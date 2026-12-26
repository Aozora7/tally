using System.Globalization;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record DailyPortfolioPoint(
    string Date,
    long TotalValueCents,
    long CostBasisCents,
    double Twr,
    double Drawdown);

public sealed record DailyPortfolioResult(
    bool HasDailyData,
    IReadOnlyList<DailyPortfolioPoint> DailyPoints,
    IReadOnlyList<DailyPortfolioPoint> WeeklyPoints,
    double? AnnualizedTwr,
    double MaxDrawdown,
    string? MaxDrawdownPeakDate,
    string? MaxDrawdownTroughDate,
    string? MaxDrawdownRecoveryDate)
{
    public List<PerformancePoint> ComputeTwrSeriesForPeriod(string period, DateOnly? today = null)
    {
        if (DailyPoints.Count < 2) return [];

        var now = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var todayIso = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (period == "1D")
        {
            var valid = DailyPoints.Where(p => string.CompareOrdinal(p.Date, todayIso) <= 0).ToList();
            if (valid.Count < 2) return [];
            var prev = valid[^2];
            var curr = valid[^1];
            double baseIdx = 1.0 + prev.Twr;
            if (baseIdx <= 0) return [];
            return
            [
                new PerformancePoint(prev.Date, 0.0),
                new PerformancePoint(curr.Date, (1.0 + curr.Twr) / baseIdx - 1.0)
            ];
        }

        var boundary = SecurityPerformance.GetBoundaryDate(period, now);
        return NormalizeFromBoundary(boundary, todayIso);
    }

    public double? ComputeCalendarYearReturn(int year)
    {
        var series = NormalizeFromBoundary($"{year:D4}-01-01", $"{year:D4}-12-31");
        return series.Count >= 2 ? series[^1].ReturnFraction : null;
    }

    public List<PerformancePoint> NormalizeFromBoundary(string boundaryDate, string endDate)
    {
        if (DailyPoints.Count < 2) return [];

        // If portfolio started after the boundary, we don't have full period coverage
        if (string.CompareOrdinal(DailyPoints[0].Date, boundaryDate) > 0)
            return [];

        DailyPortfolioPoint? baseline = null;
        var following = new List<DailyPortfolioPoint>();

        foreach (var pt in DailyPoints)
        {
            if (string.CompareOrdinal(pt.Date, endDate) > 0) break;
            if (string.CompareOrdinal(pt.Date, boundaryDate) <= 0)
            {
                baseline = pt;
            }
            else
            {
                following.Add(pt);
            }
        }

        if (baseline is null || following.Count == 0) return [];

        double baseIdx = 1.0 + baseline.Twr;
        if (baseIdx <= 0) return [];

        var result = new List<PerformancePoint>(following.Count + 1)
        {
            new PerformancePoint(boundaryDate, 0.0)
        };

        foreach (var pt in following)
        {
            result.Add(new PerformancePoint(pt.Date, (1.0 + pt.Twr) / baseIdx - 1.0));
        }

        return result;
    }
}

public static class DailyPortfolioPerformance
{
    public static DailyPortfolioResult Compute(
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPerformancePrice> dailyPrices,
        IEnumerable<SecurityPriceCacheEntry> monthlyPriceCache,
        DateOnly? today = null)
    {
        var now = today ?? DateOnly.FromDateTime(DateTime.Now);
        var todayIso = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var sortedTxns = securityTransactions
            .OrderBy(t => t.Date, StringComparer.Ordinal)
            .ThenBy(t => t.Type == SecurityTransactionType.Buy ? 0 : 1)
            .ToList();

        if (sortedTxns.Count == 0)
        {
            return new DailyPortfolioResult(false, [], [], null, 0.0, null, null, null);
        }

        var secIds = securities.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        string firstTradeDate = sortedTxns[0].Date;

        // Index daily prices by securityId -> date -> price, and build sorted union of trading dates >= firstTradeDate
        var dailyBySec = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        var dateSet = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var p in dailyPrices)
        {
            if (p.Price <= 0 || string.CompareOrdinal(p.Date, todayIso) > 0) continue;
            if (!dailyBySec.TryGetValue(p.SecurityId, out var map))
            {
                map = new Dictionary<string, long>(StringComparer.Ordinal);
                dailyBySec[p.SecurityId] = map;
            }
            map[p.Date] = p.Price;

            if (string.CompareOrdinal(p.Date, firstTradeDate) >= 0)
            {
                dateSet.Add(p.Date);
            }
        }

        // Require at least 2 daily price dates on/after first trade to consider daily data available
        if (dateSet.Count < 2)
        {
            return new DailyPortfolioResult(false, [], [], null, 0.0, null, null, null);
        }

        // Also include every trade date (<= today) so exact cash flow dates are represented on the timeline
        foreach (var t in sortedTxns)
        {
            if (string.CompareOrdinal(t.Date, todayIso) <= 0)
            {
                dateSet.Add(t.Date);
            }
        }

        // Build monthly price fallback map by (secId, yearMonth)
        var monthlyMap = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var c in monthlyPriceCache)
        {
            if (c.Price > 0)
            {
                monthlyMap[$"{c.SecurityId}_{c.YearMonth}"] = c.Price;
            }
        }

        // Seed initial last-known daily price for each security strictly before firstTradeDate
        var lastKnownPrice = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (secId, map) in dailyBySec)
        {
            string? bestDate = null;
            long bestPrice = 0;
            foreach (var (d, p) in map)
            {
                if (string.CompareOrdinal(d, firstTradeDate) < 0 &&
                    (bestDate is null || string.CompareOrdinal(d, bestDate) > 0))
                {
                    bestDate = d;
                    bestPrice = p;
                }
            }
            if (bestDate is not null)
            {
                lastKnownPrice[secId] = bestPrice;
            }
        }

        var timeline = dateSet.ToList();
        var unitsBySec = new Dictionary<string, long>(StringComparer.Ordinal);
        var lastTradePrice = new Dictionary<string, long>(StringComparer.Ordinal);
        long cumulativeCostBasis = 0;
        int txnIdx = 0;

        var dailyPoints = new List<DailyPortfolioPoint>(timeline.Count);
        double cumulativeTwr = 1.0;
        double peakIdx = 1.0;
        double maxDrawdown = 0.0;
        string? runningPeakDate = null;
        string? maxDdPeakDate = null;
        string? maxDdTroughDate = null;
        string? maxDdRecoveryDate = null;
        bool inMaxDdRecoverySearch = false;
        long prevTotalValue = 0;
        bool hasStarted = false;

        foreach (var date in timeline)
        {
            // Advance daily prices known on this date
            foreach (var (secId, map) in dailyBySec)
            {
                if (map.TryGetValue(date, out var p))
                {
                    lastKnownPrice[secId] = p;
                }
            }

            // Apply trades occurring on this exact date and accumulate day cash flow
            long dayCf = 0;
            while (txnIdx < sortedTxns.Count && string.CompareOrdinal(sortedTxns[txnIdx].Date, date) <= 0)
            {
                var t = sortedTxns[txnIdx++];
                long deltaUnits = t.Type == SecurityTransactionType.Buy ? t.Units : -t.Units;
                unitsBySec[t.SecurityId] = unitsBySec.TryGetValue(t.SecurityId, out var u) ? u + deltaUnits : deltaUnits;
                lastTradePrice[t.SecurityId] = t.PricePerUnit;

                long cf = t.Type == SecurityTransactionType.Buy
                    ? SecuritiesMath.TxnCostCents(t)
                    : -SecuritiesMath.TxnProceedsCents(t);
                cumulativeCostBasis += cf;
                dayCf += cf;
            }

            // Compute total value of active holdings on this date
            long totalValue = 0;
            bool hasHoldings = false;
            string ym = date.Length >= 7 ? date[..7] : date;

            foreach (var (secId, units) in unitsBySec)
            {
                if (units <= 0 || !secIds.Contains(secId)) continue;
                hasHoldings = true;

                long price = 0;
                if (lastKnownPrice.TryGetValue(secId, out var dp))
                {
                    price = dp;
                }
                else if (monthlyMap.TryGetValue($"{secId}_{ym}", out var mp))
                {
                    price = mp;
                }
                else if (lastTradePrice.TryGetValue(secId, out var tp))
                {
                    price = tp;
                }

                totalValue += SecuritiesMath.HoldingValueCents(units, price);
            }

            if (!hasHoldings) continue;

            if (!hasStarted)
            {
                hasStarted = true;
                runningPeakDate = date;
                dailyPoints.Add(new DailyPortfolioPoint(date, totalValue, cumulativeCostBasis, 0.0, 0.0));
                prevTotalValue = totalValue;
                continue;
            }

            // Exact daily cash-flow-adjusted return:
            // Treat cash flows as occurring at start of day if buying into an empty/small base, or midpoint (Modified Dietz for 1 day)
            double denom = prevTotalValue + 0.5 * dayCf;
            if (denom > 0)
            {
                double dayReturn = (totalValue - prevTotalValue - dayCf) / denom;
                // Guard against extreme pathological division artifacts
                if (dayReturn > -0.95 && dayReturn < 5.0)
                {
                    cumulativeTwr *= (1.0 + dayReturn);
                }
            }

            double idx = cumulativeTwr;
            if (idx >= peakIdx)
            {
                if (inMaxDdRecoverySearch && maxDdRecoveryDate is null)
                {
                    maxDdRecoveryDate = date;
                    inMaxDdRecoverySearch = false;
                }
                peakIdx = idx;
                runningPeakDate = date;
            }

            double dd = peakIdx > 0 ? (idx - peakIdx) / peakIdx : 0.0;
            if (dd < maxDrawdown)
            {
                maxDrawdown = dd;
                maxDdPeakDate = runningPeakDate;
                maxDdTroughDate = date;
                maxDdRecoveryDate = null;
                inMaxDdRecoverySearch = true;
            }

            dailyPoints.Add(new DailyPortfolioPoint(date, totalValue, cumulativeCostBasis, cumulativeTwr - 1.0, dd));
            prevTotalValue = totalValue;
        }

        if (dailyPoints.Count < 2)
        {
            return new DailyPortfolioResult(false, dailyPoints, dailyPoints, null, 0.0, null, null, null);
        }

        double? annualizedTwr = null;
        if (DateOnly.TryParseExact(dailyPoints[0].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d0) &&
            DateOnly.TryParseExact(dailyPoints[^1].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d1))
        {
            double days = d1.DayNumber - d0.DayNumber;
            if (days >= 14 && cumulativeTwr > 0)
            {
                annualizedTwr = Math.Pow(cumulativeTwr, 365.0 / days) - 1.0;
            }
        }

        var weekly = DownsampleWeekly(dailyPoints);

        return new DailyPortfolioResult(
            true,
            dailyPoints,
            weekly,
            annualizedTwr,
            maxDrawdown,
            maxDdPeakDate,
            maxDdTroughDate,
            maxDdRecoveryDate);
    }

    public static List<DailyPortfolioPoint> DownsampleWeekly(IReadOnlyList<DailyPortfolioPoint> daily)
    {
        if (daily.Count <= 2) return daily.ToList();

        var result = new List<DailyPortfolioPoint>();
        int prevIsoYear = -1;
        int prevIsoWeek = -1;
        DailyPortfolioPoint? currentBucket = null;

        foreach (var pt in daily)
        {
            if (!DateOnly.TryParseExact(pt.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                continue;

            var dt = d.ToDateTime(TimeOnly.MinValue);
            int isoYear = ISOWeek.GetYear(dt);
            int isoWeek = ISOWeek.GetWeekOfYear(dt);

            if (currentBucket is not null && (isoYear != prevIsoYear || isoWeek != prevIsoWeek))
            {
                result.Add(currentBucket);
            }

            currentBucket = pt;
            prevIsoYear = isoYear;
            prevIsoWeek = isoWeek;
        }

        if (currentBucket is not null)
        {
            result.Add(currentBucket);
        }

        return result;
    }
}
