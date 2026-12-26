using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record YearlyPivotRow(
    string Year,
    long IncomeCents,
    long FixedCents,
    long CyclicalCents,
    long IrregularCents,
    long TotalCents,
    long TotalIncomePositiveCents,
    long TotalExpensesAbsCents,
    int ActiveMonths,
    double MonthlyAvgExpensesCents,
    double SavingsRatePercent);

public sealed record MonthlyPivotRow(
    string YearMonth,
    long IncomeCents,
    long FixedCents,
    long CyclicalCents,
    long IrregularCents,
    long TotalCents);

public sealed record CategoryPivotRow(
    string CategoryId,
    string CategoryName,
    CategoryType Type,
    int SortOrder,
    IReadOnlyDictionary<string, long> PeriodAmountsCents,
    long TotalCents,
    double MonthlyAverageCents);

public sealed record CategoryPivotResult(
    IReadOnlyList<string> Periods,
    IReadOnlyList<CategoryPivotRow> Rows,
    IReadOnlyDictionary<string, long> PeriodTotalsCents,
    long GrandTotalCents,
    int ActiveMonthCount);

public static class PivotTableCalculator
{
    public static List<YearlyPivotRow> ComputeYearlyPivotTable(
        IEnumerable<Transaction> transactions,
        IEnumerable<Category> categories)
    {
        var catMap = categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var buckets = new Dictionary<string, YearlyAccumulator>(StringComparer.Ordinal);

        foreach (var t in transactions)
        {
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId)) continue;

            Category? cat = null;
            if (!string.IsNullOrWhiteSpace(t.CategoryId))
                catMap.TryGetValue(t.CategoryId, out cat);

            if (cat?.ExcludeFromReports == true) continue;
            if (t.Date.Length < 7) continue;

            var year = t.Date[..4];
            var ym = t.Date[..7];

            if (!buckets.TryGetValue(year, out var acc))
            {
                acc = new YearlyAccumulator();
                buckets[year] = acc;
            }

            acc.Months.Add(ym);
            acc.NetTotal += t.Amount;

            if (cat is not null)
            {
                switch (cat.Type)
                {
                    case CategoryType.Income: acc.Income += t.Amount; break;
                    case CategoryType.Fixed: acc.Fixed += t.Amount; break;
                    case CategoryType.Cyclical: acc.Cyclical += t.Amount; break;
                    case CategoryType.Irregular: acc.Irregular += t.Amount; break;
                }
            }

            if (t.Amount >= 0)
                acc.TotalIncomePos += t.Amount;
            else
                acc.TotalExpensesAbs += -t.Amount;
        }

        return buckets
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv =>
            {
                var a = kv.Value;
                int months = a.Months.Count;
                double avgExp = months > 0 ? a.TotalExpensesAbs / (double)months : 0.0;
                double sr = a.TotalIncomePos > 0
                    ? ((a.TotalIncomePos - a.TotalExpensesAbs) / (double)a.TotalIncomePos) * 100.0
                    : 0.0;

                return new YearlyPivotRow(
                    kv.Key,
                    a.Income,
                    a.Fixed,
                    a.Cyclical,
                    a.Irregular,
                    a.NetTotal,
                    a.TotalIncomePos,
                    a.TotalExpensesAbs,
                    months,
                    avgExp,
                    sr);
            })
            .ToList();
    }

    public static List<MonthlyPivotRow> ComputeMonthlyPivotTable(
        IEnumerable<Transaction> transactions,
        IEnumerable<Category> categories)
    {
        var catMap = categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var buckets = new Dictionary<string, MonthlyAccumulator>(StringComparer.Ordinal);

        foreach (var t in transactions)
        {
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId)) continue;

            Category? cat = null;
            if (!string.IsNullOrWhiteSpace(t.CategoryId))
                catMap.TryGetValue(t.CategoryId, out cat);

            if (cat?.ExcludeFromReports == true) continue;
            if (t.Date.Length < 7) continue;

            var ym = t.Date[..7];
            if (!buckets.TryGetValue(ym, out var acc))
            {
                acc = new MonthlyAccumulator();
                buckets[ym] = acc;
            }

            acc.NetTotal += t.Amount;
            if (cat is not null)
            {
                switch (cat.Type)
                {
                    case CategoryType.Income: acc.Income += t.Amount; break;
                    case CategoryType.Fixed: acc.Fixed += t.Amount; break;
                    case CategoryType.Cyclical: acc.Cyclical += t.Amount; break;
                    case CategoryType.Irregular: acc.Irregular += t.Amount; break;
                }
            }
        }

        return buckets
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new MonthlyPivotRow(
                kv.Key,
                kv.Value.Income,
                kv.Value.Fixed,
                kv.Value.Cyclical,
                kv.Value.Irregular,
                kv.Value.NetTotal))
            .ToList();
    }

    public static CategoryPivotResult ComputeCategoryPivot(
        IEnumerable<Transaction> transactions,
        IEnumerable<Category> categories,
        bool byMonth = false,
        CategoryType? filterType = null)
    {
        var catMap = categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var periodsSet = new HashSet<string>(StringComparer.Ordinal);
        var activeMonths = new HashSet<string>(StringComparer.Ordinal);

        // categoryId -> period -> signed cents
        var perCat = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        var periodTotals = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var t in transactions)
        {
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId)) continue;
            if (string.IsNullOrWhiteSpace(t.CategoryId)) continue;
            if (!catMap.TryGetValue(t.CategoryId, out var cat)) continue;
            if (cat.ExcludeFromReports) continue;
            if (t.Date.Length < 7) continue;

            var ym = t.Date[..7];
            activeMonths.Add(ym);

            var period = byMonth ? ym : t.Date[..4];
            periodsSet.Add(period);

            if (filterType.HasValue && cat.Type != filterType.Value) continue;

            if (!perCat.TryGetValue(cat.Id, out var catPeriods))
            {
                catPeriods = new Dictionary<string, long>(StringComparer.Ordinal);
                perCat[cat.Id] = catPeriods;
            }

            catPeriods[period] = catPeriods.TryGetValue(period, out var cur) ? cur + t.Amount : t.Amount;
            periodTotals[period] = periodTotals.TryGetValue(period, out var pt) ? pt + t.Amount : t.Amount;
        }

        // Most recent periods first so current/recent years are immediately visible without horizontal scrolling
        var periods = periodsSet.OrderByDescending(p => p, StringComparer.Ordinal).ToList();
        int monthCount = activeMonths.Count;
        long grandTotal = 0;

        var rows = new List<CategoryPivotRow>(perCat.Count);
        foreach (var (catId, catPeriods) in perCat)
        {
            var cat = catMap[catId];
            long total = 0;
            foreach (var v in catPeriods.Values) total += v;
            grandTotal += total;

            double avgPerMonth = monthCount > 0 ? total / (double)monthCount : 0.0;
            rows.Add(new CategoryPivotRow(
                cat.Id,
                cat.Name,
                cat.Type,
                cat.SortOrder,
                catPeriods,
                total,
                avgPerMonth));
        }

        // Order by CategoryType (Income, Fixed, Cyclical, Irregular), then SortOrder
        rows.Sort((a, b) =>
        {
            int tc = a.Type.CompareTo(b.Type);
            if (tc != 0) return tc;
            int sc = a.SortOrder.CompareTo(b.SortOrder);
            return sc != 0 ? sc : string.Compare(a.CategoryName, b.CategoryName, StringComparison.OrdinalIgnoreCase);
        });

        return new CategoryPivotResult(periods, rows, periodTotals, grandTotal, monthCount);
    }

    private sealed class YearlyAccumulator
    {
        public long Income;
        public long Fixed;
        public long Cyclical;
        public long Irregular;
        public long NetTotal;
        public long TotalIncomePos;
        public long TotalExpensesAbs;
        public HashSet<string> Months { get; } = new(StringComparer.Ordinal);
    }

    private sealed class MonthlyAccumulator
    {
        public long Income;
        public long Fixed;
        public long Cyclical;
        public long Irregular;
        public long NetTotal;
    }
}
