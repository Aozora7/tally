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
        var lastKnownMonthlyPrice = new Dictionary<string, long>(StringComparer.Ordinal);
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
                    lastKnownMonthlyPrice[secId] = mp;
                }
                else if (lastKnownMonthlyPrice.TryGetValue(secId, out var prevMp))
                {
                    price = prevMp;
                }
                else if (lastTradePrice.TryGetValue(secId, out var tp))
                {
                    price = tp;
                }

                totalValue += SecuritiesMath.HoldingValueCents(units, price);
            }

            if (!hasHoldings)
            {
                // Full liquidation: realize the final exit return between yesterday's value and sale proceeds,
                // then reset prevTotalValue to 0 so a later re-entry into new ETFs never causes a phantom drop.
                if (hasStarted && prevTotalValue > 0)
                {
                    double exitReturn = (0.0 - prevTotalValue - dayCf) / prevTotalValue;
                    if (exitReturn > -0.95 && exitReturn < 5.0)
                    {
                        cumulativeTwr *= (1.0 + exitReturn);
                    }

                    double exitIdx = cumulativeTwr;
                    if (exitIdx >= peakIdx)
                    {
                        if (inMaxDdRecoverySearch && maxDdRecoveryDate is null)
                        {
                            maxDdRecoveryDate = date;
                            inMaxDdRecoverySearch = false;
                        }
                        peakIdx = exitIdx;
                        runningPeakDate = date;
                    }

                    double exitDd = peakIdx > 0 ? (exitIdx - peakIdx) / peakIdx : 0.0;
                    if (exitDd < maxDrawdown)
                    {
                        maxDrawdown = exitDd;
                        maxDdPeakDate = runningPeakDate;
                        maxDdTroughDate = date;
                        maxDdRecoveryDate = null;
                        inMaxDdRecoverySearch = true;
                    }

                    dailyPoints.Add(new DailyPortfolioPoint(date, 0L, cumulativeCostBasis, cumulativeTwr - 1.0, exitDd));
                    prevTotalValue = 0;
                }
                continue;
            }

            if (!hasStarted)
            {
                hasStarted = true;
                runningPeakDate = date;
                dailyPoints.Add(new DailyPortfolioPoint(date, totalValue, cumulativeCostBasis, 0.0, 0.0));
                prevTotalValue = totalValue;
                continue;
            }

            // Daily cash-flow-adjusted return:
            // - Net buy (including re-entry from prevTotalValue == 0): capital at risk = prevTotalValue + dayCf
            // - Net sell: capital at risk = prevTotalValue (prevents midpoint denominator collapse on large withdrawals)
            double denom = dayCf >= 0
                ? prevTotalValue + dayCf
                : prevTotalValue;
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

    public static List<PerformancePoint> ComputeHourlyTwrSeriesForPeriod(
        string period,
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPerformancePrice> dailyPrices,
        IEnumerable<SecurityPerformanceIntradayPrice> intradayPrices,
        DateOnly? today = null)
    {
        if (period is not ("1M" or "3M")) return [];

        var now = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var todayIso = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var boundaryDate = SecurityPerformance.GetBoundaryDate(period, now);

        var sortedTxns = securityTransactions
            .OrderBy(t => t.Date, StringComparer.Ordinal)
            .ThenBy(t => t.Type == SecurityTransactionType.Buy ? 0 : 1)
            .ToList();

        if (sortedTxns.Count == 0 || string.CompareOrdinal(sortedTxns[0].Date, boundaryDate) > 0)
            return [];

        var secIds = securities.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);

        // Downsample intraday prices per security to 1 bar per UTC hour inside (boundaryDate, todayIso]
        var hourlyBySec = new Dictionary<string, Dictionary<long, long>>(StringComparer.Ordinal);
        var allHourTimestamps = new SortedSet<long>();

        foreach (var p in intradayPrices)
        {
            if (p.Price <= 0 || !secIds.Contains(p.SecurityId)) continue;
            var utcDate = DateTimeOffset.FromUnixTimeSeconds(p.Timestamp).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (string.CompareOrdinal(utcDate, boundaryDate) <= 0 || string.CompareOrdinal(utcDate, todayIso) > 0)
                continue;

            // Snap to start of UTC hour so multi-exchange bars align cleanly
            long snappedHourTs = (p.Timestamp / 3600L) * 3600L;
            if (!hourlyBySec.TryGetValue(p.SecurityId, out var map))
            {
                map = new Dictionary<long, long>();
                hourlyBySec[p.SecurityId] = map;
            }
            map[snappedHourTs] = p.Price;
            allHourTimestamps.Add(snappedHourTs);
        }

        if (allHourTimestamps.Count < 10) return [];

        var firstDateStr = DateTimeOffset.FromUnixTimeSeconds(allHourTimestamps.Min).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (DateOnly.TryParse(boundaryDate, out var boundD) && DateOnly.TryParse(firstDateStr, out var firstD))
        {
            int maxLeadGap = period == "1M" ? 10 : 20;
            if (firstD.DayNumber - boundD.DayNumber > maxLeadGap)
                return [];
        }

        // Seed units and latest prices as of boundaryDate
        var unitsBySec = new Dictionary<string, long>(StringComparer.Ordinal);
        var lastPriceBySec = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var p in dailyPrices
            .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, boundaryDate) <= 0)
            .OrderBy(p => p.Date, StringComparer.Ordinal))
        {
            lastPriceBySec[p.SecurityId] = p.Price;
        }

        int txnIdx = 0;
        while (txnIdx < sortedTxns.Count && string.CompareOrdinal(sortedTxns[txnIdx].Date, boundaryDate) <= 0)
        {
            var t = sortedTxns[txnIdx++];
            long delta = t.Type == SecurityTransactionType.Buy ? t.Units : -t.Units;
            unitsBySec[t.SecurityId] = unitsBySec.TryGetValue(t.SecurityId, out var prev) ? prev + delta : delta;
            if (!lastPriceBySec.ContainsKey(t.SecurityId))
                lastPriceBySec[t.SecurityId] = t.PricePerUnit;
        }

        long ComputeValue()
        {
            long sum = 0;
            foreach (var (secId, u) in unitsBySec)
            {
                if (u <= 0 || !secIds.Contains(secId)) continue;
                if (lastPriceBySec.TryGetValue(secId, out var p))
                    sum += SecuritiesMath.HoldingValueCents(u, p);
            }
            return sum;
        }

        long prevVal = ComputeValue();
        if (prevVal <= 0) return [];

        double cumulative = 1.0;
        var points = new List<PerformancePoint>(allHourTimestamps.Count + 1)
        {
            new PerformancePoint(DateTimeOffset.FromUnixTimeSeconds(allHourTimestamps.Min - 1).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture), 0.0)
        };

        foreach (var ts in allHourTimestamps)
        {
            var utcDate = DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            // Apply any trades dated <= utcDate on the first hourly bar of that date
            long stepCf = 0;
            while (txnIdx < sortedTxns.Count && string.CompareOrdinal(sortedTxns[txnIdx].Date, utcDate) <= 0)
            {
                var t = sortedTxns[txnIdx++];
                long delta = t.Type == SecurityTransactionType.Buy ? t.Units : -t.Units;
                unitsBySec[t.SecurityId] = unitsBySec.TryGetValue(t.SecurityId, out var prev) ? prev + delta : delta;
                if (!lastPriceBySec.ContainsKey(t.SecurityId))
                    lastPriceBySec[t.SecurityId] = t.PricePerUnit;

                stepCf += t.Type == SecurityTransactionType.Buy
                    ? SecuritiesMath.TxnCostCents(t)
                    : -SecuritiesMath.TxnProceedsCents(t);
            }

            foreach (var (secId, map) in hourlyBySec)
            {
                if (map.TryGetValue(ts, out var hp))
                {
                    lastPriceBySec[secId] = hp;
                }
            }

            long currVal = ComputeValue();
            if (currVal == 0)
            {
                if (prevVal > 0)
                {
                    double exitR = (0.0 - prevVal - stepCf) / prevVal;
                    if (exitR > -0.95 && exitR < 5.0) cumulative *= (1.0 + exitR);
                    prevVal = 0;
                }
                points.Add(new PerformancePoint(
                    DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    cumulative - 1.0));
                continue;
            }

            double denom = stepCf >= 0 ? prevVal + stepCf : prevVal;
            if (denom > 0)
            {
                double r = (currVal - prevVal - stepCf) / denom;
                if (r > -0.95 && r < 5.0) cumulative *= (1.0 + r);
            }

            prevVal = currVal;
            points.Add(new PerformancePoint(
                DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                cumulative - 1.0));
        }

        return points;
    }
}
