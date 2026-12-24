using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Services;

namespace Tally.Tests;

public sealed class DomainAlgorithmTests
{
    #region CurrencyFormatter & SecuritiesMath

    [Fact]
    public void CurrencyFormatter_FormatsMoneyAxisAndPrivacyCorrectly()
    {
        Assert.Equal("$1,234.56", CurrencyFormatter.FormatCents(123456, "$"));
        Assert.Equal("-$50.00", CurrencyFormatter.FormatCents(-5000, "$"));
        Assert.Equal("€1,235", CurrencyFormatter.FormatCents(123456, "€", noCents: true));
        Assert.Equal("€XXXX.XX", CurrencyFormatter.FormatCents(123456, "€", privacyMode: true));
        Assert.Equal("€XXXX", CurrencyFormatter.FormatCents(123456, "€", noCents: true, privacyMode: true));

        Assert.Equal("$XXXX", CurrencyFormatter.FormatChartAxisTick(5000, "$", privacyMode: true));
        Assert.Equal("$500", CurrencyFormatter.FormatChartAxisTick(500, "$"));
        Assert.Equal("$1.5k", CurrencyFormatter.FormatChartAxisTick(1500, "$"));
        Assert.Equal("$12k", CurrencyFormatter.FormatChartAxisTick(12400, "$"));
        Assert.Equal("$1.5M", CurrencyFormatter.FormatChartAxisTick(1_500_000, "$"));
        Assert.Equal("$12M", CurrencyFormatter.FormatChartAxisTick(12_300_000, "$"));
        Assert.Equal("-€2.5k", CurrencyFormatter.FormatChartAxisTick(-2500, "€"));
    }

    [Fact]
    public void SecuritiesMath_ScalesBy10000_AndComputesExactFeeInclusiveCostAndProceeds()
    {
        Assert.Equal(40_000L, SecuritiesMath.ToScaledUnits(4m));
        Assert.Equal(105_000L, SecuritiesMath.ToScaledPrice(10.50m));
        Assert.Equal("4.25", SecuritiesMath.UnitsToDisplay(42_500L));
        Assert.Equal("XXXX", SecuritiesMath.UnitsToDisplay(42_500L, privacyMode: true));
        Assert.Equal("$10.5000", SecuritiesMath.PriceToDisplay(105_000L, "$"));

        var buy = new SecurityTransaction
        {
            Id = "1",
            Date = "2026-01-15",
            Type = SecurityTransactionType.Buy,
            SecurityId = "s1",
            Units = 100_000L,       // 10 units
            PricePerUnit = 500_000L, // $50.0000
            Fees = 25_000L          // $2.5000
        };
        // 10 * 50 + 2.50 = $502.50 -> 50250 cents
        Assert.Equal(50_250L, SecuritiesMath.TxnCostCents(buy));
        // Proceeds if sold: 10 * 50 - 2.50 = $497.50 -> 49750 cents
        Assert.Equal(49_750L, SecuritiesMath.TxnProceedsCents(buy));
    }

    #endregion

    #region BankCsvParser & SecuritiesCsvParser

    [Fact]
    public void BankCsvParser_DetectsHeadersColumnsDatesAmounts_IgnoresIgnoredCols_AndDeduplicates()
    {
        var csv = """
        Statement Export
        Account: Checking

        Date;Merchant;Notes;Extra;Amount
        29.02.2024;Coffee Shop;Morning;IGNORE_ME;-4,50 €
        2024/3/1;Employer;Salary;IGNORE_ME;1.234,56 €
        03/02/2024;Hardware;Tools;IGNORE_ME;-1,234
        29.02.2024;Coffee Shop;Morning;IGNORE_ME;-4,50 €
        29.02.2025;Invalid Leap;Bad;IGNORE_ME;-10,00
        """;

        var parsed = BankCsvParser.ParseRaw(csv);
        Assert.Equal(";", parsed.Delimiter);
        Assert.Equal(2, parsed.HeaderRowIndex);
        Assert.Equal(BankCsvField.Date, parsed.Columns[0].SuggestedField);
        Assert.Equal(BankCsvField.Amount, parsed.Columns[4].SuggestedField);

        var mapping = new[]
        {
            BankCsvField.Date,
            BankCsvField.Description,
            BankCsvField.Description,
            BankCsvField.Ignore,
            BankCsvField.Amount
        };

        var preview = BankCsvParser.MapAndPreview(parsed.DataRows, mapping, [], []);
        Assert.Equal(3, preview.ValidNewRows.Count);
        Assert.Single(preview.DuplicateRows);
        Assert.Single(preview.InvalidRows); // 29.02.2025 is not a leap year

        Assert.Equal("2024-02-29", preview.ValidNewRows[0].Date);
        Assert.Equal(-450L, preview.ValidNewRows[0].AmountCents);
        Assert.Equal("Coffee Shop | Morning", preview.ValidNewRows[0].Description);
        Assert.DoesNotContain("IGNORE_ME", preview.ValidNewRows[0].Description);

        Assert.Equal("2024-03-01", preview.ValidNewRows[1].Date);
        Assert.Equal(123456L, preview.ValidNewRows[1].AmountCents);

        // "-1,234" must be -$1,234.00 = -123400 cents (fixes v1 bug!)
        Assert.Equal("2024-03-02", preview.ValidNewRows[2].Date);
        Assert.Equal(-123400L, preview.ValidNewRows[2].AmountCents);
    }

    [Fact]
    public void SecuritiesCsvParser_ParsesTradesAndIdentifiesNewTickers()
    {
        var tsv = "Date\tType\tStock\tUnits\tPrice\tFees\n" +
                  "2026-01-10\tBuy\tETF1.DE\t10.5\t100.25\t1.50\n" +
                  "15.02.2026\tsell\tETF2.AS\t5\t50\t\n";

        var existing = new[] { new Security { Id = "s1", Ticker = "ETF1.DE" } };
        var res = SecuritiesCsvParser.Parse(tsv, existing);

        Assert.Empty(res.Errors);
        Assert.Equal(2, res.ValidRows.Count);
        Assert.Equal(["ETF2.AS"], res.NewTickers);
        Assert.Equal(105_000L, res.ValidRows[0].Units);
        Assert.Equal(1_002_500L, res.ValidRows[0].PricePerUnit);
        Assert.Equal(15_000L, res.ValidRows[0].Fees);
        Assert.Equal("2026-02-15", res.ValidRows[1].Date);
        Assert.Equal(SecurityTransactionType.Sell, res.ValidRows[1].Type);
        Assert.Equal(0L, res.ValidRows[1].Fees);
    }

    #endregion

    #region RulesEngine

    [Fact]
    public void RulesEngine_ValidatesMatchesPrioritizesAndApplies()
    {
        var invalidRule = new Rule { Id = "r0", Name = "", SortOrder = 0 };
        Assert.NotNull(RulesEngine.ValidateRule(invalidRule));

        var r1 = new Rule
        {
            Id = "r1",
            Name = "Coffee",
            SortOrder = 0,
            MatchPattern = "coffee",
            MatchMinAmount = -1000,
            MatchMaxAmount = -100,
            ActionCategoryId = "cat-food"
        };
        var r2 = new Rule
        {
            Id = "r2",
            Name = "Fallback Delete",
            SortOrder = 1,
            MatchPattern = "coffee",
            ActionDelete = true
        };

        Assert.Null(RulesEngine.ValidateRule(r1));
        Assert.Null(RulesEngine.ValidateRule(r2));

        var triage = new List<TriageTransaction>
        {
            new() { Id = "t1", Date = "2026-01-05", Amount = -500, Description = "Morning COFFEE" },
            new() { Id = "t2", Date = "2026-01-06", Amount = -5000, Description = "Bulk Coffee Machine" }
        };

        var preview = RulesEngine.PreviewForTriage([r2, r1], triage); // unsorted input tests SortOrder priority
        Assert.Equal(1, preview.UpdateCount);
        Assert.Equal(1, preview.DeleteCount);
        Assert.Equal("r1", preview.Items.First(i => i.TransactionId == "t1").MatchedRule.Id);
        Assert.Equal("r2", preview.Items.First(i => i.TransactionId == "t2").MatchedRule.Id);

        var applied = RulesEngine.ComputeTriageApply(preview, triage, [], "acc-1");
        Assert.Equal(2, applied.TriageIdsToDelete.Count);
        Assert.Single(applied.TransactionsToAdd);
        Assert.Equal("cat-food", applied.TransactionsToAdd[0].CategoryId);
    }

    #endregion

    #region Analytics & Pivot Tables

    [Fact]
    public void AnalyticsAndPivot_HandlesRefundsWithoutMathAbs_Transfers_AndExcludedCategories()
    {
        var cats = new[]
        {
            new Category { Id = "inc", Name = "Salary", Type = CategoryType.Income, SortOrder = 0 },
            new Category { Id = "fix", Name = "Rent", Type = CategoryType.Fixed, SortOrder = 1 },
            new Category { Id = "cyc", Name = "Shopping", Type = CategoryType.Cyclical, SortOrder = 2 },
            new Category { Id = "exc", Name = "Tax Pass-through", Type = CategoryType.Irregular, SortOrder = 3, ExcludeFromReports = true }
        };
        var accs = new[]
        {
            new Account { Id = "a1", Name = "Checking", IsDefault = true },
            new Account { Id = "a2", Name = "Savings" }
        };
        var txns = new[]
        {
            new Transaction { Id = "1", Date = "2026-01-05", Amount = 300_000, Description = "Pay", AccountId = "a1", CategoryId = "inc" },
            new Transaction { Id = "2", Date = "2026-01-10", Amount = -100_000, Description = "Rent", AccountId = "a1", CategoryId = "fix" },
            new Transaction { Id = "3", Date = "2026-01-12", Amount = -20_000, Description = "Shoes", AccountId = "a1", CategoryId = "cyc" },
            new Transaction { Id = "4", Date = "2026-01-15", Amount = 5_000, Description = "Shoes Refund", AccountId = "a1", CategoryId = "cyc" },
            new Transaction { Id = "5", Date = "2026-01-20", Amount = -50_000, Description = "To Savings", AccountId = "a1", TransferAccountId = "a2" },
            new Transaction { Id = "6", Date = "2026-01-25", Amount = -99_999, Description = "Excluded", AccountId = "a1", CategoryId = "exc" }
        };

        // Account balances include ALL transactions (including transfers & excluded)
        var balances = TransactionAnalytics.ComputeAccountBalances(txns, accs);
        Assert.Equal(300_000 - 100_000 - 20_000 + 5_000 - 50_000 - 99_999, balances[0].BalanceCents);
        Assert.Equal(50_000, balances[1].BalanceCents);

        // Summary excludes transfers and ExcludeFromReports; refund reduces expenses!
        var summary = TransactionAnalytics.ComputeTransactionSummary(txns, cats);
        Assert.Equal(300_000, summary.TotalIncomeCents);
        Assert.Equal(-115_000, summary.TotalExpensesCents); // -100k - 20k + 5k
        Assert.Equal(185_000, summary.NetCents);

        // Yearly category spending: Shopping = 20000 - 5000 = 15000 (refund subtracted!)
        var spending = TransactionAnalytics.ComputeYearlyCategorySpending(txns, cats);
        Assert.Equal(2, spending.Count);
        Assert.Equal(100_000, spending[0].TotalSpendingCents); // Rent
        Assert.Equal(15_000, spending[1].TotalSpendingCents);  // Shopping

        // Pivot table
        var yearly = PivotTableCalculator.ComputeYearlyPivotTable(txns, cats);
        Assert.Single(yearly);
        Assert.Equal(300_000, yearly[0].IncomeCents);
        Assert.Equal(-100_000, yearly[0].FixedCents);
        Assert.Equal(-15_000, yearly[0].CyclicalCents); // signed sum with refund
        Assert.Equal(185_000, yearly[0].TotalCents);
    }

    #endregion

    #region Portfolio & Security Performance

    [Fact]
    public void PortfolioPerformance_ComputesCheckpointsModifiedDietzTwrAndDrawdown()
    {
        var secs = new[] { new Security { Id = "s1", Ticker = "AAA.DE" } };
        var trades = new[]
        {
            new SecurityTransaction
            {
                Id = "t1", Date = "2026-01-05", Type = SecurityTransactionType.Buy,
                SecurityId = "s1", Units = 100_000, PricePerUnit = 1_000_000, Fees = 0 // 10 @ $100 = $1000
            }
        };
        var prices = new[]
        {
            new SecurityPriceCacheEntry { Id = "s1_2026-01", SecurityId = "s1", YearMonth = "2026-01", Price = 1_000_000, Final = true }, // $1000
            new SecurityPriceCacheEntry { Id = "s1_2026-02", SecurityId = "s1", YearMonth = "2026-02", Price = 1_200_000, Final = true }, // $1200 (+20%)
            new SecurityPriceCacheEntry { Id = "s1_2026-03", SecurityId = "s1", YearMonth = "2026-03", Price = 900_000, Final = true },   // $900 (-25% from peak)
            new SecurityPriceCacheEntry { Id = "s1_2026-04", SecurityId = "s1", YearMonth = "2026-04", Price = 1_100_000, Final = false } // $1100
        };

        var perf = PortfolioPerformance.Compute(secs, trades, prices, new DateOnly(2026, 4, 15));
        Assert.Equal(4, perf.Checkpoints.Count);
        Assert.Equal(100_000L, perf.NetInvestedCents);
        Assert.Equal(110_000L, perf.CurrentValueCents);
        Assert.Equal(10_000L, perf.TotalGainLossCents);
        Assert.Equal(0.10, perf.TotalGainLossPct!.Value, 6);
        Assert.Equal(0.10, perf.TwrOverTime[^1].Twr, 6);
        Assert.Equal(-0.25, perf.MaxDrawdown, 6);
    }

    [Fact]
    public void PortfolioPerformance_YearlySummary_SplitsNetChangeIntoContributionsAndGain()
    {
        var secs = new[] { new Security { Id = "s1", Ticker = "AAA.DE" } };
        var trades = new[]
        {
            // 2023-06: Buy 10 @ $100 + $5 fee = $1,005.00
            new SecurityTransaction
            {
                Id = "t1", Date = "2023-06-15", Type = SecurityTransactionType.Buy,
                SecurityId = "s1", Units = 100_000, PricePerUnit = 1_000_000, Fees = 50_000
            },
            // 2024-03: Buy 10 @ $120 + $5 fee = $1,205.00
            new SecurityTransaction
            {
                Id = "t2", Date = "2024-03-10", Type = SecurityTransactionType.Buy,
                SecurityId = "s1", Units = 100_000, PricePerUnit = 1_200_000, Fees = 50_000
            },
            // 2025-05: Sell 5 @ $140 - $5 fee = -$695.00 contribution
            new SecurityTransaction
            {
                Id = "t3", Date = "2025-05-01", Type = SecurityTransactionType.Sell,
                SecurityId = "s1", Units = 50_000, PricePerUnit = 1_400_000, Fees = 50_000
            }
        };
        var prices = new[]
        {
            new SecurityPriceCacheEntry { Id = "s1_2023-12", SecurityId = "s1", YearMonth = "2023-12", Price = 1_100_000, Final = true }, // 10 * 110 = $1,100
            new SecurityPriceCacheEntry { Id = "s1_2024-12", SecurityId = "s1", YearMonth = "2024-12", Price = 1_300_000, Final = true }, // 20 * 130 = $2,600
            new SecurityPriceCacheEntry { Id = "s1_2025-12", SecurityId = "s1", YearMonth = "2025-12", Price = 1_500_000, Final = true }, // 15 * 150 = $2,250
            new SecurityPriceCacheEntry { Id = "s1_2026-04", SecurityId = "s1", YearMonth = "2026-04", Price = 1_400_000, Final = false } // 15 * 140 = $2,100
        };

        var perf = PortfolioPerformance.Compute(secs, trades, prices, new DateOnly(2026, 4, 15));
        Assert.Equal(4, perf.YearlySummary.Count);

        // 2023: Start $0, End $1,100, Net +$1,100, Contrib +$1,005, Gain +$95
        Assert.Equal(new YearlyPortfolioSummaryRow(2023, 0, 110_000, 110_000, 100_500, 9_500), perf.YearlySummary[0]);
        // 2024: Start $1,100, End $2,600, Net +$1,500, Contrib +$1,205, Gain +$295
        Assert.Equal(new YearlyPortfolioSummaryRow(2024, 110_000, 260_000, 150_000, 120_500, 29_500), perf.YearlySummary[1]);
        // 2025: Start $2,600, End $2,250, Net -$350, Contrib -$695, Gain +$345
        Assert.Equal(new YearlyPortfolioSummaryRow(2025, 260_000, 225_000, -35_000, -69_500, 34_500), perf.YearlySummary[2]);
        // 2026 (YTD through 2026-04): Start $2,250, End $2,100, Net -$150, Contrib $0, Gain -$150
        Assert.Equal(new YearlyPortfolioSummaryRow(2026, 225_000, 210_000, -15_000, 0, -15_000), perf.YearlySummary[3]);

        // Totals telescope exactly to portfolio KPIs
        Assert.Equal(perf.CurrentValueCents, perf.YearlySummary.Sum(r => r.NetChangeCents));
        Assert.Equal(perf.NetInvestedCents, perf.YearlySummary.Sum(r => r.ContributionsCents));
        Assert.Equal(perf.TotalGainLossCents, perf.YearlySummary.Sum(r => r.GainCents));
    }

    [Fact]
    public void PortfolioPerformance_YearlySummary_HandlesFullLiquidationAndReentryAndUncachedCurrentMonth()
    {
        var secs = new[] { new Security { Id = "s1", Ticker = "AAA.DE" } };
        var trades = new[]
        {
            // 2022: Buy 10 @ $100 = $1,000
            new SecurityTransaction
            {
                Id = "t1", Date = "2022-06-01", Type = SecurityTransactionType.Buy,
                SecurityId = "s1", Units = 100_000, PricePerUnit = 1_000_000, Fees = 0
            },
            // 2023-06: Sell all 10 @ $120 = $1,200 proceeds (0 holdings at 2023-12)
            new SecurityTransaction
            {
                Id = "t2", Date = "2023-06-01", Type = SecurityTransactionType.Sell,
                SecurityId = "s1", Units = 100_000, PricePerUnit = 1_200_000, Fees = 0
            },
            // 2025-02: Re-enter 10 @ $100 = $1,000
            new SecurityTransaction
            {
                Id = "t3", Date = "2025-02-01", Type = SecurityTransactionType.Buy,
                SecurityId = "s1", Units = 100_000, PricePerUnit = 1_000_000, Fees = 0
            },
            // 2026-04: Trade in uncached current month (should not distort 2026-03 cutoff)
            new SecurityTransaction
            {
                Id = "t4", Date = "2026-04-02", Type = SecurityTransactionType.Buy,
                SecurityId = "s1", Units = 50_000, PricePerUnit = 1_000_000, Fees = 0
            }
        };
        var prices = new[]
        {
            new SecurityPriceCacheEntry { Id = "s1_2022-12", SecurityId = "s1", YearMonth = "2022-12", Price = 1_100_000, Final = true }, // $1,100
            new SecurityPriceCacheEntry { Id = "s1_2025-12", SecurityId = "s1", YearMonth = "2025-12", Price = 1_150_000, Final = true }, // $1,150
            new SecurityPriceCacheEntry { Id = "s1_2026-03", SecurityId = "s1", YearMonth = "2026-03", Price = 1_250_000, Final = true }  // $1,250 (2026-04 NOT cached)
        };

        var perf = PortfolioPerformance.Compute(secs, trades, prices, new DateOnly(2026, 4, 15));
        Assert.Equal(5, perf.YearlySummary.Count);

        // 2022: Start $0, End $1,100, Net +$1,100, Contrib +$1,000, Gain +$100
        Assert.Equal(new YearlyPortfolioSummaryRow(2022, 0, 110_000, 110_000, 100_000, 10_000), perf.YearlySummary[0]);
        // 2023: Liquidated at $1,200 from $1,100 start -> Net -$1,100, Contrib -$1,200, Gain +$100
        Assert.Equal(new YearlyPortfolioSummaryRow(2023, 110_000, 0, -110_000, -120_000, 10_000), perf.YearlySummary[1]);
        // 2024: No holdings, no trades -> all 0
        Assert.Equal(new YearlyPortfolioSummaryRow(2024, 0, 0, 0, 0, 0), perf.YearlySummary[2]);
        // 2025: Re-entered $1,000, ended $1,150 -> Net +$1,150, Contrib +$1,000, Gain +$150
        Assert.Equal(new YearlyPortfolioSummaryRow(2025, 0, 115_000, 115_000, 100_000, 15_000), perf.YearlySummary[3]);
        // 2026 (through 2026-03): Start $1,150, End $1,250, Net +$100, Contrib $0, Gain +$100 (April buy excluded until April priced)
        Assert.Equal(new YearlyPortfolioSummaryRow(2026, 115_000, 125_000, 10_000, 0, 10_000), perf.YearlySummary[4]);

        // Empty portfolio produces empty summary
        var empty = PortfolioPerformance.Compute(secs, [], prices, new DateOnly(2026, 4, 15));
        Assert.Empty(empty.YearlySummary);
    }

    [Fact]
    public void SecurityPerformance_RespectsInceptionDateAndIntradaySeries()
    {
        var daily = new[]
        {
            new SecurityPerformancePrice { SecurityId = "s1", Date = "2025-12-31", Price = 1_000_000 },
            new SecurityPerformancePrice { SecurityId = "s1", Date = "2026-06-01", Price = 1_150_000 }
        };

        // Inception after boundary -> empty
        var empty = SecurityPerformance.NormalizedFromBoundary(daily, "2026-01-01", "2026-06-01", inceptionDate: "2026-02-01");
        Assert.Empty(empty);

        // Valid boundary
        var series = SecurityPerformance.NormalizedFromBoundary(daily, "2026-01-01", "2026-06-01", inceptionDate: "2020-01-01");
        Assert.Equal(2, series.Count);
        Assert.Equal(0.0, series[0].ReturnFraction, 6);
        Assert.Equal(0.15, series[1].ReturnFraction, 6);

        // Intraday 1D series
        var ts1 = new DateTimeOffset(2026, 6, 2, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var ts2 = new DateTimeOffset(2026, 6, 2, 15, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var intraday = new[]
        {
            new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts1, Price = 1_173_000 },
            new SecurityPerformanceIntradayPrice { SecurityId = "s1", Timestamp = ts2, Price = 1_265_000 }
        };
        var oneDay = SecurityPerformance.ComputeSeriesForPeriod("1D", daily, intraday, "2020-01-01", new DateOnly(2026, 6, 2));
        Assert.Equal(3, oneDay.Count);
        // Baseline is 2026-06-01 daily price 1_150_000 -> 1_265_000 / 1_150_000 - 1 = +0.10
        Assert.Equal(0.10, oneDay[^1].ReturnFraction, 6);
    }

    #endregion

    #region AllocationSolver & ChartTickCalculator

    [Fact]
    public void AllocationSolver_SolvesLinearEquationsAndRecommendsRebalance()
    {
        var rules = new[]
        {
            "Total * 0.85 = (EQ1.DE + EQ2.DE + EQ3.AS)",
            "Total * 0.15 = BOND.DE",
            "(EQ1.DE + EQ2.DE + EQ3.AS) * 0.112 = EQ3.AS",
            "(EQ1.DE + EQ2.DE + EQ3.AS) * 0.647 = EQ1.DE"
        };
        var tickers = new[] { "EQ1.DE", "EQ2.DE", "EQ3.AS", "BOND.DE" };

        var solved = AllocationSolver.Solve(rules, tickers);
        Assert.True(solved.Success, solved.Error);
        Assert.Equal(0.15, solved.Targets["BOND.DE"], 6);
        Assert.Equal(0.85 * 0.112, solved.Targets["EQ3.AS"], 6);
        Assert.Equal(0.85 * 0.647, solved.Targets["EQ1.DE"], 6);
        Assert.Equal(0.85 * (1 - 0.112 - 0.647), solved.Targets["EQ2.DE"], 6);

        // Underdetermined & inconsistent checks
        Assert.False(AllocationSolver.Solve(["Total * 0.5 = EQ1.DE", "EQ2.DE + EQ3.AS = EQ2.DE + EQ3.AS"], tickers).Success);
        Assert.False(AllocationSolver.Solve(["Total * 0.6 = EQ1.DE", "Total * 0.6 = BOND.DE"], tickers).Success);

        // Rebalance recommendation
        var holdings = new List<HoldingSnapshot>
        {
            new("EQ1.DE", 600_000),
            new("EQ2.DE", 200_000),
            new("EQ3.AS", 100_000),
            new("BOND.DE", 100_000) // Underweight (10% vs 15% target)
        };
        var buyRec = AllocationSolver.ComputeRebalanceRecommendation(holdings, solved.Targets, 50_000);
        Assert.NotNull(buyRec);
        Assert.True(buyRec.IsBuy);
        Assert.Equal("BOND.DE", buyRec.Ticker);

        // Withdrawal exceeding holding value must skip that security
        var sellRec = AllocationSolver.ComputeRebalanceRecommendation(holdings, solved.Targets, -150_000);
        Assert.NotNull(sellRec);
        Assert.False(sellRec.IsBuy);
        Assert.NotEqual("BOND.DE", sellRec.Ticker);
        Assert.NotEqual("EQ3.AS", sellRec.Ticker);
    }

    [Fact]
    public void ChartTickCalculator_ComputesYearBandsAndCalendarAlignedTicks()
    {
        var months = PortfolioCheckpoints.GenerateMonthSequence("2024-01", "2026-12"); // 36 months (<= 48 -> step 2)
        var groups = ChartTickCalculator.ComputeYearGroups(months);
        Assert.Equal(3, groups.Count);
        Assert.Equal(0, groups[0].StartIndex);
        Assert.Equal(11, groups[0].EndIndex);

        var monthLabels = ChartTickCalculator.ComputeMonthTickLabels(months);
        Assert.Equal("Jan", monthLabels[0]);
        Assert.Equal("", monthLabels[1]);
        Assert.Equal("Mar", monthLabels[2]);

        var yearLabels = ChartTickCalculator.ComputeYearTickLabels(months, groups);
        Assert.Equal("2024", yearLabels[5]);
        Assert.Equal("2025", yearLabels[17]);
        Assert.Equal("2026", yearLabels[29]);
    }

    [Fact]
    public void YahooFinanceClient_FiltersIsolatedZeroVolumeSpikeBars()
    {
        var bars = new List<YahooDailyBar>
        {
            new(1700000000, 100, 101, 99, 100.0, 5000),
            new(1700086400, 150, 150, 150, 150.0, 0),    // Isolated flat zero-vol +50% spike -> invalid
            new(1700172800, 101, 102, 100, 101.0, 4800),
            new(1700259200, 150, 150, 150, 150.0, 1000), // Non-zero volume -> valid
            new(1700345600, 102, 103, 101, 102.0, 4900)
        };

        Assert.False(YahooFinanceClient.IsIsolatedInvalidDailyBar(bars, 0));
        Assert.True(YahooFinanceClient.IsIsolatedInvalidDailyBar(bars, 1));
        Assert.False(YahooFinanceClient.IsIsolatedInvalidDailyBar(bars, 2));
        Assert.False(YahooFinanceClient.IsIsolatedInvalidDailyBar(bars, 3));
        Assert.False(YahooFinanceClient.IsIsolatedInvalidDailyBar(bars, 4));
    }

    [Fact]
    public async Task OptionalLocalBackup_AllAnalyticsPipelinesExecuteCleanly()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var backupPath = Path.Combine(repoRoot, "data", "finance-backup-2026-12-12.json");
        if (!File.Exists(backupPath)) return;

        var json = await File.ReadAllTextAsync(backupPath);
        var state = StateSerializer.Deserialize(json);

        var balances = TransactionAnalytics.ComputeAccountBalances(state.Transactions, state.Accounts);
        Assert.Equal(state.Accounts.Count, balances.Count);

        var summary = TransactionAnalytics.ComputeTransactionSummary(state.Transactions, state.Categories);
        Assert.True(summary.TransactionCount > 0);
        Assert.True(summary.TotalIncomeCents > 0);
        Assert.True(summary.TotalExpensesCents < 0);

        var spending = TransactionAnalytics.ComputeYearlyCategorySpending(state.Transactions, state.Categories);
        Assert.NotEmpty(spending);

        // Verify SpendingTrendCalculator executes cleanly on total & top category spending
        var totalByYear = new Dictionary<int, double>();
        foreach (var c in spending)
        {
            foreach (var yb in c.YearlyBreakdown)
            {
                if (int.TryParse(yb.Year, out int yr))
                {
                    totalByYear[yr] = totalByYear.TryGetValue(yr, out var prev)
                        ? prev + yb.SpendingCents / 100.0
                        : yb.SpendingCents / 100.0;
                }
            }
        }
        var backupAsOf = new DateOnly(2026, 12, 12);
        var backupExcluded = state.Categories.Where(c => c.ExcludeFromReports).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        DateOnly? backupFirstDate = null;
        DateOnly? backupLastDate = null;
        foreach (var t in state.Transactions)
        {
            if (!string.IsNullOrEmpty(t.CategoryId) && backupExcluded.Contains(t.CategoryId)) continue;
            if (!DateOnly.TryParseExact(t.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) continue;
            if (d > backupAsOf) continue;
            if (backupFirstDate is null || d < backupFirstDate) backupFirstDate = d;
            if (backupLastDate is null || d > backupLastDate) backupLastDate = d;
        }
        bool backupHasCurrentYear = backupLastDate is { } bld && bld.Year == backupAsOf.Year;

        var totalTrendPts = totalByYear.OrderBy(kv => kv.Key).Select(kv => new YearlySpendingPoint(kv.Key, kv.Value)).ToList();
        var totalTrend = SpendingTrendCalculator.Compute(totalTrendPts, backupHasCurrentYear, backupAsOf, backupFirstDate, backupLastDate);
        Assert.True(double.IsFinite(totalTrend.AnnualizedGrowthFraction));
        Assert.True(double.IsFinite(totalTrend.CurrentYearEstimateDollars));
        Assert.True(double.IsFinite(totalTrend.NextYearEstimateDollars));

        var topCat = spending[0];
        var topCatPts = topCat.YearlyBreakdown
            .Where(y => int.TryParse(y.Year, out _))
            .Select(y => new YearlySpendingPoint(int.Parse(y.Year), y.SpendingCents / 100.0))
            .ToList();
        var topCatTrend = SpendingTrendCalculator.Compute(topCatPts, backupHasCurrentYear, backupAsOf, backupFirstDate, backupLastDate);
        Assert.True(double.IsFinite(topCatTrend.AnnualizedGrowthFraction));
        Assert.True(double.IsFinite(topCatTrend.CurrentYearEstimateDollars));
        Assert.True(double.IsFinite(topCatTrend.NextYearEstimateDollars));

        var yearlyPivot = PivotTableCalculator.ComputeYearlyPivotTable(state.Transactions, state.Categories);
        var monthlyPivot = PivotTableCalculator.ComputeMonthlyPivotTable(state.Transactions, state.Categories);
        Assert.NotEmpty(yearlyPivot);
        Assert.NotEmpty(monthlyPivot);

        var portfolio = PortfolioPerformance.Compute(
            state.Securities ?? [],
            state.SecurityTransactions ?? [],
            state.SecurityPriceCache ?? [],
            new DateOnly(2026, 12, 12));
        Assert.NotEmpty(portfolio.Checkpoints);
        Assert.NotNull(portfolio.LatestCheckpoint);
        Assert.True(portfolio.CurrentValueCents > 0);
        Assert.NotNull(portfolio.AnnualizedTwr);
        Assert.NotEmpty(portfolio.YearlySummary);
        Assert.Equal(0L, portfolio.YearlySummary[0].StartingValueCents);
        for (int i = 0; i < portfolio.YearlySummary.Count; i++)
        {
            var row = portfolio.YearlySummary[i];
            Assert.Equal(row.EndingValueCents - row.StartingValueCents, row.NetChangeCents);
            Assert.Equal(row.ContributionsCents + row.GainCents, row.NetChangeCents);
            if (i > 0)
            {
                Assert.Equal(portfolio.YearlySummary[i - 1].EndingValueCents, row.StartingValueCents);
            }
        }
        Assert.Equal(portfolio.YearlySummary[^1].EndingValueCents, portfolio.YearlySummary.Sum(r => r.NetChangeCents));

        var activeSecs = SecurityPerformance.GetActiveSecurities(state.Securities ?? [], state.SecurityTransactions ?? []);
        Assert.NotEmpty(activeSecs);

        var perfTable = SecurityPerformance.ComputePeriodTable(
            activeSecs,
            state.SecurityTransactions ?? [],
            state.SecurityPerformancePrices ?? [],
            state.SecurityPerformanceIntradayPrices ?? [],
            state.SecurityPerformanceMetadata ?? [],
            new DateOnly(2026, 12, 12));
        Assert.NotEmpty(perfTable);

        var allocSetting = state.Settings?.FirstOrDefault(s => s.Key == "allocationRules")?.Value;
        if (!string.IsNullOrWhiteSpace(allocSetting))
        {
            var rules = System.Text.Json.JsonSerializer.Deserialize<List<string>>(allocSetting) ?? [];
            if (rules.Count > 0)
            {
                var solved = AllocationSolver.Solve(rules, (state.Securities ?? []).Select(s => s.Ticker));
                Assert.True(solved.Success, solved.Error);
                Assert.Equal(1.0, solved.Targets.Values.Sum(), 4);
            }
        }
    }

    #endregion

    #region SpendingTrendCalculator

    [Fact]
    public void SpendingTrend_SteadyLinearGrowth_MatchesExactTrendAndMonthSum()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2022, 10000),
            new(2023, 11000),
            new(2024, 12000),
            new(2025, 13000)
        };

        var trend = SpendingTrendCalculator.Compute(points, hasCurrentYearInDataset: false, asOfDate: new DateOnly(2026, 6, 15));
        Assert.True(trend.HasTrend);
        Assert.Equal(2022, trend.FirstActiveYear);
        Assert.Equal(2025, trend.LastDataYear);
        Assert.Equal(2026, trend.CurrentYear);
        Assert.Equal(2027, trend.NextYear);
        Assert.Equal(1000.0, trend.SlopePerYear, 6);
        Assert.Equal(14000.0, trend.CurrentYearEstimateDollars, 6);
        Assert.Equal(15000.0, trend.NextYearEstimateDollars, 6);

        double expectedCagr = Math.Pow(13000.0 / 10000.0, 1.0 / 3.0) - 1.0;
        Assert.Equal(expectedCagr, trend.AnnualizedGrowthFraction, 6);

        double monthSum = Enumerable.Range(1, 12).Sum(m => trend.EvaluateMonth(2024, m));
        Assert.Equal(trend.EvaluateYear(2024), monthSum, 6);
    }

    [Fact]
    public void SpendingTrend_LargeJanuaryPurchaseInFebruary_DoesNotOverExtrapolate()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2022, 4000),
            new(2023, 4200),
            new(2024, 4500),
            new(2025, 4800),
            new(2026, 2500) // Big Jan purchase measured mid-February
        };

        var trend = SpendingTrendCalculator.Compute(points, hasCurrentYearInDataset: true, asOfDate: new DateOnly(2026, 2, 15));
        Assert.True(trend.HasTrend);
        Assert.InRange(trend.CurrentYearEstimateDollars, 2500.0, 8000.0);
        Assert.InRange(trend.NextYearEstimateDollars, 5000.0, 6000.0);
        Assert.True(trend.AnnualizedGrowthFraction < 0.12);
    }

    [Fact]
    public void SpendingTrend_MonotonicInfluenceThroughYear_ConvergesToOlsAtDec31()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2022, 10000),
            new(2023, 10000),
            new(2024, 10000),
            new(2025, 10000),
            new(2026, 12000) // Sustained +20% jump
        };

        var dates = new[]
        {
            new DateOnly(2026, 2, 15),
            new DateOnly(2026, 6, 30),
            new DateOnly(2026, 9, 30),
            new DateOnly(2026, 12, 31)
        };

        var results = dates.Select(d =>
            SpendingTrendCalculator.Compute(
                points.Select(p => p.Year == 2026
                    ? new YearlySpendingPoint(2026, 12000.0 * (d.DayOfYear / 365.0))
                    : p).ToList(),
                hasCurrentYearInDataset: true,
                asOfDate: d)).ToList();

        // Influence of +20% current year should increase monotonically
        Assert.True(results[0].SlopePerYear < results[1].SlopePerYear);
        Assert.True(results[1].SlopePerYear < results[2].SlopePerYear);
        Assert.True(results[2].SlopePerYear < results[3].SlopePerYear);

        // Dec 31 (f = 1.0) matches exact OLS over [2022:10k, 2023:10k, 2024:10k, 2025:10k, 2026:12k]
        // meanX = 2024, meanY = 10400, sxx = 4+1+0+1+4 = 10, sxy = 2*1600 = 3200 => slope = 400
        Assert.Equal(400.0, results[3].SlopePerYear, 6);
        Assert.Equal(12000.0, results[3].CurrentYearEstimateDollars, 6);
        Assert.Equal(11600.0, results[3].NextYearEstimateDollars, 6);
    }

    [Fact]
    public void SpendingTrend_TwoYearDatasetWithEarlySpike_StaysReasonable()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2025, 10000),
            new(2026, 5000) // Large Jan purchase measured in Feb
        };

        var trend = SpendingTrendCalculator.Compute(points, hasCurrentYearInDataset: true, asOfDate: new DateOnly(2026, 2, 15));
        Assert.True(trend.HasTrend);
        Assert.InRange(trend.CurrentYearEstimateDollars, 5000.0, 15000.0);
        Assert.InRange(trend.NextYearEstimateDollars, 9000.0, 12000.0);
        Assert.True(Math.Abs(trend.AnnualizedGrowthFraction) < 0.15);
    }

    [Fact]
    public void SpendingTrend_LeadingZeroYearsTrimmed()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2021, 0),
            new(2022, 0),
            new(2023, 0),
            new(2024, 5000),
            new(2025, 5200)
        };

        var trend = SpendingTrendCalculator.Compute(points, hasCurrentYearInDataset: false, asOfDate: new DateOnly(2026, 5, 1));
        Assert.True(trend.HasTrend);
        Assert.Equal(2024, trend.FirstActiveYear);
        Assert.Equal(0.04, trend.AnnualizedGrowthFraction, 6);
        Assert.Equal(5400.0, trend.CurrentYearEstimateDollars, 6);
        Assert.Equal(5600.0, trend.NextYearEstimateDollars, 6);
    }

    [Fact]
    public void SpendingTrend_NoCurrentYearData_ProjectsFromCompletedYears()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2023, 2000),
            new(2024, 2200),
            new(2025, 2400)
        };

        var trend = SpendingTrendCalculator.Compute(points, hasCurrentYearInDataset: false, asOfDate: new DateOnly(2026, 3, 1));
        Assert.True(trend.HasTrend);
        Assert.Equal(2025, trend.LastDataYear);
        Assert.Equal(2600.0, trend.CurrentYearEstimateDollars, 6);
        Assert.Equal(2800.0, trend.NextYearEstimateDollars, 6);
    }

    [Fact]
    public void SpendingTrend_InsufficientData_ReturnsHasTrendFalse()
    {
        var empty = SpendingTrendCalculator.Compute([], hasCurrentYearInDataset: false, asOfDate: new DateOnly(2026, 6, 1));
        Assert.False(empty.HasTrend);
        Assert.False(string.IsNullOrWhiteSpace(empty.InsufficientDataReason));

        var singleCompleted = SpendingTrendCalculator.Compute([new(2025, 5000)], hasCurrentYearInDataset: false, asOfDate: new DateOnly(2026, 6, 1));
        Assert.False(singleCompleted.HasTrend);
        Assert.False(string.IsNullOrWhiteSpace(singleCompleted.InsufficientDataReason));

        var onlyCurrent = SpendingTrendCalculator.Compute([new(2026, 2000)], hasCurrentYearInDataset: true, asOfDate: new DateOnly(2026, 6, 1));
        Assert.False(onlyCurrent.HasTrend);
        Assert.False(string.IsNullOrWhiteSpace(onlyCurrent.InsufficientDataReason));
    }

    [Fact]
    public void SpendingTrend_DecliningToZero_ClampsNonNegativeAndBoundedGrowth()
    {
        var points = new List<YearlySpendingPoint>
        {
            new(2022, 10000),
            new(2023, 6000),
            new(2024, 2000),
            new(2025, 0)
        };

        var trend = SpendingTrendCalculator.Compute(points, hasCurrentYearInDataset: false, asOfDate: new DateOnly(2026, 4, 1));
        Assert.True(trend.HasTrend);
        Assert.True(trend.CurrentYearEstimateDollars >= 0.0);
        Assert.True(trend.NextYearEstimateDollars >= 0.0);
        Assert.True(double.IsFinite(trend.AnnualizedGrowthFraction));
        Assert.True(trend.AnnualizedGrowthFraction >= -1.0);
    }

    [Fact]
    public void SpendingTrend_PartialFirstYearOnPace_RecoversExactSlope()
    {
        var firstDate = new DateOnly(2022, 8, 1);
        double cov2022 = (365 - firstDate.DayOfYear + 1) / 365.0; // 153 / 365
        var points = new List<YearlySpendingPoint>
        {
            new(2022, 4000.0 * cov2022),
            new(2023, 4200.0),
            new(2024, 4400.0),
            new(2025, 4600.0)
        };

        var trend = SpendingTrendCalculator.Compute(
            points,
            hasCurrentYearInDataset: false,
            asOfDate: new DateOnly(2026, 6, 1),
            firstDataDate: firstDate,
            lastDataDate: new DateOnly(2025, 12, 31));

        Assert.True(trend.HasTrend);
        Assert.Equal(200.0, trend.SlopePerYear, 6);
        Assert.Equal(4800.0, trend.CurrentYearEstimateDollars, 6);
        Assert.Equal(5000.0, trend.NextYearEstimateDollars, 6);
    }

    [Fact]
    public void SpendingTrend_PartialFirstYearWithSpike_DoesNotOverExtrapolate()
    {
        var firstDate = new DateOnly(2022, 11, 15);
        var points = new List<YearlySpendingPoint>
        {
            new(2022, 2500.0), // Large holiday purchase in ~1.5 months
            new(2023, 4200.0),
            new(2024, 4400.0),
            new(2025, 4600.0)
        };

        var trend = SpendingTrendCalculator.Compute(
            points,
            hasCurrentYearInDataset: false,
            asOfDate: new DateOnly(2026, 6, 1),
            firstDataDate: firstDate,
            lastDataDate: new DateOnly(2025, 12, 31));

        Assert.True(trend.HasTrend);
        Assert.InRange(trend.SlopePerYear, 100.0, 300.0);
        Assert.InRange(trend.CurrentYearEstimateDollars, 4600.0, 5000.0);
    }

    [Fact]
    public void SpendingTrend_CurrentYearElapsed_UsesLastDataDateNotWallClock()
    {
        var lastDate = new DateOnly(2026, 10, 31); // DayOfYear = 304
        double expectedFrac = 304.0 / 365.0;
        var points = new List<YearlySpendingPoint>
        {
            new(2023, 10000.0),
            new(2024, 10000.0),
            new(2025, 10000.0),
            new(2026, 10000.0 * expectedFrac)
        };

        var trend = SpendingTrendCalculator.Compute(
            points,
            hasCurrentYearInDataset: true,
            asOfDate: new DateOnly(2026, 12, 21),
            firstDataDate: new DateOnly(2023, 1, 2),
            lastDataDate: lastDate);

        Assert.True(trend.HasTrend);
        Assert.Equal(expectedFrac, trend.CurrentYearElapsedFraction, 6);
        Assert.Equal(0.0, trend.SlopePerYear, 6);
        Assert.Equal(10000.0, trend.CurrentYearEstimateDollars, 4);
        Assert.Equal(10000.0, trend.NextYearEstimateDollars, 4);
    }

    [Fact]
    public void SpendingTrend_BothFirstAndCurrentYearPartial_UsesPooledRatePrior()
    {
        var firstDate = new DateOnly(2025, 8, 1);  // 153 / 365
        var lastDate = new DateOnly(2026, 2, 15);  // 46 / 365
        double cov2025 = 153.0 / 365.0;
        double cov2026 = 46.0 / 365.0;
        var points = new List<YearlySpendingPoint>
        {
            new(2025, 4000.0 * cov2025),
            new(2026, 4000.0 * cov2026)
        };

        var trend = SpendingTrendCalculator.Compute(
            points,
            hasCurrentYearInDataset: true,
            asOfDate: new DateOnly(2026, 12, 21),
            firstDataDate: firstDate,
            lastDataDate: lastDate);

        Assert.True(trend.HasTrend);
        Assert.Equal(0.0, trend.SlopePerYear, 4);
        Assert.Equal(4000.0, trend.CurrentYearEstimateDollars, 2);
        Assert.Equal(4000.0, trend.NextYearEstimateDollars, 2);
    }

    [Fact]
    public void SpendingTrend_FirstWeekOfJanuary_TreatedAsFullYear()
    {
        double cov = SpendingTrendCalculator.ComputeYearCoverage(
            year: 2022,
            firstDataDate: new DateOnly(2022, 1, 5),
            lastDataDate: new DateOnly(2026, 6, 1),
            currentYear: 2026);

        Assert.Equal(1.0, cov, 6);

        double covEndOfPriorYear = SpendingTrendCalculator.ComputeYearCoverage(
            year: 2025,
            firstDataDate: new DateOnly(2022, 1, 5),
            lastDataDate: new DateOnly(2025, 12, 28),
            currentYear: 2026);

        Assert.Equal(1.0, covEndOfPriorYear, 6);
    }

    #endregion
}
