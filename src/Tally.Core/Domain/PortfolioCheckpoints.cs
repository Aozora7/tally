using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record CheckpointHolding(
    string SecurityId,
    string Ticker,
    string? Label,
    long Units,
    long Price,
    long ValueCents);

public sealed record PortfolioCheckpoint(
    string YearMonth,
    long TotalValueCents,
    long CostBasisCents,
    long GainLossCents,
    IReadOnlyList<CheckpointHolding> Holdings);

public static class PortfolioCheckpoints
{
    public static List<PortfolioCheckpoint> ComputeMonthlyCheckpoints(
        IEnumerable<Security> securities,
        IEnumerable<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPriceCacheEntry> priceCache,
        DateOnly? today = null)
    {
        var sortedTxns = securityTransactions
            .OrderBy(t => t.Date, StringComparer.Ordinal)
            .ToList();

        if (sortedTxns.Count == 0) return [];

        var prices = priceCache as IReadOnlyList<SecurityPriceCacheEntry> ?? priceCache.ToList();
        var range = ResolveMonthRange(sortedTxns, prices, today);
        if (range is null) return [];

        var secMap = securities.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var priceMap = new Dictionary<string, SecurityPriceCacheEntry>(StringComparer.Ordinal);
        foreach (var entry in prices)
        {
            priceMap[$"{entry.SecurityId}_{entry.YearMonth}"] = entry;
        }

        var (firstYearMonth, lastIncludedMonth) = range.Value;

        var months = GenerateMonthSequence(firstYearMonth, lastIncludedMonth);
        var checkpoints = new List<PortfolioCheckpoint>(months.Count);

        var unitsBySec = new Dictionary<string, long>(StringComparer.Ordinal);
        var lastTradePriceBySec = new Dictionary<string, long>(StringComparer.Ordinal);
        long cumulativeCostBasis = 0;
        int txnIdx = 0;

        foreach (var ym in months)
        {
            var monthEnd = GetMonthEndIso(ym);

            while (txnIdx < sortedTxns.Count && string.CompareOrdinal(sortedTxns[txnIdx].Date, monthEnd) <= 0)
            {
                var t = sortedTxns[txnIdx++];
                var deltaUnits = t.Type == SecurityTransactionType.Buy ? t.Units : -t.Units;
                unitsBySec[t.SecurityId] = unitsBySec.TryGetValue(t.SecurityId, out var prevU) ? prevU + deltaUnits : deltaUnits;
                lastTradePriceBySec[t.SecurityId] = t.PricePerUnit;

                cumulativeCostBasis += t.Type == SecurityTransactionType.Buy
                    ? SecuritiesMath.TxnCostCents(t)
                    : -SecuritiesMath.TxnProceedsCents(t);
            }

            var holdings = new List<CheckpointHolding>();
            long totalValue = 0;

            foreach (var (secId, units) in unitsBySec)
            {
                if (units <= 0) continue;
                if (!secMap.TryGetValue(secId, out var sec)) continue;

                long price = 0;
                if (priceMap.TryGetValue($"{secId}_{ym}", out var cached))
                {
                    price = cached.Price;
                }
                else if (lastTradePriceBySec.TryGetValue(secId, out var fallbackPrice))
                {
                    price = fallbackPrice;
                }

                long valueCents = SecuritiesMath.HoldingValueCents(units, price);
                totalValue += valueCents;
                holdings.Add(new CheckpointHolding(secId, sec.Ticker, sec.Label, units, price, valueCents));
            }

            if (holdings.Count > 0)
            {
                holdings.Sort((a, b) => string.Compare(a.Ticker, b.Ticker, StringComparison.OrdinalIgnoreCase));
                checkpoints.Add(new PortfolioCheckpoint(
                    ym,
                    totalValue,
                    cumulativeCostBasis,
                    totalValue - cumulativeCostBasis,
                    holdings));
            }
        }

        return checkpoints;
    }

    public static (string FirstYearMonth, string LastIncludedMonth)? ResolveMonthRange(
        IReadOnlyList<SecurityTransaction> sortedTxns,
        IEnumerable<SecurityPriceCacheEntry> priceCache,
        DateOnly? today = null)
    {
        if (sortedTxns.Count == 0) return null;

        var now = today ?? DateOnly.FromDateTime(DateTime.Now);
        var currentYearMonth = $"{now.Year:D4}-{now.Month:D2}";
        bool includeCurrentMonth = priceCache.Any(entry => entry.YearMonth == currentYearMonth);

        var firstYearMonth = sortedTxns[0].Date[..7];
        var lastIncludedMonth = includeCurrentMonth
            ? currentYearMonth
            : PreviousMonth(currentYearMonth);

        if (string.CompareOrdinal(firstYearMonth, lastIncludedMonth) > 0)
        {
            // All trades happened in current month and no current month price cached yet -> include current month so holdings still appear
            lastIncludedMonth = firstYearMonth;
        }

        return (firstYearMonth, lastIncludedMonth);
    }

    public static string PreviousMonth(string yearMonth)
    {
        int year = int.Parse(yearMonth[..4]);
        int month = int.Parse(yearMonth.Substring(5, 2));
        month--;
        if (month == 0)
        {
            month = 12;
            year--;
        }
        return $"{year:D4}-{month:D2}";
    }

    public static List<string> GenerateMonthSequence(string startYm, string endYm)
    {
        var result = new List<string>();
        int y = int.Parse(startYm[..4]);
        int m = int.Parse(startYm.Substring(5, 2));
        int endY = int.Parse(endYm[..4]);
        int endM = int.Parse(endYm.Substring(5, 2));

        while (y < endY || (y == endY && m <= endM))
        {
            result.Add($"{y:D4}-{m:D2}");
            m++;
            if (m > 12)
            {
                m = 1;
                y++;
            }
        }

        return result;
    }

    public static string GetMonthEndIso(string yearMonth)
    {
        int y = int.Parse(yearMonth[..4]);
        int m = int.Parse(yearMonth.Substring(5, 2));
        int days = DateTime.DaysInMonth(y, m);
        return $"{y:D4}-{m:D2}-{days:D2}";
    }
}
