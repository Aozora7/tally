using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record TwrPoint(string YearMonth, double Twr);

public sealed record PortfolioPerformanceResult(
    long NetInvestedCents,
    long CurrentValueCents,
    long TotalGainLossCents,
    double? TotalGainLossPct,
    double? AnnualizedTwr,
    double MaxDrawdown,
    IReadOnlyList<TwrPoint> TwrOverTime,
    IReadOnlyList<PortfolioCheckpoint> Checkpoints,
    PortfolioCheckpoint? LatestCheckpoint);

public static class PortfolioPerformance
{
    public static PortfolioPerformanceResult Compute(
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPriceCacheEntry> priceCache,
        DateOnly? today = null)
    {
        var txns = securityTransactions.ToList();
        var checkpoints = PortfolioCheckpoints.ComputeMonthlyCheckpoints(securities, txns, priceCache, today);

        if (checkpoints.Count == 0)
        {
            return new PortfolioPerformanceResult(0, 0, 0, null, null, 0.0, [], [], null);
        }

        long totalInvestedCents = 0;
        var cashFlowByMonth = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var t in txns)
        {
            long cf = t.Type == SecurityTransactionType.Buy
                ? SecuritiesMath.TxnCostCents(t)
                : -SecuritiesMath.TxnProceedsCents(t);
            totalInvestedCents += cf;

            if (t.Date.Length >= 7)
            {
                var ym = t.Date[..7];
                cashFlowByMonth[ym] = cashFlowByMonth.TryGetValue(ym, out var prev) ? prev + cf : cf;
            }
        }

        var latest = checkpoints[^1];
        long gainLossCents = latest.TotalValueCents - totalInvestedCents;
        double? gainLossPct = totalInvestedCents != 0
            ? (double)gainLossCents / totalInvestedCents
            : null;

        // Modified Dietz monthly TWR chaining
        var twrPoints = new List<TwrPoint>(checkpoints.Count)
        {
            new TwrPoint(checkpoints[0].YearMonth, 0.0)
        };

        double cumulative = 1.0;
        for (int i = 1; i < checkpoints.Count; i++)
        {
            var prev = checkpoints[i - 1];
            var curr = checkpoints[i];
            long cf = cashFlowByMonth.TryGetValue(curr.YearMonth, out var monthCf) ? monthCf : 0L;

            double denom = prev.TotalValueCents + 0.5 * cf;
            if (denom > 0)
            {
                double monthReturn = (curr.TotalValueCents - prev.TotalValueCents - cf) / denom;
                cumulative *= (1.0 + monthReturn);
            }

            twrPoints.Add(new TwrPoint(curr.YearMonth, cumulative - 1.0));
        }

        int numMonths = checkpoints.Count - 1;
        double? annualizedTwr = numMonths >= 1 && cumulative > 0
            ? Math.Pow(cumulative, 12.0 / numMonths) - 1.0
            : null;

        // Max drawdown on TWR index (1 + twr)
        double peak = 1.0;
        double maxDrawdown = 0.0;
        foreach (var pt in twrPoints)
        {
            double idx = 1.0 + pt.Twr;
            if (idx > peak) peak = idx;
            if (peak > 0)
            {
                double dd = (idx - peak) / peak;
                if (dd < maxDrawdown) maxDrawdown = dd;
            }
        }

        return new PortfolioPerformanceResult(
            totalInvestedCents,
            latest.TotalValueCents,
            gainLossCents,
            gainLossPct,
            annualizedTwr,
            maxDrawdown,
            twrPoints,
            checkpoints,
            latest);
    }
}
