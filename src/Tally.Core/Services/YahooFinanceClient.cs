using System.Text.Json;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.Core.Services;

public sealed record YahooDailyBar(
    long Timestamp,
    double? Open,
    double? High,
    double? Low,
    double Close,
    long? Volume);

public sealed record DailyPricesResult(
    IReadOnlyList<(string Date, long Price)> Prices,
    string? InceptionDate);

public sealed class YahooFinanceClient
{
    public const int PerformanceCacheVersion = 3;
    private const string BaseUrl = "https://query1.finance.yahoo.com/v8/finance/chart/";

    private readonly HttpClient _http;

    public YahooFinanceClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient();
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36");
        }
    }

    public static bool IsIsolatedInvalidDailyBar(IReadOnlyList<YahooDailyBar> bars, int index)
    {
        if (index <= 0 || index >= bars.Count - 1) return false;

        var prev = bars[index - 1];
        var curr = bars[index];
        var next = bars[index + 1];

        if (curr.Volume != 0) return false;
        if (!curr.Open.HasValue || !curr.High.HasValue || !curr.Low.HasValue) return false;

        double flatTol = Math.Abs(curr.Close) * 1e-6;
        if (Math.Abs(curr.Open.Value - curr.Close) > flatTol ||
            Math.Abs(curr.High.Value - curr.Close) > flatTol ||
            Math.Abs(curr.Low.Value - curr.Close) > flatTol)
        {
            return false;
        }

        if (prev.Close <= 0 || next.Close <= 0) return false;

        if (Math.Abs(next.Close / prev.Close - 1.0) > 0.05) return false;

        return Math.Abs(curr.Close / prev.Close - 1.0) >= 0.10 &&
               Math.Abs(curr.Close / next.Close - 1.0) >= 0.10;
    }

    public async Task<DailyPricesResult> FetchDailyPricesAsync(
        string ticker,
        DateOnly? startDate = null,
        DateOnly? endDate = null,
        CancellationToken ct = default)
    {
        string url = startDate.HasValue && endDate.HasValue
            ? $"{BaseUrl}{Uri.EscapeDataString(ticker)}?interval=1d&period1={ToUnixSeconds(startDate.Value)}&period2={ToUnixSeconds(endDate.Value)}"
            : $"{BaseUrl}{Uri.EscapeDataString(ticker)}?interval=1d&range=max";

        using var doc = await GetChartDocumentAsync(url, ct);
        if (!TryGetFirstResult(doc, out var result))
            return new DailyPricesResult([], null);

        var tz = ResolveTimeZone(result);
        string? inceptionDate = null;
        if (result.TryGetProperty("meta", out var meta) &&
            meta.TryGetProperty("firstTradeDate", out var ftd) &&
            ftd.ValueKind == JsonValueKind.Number &&
            ftd.TryGetInt64(out var firstTradeSec))
        {
            inceptionDate = FormatDateInTimeZone(firstTradeSec, tz);
        }

        var rawBars = ExtractBars(result);
        var prices = new List<(string Date, long Price)>(rawBars.Count);
        for (int i = 0; i < rawBars.Count; i++)
        {
            if (IsIsolatedInvalidDailyBar(rawBars, i)) continue;
            var bar = rawBars[i];
            if (bar.Close <= 0) continue;
            var dateStr = FormatDateInTimeZone(bar.Timestamp, tz);
            prices.Add((dateStr, ScalePrice(bar.Close)));
        }

        return new DailyPricesResult(prices, inceptionDate);
    }

    public async Task<List<(long Timestamp, long Price)>> FetchIntradayPricesAsync(
        string ticker,
        CancellationToken ct = default)
    {
        var url = $"{BaseUrl}{Uri.EscapeDataString(ticker)}?interval=5m&range=5d&includePrePost=false";
        using var doc = await GetChartDocumentAsync(url, ct);
        if (!TryGetFirstResult(doc, out var result)) return [];

        var bars = ExtractBars(result);
        var list = new List<(long Timestamp, long Price)>(bars.Count);
        foreach (var b in bars)
        {
            if (b.Close > 0)
            {
                list.Add((b.Timestamp, ScalePrice(b.Close)));
            }
        }
        return list;
    }

    public async Task<List<(string YearMonth, long Price)>> FetchMonthlyPricesAsync(
        string ticker,
        DateOnly startDate,
        DateOnly endDate,
        CancellationToken ct = default)
    {
        var url = $"{BaseUrl}{Uri.EscapeDataString(ticker)}?interval=1mo&period1={ToUnixSeconds(startDate)}&period2={ToUnixSeconds(endDate)}";
        using var doc = await GetChartDocumentAsync(url, ct);
        if (!TryGetFirstResult(doc, out var result)) return [];

        var bars = ExtractBars(result);
        var byMonth = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var b in bars)
        {
            if (b.Close <= 0) continue;
            var ym = DateTimeOffset.FromUnixTimeSeconds(b.Timestamp).UtcDateTime.ToString("yyyy-MM");
            byMonth[ym] = ScalePrice(b.Close);
        }

        return byMonth
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    public async Task<long?> FetchCurrentPriceAsync(string ticker, CancellationToken ct = default)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);
        var weekAgo = today.AddDays(-8);
        var url = $"{BaseUrl}{Uri.EscapeDataString(ticker)}?interval=1d&period1={ToUnixSeconds(weekAgo)}&period2={ToUnixSeconds(today)}";
        using var doc = await GetChartDocumentAsync(url, ct);
        if (!TryGetFirstResult(doc, out var result)) return null;

        if (result.TryGetProperty("meta", out var meta))
        {
            if (meta.TryGetProperty("regularMarketPrice", out var rmp) &&
                rmp.ValueKind == JsonValueKind.Number &&
                rmp.TryGetDouble(out var rmpVal) && rmpVal > 0)
            {
                return ScalePrice(rmpVal);
            }

            if (meta.TryGetProperty("chartPreviousClose", out var cpc) &&
                cpc.ValueKind == JsonValueKind.Number &&
                cpc.TryGetDouble(out var cpcVal) && cpcVal > 0)
            {
                return ScalePrice(cpcVal);
            }
        }

        var bars = ExtractBars(result);
        for (int i = bars.Count - 1; i >= 0; i--)
        {
            if (bars[i].Close > 0) return ScalePrice(bars[i].Close);
        }

        return null;
    }

    private async Task<JsonDocument> GetChartDocumentAsync(string url, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private static bool TryGetFirstResult(JsonDocument doc, out JsonElement result)
    {
        result = default;
        if (!doc.RootElement.TryGetProperty("chart", out var chart)) return false;
        if (!chart.TryGetProperty("result", out var results) || results.ValueKind != JsonValueKind.Array) return false;
        if (results.GetArrayLength() == 0) return false;
        result = results[0];
        return result.ValueKind == JsonValueKind.Object;
    }

    private static List<YahooDailyBar> ExtractBars(JsonElement result)
    {
        var bars = new List<YahooDailyBar>();
        if (!result.TryGetProperty("timestamp", out var tsArr) || tsArr.ValueKind != JsonValueKind.Array) return bars;
        if (!result.TryGetProperty("indicators", out var ind) ||
            !ind.TryGetProperty("quote", out var quotes) ||
            quotes.ValueKind != JsonValueKind.Array ||
            quotes.GetArrayLength() == 0)
        {
            return bars;
        }

        var quote = quotes[0];
        if (!quote.TryGetProperty("close", out var closeArr) || closeArr.ValueKind != JsonValueKind.Array) return bars;

        quote.TryGetProperty("open", out var openArr);
        quote.TryGetProperty("high", out var highArr);
        quote.TryGetProperty("low", out var lowArr);
        quote.TryGetProperty("volume", out var volArr);

        int count = Math.Min(tsArr.GetArrayLength(), closeArr.GetArrayLength());
        for (int i = 0; i < count; i++)
        {
            var closeEl = closeArr[i];
            if (closeEl.ValueKind != JsonValueKind.Number || !closeEl.TryGetDouble(out var closeVal)) continue;

            var tsEl = tsArr[i];
            if (tsEl.ValueKind != JsonValueKind.Number || !tsEl.TryGetInt64(out var ts)) continue;

            bars.Add(new YahooDailyBar(
                ts,
                ReadOptionalDouble(openArr, i),
                ReadOptionalDouble(highArr, i),
                ReadOptionalDouble(lowArr, i),
                closeVal,
                ReadOptionalLong(volArr, i)));
        }

        return bars;
    }

    private static double? ReadOptionalDouble(JsonElement arr, int index)
    {
        if (arr.ValueKind != JsonValueKind.Array || index >= arr.GetArrayLength()) return null;
        var el = arr[index];
        return el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var v) ? v : null;
    }

    private static long? ReadOptionalLong(JsonElement arr, int index)
    {
        if (arr.ValueKind != JsonValueKind.Array || index >= arr.GetArrayLength()) return null;
        var el = arr[index];
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var v) ? v : null;
    }

    private static TimeZoneInfo ResolveTimeZone(JsonElement result)
    {
        if (result.TryGetProperty("meta", out var meta) &&
            meta.TryGetProperty("exchangeTimezoneName", out var tzEl) &&
            tzEl.ValueKind == JsonValueKind.String)
        {
            var tzName = tzEl.GetString();
            if (!string.IsNullOrWhiteSpace(tzName))
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById(tzName);
                }
                catch
                {
                    // Fallback UTC
                }
            }
        }
        return TimeZoneInfo.Utc;
    }

    private static string FormatDateInTimeZone(long unixSeconds, TimeZoneInfo tz)
    {
        var dto = DateTimeOffset.FromUnixTimeSeconds(unixSeconds);
        var local = TimeZoneInfo.ConvertTime(dto, tz);
        return local.ToString("yyyy-MM-dd");
    }

    private static long ToUnixSeconds(DateOnly date) =>
        new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();

    private static long ScalePrice(double close) =>
        (long)Math.Round((decimal)close * 10_000m, MidpointRounding.AwayFromZero);
}

public sealed class PriceRefreshService
{
    private readonly YahooFinanceClient _yahoo;
    private readonly SecuritiesStore _store;

    public PriceRefreshService(YahooFinanceClient yahoo, SecuritiesStore store)
    {
        _yahoo = yahoo;
        _store = store;
    }

    public async Task<(int UpdatedCount, List<string> Errors)> FetchMonthlyAndCurrentForSecurityAsync(
        Security sec,
        CancellationToken ct = default)
    {
        var errors = new List<string>();
        var now = DateOnly.FromDateTime(DateTime.Now);
        var currentYm = $"{now.Year:D4}-{now.Month:D2}";

        var secTrades = _store.SecurityTransactions
            .Where(t => t.SecurityId == sec.Id)
            .OrderBy(t => t.Date, StringComparer.Ordinal)
            .ToList();

        var startDate = secTrades.Count > 0 && DateOnly.TryParse(secTrades[0].Date, out var firstDate)
            ? new DateOnly(firstDate.Year, firstDate.Month, 1)
            : now.AddYears(-1);

        var entries = new List<SecurityPriceCacheEntry>();

        try
        {
            var monthly = await _yahoo.FetchMonthlyPricesAsync(sec.Ticker, startDate, now.AddDays(1), ct);
            foreach (var (ym, price) in monthly)
            {
                if (string.CompareOrdinal(ym, currentYm) < 0)
                {
                    entries.Add(new SecurityPriceCacheEntry
                    {
                        Id = $"{sec.Id}_{ym}",
                        SecurityId = sec.Id,
                        YearMonth = ym,
                        Price = price,
                        Final = true
                    });
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"{sec.Ticker} monthly: {ex.Message}");
        }

        try
        {
            var curPrice = await _yahoo.FetchCurrentPriceAsync(sec.Ticker, ct);
            if (curPrice.HasValue)
            {
                entries.Add(new SecurityPriceCacheEntry
                {
                    Id = $"{sec.Id}_{currentYm}",
                    SecurityId = sec.Id,
                    YearMonth = currentYm,
                    Price = curPrice.Value,
                    Final = false
                });
            }
        }
        catch (Exception ex)
        {
            errors.Add($"{sec.Ticker} current: {ex.Message}");
        }

        if (entries.Count > 0)
        {
            _store.SetSecurityPriceEntries(entries);
        }

        return (entries.Count, errors);
    }

    public async Task<(int SecuritiesUpdated, List<string> Errors)> FetchCurrentPortfolioPricesAsync(CancellationToken ct = default)
    {
        var active = SecurityPerformance.GetActiveSecurities(_store.Securities, _store.SecurityTransactions);
        var now = DateOnly.FromDateTime(DateTime.Now);
        var currentYm = $"{now.Year:D4}-{now.Month:D2}";
        var errors = new List<string>();
        var allEntries = new List<SecurityPriceCacheEntry>();
        int updated = 0;

        foreach (var sec in active)
        {
            var secTrades = _store.SecurityTransactions
                .Where(t => t.SecurityId == sec.Id)
                .OrderBy(t => t.Date, StringComparer.Ordinal)
                .ToList();

            var firstYm = secTrades.Count > 0 ? secTrades[0].Date[..7] : currentYm;
            var prevYm = PortfolioCheckpoints.PreviousMonth(currentYm);
            int entriesBefore = allEntries.Count;

            if (string.CompareOrdinal(firstYm, prevYm) <= 0)
            {
                var allPastMonths = PortfolioCheckpoints.GenerateMonthSequence(firstYm, prevYm);
                var missingMonths = allPastMonths
                    .Where(ym => _store.GetPriceCacheEntry(sec.Id, ym) is not { Final: true })
                    .ToList();

                if (missingMonths.Count > 0 && DateOnly.TryParse(missingMonths[0] + "-01", out var earliestMissing))
                {
                    try
                    {
                        var monthly = await _yahoo.FetchMonthlyPricesAsync(sec.Ticker, earliestMissing, now.AddDays(1), ct);
                        foreach (var (ym, price) in monthly)
                        {
                            if (string.CompareOrdinal(ym, currentYm) < 0)
                            {
                                allEntries.Add(new SecurityPriceCacheEntry
                                {
                                    Id = $"{sec.Id}_{ym}",
                                    SecurityId = sec.Id,
                                    YearMonth = ym,
                                    Price = price,
                                    Final = true
                                });
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{sec.Ticker} monthly: {ex.Message}");
                    }
                }
            }

            try
            {
                var curPrice = await _yahoo.FetchCurrentPriceAsync(sec.Ticker, ct);
                if (curPrice.HasValue)
                {
                    allEntries.Add(new SecurityPriceCacheEntry
                    {
                        Id = $"{sec.Id}_{currentYm}",
                        SecurityId = sec.Id,
                        YearMonth = currentYm,
                        Price = curPrice.Value,
                        Final = false
                    });
                }
            }
            catch (Exception ex)
            {
                errors.Add($"{sec.Ticker} current: {ex.Message}");
            }

            if (allEntries.Count > entriesBefore)
            {
                updated++;
            }
        }

        if (allEntries.Count > 0)
        {
            _store.SetSecurityPriceEntries(allEntries);
        }

        return (updated, errors);
    }

    public async Task<(int SecuritiesRefreshed, List<string> Errors)> RefreshPerformancePricesAsync(CancellationToken ct = default)
    {
        var active = SecurityPerformance.GetActiveSecurities(_store.Securities, _store.SecurityTransactions);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var startDate = SecurityPerformance.GetRequiredHistoryStart(_store.SecurityTransactions, today);
        var endDate = today.AddDays(1);
        var startIso = startDate.ToString("yyyy-MM-dd");
        var endIso = endDate.ToString("yyyy-MM-dd");

        var errors = new List<string>();
        var updates = new List<SecurityPerformanceBatchUpdate>();

        foreach (var sec in active)
        {
            try
            {
                var dailyTask = _yahoo.FetchDailyPricesAsync(sec.Ticker, startDate, endDate, ct);
                var intradayTask = _yahoo.FetchIntradayPricesAsync(sec.Ticker, ct);
                await Task.WhenAll(dailyTask, intradayTask);

                var dailyRes = dailyTask.Result;
                var intradayRes = intradayTask.Result;

                string? inceptionDate = dailyRes.InceptionDate;
                bool usedFullRange = false;

                if (string.IsNullOrWhiteSpace(inceptionDate))
                {
                    var maxRes = await _yahoo.FetchDailyPricesAsync(sec.Ticker, null, null, ct);
                    if (maxRes.Prices.Count > 0)
                    {
                        dailyRes = maxRes;
                        inceptionDate = maxRes.InceptionDate ?? maxRes.Prices[0].Date;
                        usedFullRange = true;
                    }
                }

                var dailyEntities = dailyRes.Prices.Select(p => new SecurityPerformancePrice
                {
                    SecurityId = sec.Id,
                    Date = p.Date,
                    Price = p.Price
                }).ToList();

                var intradayEntities = intradayRes.Select(p => new SecurityPerformanceIntradayPrice
                {
                    SecurityId = sec.Id,
                    Timestamp = p.Timestamp,
                    Price = p.Price
                }).ToList();

                var metadata = !string.IsNullOrWhiteSpace(inceptionDate)
                    ? new SecurityPerformanceMetadata
                    {
                        SecurityId = sec.Id,
                        InceptionDate = inceptionDate,
                        CacheVersion = YahooFinanceClient.PerformanceCacheVersion
                    }
                    : null;

                updates.Add(new SecurityPerformanceBatchUpdate(
                    sec.Id,
                    usedFullRange ? null : startIso,
                    usedFullRange ? null : endIso,
                    dailyEntities,
                    intradayEntities,
                    metadata));
            }
            catch (Exception ex)
            {
                errors.Add($"{sec.Ticker}: {ex.Message}");
            }
        }

        if (updates.Count > 0)
        {
            _store.ApplyPerformancePriceUpdates(updates);
        }

        return (updates.Count, errors);
    }
}
