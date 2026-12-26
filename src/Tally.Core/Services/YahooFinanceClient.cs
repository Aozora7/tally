using System.Net;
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
    private const int MaxRetries = 2;

    private readonly HttpClient _http;
    private readonly TimeSpan _requestDelay;
    private readonly TimeSpan _retryBaseDelay;
    private readonly SemaphoreSlim _paceLock = new(1, 1);
    private DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;

    public YahooFinanceClient(
        HttpClient? httpClient = null,
        TimeSpan? requestDelay = null,
        TimeSpan? retryBaseDelay = null)
    {
        _http = httpClient ?? new HttpClient();
        _requestDelay = requestDelay ?? TimeSpan.FromMilliseconds(250);
        _retryBaseDelay = retryBaseDelay ?? TimeSpan.FromMilliseconds(1500);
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

    public async Task<List<(long Timestamp, long Price)>> FetchHourlyIntradayPricesAsync(
        string ticker,
        string range = "3mo",
        CancellationToken ct = default)
    {
        var url = $"{BaseUrl}{Uri.EscapeDataString(ticker)}?interval=1h&range={Uri.EscapeDataString(range)}&includePrePost=false";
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
        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            await WaitForPaceSlotAsync(ct).ConfigureAwait(false);

            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
            }

            bool isRetryable = resp.StatusCode is HttpStatusCode.TooManyRequests
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;

            if (!isRetryable || attempt == MaxRetries)
            {
                if (resp.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    throw new HttpRequestException(
                        "Yahoo Finance rate limit reached (HTTP 429). Please wait a moment and try again.",
                        null,
                        resp.StatusCode);
                }
                resp.EnsureSuccessStatusCode();
            }

            var delay = ComputeRetryDelay(resp, attempt);
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }

        throw new InvalidOperationException("Unreachable retry loop termination.");
    }

    private async Task WaitForPaceSlotAsync(CancellationToken ct)
    {
        if (_requestDelay <= TimeSpan.Zero) return;

        await _paceLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var elapsed = now - _lastRequestUtc;
            if (elapsed < _requestDelay)
            {
                await Task.Delay(_requestDelay - elapsed, ct).ConfigureAwait(false);
            }
            _lastRequestUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            _paceLock.Release();
        }
    }

    private TimeSpan ComputeRetryDelay(HttpResponseMessage resp, int attempt)
    {
        if (resp.Headers.RetryAfter?.Delta is { } retryAfter && retryAfter > TimeSpan.Zero)
        {
            return retryAfter > TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(15) : retryAfter;
        }

        if (_retryBaseDelay <= TimeSpan.Zero) return TimeSpan.Zero;
        double multiplier = Math.Pow(2, attempt);
        var computed = TimeSpan.FromMilliseconds(_retryBaseDelay.TotalMilliseconds * multiplier);
        return computed > TimeSpan.FromSeconds(15) ? TimeSpan.FromSeconds(15) : computed;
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

    public async Task<(int SecuritiesRefreshed, List<string> Errors)> RefreshPerformancePricesAsync(
        bool includeBenchmarks = false,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var active = SecurityPerformance.GetActiveSecurities(_store.Securities, _store.SecurityTransactions);
        var activeIds = active.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        // Also include closed positions that have trades (daily closes only, and only if missing coverage)
        var tradedSecIds = _store.SecurityTransactions
            .Select(t => t.SecurityId)
            .ToHashSet(StringComparer.Ordinal);

        var targets = new List<(Security Sec, bool FetchIntraday, bool IsClosedPosition)>();
        foreach (var sec in active)
        {
            targets.Add((sec, true, false));
        }

        foreach (var sec in _store.Securities.OrderBy(s => s.Ticker, StringComparer.OrdinalIgnoreCase))
        {
            if (activeIds.Contains(sec.Id)) continue;
            if (tradedSecIds.Contains(sec.Id))
            {
                targets.Add((sec, false, true));
            }
            else if (includeBenchmarks)
            {
                targets.Add((sec, true, false));
            }
        }

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var currentYm = $"{today.Year:D4}-{today.Month:D2}";
        var globalStartDate = SecurityPerformance.GetRequiredHistoryStart(_store.SecurityTransactions, today);
        var endDate = today.AddDays(1);

        var existingDailyBySec = _store.SecurityPerformancePrices
            .GroupBy(p => p.SecurityId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Date, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);

        var existingIntradayBySec = _store.SecurityPerformanceIntradayPrices
            .GroupBy(p => p.SecurityId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Timestamp).ToList(),
                StringComparer.Ordinal);

        var tradesBySec = _store.SecurityTransactions
            .GroupBy(t => t.SecurityId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Date, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);

        var errors = new List<string>();
        var updates = new List<SecurityPerformanceBatchUpdate>();
        int idx = 0;

        foreach (var (sec, fetchIntraday, isClosed) in targets)
        {
            idx++;
            ct.ThrowIfCancellationRequested();

            try
            {
                existingDailyBySec.TryGetValue(sec.Id, out var cachedDaily);
                var existingMeta = _store.GetPerformanceMetadata(sec.Id);

                // For closed positions, we only need daily history from first trade - 10d through last trade + 5d
                DateOnly requiredStart = globalStartDate;
                DateOnly requiredEnd = endDate;
                if (isClosed && tradesBySec.TryGetValue(sec.Id, out var secTrades) && secTrades.Count > 0)
                {
                    if (DateOnly.TryParse(secTrades[0].Date, out var firstTd))
                        requiredStart = firstTd.AddDays(-10);
                    if (DateOnly.TryParse(secTrades[^1].Date, out var lastTd))
                    {
                        var closedEnd = lastTd.AddDays(5);
                        requiredEnd = closedEnd < endDate ? closedEnd : endDate;
                    }

                    // Skip closed positions that already have complete cached daily coverage!
                    if (cachedDaily is { Count: > 0 } &&
                        existingMeta?.CacheVersion == YahooFinanceClient.PerformanceCacheVersion &&
                        DateOnly.TryParse(cachedDaily[0].Date, out var cMin) &&
                        DateOnly.TryParse(cachedDaily[^1].Date, out var cMax))
                    {
                        bool coversStart = cMin <= requiredStart.AddDays(10) ||
                            (DateOnly.TryParse(existingMeta.InceptionDate, out var inc) && cMin <= inc.AddDays(10));
                        bool coversEnd = cMax >= requiredEnd.AddDays(-5);
                        if (coversStart && coversEnd)
                        {
                            continue;
                        }
                    }
                }

                // Determine incremental vs full range fetch to minimize payload and avoid rate limits
                DateOnly fetchStart = requiredStart;
                bool isIncremental = false;
                if (cachedDaily is { Count: > 0 } &&
                    existingMeta?.CacheVersion == YahooFinanceClient.PerformanceCacheVersion &&
                    DateOnly.TryParse(cachedDaily[0].Date, out var minCached) &&
                    DateOnly.TryParse(cachedDaily[^1].Date, out var maxCached))
                {
                    bool hasHistory = minCached <= requiredStart.AddDays(10) ||
                        (DateOnly.TryParse(existingMeta.InceptionDate, out var incDate) && minCached <= incDate.AddDays(10));
                    if (hasHistory)
                    {
                        var incrementalStart = maxCached.AddDays(-7);
                        if (incrementalStart > requiredStart)
                        {
                            fetchStart = incrementalStart;
                            isIncremental = true;
                        }
                    }
                }

                progress?.Report($"Fetching {sec.Ticker} ({idx}/{targets.Count})...");

                // Fetch sequentially so YahooFinanceClient's polite pacer spaces requests cleanly
                var dailyRes = await _yahoo.FetchDailyPricesAsync(sec.Ticker, fetchStart, requiredEnd, ct).ConfigureAwait(false);
                List<(long Timestamp, long Price)> intradayRes = [];
                if (fetchIntraday)
                {
                    var fiveMinBars = await _yahoo.FetchIntradayPricesAsync(sec.Ticker, ct).ConfigureAwait(false);
                    existingIntradayBySec.TryGetValue(sec.Id, out var cachedIntraday);
                    var hourlyBars = await FetchMissingHourlyHistoryAsync(sec.Ticker, cachedIntraday, fiveMinBars, today, ct).ConfigureAwait(false);
                    intradayRes = MergeIntradayHistory(cachedIntraday, hourlyBars, fiveMinBars, today);
                }

                string? inceptionDate = dailyRes.InceptionDate ?? existingMeta?.InceptionDate;
                bool usedFullRange = false;

                if (!isIncremental && string.IsNullOrWhiteSpace(inceptionDate))
                {
                    var maxRes = await _yahoo.FetchDailyPricesAsync(sec.Ticker, null, null, ct).ConfigureAwait(false);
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
                    : existingMeta;

                // Derive monthly close entries from the fetched daily/intraday data (zero extra HTTP requests!)
                var derivedMonthly = DeriveMonthlyCacheEntries(sec.Id, dailyRes.Prices, intradayRes, currentYm);

                updates.Add(new SecurityPerformanceBatchUpdate(
                    sec.Id,
                    usedFullRange ? null : fetchStart.ToString("yyyy-MM-dd"),
                    usedFullRange ? null : requiredEnd.ToString("yyyy-MM-dd"),
                    dailyEntities,
                    intradayEntities,
                    metadata,
                    derivedMonthly));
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

    private async Task<List<(long Timestamp, long Price)>> FetchMissingHourlyHistoryAsync(
        string ticker,
        List<SecurityPerformanceIntradayPrice>? cachedIntraday,
        List<(long Timestamp, long Price)> newFiveMinBars,
        DateOnly today,
        CancellationToken ct)
    {
        var desiredStartSec = new DateTimeOffset(today.AddMonths(-3).AddDays(-5).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        long fiveMinStartSec = newFiveMinBars.Count > 0
            ? newFiveMinBars.Min(b => b.Timestamp)
            : new DateTimeOffset(today.AddDays(-5).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();

        if (cachedIntraday is { Count: > 0 })
        {
            long minCached = cachedIntraday[0].Timestamp;
            long maxCached = cachedIntraday[^1].Timestamp;
            bool coversBackTo3M = minCached <= desiredStartSec + (14 * 86400L);
            bool bridgesToFiveMin = maxCached >= fiveMinStartSec - (4 * 86400L);

            if (coversBackTo3M && bridgesToFiveMin)
            {
                // Existing cache already spans 3M and connects seamlessly to the fresh 5m window -> 0 extra HTTP requests!
                return [];
            }

            if (coversBackTo3M)
            {
                long gapDays = (fiveMinStartSec - maxCached) / 86400L;
                string range = gapDays <= 25 ? "1mo" : "3mo";
                try
                {
                    return await _yahoo.FetchHourlyIntradayPricesAsync(ticker, range, ct).ConfigureAwait(false);
                }
                catch
                {
                    // Non-fatal: 5m + daily still succeed
                    return [];
                }
            }
        }

        try
        {
            return await _yahoo.FetchHourlyIntradayPricesAsync(ticker, "3mo", ct).ConfigureAwait(false);
        }
        catch
        {
            // Non-fatal: 5m + daily still succeed
            return [];
        }
    }

    public static List<(long Timestamp, long Price)> MergeIntradayHistory(
        IReadOnlyList<SecurityPerformanceIntradayPrice>? cachedIntraday,
        IReadOnlyList<(long Timestamp, long Price)> fetchedHourly,
        IReadOnlyList<(long Timestamp, long Price)> fetchedFiveMin,
        DateOnly today)
    {
        long retainCutoffSec = new DateTimeOffset(today.AddMonths(-3).AddDays(-10).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        long fiveMinStartSec = fetchedFiveMin.Count > 0
            ? fetchedFiveMin.Min(b => b.Timestamp)
            : long.MaxValue;

        // Collect all bars older than the fresh 5m window and downsample them to 1 bar per UTC hour
        // so aged 5m bars never bloat SQLite or JSON backups.
        var hourlyBuckets = new Dictionary<long, (long Timestamp, long Price)>();

        void AddOlderBar(long ts, long price)
        {
            if (price <= 0 || ts < retainCutoffSec || ts >= fiveMinStartSec) return;
            long hourBucket = ts / 3600L;
            if (!hourlyBuckets.TryGetValue(hourBucket, out var existing) || ts >= existing.Timestamp)
            {
                hourlyBuckets[hourBucket] = (ts, price);
            }
        }

        if (cachedIntraday is not null)
        {
            foreach (var p in cachedIntraday)
                AddOlderBar(p.Timestamp, p.Price);
        }

        foreach (var (ts, price) in fetchedHourly)
            AddOlderBar(ts, price);

        var merged = new SortedDictionary<long, long>();
        foreach (var (_, (ts, price)) in hourlyBuckets)
        {
            merged[ts] = price;
        }

        foreach (var (ts, price) in fetchedFiveMin)
        {
            if (price > 0)
            {
                merged[ts] = price;
            }
        }

        return merged.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private static List<SecurityPriceCacheEntry> DeriveMonthlyCacheEntries(
        string securityId,
        IReadOnlyList<(string Date, long Price)> dailyPrices,
        IReadOnlyList<(long Timestamp, long Price)> intradayPrices,
        string currentYm)
    {
        var lastByMonth = new Dictionary<string, (string Date, long Price)>(StringComparer.Ordinal);
        foreach (var (date, price) in dailyPrices)
        {
            if (price <= 0 || date.Length < 7) continue;
            var ym = date[..7];
            if (!lastByMonth.TryGetValue(ym, out var existing) || string.CompareOrdinal(date, existing.Date) >= 0)
            {
                lastByMonth[ym] = (date, price);
            }
        }

        var entries = new List<SecurityPriceCacheEntry>(lastByMonth.Count + 1);
        foreach (var (ym, (_, price)) in lastByMonth)
        {
            bool isPastMonth = string.CompareOrdinal(ym, currentYm) < 0;
            entries.Add(new SecurityPriceCacheEntry
            {
                Id = $"{securityId}_{ym}",
                SecurityId = securityId,
                YearMonth = ym,
                Price = price,
                Final = isPastMonth
            });
        }

        // If intraday has a fresher current-month price, use it for provisional currentYm
        if (intradayPrices.Count > 0)
        {
            var latestIntra = intradayPrices.OrderBy(p => p.Timestamp).Last();
            if (latestIntra.Price > 0)
            {
                var intraYm = DateTimeOffset.FromUnixTimeSeconds(latestIntra.Timestamp).UtcDateTime.ToString("yyyy-MM");
                if (intraYm == currentYm)
                {
                    entries.RemoveAll(e => e.YearMonth == currentYm);
                    entries.Add(new SecurityPriceCacheEntry
                    {
                        Id = $"{securityId}_{currentYm}",
                        SecurityId = securityId,
                        YearMonth = currentYm,
                        Price = latestIntra.Price,
                        Final = false
                    });
                }
            }
        }

        return entries;
    }
}
