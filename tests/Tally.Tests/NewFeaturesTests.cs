using System.Net;
using System.Text;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.Tests;

public sealed class NewFeaturesTests : IDisposable
{
    private readonly string _tempDir;

    public NewFeaturesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tally-new-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    #region PositionAnalytics & XIRR

    [Fact]
    public void PositionAnalytics_ComputesAverageCost_Unrealized_Realized_Fees_And_ClosedPositions()
    {
        var secOpen = new Security { Id = "s1", Ticker = "VWCE.DE", Label = "All-World" };
        var secClosed = new Security { Id = "s2", Ticker = "AAPL", Label = "Apple" };

        var trades = new List<SecurityTransaction>
        {
            // Open position: buy 10 @ $100 ($10 fee) -> cost $1010; buy 10 @ $120 ($10 fee) -> cost $1210; total 20 units, $2220 ($111 avg)
            new() { Id = "t1", Date = "2025-01-10", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 10_0000, PricePerUnit = 100_0000, Fees = 10_0000 },
            new() { Id = "t2", Date = "2025-06-10", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 10_0000, PricePerUnit = 120_0000, Fees = 10_0000 },
            // Partial sell 5 @ $140 ($5 fee) -> proceeds $695, cost removed = 5/20 * $2220 = $555 -> realized +$140, remaining cost $1665 (15 units @ $111)
            new() { Id = "t3", Date = "2025-10-10", Type = SecurityTransactionType.Sell, SecurityId = "s1", Units = 5_0000, PricePerUnit = 140_0000, Fees = 5_0000 },

            // Closed position: buy 10 @ $200 ($5 fee) -> $2005; sell 10 @ $250 ($5 fee) -> $2495 -> realized +$490
            new() { Id = "t4", Date = "2025-02-01", Type = SecurityTransactionType.Buy, SecurityId = "s2", Units = 10_0000, PricePerUnit = 200_0000, Fees = 5_0000 },
            new() { Id = "t5", Date = "2025-08-01", Type = SecurityTransactionType.Sell, SecurityId = "s2", Units = 10_0000, PricePerUnit = 250_0000, Fees = 5_0000 },
        };

        var dailyPrices = new List<SecurityPerformancePrice>
        {
            new() { SecurityId = "s1", Date = "2026-01-09", Price = 148_0000 },
            new() { SecurityId = "s1", Date = "2026-01-10", Price = 150_0000 },
        };

        var res = PositionAnalytics.Compute(
            [secOpen, secClosed],
            trades,
            [],
            dailyPrices,
            [],
            today: new DateOnly(2026, 1, 10));

        // Open position checks
        var open = Assert.Single(res.ActivePositions);
        Assert.Equal("VWCE.DE", open.Ticker);
        Assert.Equal(15_0000L, open.Units);
        Assert.Equal(166_500L, open.CostBasisCents); // $1,665.00
        Assert.Equal(111_0000L, open.AvgCostPrice);  // $111.0000
        Assert.Equal(225_000L, open.CurrentValueCents); // 15 * $150 = $2,250.00
        Assert.Equal(58_500L, open.UnrealizedGainCents); // +$585.00
        Assert.Equal(14_000L, open.RealizedGainCents);   // +$140.00
        Assert.Equal(2_500L, open.TotalFeesCents);       // $25.00
        Assert.Equal(3_000L, open.DayChangeCents);       // 15 * ($150 - $148) = +$30.00

        // Closed position checks
        var closed = Assert.Single(res.ClosedPositions);
        Assert.Equal("AAPL", closed.Ticker);
        Assert.Equal(200_500L, closed.TotalBoughtCents);
        Assert.Equal(249_500L, closed.TotalSoldCents);
        Assert.Equal(49_000L, closed.RealizedGainCents);
        Assert.Equal(1_000L, closed.TotalFeesCents);

        // Totals identity: TotalUnrealized + TotalRealized == CurrentValue - NetInvested
        long netInvested = 101_000 + 121_000 - 69_500 + 200_500 - 249_500; // $1,035.00
        Assert.Equal(res.TotalCurrentValueCents - netInvested, res.TotalUnrealizedGainCents + res.TotalRealizedGainCents);
        Assert.Equal(3_500L, res.TotalFeesCents); // $35.00
        Assert.True(res.Xirr.HasValue && res.Xirr.Value > 0.30);
    }

    [Fact]
    public void Xirr_ExactOneYearTenPercentReturn_MatchesTenPercent()
    {
        var flows = new List<(DateOnly Date, double Amount)>
        {
            (new DateOnly(2025, 1, 1), -1000.0),
            (new DateOnly(2026, 1, 1), 1100.0)
        };

        var xirr = PositionAnalytics.ComputeXirr(flows);
        Assert.NotNull(xirr);
        Assert.InRange(xirr.Value, 0.0999, 0.1001);
    }

    [Fact]
    public void Xirr_TooShortHorizon_ReturnsNull()
    {
        var flows = new List<(DateOnly Date, double Amount)>
        {
            (new DateOnly(2026, 1, 1), -1000.0),
            (new DateOnly(2026, 1, 5), 1020.0)
        };

        Assert.Null(PositionAnalytics.ComputeXirr(flows));
    }

    #endregion

    #region DailyPortfolioPerformance & SecurityRiskAnalytics

    [Fact]
    public void DailyPortfolioPerformance_ComputesDailyTwr_Drawdown_And_WeeklyDownsampling()
    {
        var sec = new Security { Id = "s1", Ticker = "ETF" };
        var trades = new List<SecurityTransaction>
        {
            new() { Id = "t1", Date = "2025-01-02", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 10_0000, PricePerUnit = 100_0000, Fees = 0 }
        };

        var dailyPrices = new List<SecurityPerformancePrice>
        {
            new() { SecurityId = "s1", Date = "2025-01-02", Price = 100_0000 },
            new() { SecurityId = "s1", Date = "2025-01-03", Price = 120_0000 }, // Peak (+20%)
            new() { SecurityId = "s1", Date = "2025-01-10", Price = 90_0000 },  // -25% drawdown from peak 120
            new() { SecurityId = "s1", Date = "2025-01-17", Price = 126_0000 }, // Recovered above peak (+26% TWR)
        };

        var result = DailyPortfolioPerformance.Compute(
            [sec],
            trades,
            dailyPrices,
            [],
            today: new DateOnly(2025, 1, 20));

        Assert.True(result.HasDailyData);
        Assert.Equal(4, result.DailyPoints.Count);
        Assert.InRange(result.DailyPoints[^1].Twr, 0.259, 0.261);
        Assert.InRange(result.MaxDrawdown, -0.251, -0.249);
        Assert.Equal("2025-01-03", result.MaxDrawdownPeakDate);
        Assert.Equal("2025-01-10", result.MaxDrawdownTroughDate);
        Assert.Equal("2025-01-17", result.MaxDrawdownRecoveryDate);
        Assert.Equal(3, result.WeeklyPoints.Count); // 3 distinct ISO weeks
    }

    [Fact]
    public void DailyPortfolioPerformance_FullLiquidationAndReentryIntoNewEtfs_PreservesTwrContinuity()
    {
        var oldEtf = new Security { Id = "old", Ticker = "OLD.DE" };
        var newEtf = new Security { Id = "new", Ticker = "NEW.DE" };

        // Buy 100 @ 100 (= 10,000), grows to 200 (+100%), sell ALL on Dec 29 for 20,000,
        // pay CGT (reinvest only 18,000) into NEW.DE on Jan 2 @ 100 (180 units), grows 10% to 110.
        // True cumulative TWR should be: 2.0 * 1.10 - 1 = +120% (with 0% drawdown!)
        var trades = new List<SecurityTransaction>
        {
            new() { Id = "t1", Date = "2024-01-02", Type = SecurityTransactionType.Buy, SecurityId = "old", Units = 100_0000, PricePerUnit = 100_0000, Fees = 0 },
            new() { Id = "t2", Date = "2024-12-29", Type = SecurityTransactionType.Sell, SecurityId = "old", Units = 100_0000, PricePerUnit = 200_0000, Fees = 0 },
            new() { Id = "t3", Date = "2025-01-02", Type = SecurityTransactionType.Buy, SecurityId = "new", Units = 180_0000, PricePerUnit = 100_0000, Fees = 0 }
        };

        var dailyPrices = new List<SecurityPerformancePrice>
        {
            new() { SecurityId = "old", Date = "2024-01-02", Price = 100_0000 },
            new() { SecurityId = "old", Date = "2024-06-15", Price = 150_0000 },
            new() { SecurityId = "old", Date = "2024-12-27", Price = 200_0000 },
            new() { SecurityId = "old", Date = "2024-12-29", Price = 200_0000 },
            new() { SecurityId = "new", Date = "2024-12-30", Price = 99_0000 },  // Cash gap day (0 units held)
            new() { SecurityId = "new", Date = "2025-01-02", Price = 100_0000 }, // Re-entry day
            new() { SecurityId = "new", Date = "2025-06-01", Price = 110_0000 }  // +10% after re-entry
        };

        var result = DailyPortfolioPerformance.Compute(
            [oldEtf, newEtf],
            trades,
            dailyPrices,
            [],
            today: new DateOnly(2025, 6, 15));

        Assert.True(result.HasDailyData);
        Assert.InRange(result.DailyPoints[^1].Twr, 1.199, 1.201); // Exact +120% TWR
        Assert.InRange(result.MaxDrawdown, -0.001, 0.0);          // Zero phantom drawdown!
    }

    [Fact]
    public void SecurityRiskAnalytics_ComputesVolatility_Drawdown_And_Correlation()
    {
        var dates = Enumerable.Range(0, 20).Select(i => new DateOnly(2025, 1, 1).AddDays(i).ToString("yyyy-MM-dd")).ToList();
        var sA = new List<PerformancePoint>();
        var sB = new List<PerformancePoint>();
        var sInv = new List<PerformancePoint>();

        double valA = 1.0, valB = 1.0, valInv = 1.0;
        for (int i = 0; i < dates.Count; i++)
        {
            double step = (i % 2 == 0) ? 0.02 : -0.01;
            if (i > 0)
            {
                valA *= (1.0 + step);
                valB *= (1.0 + step * 1.5);
                valInv *= (1.0 - step);
            }
            sA.Add(new PerformancePoint(dates[i], valA - 1.0));
            sB.Add(new PerformancePoint(dates[i], valB - 1.0));
            sInv.Add(new PerformancePoint(dates[i], valInv - 1.0));
        }

        var riskA = SecurityRiskAnalytics.ComputeFromNormalizedSeries("a", "A", sA);
        Assert.NotNull(riskA.AnnualizedVolatility);
        Assert.True(riskA.AnnualizedVolatility > 0);
        Assert.NotNull(riskA.MaxDrawdown);
        Assert.True(riskA.MaxDrawdown < 0);

        var corr = SecurityRiskAnalytics.ComputeCorrelationMatrix([("A", sA), ("B", sB), ("INV", sInv)]);
        Assert.InRange(corr.Matrix[0, 1]!.Value, 0.99, 1.0);
        Assert.InRange(corr.Matrix[0, 2]!.Value, -1.0, -0.99);
    }

    #endregion

    #region Rules Diagnostics & Triage Suggestions

    [Fact]
    public void RulesEngine_ComputeDiagnostics_DetectsShadowedAndUnusedRules_AndLivePreview()
    {
        var rules = new List<Rule>
        {
            new() { Id = "r1", Name = "All Supermarkets", SortOrder = 0, MatchPattern = "freshmart|whole foods", ActionCategoryId = "c1" },
            new() { Id = "r2", Name = "FreshMart Only", SortOrder = 1, MatchPattern = "freshmart", ActionCategoryId = "c2" },
            new() { Id = "r3", Name = "Unused Rule", SortOrder = 2, MatchPattern = "never_matches_anything", ActionCategoryId = "c3" }
        };

        var txns = new List<Transaction>
        {
            new() { Id = "tx1", Date = "2026-01-10", Amount = -5000, Description = "FreshMart #1", AccountId = "a1", CategoryId = "c1" },
            new() { Id = "tx2", Date = "2026-01-15", Amount = -6000, Description = "Whole Foods", AccountId = "a1", CategoryId = "c1" }
        };

        var triage = new List<TriageTransaction>
        {
            new() { Id = "tr1", Date = "2026-01-20", Amount = -4500, Description = "FreshMart #2" }
        };

        var diags = RulesEngine.ComputeDiagnostics(rules, txns, triage);

        Assert.Equal(2, diags["r1"].EffectiveTransactionMatches);
        Assert.Equal(1, diags["r1"].EffectiveTriageMatches);
        Assert.False(diags["r1"].IsCompletelyShadowed);

        Assert.Equal(0, diags["r2"].EffectiveTransactionMatches);
        Assert.Equal(1, diags["r2"].RawTransactionMatches);
        Assert.True(diags["r2"].IsCompletelyShadowed);
        Assert.Equal("All Supermarkets", diags["r2"].ShadowedByRuleName);

        Assert.Equal(0, diags["r3"].RawTransactionMatches);

        var live = RulesEngine.PreviewSingleRuleLive(rules[1], txns, triage, maxSamples: 5);
        Assert.Equal(1, live.TransactionMatchCount);
        Assert.Equal(1, live.TriageMatchCount);
        Assert.Equal(2, live.Samples.Count);
    }

    [Fact]
    public void TriageSuggestionEngine_SuggestsMatchingRuleAndHistoricalCategory()
    {
        var cats = new List<Category>
        {
            new() { Id = "c1", Name = "Groceries", Type = CategoryType.Cyclical },
            new() { Id = "c2", Name = "Dining", Type = CategoryType.Cyclical }
        };
        var accs = new List<Account> { new() { Id = "a1", Name = "Checking", IsDefault = true } };
        var history = new List<Transaction>
        {
            new() { Id = "h1", Date = "2026-01-05", Amount = -1250, Description = "Blue Bottle Coffee Midtown", AccountId = "a1", CategoryId = "c2" },
            new() { Id = "h2", Date = "2026-01-12", Amount = -1400, Description = "Blue Bottle Coffee Airport", AccountId = "a1", CategoryId = "c2" },
            new() { Id = "h3", Date = "2026-01-15", Amount = -6500, Description = "FreshMart Supermarket", AccountId = "a1", CategoryId = "c1" }
        };

        var item = new TriageTransaction
        {
            Id = "tr1",
            Date = "2026-01-20",
            Amount = -1325,
            Description = "BLUE BOTTLE COFFEE #441"
        };

        var suggestions = TriageSuggestionEngine.Suggest(item, history, cats, accs);
        var top = Assert.Single(suggestions);
        Assert.Equal(TriageSuggestionKind.Category, top.Kind);
        Assert.Equal("c2", top.TargetId);
        Assert.Equal(2, top.MatchCount);
    }

    #endregion

    #region DataAuditEngine

    [Fact]
    public void DataAuditEngine_DetectsAllIntegrityIssues_AndIgnoresIntentionalSplitSiblings()
    {
        var acc = new Account { Id = "a1", Name = "Checking", IsDefault = true };
        var cat = new Category { Id = "c1", Name = "Groceries", Type = CategoryType.Cyclical };
        var sec = new Security { Id = "s1", Ticker = "VWCE.DE" };

        var splitGroup = "grp-1";
        var txns = new List<Transaction>
        {
            // Uncategorized
            new() { Id = "t1", Date = "2026-01-01", Amount = -1000, Description = "Mystery Charge", AccountId = "a1" },
            // Orphaned category
            new() { Id = "t2", Date = "2026-01-02", Amount = -2000, Description = "Deleted Cat Txn", AccountId = "a1", CategoryId = "deleted-cat" },
            // Exact duplicate pair
            new() { Id = "t3", Date = "2026-01-05", Amount = -3500, Description = "Coffee Shop", AccountId = "a1", CategoryId = "c1" },
            new() { Id = "t4", Date = "2026-01-05", Amount = -3500, Description = "Coffee Shop", AccountId = "a1", CategoryId = "c1" },
            // Intentional split siblings with identical amount/desc -> must NOT be flagged as duplicate
            new() { Id = "t5", Date = "2026-01-06", Amount = -5000, Description = "Target Split", AccountId = "a1", CategoryId = "c1", GroupId = splitGroup },
            new() { Id = "t6", Date = "2026-01-06", Amount = -5000, Description = "Target Split", AccountId = "a1", CategoryId = "c1", GroupId = splitGroup },
            // Self transfer
            new() { Id = "t7", Date = "2026-01-07", Amount = -4000, Description = "Self Move", AccountId = "a1", TransferAccountId = "a1" },
            // Orphan single-item split
            new() { Id = "t8", Date = "2026-01-08", Amount = -1200, Description = "Lonely Split", AccountId = "a1", CategoryId = "c1", GroupId = "orphan-grp" }
        };

        var rules = new List<Rule>
        {
            new() { Id = "r1", Name = "Rule Orphan", SortOrder = 0, MatchPattern = "coffee", ActionCategoryId = "missing-cat" }
        };

        var trades = new List<SecurityTransaction>
        {
            // Oversold: sells 10 when only 5 bought
            new() { Id = "st1", Date = "2026-01-01", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 5_0000, PricePerUnit = 100_0000, Fees = 0 },
            new() { Id = "st2", Date = "2026-01-05", Type = SecurityTransactionType.Sell, SecurityId = "s1", Units = 10_0000, PricePerUnit = 110_0000, Fees = 0 }
        };

        var report = DataAuditEngine.Run(
            txns,
            [],
            [cat],
            [acc],
            rules,
            [sec],
            trades,
            [],
            [],
            today: new DateOnly(2026, 2, 1));

        Assert.Contains(report.Issues, i => i.Category == AuditCategory.UncategorizedTransactions && i.EntityId == "t1");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.OrphanedReferences && i.EntityId == "t2");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.OrphanedReferences && i.EntityId == "r1");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.DuplicateTransactions && i.EntityId == "t4");
        Assert.DoesNotContain(report.Issues, i => i.Category == AuditCategory.DuplicateTransactions && (i.EntityId == "t5" || i.EntityId == "t6"));
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.SplitAndTransferIntegrity && i.EntityId == "t7");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.SplitAndTransferIntegrity && i.EntityId == "t8");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.OversoldSecurities && i.EntityId == "s1");
    }

    #endregion

    #region Rate-Limit Retry & Incremental Refresh

    private sealed class SequenceMockHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, int, HttpResponseMessage> _handler;
        public int CallCount { get; private set; }
        public List<string> RequestedUrls { get; } = [];

        public SequenceMockHandler(Func<HttpRequestMessage, int, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            RequestedUrls.Add(request.RequestUri!.ToString());
            return Task.FromResult(_handler(request, CallCount));
        }
    }

    [Fact]
    public async Task YahooFinanceClient_RetriesOnHttp429_AndSucceeds()
    {
        var handler = new SequenceMockHandler((_, call) =>
        {
            if (call == 1)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {
                      "chart": {
                        "result": [
                          {
                            "meta": { "regularMarketPrice": 123.45 },
                            "timestamp": [],
                            "indicators": { "quote": [ { "close": [] } ] }
                          }
                        ]
                      }
                    }
                    """, Encoding.UTF8, "application/json")
            };
        });

        var client = new YahooFinanceClient(
            new HttpClient(handler),
            requestDelay: TimeSpan.Zero,
            retryBaseDelay: TimeSpan.Zero);

        var price = await client.FetchCurrentPriceAsync("TEST");
        Assert.Equal(2, handler.CallCount);
        Assert.Equal(1_234_500L, price);
    }

    [Fact]
    public async Task RefreshPerformancePricesAsync_UsesIncrementalRange_AndDerivesMonthlyCache()
    {
        var dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new TallyDatabase(dbPath);
        await using var queue = new SqliteWriteQueue(db);
        var settings = new SettingsStore(queue);
        var finance = new FinanceStore(queue);
        var securities = new SecuritiesStore(queue);
        var data = new TallyDataService(queue, settings, finance, securities);
        await data.LoadAllAsync();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var oldDate = today.AddYears(-6);
        var recentDate = today.AddDays(-3);

        var sec = securities.AddSecurity("INC.DE");
        securities.AddTrade(new SecurityTransaction
        {
            Id = Guid.NewGuid().ToString(),
            Date = oldDate.ToString("yyyy-MM-dd"),
            Type = SecurityTransactionType.Buy,
            SecurityId = sec.Id,
            Units = 10_0000,
            PricePerUnit = 100_0000,
            Fees = 0
        });

        // Pre-seed existing daily cache covering required history (Jan 1 of first trade year - 10d) up to 3 days ago
        var requiredStart = SecurityPerformance.GetRequiredHistoryStart(securities.SecurityTransactions, today);
        securities.ApplyPerformancePriceUpdates(
        [
            new SecurityPerformanceBatchUpdate(
                sec.Id,
                null,
                null,
                [
                    new SecurityPerformancePrice { SecurityId = sec.Id, Date = requiredStart.ToString("yyyy-MM-dd"), Price = 95_0000 },
                    new SecurityPerformancePrice { SecurityId = sec.Id, Date = recentDate.ToString("yyyy-MM-dd"), Price = 150_0000 }
                ],
                [],
                new SecurityPerformanceMetadata { SecurityId = sec.Id, InceptionDate = requiredStart.AddYears(-1).ToString("yyyy-MM-dd"), CacheVersion = YahooFinanceClient.PerformanceCacheVersion })
        ]);

        var barTs = new DateTimeOffset(today.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        var handler = new SequenceMockHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""
                {
                  "chart": {
                    "result": [
                      {
                        "meta": {
                          "exchangeTimezoneName": "UTC",
                          "firstTradeDate": 1400000000
                        },
                        "timestamp": [{{barTs}}],
                        "indicators": {
                          "quote": [
                            {
                              "open": [155.0],
                              "high": [156.0],
                              "low": [154.0],
                              "close": [155.5],
                              "volume": [1000]
                            }
                          ]
                        }
                      }
                    ]
                  }
                }
                """, Encoding.UTF8, "application/json")
        });

        var yahoo = new YahooFinanceClient(new HttpClient(handler), TimeSpan.Zero, TimeSpan.Zero);
        var refresh = new PriceRefreshService(yahoo, securities);

        var (refreshed, errors) = await refresh.RefreshPerformancePricesAsync();

        Assert.Equal(1, refreshed);
        Assert.Empty(errors);

        // Verify the daily URL requested an incremental period1 (approx 10 days ago), NOT 6 years ago!
        var dailyUrl = handler.RequestedUrls.First(u => u.Contains("interval=1d"));
        var expectedIncrementalStart = new DateTimeOffset(recentDate.AddDays(-7).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Contains($"period1={expectedIncrementalStart}", dailyUrl);

        // Verify monthly cache was automatically derived for current month with zero extra requests
        var currentYm = today.ToString("yyyy-MM");
        Assert.Equal(1_555_000L, securities.GetPriceCacheEntry(sec.Id, currentYm)?.Price);
    }

    [Fact]
    public void SecurityPerformance_1M_UsesHourlyIntradayWhenAvailable_AndFallsBackToDailyWhenSparse()
    {
        var today = new DateOnly(2026, 6, 30);
        var daily = new List<SecurityPerformancePrice>();
        for (int d = 0; d <= 40; d++)
        {
            var dt = new DateOnly(2026, 5, 21).AddDays(d);
            daily.Add(new SecurityPerformancePrice { SecurityId = "s1", Date = dt.ToString("yyyy-MM-dd"), Price = 100_0000 + d * 2500 });
        }

        // Only 5 days of intraday -> should NOT truncate 1M, must fall back to daily
        var fiveDayIntraday = new List<SecurityPerformanceIntradayPrice>();
        for (int d = 25; d <= 29; d++)
        {
            for (int h = 9; h <= 16; h++)
            {
                var ts = new DateTimeOffset(2026, 6, d, h, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
                fiveDayIntraday.Add(new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts, Price = 110_0000 });
            }
        }

        var fallback1M = SecurityPerformance.ComputeSeriesForPeriod("1M", daily, fiveDayIntraday, null, today);
        Assert.DoesNotContain(fallback1M, p => p.Label.Contains('T')); // Fell back to daily dates

        // Full 1M of hourly intraday (plus 5m bars in last 2 days) -> should use uniform hourly resolution!
        var fullHourly = new List<SecurityPerformanceIntradayPrice>();
        for (int d = 1; d <= 30; d++)
        {
            for (int h = 9; h <= 15; h++)
            {
                var ts = new DateTimeOffset(2026, 6, d, h, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
                fullHourly.Add(new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts, Price = 102_0000 + d * 2000 + h * 100 });
                if (d >= 29)
                {
                    // Extra 5m bars in same hour should be downsampled to 1 bar/hour
                    fullHourly.Add(new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts + 300, Price = 102_0000 + d * 2000 + h * 100 + 50 });
                }
            }
        }

        var hourly1M = SecurityPerformance.ComputeSeriesForPeriod("1M", daily, fullHourly, null, today);
        Assert.True(hourly1M.Count == 30 * 7 + 1); // 210 uniform hourly bars + 1 baseline
        Assert.All(hourly1M, p => Assert.Contains('T', p.Label));
    }

    [Fact]
    public void MergeIntradayHistory_DownsamplesAged5mBarsToHourly_AndKeepsFresh5mTail()
    {
        var today = new DateOnly(2026, 6, 30);
        // 10 days ago: three 5m bars in the same UTC hour -> should collapse to 1 hourly bar (latest timestamp)
        var oldBase = new DateTimeOffset(2026, 6, 20, 14, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var cached = new List<SecurityPerformanceIntradayPrice>
        {
            new() { SecurityId = "s1", Timestamp = oldBase, Price = 100_0000 },
            new() { SecurityId = "s1", Timestamp = oldBase + 300, Price = 101_0000 },
            new() { SecurityId = "s1", Timestamp = oldBase + 600, Price = 102_0000 },
        };

        var freshBase = new DateTimeOffset(2026, 6, 29, 14, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var freshFiveMin = new List<(long Timestamp, long Price)>
        {
            (freshBase, 105_0000),
            (freshBase + 300, 106_0000),
            (freshBase + 600, 107_0000),
        };

        var merged = PriceRefreshService.MergeIntradayHistory(cached, [], freshFiveMin, today);
        Assert.Equal(4, merged.Count); // 1 downsampled old hourly bar + 3 fresh 5m bars
        Assert.Equal((oldBase + 600, 102_0000L), merged[0]);
        Assert.Equal((freshBase, 105_0000L), merged[1]);
        Assert.Equal((freshBase + 600, 107_0000L), merged[3]);
    }

    [Fact]
    public void ComputeDailyDateTickLabels_MatchesMonthlyStepOnMultiYearTimeline()
    {
        // 9 years (~108 months, ~2,200 weekdays) -> should show Jan, Apr, Jul, Oct just like Monthly
        var dates = new List<string>();
        var start = new DateOnly(2018, 1, 2);
        var end = new DateOnly(2026, 12, 24);
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            dates.Add(d.ToString("yyyy-MM-dd"));
        }

        var labels = ChartTickCalculator.ComputeDailyDateTickLabels(dates);
        var nonEmpty = labels.Where(l => !string.IsNullOrEmpty(l)).ToList();

        Assert.Contains("Jan", nonEmpty);
        Assert.Contains("Apr", nonEmpty);
        Assert.Contains("Jul", nonEmpty);
        Assert.Contains("Oct", nonEmpty);
        Assert.Equal(36, nonEmpty.Count); // 9 years * 4 quarters
    }

    #endregion
}
