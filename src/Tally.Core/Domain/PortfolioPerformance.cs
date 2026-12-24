using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record TwrPoint(string YearMonth, double Twr);

public sealed record YearlyPortfolioSummaryRow(
    int Year,
    long StartingValueCents,
    long EndingValueCents,
    long NetChangeCents,
    long ContributionsCents,
    long GainCents);

public sealed record PortfolioPerformanceResult(
    long NetInvestedCents,
    long CurrentValueCents,
    long TotalGainLossCents,
    double? TotalGainLossPct,
    double? AnnualizedTwr,
    double MaxDrawdown,
    IReadOnlyList<TwrPoint> TwrOverTime,
    IReadOnlyList<PortfolioCheckpoint> Checkpoints,
    PortfolioCheckpoint? LatestCheckpoint,
    IReadOnlyList<YearlyPortfolioSummaryRow> YearlySummary);

public static class PortfolioPerformance
{
    public static PortfolioPerformanceResult Compute(
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPriceCacheEntry> priceCache,
        DateOnly? today = null)
    {
        var txns = securityTransactions.ToList();
        var prices = priceCache as IReadOnlyList<SecurityPriceCacheEntry> ?? priceCache.ToList();
        var checkpoints = PortfolioCheckpoints.ComputeMonthlyCheckpoints(securities, txns, prices, today);

        if (checkpoints.Count == 0)
        {
            return new PortfolioPerformanceResult(0, 0, 0, null, null, 0.0, [], [], null, []);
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

        var sortedTxns = txns.OrderBy(t => t.Date, StringComparer.Ordinal).ToList();
        var range = PortfolioCheckpoints.ResolveMonthRange(sortedTxns, prices, today);
        var yearlySummary = range is { } r
            ? ComputeYearlySummary(sortedTxns, checkpoints, r.FirstYearMonth, r.LastIncludedMonth)
            : [];

        return new PortfolioPerformanceResult(
            totalInvestedCents,
            latest.TotalValueCents,
            gainLossCents,
            gainLossPct,
            annualizedTwr,
            maxDrawdown,
            twrPoints,
            checkpoints,
            latest,
            yearlySummary);
    }

    private static List<YearlyPortfolioSummaryRow> ComputeYearlySummary(
        IReadOnlyList<SecurityTransaction> sortedTxns,
        IReadOnlyList<PortfolioCheckpoint> checkpoints,
        string firstYearMonth,
        string lastIncludedMonth)
    {
        var checkpointByYm = checkpoints.ToDictionary(c => c.YearMonth, StringComparer.Ordinal);
        int firstYear = int.Parse(firstYearMonth[..4]);
        int lastYear = int.Parse(lastIncludedMonth[..4]);

        var rows = new List<YearlyPortfolioSummaryRow>(lastYear - firstYear + 1);
        long prevEndValue = 0;
        long prevEndCostBasis = 0;
        long cumulativeCostBasis = 0;
        int txnIdx = 0;

        for (int year = firstYear; year <= lastYear; year++)
        {
            string yearEndYm = year == lastYear ? lastIncludedMonth : $"{year:D4}-12";
            string yearEndIso = PortfolioCheckpoints.GetMonthEndIso(yearEndYm);

            while (txnIdx < sortedTxns.Count && string.CompareOrdinal(sortedTxns[txnIdx].Date, yearEndIso) <= 0)
            {
                var t = sortedTxns[txnIdx++];
                cumulativeCostBasis += t.Type == SecurityTransactionType.Buy
                    ? SecuritiesMath.TxnCostCents(t)
                    : -SecuritiesMath.TxnProceedsCents(t);
            }

            long endValue;
            long endCostBasis;
            if (checkpointByYm.TryGetValue(yearEndYm, out var cp))
            {
                endValue = cp.TotalValueCents;
                endCostBasis = cp.CostBasisCents;
            }
            else
            {
                endValue = 0;
                endCostBasis = cumulativeCostBasis;
            }

            long startingValue = prevEndValue;
            long netChange = endValue - startingValue;
            long contributions = endCostBasis - prevEndCostBasis;
            long gain = netChange - contributions;

            rows.Add(new YearlyPortfolioSummaryRow(
                year,
                startingValue,
                endValue,
                netChange,
                contributions,
                gain));

            prevEndValue = endValue;
            prevEndCostBasis = endCostBasis;
        }

        return rows;
    }
}
