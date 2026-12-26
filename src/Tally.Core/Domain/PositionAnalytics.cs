using System.Globalization;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public enum HoldingPriceSource
{
    Daily,
    Monthly,
    TradeFallback
}

public sealed record ActivePositionMetrics(
    string SecurityId,
    string Ticker,
    string? Label,
    long Units,
    long AvgCostPrice,
    long CurrentPrice,
    HoldingPriceSource PriceSource,
    long CostBasisCents,
    long CurrentValueCents,
    long UnrealizedGainCents,
    double? UnrealizedGainPct,
    long RealizedGainCents,
    long TotalFeesCents,
    long? DayChangeCents,
    double? DayChangePct);

public sealed record ClosedPositionMetrics(
    string SecurityId,
    string Ticker,
    string? Label,
    string FirstTradeDate,
    string LastTradeDate,
    long TotalBoughtCents,
    long TotalSoldCents,
    long RealizedGainCents,
    double? RealizedGainPct,
    long TotalFeesCents,
    int TradeCount);

public sealed record PositionAnalyticsResult(
    IReadOnlyList<ActivePositionMetrics> ActivePositions,
    IReadOnlyList<ClosedPositionMetrics> ClosedPositions,
    long TotalCostBasisCents,
    long TotalCurrentValueCents,
    long TotalUnrealizedGainCents,
    long TotalRealizedGainCents,
    long TotalFeesCents,
    double? FeeDragPct,
    long? PortfolioDayChangeCents,
    double? PortfolioDayChangePct,
    double? Xirr,
    string? ValuationDate);

public static class PositionAnalytics
{
    private const double MinXirrDays = 14.0;

    public static PositionAnalyticsResult Compute(
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPriceCacheEntry> monthlyPriceCache,
        IEnumerable<SecurityPerformancePrice>? dailyPrices = null,
        IEnumerable<SecurityPerformanceIntradayPrice>? intradayPrices = null,
        DateOnly? today = null)
    {
        var now = today ?? DateOnly.FromDateTime(DateTime.Now);
        var todayIso = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var secMap = securities.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var allTxns = securityTransactions
            .OrderBy(t => t.Date, StringComparer.Ordinal)
            .ThenBy(t => t.Type == SecurityTransactionType.Buy ? 0 : 1)
            .ToList();

        if (allTxns.Count == 0)
        {
            return new PositionAnalyticsResult([], [], 0, 0, 0, 0, 0, null, null, null, null, null);
        }

        // Latest monthly price per security
        var latestMonthlyBySec = monthlyPriceCache
            .Where(c => c.Price > 0)
            .GroupBy(c => c.SecurityId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.YearMonth, StringComparer.Ordinal).Last(),
                StringComparer.Ordinal);

        // Daily prices sorted ascending per security (<= today)
        var dailyBySec = (dailyPrices ?? [])
            .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, todayIso) <= 0)
            .GroupBy(p => p.SecurityId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Date, StringComparer.Ordinal).ToList(),
                StringComparer.Ordinal);

        // Latest intraday price per security
        var intradayBySec = (intradayPrices ?? [])
            .Where(p => p.Price > 0)
            .GroupBy(p => p.SecurityId, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(x => x.Timestamp).ToList(),
                StringComparer.Ordinal);

        var txnsBySec = allTxns
            .GroupBy(t => t.SecurityId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var active = new List<ActivePositionMetrics>();
        var closed = new List<ClosedPositionMetrics>();

        long totalCostBasis = 0;
        long totalCurrentValue = 0;
        long totalUnrealized = 0;
        long totalRealized = 0;
        long totalFees = 0;
        long totalGrossVolumeCents = 0;
        long dayChangeSumCents = 0;
        long prevDayValueSumCents = 0;
        bool hasAnyDayChange = false;
        string? latestValuationDate = null;

        foreach (var (secId, secTxns) in txnsBySec)
        {
            secMap.TryGetValue(secId, out var sec);
            var ticker = sec?.Ticker ?? "(Unknown)";
            var label = sec?.Label;

            long units = 0;
            decimal remainingCostDollars = 0m;
            long realizedGainCents = 0;
            long totalBoughtCents = 0;
            long totalSoldCents = 0;
            decimal totalFeesDollars = 0m;
            long lastTradePrice = 0;

            foreach (var t in secTxns)
            {
                lastTradePrice = t.PricePerUnit;
                decimal feesDollars = t.Fees / 10_000m;
                totalFeesDollars += feesDollars;
                decimal grossDollars = (t.Units / 10_000m) * (t.PricePerUnit / 10_000m);
                totalGrossVolumeCents += (long)Math.Round(grossDollars * 100m, MidpointRounding.AwayFromZero);

                if (t.Type == SecurityTransactionType.Buy)
                {
                    long costCents = SecuritiesMath.TxnCostCents(t);
                    totalBoughtCents += costCents;
                    remainingCostDollars += costCents / 100m;
                    units += t.Units;
                }
                else
                {
                    long proceedsCents = SecuritiesMath.TxnProceedsCents(t);
                    totalSoldCents += proceedsCents;

                    if (units > 0)
                    {
                        decimal soldFraction = Math.Min(1m, (decimal)t.Units / units);
                        decimal costRemovedDollars = remainingCostDollars * soldFraction;
                        long costRemovedCents = (long)Math.Round(costRemovedDollars * 100m, MidpointRounding.AwayFromZero);
                        realizedGainCents += proceedsCents - costRemovedCents;
                        remainingCostDollars = Math.Max(0m, remainingCostDollars - costRemovedDollars);
                        units = Math.Max(0L, units - t.Units);
                    }
                    else
                    {
                        // Oversold / short-like fallback: treat proceeds as realized
                        realizedGainCents += proceedsCents;
                    }
                }
            }

            long secFeesCents = (long)Math.Round(totalFeesDollars * 100m, MidpointRounding.AwayFromZero);
            totalFees += secFeesCents;
            totalRealized += realizedGainCents;

            if (units > 0)
            {
                var (currentPrice, priceSource, priceDate, prevClosePrice) = ResolveLatestPrice(
                    secId,
                    latestMonthlyBySec,
                    dailyBySec,
                    intradayBySec,
                    lastTradePrice);

                if (priceDate is not null &&
                    (latestValuationDate is null || string.CompareOrdinal(priceDate, latestValuationDate) > 0))
                {
                    latestValuationDate = priceDate;
                }

                long costBasisCents = (long)Math.Round(remainingCostDollars * 100m, MidpointRounding.AwayFromZero);
                long currentValueCents = SecuritiesMath.HoldingValueCents(units, currentPrice);
                long unrealizedGainCents = currentValueCents - costBasisCents;
                double? unrealizedGainPct = costBasisCents > 0
                    ? (double)unrealizedGainCents / costBasisCents
                    : null;

                decimal unitsDec = units / 10_000m;
                long avgCostPrice = unitsDec > 0m
                    ? SecuritiesMath.ToScaledPrice((costBasisCents / 100m) / unitsDec)
                    : 0L;

                long? dayChangeCents = null;
                double? dayChangePct = null;
                if (prevClosePrice.HasValue && prevClosePrice.Value > 0 && currentPrice > 0)
                {
                    long prevValueCents = SecuritiesMath.HoldingValueCents(units, prevClosePrice.Value);
                    dayChangeCents = currentValueCents - prevValueCents;
                    dayChangePct = (double)currentPrice / prevClosePrice.Value - 1.0;

                    hasAnyDayChange = true;
                    dayChangeSumCents += dayChangeCents.Value;
                    prevDayValueSumCents += prevValueCents;
                }

                totalCostBasis += costBasisCents;
                totalCurrentValue += currentValueCents;
                totalUnrealized += unrealizedGainCents;

                active.Add(new ActivePositionMetrics(
                    secId,
                    ticker,
                    label,
                    units,
                    avgCostPrice,
                    currentPrice,
                    priceSource,
                    costBasisCents,
                    currentValueCents,
                    unrealizedGainCents,
                    unrealizedGainPct,
                    realizedGainCents,
                    secFeesCents,
                    dayChangeCents,
                    dayChangePct));
            }
            else
            {
                double? realizedPct = totalBoughtCents > 0
                    ? (double)realizedGainCents / totalBoughtCents
                    : null;

                closed.Add(new ClosedPositionMetrics(
                    secId,
                    ticker,
                    label,
                    secTxns[0].Date,
                    secTxns[^1].Date,
                    totalBoughtCents,
                    totalSoldCents,
                    realizedGainCents,
                    realizedPct,
                    secFeesCents,
                    secTxns.Count));
            }
        }

        active.Sort((a, b) => b.CurrentValueCents.CompareTo(a.CurrentValueCents));
        closed.Sort((a, b) => string.CompareOrdinal(b.LastTradeDate, a.LastTradeDate));

        double? feeDragPct = totalGrossVolumeCents > 0
            ? (double)totalFees / totalGrossVolumeCents
            : null;

        long? portfolioDayChangeCents = hasAnyDayChange ? dayChangeSumCents : null;
        double? portfolioDayChangePct = hasAnyDayChange && prevDayValueSumCents > 0
            ? (double)dayChangeSumCents / prevDayValueSumCents
            : null;

        DateOnly valuationDate = latestValuationDate is not null &&
                                 DateOnly.TryParseExact(latestValuationDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedVal)
            ? parsedVal
            : now;

        double? xirr = ComputePortfolioXirr(allTxns, totalCurrentValue, valuationDate);

        return new PositionAnalyticsResult(
            active,
            closed,
            totalCostBasis,
            totalCurrentValue,
            totalUnrealized,
            totalRealized,
            totalFees,
            feeDragPct,
            portfolioDayChangeCents,
            portfolioDayChangePct,
            xirr,
            valuationDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static (long Price, HoldingPriceSource Source, string? PriceDate, long? PrevClosePrice) ResolveLatestPrice(
        string secId,
        Dictionary<string, SecurityPriceCacheEntry> latestMonthlyBySec,
        Dictionary<string, List<SecurityPerformancePrice>> dailyBySec,
        Dictionary<string, List<SecurityPerformanceIntradayPrice>> intradayBySec,
        long fallbackTradePrice)
    {
        dailyBySec.TryGetValue(secId, out var dailyList);
        intradayBySec.TryGetValue(secId, out var intradayList);
        latestMonthlyBySec.TryGetValue(secId, out var monthlyEntry);

        // Compute prev close & latest daily/intraday price if available
        string? latestDailyDate = dailyList is { Count: > 0 } ? dailyList[^1].Date : null;
        long? latestDailyPrice = dailyList is { Count: > 0 } ? dailyList[^1].Price : null;

        string? latestIntradayDate = null;
        long? latestIntradayPrice = null;
        if (intradayList is { Count: > 0 })
        {
            var lastIntra = intradayList[^1];
            latestIntradayPrice = lastIntra.Price;
            latestIntradayDate = DateTimeOffset.FromUnixTimeSeconds(lastIntra.Timestamp).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        // Choose freshest high-resolution price (intraday if >= latest daily date, else latest daily)
        if (latestIntradayPrice.HasValue && latestIntradayDate is not null &&
            (latestDailyDate is null || string.CompareOrdinal(latestIntradayDate, latestDailyDate) >= 0))
        {
            // Previous close is the last daily close strictly before latestIntradayDate
            long? prevClose = dailyList?
                .LastOrDefault(d => string.CompareOrdinal(d.Date, latestIntradayDate) < 0)?.Price;

            if (!prevClose.HasValue && intradayList is { Count: >= 2 })
            {
                // Fallback: first point of the same day
                var firstToday = intradayList.FirstOrDefault(p =>
                    DateTimeOffset.FromUnixTimeSeconds(p.Timestamp).UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) == latestIntradayDate);
                prevClose = firstToday?.Price;
            }

            // Check if monthly cache is strictly newer (e.g. user fetched monthly but hasn't refreshed daily in months)
            if (monthlyEntry is not null && string.CompareOrdinal(monthlyEntry.YearMonth, latestIntradayDate[..7]) > 0)
            {
                return (monthlyEntry.Price, HoldingPriceSource.Monthly, PortfolioCheckpoints.GetMonthEndIso(monthlyEntry.YearMonth), null);
            }

            return (latestIntradayPrice.Value, HoldingPriceSource.Daily, latestIntradayDate, prevClose);
        }

        if (latestDailyPrice.HasValue && latestDailyDate is not null)
        {
            if (monthlyEntry is not null && string.CompareOrdinal(monthlyEntry.YearMonth, latestDailyDate[..7]) > 0)
            {
                return (monthlyEntry.Price, HoldingPriceSource.Monthly, PortfolioCheckpoints.GetMonthEndIso(monthlyEntry.YearMonth), null);
            }

            long? prevClose = dailyList!.Count >= 2 ? dailyList[^2].Price : null;
            return (latestDailyPrice.Value, HoldingPriceSource.Daily, latestDailyDate, prevClose);
        }

        if (monthlyEntry is not null)
        {
            return (monthlyEntry.Price, HoldingPriceSource.Monthly, PortfolioCheckpoints.GetMonthEndIso(monthlyEntry.YearMonth), null);
        }

        return (fallbackTradePrice, HoldingPriceSource.TradeFallback, null, null);
    }

    public static double? ComputePortfolioXirr(
        IReadOnlyList<SecurityTransaction> sortedTxns,
        long currentPortfolioValueCents,
        DateOnly valuationDate)
    {
        var flows = new List<(DateOnly Date, double Amount)>(sortedTxns.Count + 1);
        foreach (var t in sortedTxns)
        {
            if (!DateOnly.TryParseExact(t.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                continue;

            double amount = t.Type == SecurityTransactionType.Buy
                ? -SecuritiesMath.TxnCostCents(t) / 100.0
                : SecuritiesMath.TxnProceedsCents(t) / 100.0;

            if (Math.Abs(amount) > 1e-9)
                flows.Add((dt, amount));
        }

        if (flows.Count == 0) return null;

        DateOnly endDate = valuationDate;
        DateOnly lastTradeDate = flows.Max(f => f.Date);
        if (endDate < lastTradeDate) endDate = lastTradeDate;

        if (currentPortfolioValueCents > 0)
        {
            flows.Add((endDate, currentPortfolioValueCents / 100.0));
        }

        return ComputeXirr(flows);
    }

    public static double? ComputeXirr(IReadOnlyList<(DateOnly Date, double Amount)> cashFlows)
    {
        if (cashFlows.Count < 2) return null;

        bool hasNeg = false;
        bool hasPos = false;
        DateOnly minDate = cashFlows[0].Date;
        DateOnly maxDate = cashFlows[0].Date;

        foreach (var (d, amt) in cashFlows)
        {
            if (amt < 0) hasNeg = true;
            if (amt > 0) hasPos = true;
            if (d < minDate) minDate = d;
            if (d > maxDate) maxDate = d;
        }

        if (!hasNeg || !hasPos) return null;

        double spanDays = maxDate.DayNumber - minDate.DayNumber;
        if (spanDays < MinXirrDays) return null;

        var items = cashFlows
            .Select(f => (Years: (f.Date.DayNumber - minDate.DayNumber) / 365.0, f.Amount))
            .ToArray();

        double Npv(double rate)
        {
            double baseVal = 1.0 + rate;
            if (baseVal <= 0) return double.NaN;
            double sum = 0.0;
            foreach (var (years, amt) in items)
            {
                sum += amt / Math.Pow(baseVal, years);
            }
            return sum;
        }

        double NpvDerivative(double rate)
        {
            double baseVal = 1.0 + rate;
            if (baseVal <= 0) return double.NaN;
            double sum = 0.0;
            foreach (var (years, amt) in items)
            {
                if (years == 0) continue;
                sum += -years * amt / Math.Pow(baseVal, years + 1.0);
            }
            return sum;
        }

        // Try Newton-Raphson from a few sensible initial guesses
        double[] guesses = [0.08, 0.0, 0.20, -0.20];
        foreach (var start in guesses)
        {
            double r = start;
            for (int iter = 0; iter < 60; iter++)
            {
                double f = Npv(r);
                if (double.IsNaN(f) || double.IsInfinity(f)) break;
                if (Math.Abs(f) < 1e-7) return r;

                double df = NpvDerivative(r);
                if (double.IsNaN(df) || double.IsInfinity(df) || Math.Abs(df) < 1e-12) break;

                double next = r - f / df;
                if (next <= -0.9999 || next > 100.0) break;

                if (Math.Abs(next - r) < 1e-9 && Math.Abs(Npv(next)) < 1e-5)
                    return next;

                r = next;
            }
        }

        // Fallback: bracketed bisection over [-0.999, 10.0]
        double[] grid = [-0.999, -0.95, -0.8, -0.5, -0.2, 0.0, 0.1, 0.25, 0.5, 1.0, 2.0, 5.0, 10.0];
        for (int i = 0; i < grid.Length - 1; i++)
        {
            double lo = grid[i];
            double hi = grid[i + 1];
            double fLo = Npv(lo);
            double fHi = Npv(hi);
            if (double.IsNaN(fLo) || double.IsNaN(fHi)) continue;
            if (Math.Abs(fLo) < 1e-7) return lo;
            if (Math.Abs(fHi) < 1e-7) return hi;

            if ((fLo > 0 && fHi < 0) || (fLo < 0 && fHi > 0))
            {
                for (int iter = 0; iter < 100; iter++)
                {
                    double mid = 0.5 * (lo + hi);
                    double fMid = Npv(mid);
                    if (Math.Abs(fMid) < 1e-7 || hi - lo < 1e-9) return mid;
                    if ((fLo > 0 && fMid > 0) || (fLo < 0 && fMid < 0))
                    {
                        lo = mid;
                        fLo = fMid;
                    }
                    else
                    {
                        hi = mid;
                    }
                }
                return 0.5 * (lo + hi);
            }
        }

        return null;
    }
}
