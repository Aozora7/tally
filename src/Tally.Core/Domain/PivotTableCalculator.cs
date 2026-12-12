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
