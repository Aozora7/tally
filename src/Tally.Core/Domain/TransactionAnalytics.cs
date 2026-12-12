using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record AccountBalance(Account Account, long BalanceCents);

public sealed record TransactionSummary(
    long TotalIncomeCents,
    long TotalExpensesCents,
    long NetCents,
    int TransactionCount);

public sealed record CategoryYearSpending(string Year, long SpendingCents);

public sealed record CategorySpendingSummary(
    string CategoryId,
    string CategoryName,
    long TotalSpendingCents,
    IReadOnlyList<CategoryYearSpending> YearlyBreakdown);

public static class TransactionAnalytics
{
    public static List<AccountBalance> ComputeAccountBalances(
        IEnumerable<Transaction> transactions,
        IEnumerable<Account> accounts)
    {
        var balances = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var t in transactions)
        {
            balances[t.AccountId] = balances.TryGetValue(t.AccountId, out var cur) ? cur + t.Amount : t.Amount;
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId))
            {
                balances[t.TransferAccountId] = balances.TryGetValue(t.TransferAccountId, out var target)
                    ? target - t.Amount
                    : -t.Amount;
            }
        }

        return accounts
            .Select(a => new AccountBalance(a, balances.TryGetValue(a.Id, out var bal) ? bal : 0L))
            .ToList();
    }

    public static TransactionSummary ComputeTransactionSummary(
        IEnumerable<Transaction> transactions,
        IEnumerable<Category> categories,
        string? startDate = null,
        string? endDate = null)
    {
        var catMap = categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        long totalIncome = 0;
        long totalExpenses = 0;
        int count = 0;

        foreach (var t in transactions)
        {
            if (startDate is not null && string.CompareOrdinal(t.Date, startDate) < 0) continue;
            if (endDate is not null && string.CompareOrdinal(t.Date, endDate) > 0) continue;

            Category? cat = null;
            if (!string.IsNullOrWhiteSpace(t.CategoryId))
            {
                catMap.TryGetValue(t.CategoryId, out cat);
            }

            if (cat?.ExcludeFromReports == true) continue;

            count++;

            // Skip transfers from monetary sums
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId)) continue;

            if (cat?.Type == CategoryType.Income)
            {
                totalIncome += t.Amount;
            }
            else
            {
                totalExpenses += t.Amount;
            }
        }

        return new TransactionSummary(totalIncome, totalExpenses, totalIncome + totalExpenses, count);
    }

    public static List<CategorySpendingSummary> ComputeYearlyCategorySpending(
        IEnumerable<Transaction> transactions,
        IEnumerable<Category> categories,
        string? startDate = null,
        string? endDate = null)
    {
        var catMap = categories.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var byCatYear = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);

        foreach (var t in transactions)
        {
            if (startDate is not null && string.CompareOrdinal(t.Date, startDate) < 0) continue;
            if (endDate is not null && string.CompareOrdinal(t.Date, endDate) > 0) continue;

            // Exclude transfers and uncategorized
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId)) continue;
            if (string.IsNullOrWhiteSpace(t.CategoryId)) continue;
            if (!catMap.TryGetValue(t.CategoryId, out var cat)) continue;

            // Exclude report-excluded and Income categories
            if (cat.ExcludeFromReports || cat.Type == CategoryType.Income) continue;

            if (t.Date.Length < 4) continue;
            var year = t.Date[..4];

            if (!byCatYear.TryGetValue(cat.Id, out var yearMap))
            {
                yearMap = new Dictionary<string, long>(StringComparer.Ordinal);
                byCatYear[cat.Id] = yearMap;
            }

            // Negate without Math.Abs: expenses (-amount) become positive spending, refunds (+amount) reduce spending
            var spending = -t.Amount;
            yearMap[year] = yearMap.TryGetValue(year, out var prev) ? prev + spending : spending;
        }

        var result = new List<CategorySpendingSummary>(byCatYear.Count);
        foreach (var (catId, yearMap) in byCatYear)
        {
            var cat = catMap[catId];
            var yearly = yearMap
                .OrderBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new CategoryYearSpending(kv.Key, kv.Value))
                .ToList();
            var total = yearly.Sum(y => y.SpendingCents);
            result.Add(new CategorySpendingSummary(catId, cat.Name, total, yearly));
        }

        return result.OrderByDescending(c => c.TotalSpendingCents).ToList();
    }
}
