using Tally.Core.Domain;
using Tally.Core.Models;

namespace Tally.Tests;

public sealed class PivotTableTests
{
    [Fact]
    public void ComputeCategoryPivot_GroupsByCategoryAndPeriod_RespectsRefundsAndExclusions()
    {
        var cats = new List<Category>
        {
            new() { Id = "c_inc", Name = "Salary", Type = CategoryType.Income, SortOrder = 0 },
            new() { Id = "c_groc", Name = "Groceries", Type = CategoryType.Cyclical, SortOrder = 1 },
            new() { Id = "c_excl", Name = "Reimbursable", Type = CategoryType.Irregular, SortOrder = 2, ExcludeFromReports = true }
        };

        var txns = new List<Transaction>
        {
            new() { Id = "1", Date = "2025-01-10", Amount = 500_000, Description = "Payroll", AccountId = "a1", CategoryId = "c_inc" },
            new() { Id = "2", Date = "2025-01-12", Amount = -20_000, Description = "Supermarket", AccountId = "a1", CategoryId = "c_groc" },
            new() { Id = "3", Date = "2025-01-15", Amount = 5_000, Description = "Grocery Refund", AccountId = "a1", CategoryId = "c_groc" },
            new() { Id = "4", Date = "2026-02-05", Amount = -30_000, Description = "Supermarket", AccountId = "a1", CategoryId = "c_groc" },
            new() { Id = "5", Date = "2026-02-06", Amount = -100_000, Description = "Reimbursable", AccountId = "a1", CategoryId = "c_excl" },
            new() { Id = "6", Date = "2026-02-07", Amount = -50_000, Description = "Transfer", AccountId = "a1", TransferAccountId = "a2" }
        };

        var yearly = PivotTableCalculator.ComputeCategoryPivot(txns, cats, byMonth: false);

        Assert.Equal(["2026", "2025"], yearly.Periods);
        Assert.Equal(2, yearly.Rows.Count); // Excluded category omitted

        var groc = yearly.Rows.Single(r => r.CategoryId == "c_groc");
        Assert.Equal(-15_000L, groc.PeriodAmountsCents["2025"]); // -200 + 50 refund = -150
        Assert.Equal(-30_000L, groc.PeriodAmountsCents["2026"]);
        Assert.Equal(-45_000L, groc.TotalCents);
        Assert.Equal(2, yearly.ActiveMonthCount);
        Assert.Equal(-22_500.0, groc.MonthlyAverageCents, precision: 2);

        var filtered = PivotTableCalculator.ComputeCategoryPivot(txns, cats, byMonth: true, filterType: CategoryType.Cyclical);
        Assert.Single(filtered.Rows);
        Assert.Equal(["2026-02", "2025-01"], filtered.Periods);
    }
}
