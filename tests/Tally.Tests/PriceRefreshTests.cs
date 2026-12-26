using System.Net;
using System.Text;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.Tests;

public sealed class PriceRefreshTests : IDisposable
{
    private readonly string _tempDir;

    public PriceRefreshTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tally-price-tests-" + Guid.NewGuid().ToString("N"));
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

    private sealed class MockHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;

        public MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(_handler(request));
        }
    }

    private (TallyDataService Data, SqliteWriteQueue Queue) CreateHarness()
    {
        var dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new TallyDatabase(dbPath);
        var queue = new SqliteWriteQueue(db);
        var settings = new SettingsStore(queue);
        var finance = new FinanceStore(queue);
        var securities = new SecuritiesStore(queue);
        var data = new TallyDataService(queue, settings, finance, securities);
        return (data, queue);
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task ApplyPerformancePriceUpdates_CommitsAllSecuritiesAndNotifiesOnce()
    {
        var (data, queue) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        var s1 = data.Securities.AddSecurity("AAA.DE");
        var s2 = data.Securities.AddSecurity("BBB.DE");

        // Pre-seed an older daily price outside the replacement range for s1, and one inside the range
        data.Securities.ReplaceDailyPerformancePrices(s1.Id, null, null,
        [
            new SecurityPerformancePrice { SecurityId = s1.Id, Date = "2025-01-01", Price = 500_000 },
            new SecurityPerformancePrice { SecurityId = s1.Id, Date = "2026-01-02", Price = 550_000 }
        ]);

        int changedCount = 0;
        int mutatedCount = 0;
        data.Securities.Changed += () => changedCount++;
        data.Securities.DataMutated += () => mutatedCount++;

        data.Securities.ApplyPerformancePriceUpdates(
        [
            new SecurityPerformanceBatchUpdate(
                s1.Id,
                "2026-01-01",
                "2026-12-31",
                [new SecurityPerformancePrice { SecurityId = s1.Id, Date = "2026-01-02", Price = 600_000 }],
                [new SecurityPerformanceIntradayPrice { SecurityId = s1.Id, Timestamp = 1700000000, Price = 605_000 }],
                new SecurityPerformanceMetadata { SecurityId = s1.Id, InceptionDate = "2020-01-01", CacheVersion = 3 }),
            new SecurityPerformanceBatchUpdate(
                s2.Id,
                null,
                null,
                [new SecurityPerformancePrice { SecurityId = s2.Id, Date = "2026-01-02", Price = 200_000 }],
                [new SecurityPerformanceIntradayPrice { SecurityId = s2.Id, Timestamp = 1700000300, Price = 201_000 }],
                new SecurityPerformanceMetadata { SecurityId = s2.Id, InceptionDate = "2021-06-01", CacheVersion = 3 })
        ]);

        Assert.Equal(1, changedCount);
        Assert.Equal(1, mutatedCount);

        // Reload from SQLite to confirm single transaction persisted everything accurately
        await data.FlushAsync();
        await data.LoadAllAsync();

        var s1Daily = data.Securities.SecurityPerformancePrices.Where(p => p.SecurityId == s1.Id).OrderBy(p => p.Date).ToList();
        Assert.Equal(2, s1Daily.Count);
        Assert.Equal(("2025-01-01", 500_000L), (s1Daily[0].Date, s1Daily[0].Price));
        Assert.Equal(("2026-01-02", 600_000L), (s1Daily[1].Date, s1Daily[1].Price));

        var s2Daily = data.Securities.SecurityPerformancePrices.Where(p => p.SecurityId == s2.Id).ToList();
        Assert.Single(s2Daily);
        Assert.Equal(200_000L, s2Daily[0].Price);

        Assert.Equal(2, data.Securities.SecurityPerformanceIntradayPrices.Count);
        Assert.Equal("2020-01-01", data.Securities.GetPerformanceMetadata(s1.Id)?.InceptionDate);
        Assert.Equal("2021-06-01", data.Securities.GetPerformanceMetadata(s2.Id)?.InceptionDate);
    }

    [Fact]
    public async Task FetchCurrentPortfolioPricesAsync_FetchesAllSecuritiesThenCommitsOnce()
    {
        var (data, queue) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        var todayIso = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");
        var currentYm = todayIso[..7];

        var s1 = data.Securities.AddSecurity("AAA.DE");
        var s2 = data.Securities.AddSecurity("BBB.DE");
        var s3 = data.Securities.AddSecurity("CCC.DE");

        data.Securities.AddTrades(
        [
            new SecurityTransaction { Id = Guid.NewGuid().ToString(), Date = todayIso, Type = SecurityTransactionType.Buy, SecurityId = s1.Id, Units = 10_000, PricePerUnit = 100_000, Fees = 0 },
            new SecurityTransaction { Id = Guid.NewGuid().ToString(), Date = todayIso, Type = SecurityTransactionType.Buy, SecurityId = s2.Id, Units = 10_000, PricePerUnit = 200_000, Fees = 0 },
            new SecurityTransaction { Id = Guid.NewGuid().ToString(), Date = todayIso, Type = SecurityTransactionType.Buy, SecurityId = s3.Id, Units = 10_000, PricePerUnit = 300_000, Fees = 0 }
        ]);

        var handler = new MockHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            double price = url.Contains("AAA.DE") ? 12.34 : url.Contains("BBB.DE") ? 56.78 : 90.12;
            return JsonResponse($$"""
                {
                  "chart": {
                    "result": [
                      {
                        "meta": { "regularMarketPrice": {{price.ToString(System.Globalization.CultureInfo.InvariantCulture)}} },
                        "timestamp": [],
                        "indicators": { "quote": [ { "close": [] } ] }
                      }
                    ]
                  }
                }
                """);
        });

        var yahoo = new YahooFinanceClient(new HttpClient(handler));
        var refresh = new PriceRefreshService(yahoo, data.Securities);

        int changedCount = 0;
        int mutatedCount = 0;
        data.Securities.Changed += () => changedCount++;
        data.Securities.DataMutated += () => mutatedCount++;

        var (updated, errors) = await refresh.FetchCurrentPortfolioPricesAsync();

        Assert.Equal(3, updated);
        Assert.Empty(errors);
        Assert.Equal(1, changedCount);
        Assert.Equal(1, mutatedCount);

        await data.FlushAsync();
        await data.LoadAllAsync();

        Assert.Equal(123_400L, data.Securities.GetPriceCacheEntry(s1.Id, currentYm)?.Price);
        Assert.Equal(567_800L, data.Securities.GetPriceCacheEntry(s2.Id, currentYm)?.Price);
        Assert.Equal(901_200L, data.Securities.GetPriceCacheEntry(s3.Id, currentYm)?.Price);
    }

    [Fact]
    public async Task RefreshPerformancePricesAsync_FetchesAllSecuritiesThenCommitsOnce()
    {
        var (data, queue) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        var todayIso = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd");
        var s1 = data.Securities.AddSecurity("AAA.DE");
        var s2 = data.Securities.AddSecurity("BBB.DE");

        data.Securities.AddTrades(
        [
            new SecurityTransaction { Id = Guid.NewGuid().ToString(), Date = todayIso, Type = SecurityTransactionType.Buy, SecurityId = s1.Id, Units = 10_000, PricePerUnit = 100_000, Fees = 0 },
            new SecurityTransaction { Id = Guid.NewGuid().ToString(), Date = todayIso, Type = SecurityTransactionType.Buy, SecurityId = s2.Id, Units = 10_000, PricePerUnit = 200_000, Fees = 0 }
        ]);

        var handler = new MockHttpHandler(req =>
        {
            var url = req.RequestUri!.ToString();
            bool isS1 = url.Contains("AAA.DE");
            double price = isS1 ? 25.5 : 42.25;
            long firstTrade = isS1 ? 1577836800 : 1609459200; // 2020-01-01 / 2021-01-01 UTC
            long barTs = new DateTimeOffset(DateTime.UtcNow.Date, TimeSpan.Zero).ToUnixTimeSeconds();

            return JsonResponse($$"""
                {
                  "chart": {
                    "result": [
                      {
                        "meta": {
                          "exchangeTimezoneName": "UTC",
                          "firstTradeDate": {{firstTrade}}
                        },
                        "timestamp": [{{barTs}}],
                        "indicators": {
                          "quote": [
                            {
                              "open": [{{price.ToString(System.Globalization.CultureInfo.InvariantCulture)}}],
                              "high": [{{price.ToString(System.Globalization.CultureInfo.InvariantCulture)}}],
                              "low": [{{price.ToString(System.Globalization.CultureInfo.InvariantCulture)}}],
                              "close": [{{price.ToString(System.Globalization.CultureInfo.InvariantCulture)}}],
                              "volume": [1000]
                            }
                          ]
                        }
                      }
                    ]
                  }
                }
                """);
        });

        var yahoo = new YahooFinanceClient(new HttpClient(handler));
        var refresh = new PriceRefreshService(yahoo, data.Securities);

        int changedCount = 0;
        int mutatedCount = 0;
        data.Securities.Changed += () => changedCount++;
        data.Securities.DataMutated += () => mutatedCount++;

        var (refreshed, errors) = await refresh.RefreshPerformancePricesAsync();

        Assert.Equal(2, refreshed);
        Assert.Empty(errors);
        Assert.Equal(1, changedCount);
        Assert.Equal(1, mutatedCount);

        await data.FlushAsync();
        await data.LoadAllAsync();

        Assert.Equal(255_000L, data.Securities.SecurityPerformancePrices.Single(p => p.SecurityId == s1.Id).Price);
        Assert.Equal(422_500L, data.Securities.SecurityPerformancePrices.Single(p => p.SecurityId == s2.Id).Price);
        Assert.Equal(255_000L, data.Securities.SecurityPerformanceIntradayPrices.Single(p => p.SecurityId == s1.Id).Price);
        Assert.Equal(422_500L, data.Securities.SecurityPerformanceIntradayPrices.Single(p => p.SecurityId == s2.Id).Price);
        Assert.Equal("2020-01-01", data.Securities.GetPerformanceMetadata(s1.Id)?.InceptionDate);
        Assert.Equal("2021-01-01", data.Securities.GetPerformanceMetadata(s2.Id)?.InceptionDate);
    }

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
            return JsonResponse("""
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
                """);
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
        var (data, queue) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var oldDate = today.AddYears(-6);
        var recentDate = today.AddDays(-3);

        var sec = data.Securities.AddSecurity("INC.DE");
        data.Securities.AddTrade(new SecurityTransaction
        {
            Id = Guid.NewGuid().ToString(),
            Date = oldDate.ToString("yyyy-MM-dd"),
            Type = SecurityTransactionType.Buy,
            SecurityId = sec.Id,
            Units = 10_0000,
            PricePerUnit = 100_0000,
            Fees = 0
        });

        var requiredStart = SecurityPerformance.GetRequiredHistoryStart(data.Securities.SecurityTransactions, today);
        data.Securities.ApplyPerformancePriceUpdates(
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
        var handler = new SequenceMockHandler((_, _) => JsonResponse($$"""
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
            """));

        var yahoo = new YahooFinanceClient(new HttpClient(handler), TimeSpan.Zero, TimeSpan.Zero);
        var refresh = new PriceRefreshService(yahoo, data.Securities);

        var (refreshed, errors) = await refresh.RefreshPerformancePricesAsync();

        Assert.Equal(1, refreshed);
        Assert.Empty(errors);

        var dailyUrl = handler.RequestedUrls.First(u => u.Contains("interval=1d"));
        var expectedIncrementalStart = new DateTimeOffset(recentDate.AddDays(-7).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Contains($"period1={expectedIncrementalStart}", dailyUrl);

        var currentYm = today.ToString("yyyy-MM");
        Assert.Equal(1_555_000L, data.Securities.GetPriceCacheEntry(sec.Id, currentYm)?.Price);
    }

    [Fact]
    public void MergeIntradayHistory_DownsamplesAged5mBarsToHourly_AndKeepsFresh5mTail()
    {
        var today = new DateOnly(2026, 6, 30);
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
        Assert.Equal(4, merged.Count);
        Assert.Equal((oldBase + 600, 102_0000L), merged[0]);
        Assert.Equal((freshBase, 105_0000L), merged[1]);
        Assert.Equal((freshBase + 600, 107_0000L), merged[3]);
    }
}
