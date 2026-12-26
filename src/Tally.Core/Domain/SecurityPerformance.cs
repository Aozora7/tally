using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record PerformancePoint(string Label, double ReturnFraction);

public sealed record SecurityPeriodSeries(
    string SecurityId,
    string Ticker,
    IReadOnlyList<PerformancePoint> Points);

public sealed record SecurityPeriodTableRow(
    string Period,
    IReadOnlyDictionary<string, double?> ReturnsBySecurityId);

public static class SecurityPerformance
{
    public static readonly IReadOnlyList<string> ChartPeriods =
        ["1D", "5D", "1M", "3M", "6M", "YTD", "1Y", "3Y", "5Y"];

    public static readonly IReadOnlyList<string> TableBasePeriods =
        ["1D", "5D", "1M", "3M", "6M", "1Y", "3Y", "5Y", "YTD"];

    public static List<Security> GetActiveSecurities(
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> trades)
    {
        var unitsBySec = SecuritiesMath.ComputeCurrentUnitsBySecurity(trades);
        return securities
            .Where(s => unitsBySec.TryGetValue(s.Id, out var u) && u > 0)
            .OrderBy(s => s.Ticker, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static DateOnly GetRequiredHistoryStart(IEnumerable<SecurityTransaction> trades, DateOnly? today = null)
    {
        var now = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var fiveYearsAgo = now.AddYears(-5);

        int firstYear = now.Year;
        foreach (var t in trades)
        {
            if (t.Date.Length >= 4 && int.TryParse(t.Date[..4], out var y) && y < firstYear)
            {
                firstYear = y;
            }
        }

        var firstPortfolioJan1 = new DateOnly(firstYear, 1, 1);
        var minDate = firstPortfolioJan1 < fiveYearsAgo ? firstPortfolioJan1 : fiveYearsAgo;
        return minDate.AddDays(-10);
    }

    public static string GetBoundaryDate(string period, DateOnly today) => period switch
    {
        "5D" => today.AddDays(-5).ToString("yyyy-MM-dd"),
        "1M" => today.AddMonths(-1).ToString("yyyy-MM-dd"),
        "3M" => today.AddMonths(-3).ToString("yyyy-MM-dd"),
        "6M" => today.AddMonths(-6).ToString("yyyy-MM-dd"),
        "YTD" => $"{today.Year:D4}-01-01",
        "1Y" => today.AddYears(-1).ToString("yyyy-MM-dd"),
        "3Y" => today.AddYears(-3).ToString("yyyy-MM-dd"),
        "5Y" => today.AddYears(-5).ToString("yyyy-MM-dd"),
        _ => today.AddYears(-1).ToString("yyyy-MM-dd")
    };

    public static List<PerformancePoint> NormalizedFromBoundary(
        IEnumerable<SecurityPerformancePrice> prices,
        string boundaryDate,
        string endDate,
        string? inceptionDate = null)
    {
        if (!string.IsNullOrWhiteSpace(inceptionDate) &&
            string.CompareOrdinal(inceptionDate, boundaryDate) > 0)
        {
            return [];
        }

        var sorted = prices
            .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, endDate) <= 0)
            .OrderBy(p => p.Date, StringComparer.Ordinal)
            .ToList();

        SecurityPerformancePrice? baseline = null;
        var following = new List<SecurityPerformancePrice>();

        foreach (var p in sorted)
        {
            if (string.CompareOrdinal(p.Date, boundaryDate) <= 0)
            {
                baseline = p;
            }
            else
            {
                following.Add(p);
            }
        }

        if (baseline is null || following.Count == 0)
        {
            return [];
        }

        var result = new List<PerformancePoint>(following.Count + 1)
        {
            new PerformancePoint(boundaryDate, 0.0)
        };

        foreach (var p in following)
        {
            result.Add(new PerformancePoint(p.Date, (double)p.Price / baseline.Price - 1.0));
        }

        return result;
    }

    public static List<PerformancePoint> ComputeSeriesForPeriod(
        string period,
        IEnumerable<SecurityPerformancePrice> dailyPrices,
        IEnumerable<SecurityPerformanceIntradayPrice> intradayPrices,
        string? inceptionDate = null,
        DateOnly? today = null,
        bool useHourlyForShortPeriods = true)
    {
        var now = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var todayIso = now.ToString("yyyy-MM-dd");

        if (period is "1D" or "5D")
        {
            var intradaySeries = ComputeIntradaySeries(period == "1D" ? 1 : 5, dailyPrices, intradayPrices);
            if (intradaySeries.Count >= 2)
            {
                return intradaySeries;
            }

            if (period == "1D")
            {
                // Fallback 1D without intraday: last two daily closes <= today
                var sortedDaily = dailyPrices
                    .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, todayIso) <= 0)
                    .OrderBy(p => p.Date, StringComparer.Ordinal)
                    .ToList();

                if (sortedDaily.Count >= 2)
                {
                    var prev = sortedDaily[^2];
                    var curr = sortedDaily[^1];
                    return
                    [
                        new PerformancePoint(prev.Date, 0.0),
                        new PerformancePoint(curr.Date, (double)curr.Price / prev.Price - 1.0)
                    ];
                }
                return [];
            }
        }

        var boundary = GetBoundaryDate(period, now);

        if (useHourlyForShortPeriods && period is "1M" or "3M")
        {
            var hourlySeries = ComputeHourlySeriesForRange(period, boundary, todayIso, dailyPrices, intradayPrices, inceptionDate);
            if (hourlySeries.Count >= 10)
            {
                return hourlySeries;
            }
        }

        return NormalizedFromBoundary(dailyPrices, boundary, todayIso, inceptionDate);
    }

    public static List<PerformancePoint> ComputeHourlySeriesForRange(
        string period,
        string boundaryDate,
        string endDate,
        IEnumerable<SecurityPerformancePrice> dailyPrices,
        IEnumerable<SecurityPerformanceIntradayPrice> intradayPrices,
        string? inceptionDate = null)
    {
        if (!string.IsNullOrWhiteSpace(inceptionDate) &&
            string.CompareOrdinal(inceptionDate, boundaryDate) > 0)
        {
            return [];
        }

        // Downsample intraday points to uniform 1 point per UTC hour so the 5m tail has identical density to 1h bars
        var hourlyBuckets = new SortedDictionary<long, (long Timestamp, long Price)>();
        foreach (var p in intradayPrices)
        {
            if (p.Price <= 0) continue;
            var utcDate = DateTimeOffset.FromUnixTimeSeconds(p.Timestamp).UtcDateTime.ToString("yyyy-MM-dd");
            if (string.CompareOrdinal(utcDate, boundaryDate) <= 0 || string.CompareOrdinal(utcDate, endDate) > 0)
                continue;

            long bucket = p.Timestamp / 3600L;
            if (!hourlyBuckets.TryGetValue(bucket, out var existing) || p.Timestamp >= existing.Timestamp)
            {
                hourlyBuckets[bucket] = (p.Timestamp, p.Price);
            }
        }

        if (hourlyBuckets.Count < 10) return [];

        // Verify hourly cache actually spans back near the boundary (don't truncate 1M/3M to a 5-day tail!)
        var firstPt = hourlyBuckets.Values.First();
        var firstDateStr = DateTimeOffset.FromUnixTimeSeconds(firstPt.Timestamp).UtcDateTime.ToString("yyyy-MM-dd");
        if (DateOnly.TryParse(boundaryDate, out var boundD) && DateOnly.TryParse(firstDateStr, out var firstD))
        {
            int maxAllowedLeadGapDays = period == "1M" ? 10 : 20;
            if (firstD.DayNumber - boundD.DayNumber > maxAllowedLeadGapDays)
            {
                return [];
            }
        }

        // Baseline: latest daily close <= boundaryDate (matches daily return math exactly)
        var baselineDaily = dailyPrices
            .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, boundaryDate) <= 0)
            .OrderBy(p => p.Date, StringComparer.Ordinal)
            .LastOrDefault();

        long baselinePrice = baselineDaily?.Price ?? firstPt.Price;
        if (baselinePrice <= 0) return [];

        long firstSnappedTs = hourlyBuckets.Keys.First() * 3600L;
        var result = new List<PerformancePoint>(hourlyBuckets.Count + 1)
        {
            new PerformancePoint(FormatIsoUtc(firstSnappedTs - 1), 0.0)
        };

        foreach (var (bucket, (_, price)) in hourlyBuckets)
        {
            long snappedTs = bucket * 3600L;
            result.Add(new PerformancePoint(FormatIsoUtc(snappedTs), (double)price / baselinePrice - 1.0));
        }

        return result;
    }

    private static List<PerformancePoint> ComputeIntradaySeries(
        int dayCount,
        IEnumerable<SecurityPerformancePrice> dailyPrices,
        IEnumerable<SecurityPerformanceIntradayPrice> intradayPrices)
    {
        var sortedIntraday = intradayPrices
            .Where(p => p.Price > 0)
            .OrderBy(p => p.Timestamp)
            .ToList();

        if (sortedIntraday.Count == 0) return [];

        var byDate = new SortedDictionary<string, List<SecurityPerformanceIntradayPrice>>(StringComparer.Ordinal);
        foreach (var p in sortedIntraday)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(p.Timestamp).UtcDateTime;
            var dateStr = dt.ToString("yyyy-MM-dd");
            if (!byDate.TryGetValue(dateStr, out var list))
            {
                list = [];
                byDate[dateStr] = list;
            }
            list.Add(p);
        }

        var selectedDates = byDate.Keys.TakeLast(dayCount).ToList();
        if (selectedDates.Count == 0) return [];

        var selectedPoints = selectedDates.SelectMany(d => byDate[d]).OrderBy(p => p.Timestamp).ToList();
        if (selectedPoints.Count == 0) return [];

        var firstDate = selectedDates[0];
        var baselineDaily = dailyPrices
            .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, firstDate) < 0)
            .OrderBy(p => p.Date, StringComparer.Ordinal)
            .LastOrDefault();

        long baselinePrice = baselineDaily?.Price ?? selectedPoints[0].Price;
        if (baselinePrice <= 0) return [];

        var result = new List<PerformancePoint>(selectedPoints.Count + 1)
        {
            new PerformancePoint(FormatIsoUtc(selectedPoints[0].Timestamp - 1), 0.0)
        };

        foreach (var p in selectedPoints)
        {
            result.Add(new PerformancePoint(FormatIsoUtc(p.Timestamp), (double)p.Price / baselinePrice - 1.0));
        }

        return result;
    }

    public static double? ComputeCalendarYearReturn(
        IEnumerable<SecurityPerformancePrice> dailyPrices,
        int year,
        string? inceptionDate = null)
    {
        var series = NormalizedFromBoundary(dailyPrices, $"{year:D4}-01-01", $"{year:D4}-12-31", inceptionDate);
        return series.Count >= 2 ? series[^1].ReturnFraction : null;
    }

    public static List<SecurityPeriodTableRow> ComputePeriodTable(
        IReadOnlyList<Security> activeSecurities,
        IEnumerable<SecurityTransaction> trades,
        IEnumerable<SecurityPerformancePrice> allDailyPrices,
        IEnumerable<SecurityPerformanceIntradayPrice> allIntradayPrices,
        IEnumerable<SecurityPerformanceMetadata> allMetadata,
        DateOnly? today = null)
    {
        var now = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var dailyBySec = allDailyPrices.GroupBy(p => p.SecurityId)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var intradayBySec = allIntradayPrices.GroupBy(p => p.SecurityId)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var metaBySec = allMetadata.ToDictionary(m => m.SecurityId, StringComparer.Ordinal);

        int inceptionYear = now.Year;
        foreach (var t in trades)
        {
            if (t.Date.Length >= 4 && int.TryParse(t.Date[..4], out var y) && y < inceptionYear)
            {
                inceptionYear = y;
            }
        }

        var rows = new List<SecurityPeriodTableRow>();

        foreach (var period in TableBasePeriods)
        {
            var dict = new Dictionary<string, double?>(StringComparer.Ordinal);
            foreach (var sec in activeSecurities)
            {
                dailyBySec.TryGetValue(sec.Id, out var daily);
                intradayBySec.TryGetValue(sec.Id, out var intraday);
                metaBySec.TryGetValue(sec.Id, out var meta);

                var series = ComputeSeriesForPeriod(
                    period,
                    daily ?? [],
                    intraday ?? [],
                    meta?.InceptionDate,
                    now);

                dict[sec.Id] = series.Count >= 2 ? series[^1].ReturnFraction : null;
            }
            rows.Add(new SecurityPeriodTableRow(period, dict));
        }

        for (int year = now.Year - 1; year >= inceptionYear; year--)
        {
            var dict = new Dictionary<string, double?>(StringComparer.Ordinal);
            foreach (var sec in activeSecurities)
            {
                dailyBySec.TryGetValue(sec.Id, out var daily);
                metaBySec.TryGetValue(sec.Id, out var meta);
                dict[sec.Id] = ComputeCalendarYearReturn(daily ?? [], year, meta?.InceptionDate);
            }
            rows.Add(new SecurityPeriodTableRow(year.ToString(), dict));
        }

        return rows;
    }

    private static string FormatIsoUtc(long unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");
}
