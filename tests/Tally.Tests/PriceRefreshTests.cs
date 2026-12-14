using System.Net;
using System.Text;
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
}
