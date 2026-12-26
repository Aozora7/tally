using Tally.Core.Domain;
using Tally.Core.Models;

namespace Tally.Tests;

public sealed class DataAuditTests
{
    [Fact]
    public void DataAuditEngine_DetectsAllIntegrityIssues_AndIgnoresIntentionalSplitSiblings()
    {
        var acc = new Account { Id = "a1", Name = "Checking", IsDefault = true };
        var cat = new Category { Id = "c1", Name = "Groceries", Type = CategoryType.Cyclical };
        var sec = new Security { Id = "s1", Ticker = "VWCE.DE" };

        var splitGroup = "grp-1";
        var txns = new List<Transaction>
        {
            new() { Id = "t1", Date = "2026-01-01", Amount = -1000, Description = "Mystery Charge", AccountId = "a1" },
            new() { Id = "t2", Date = "2026-01-02", Amount = -2000, Description = "Deleted Cat Txn", AccountId = "a1", CategoryId = "deleted-cat" },
            new() { Id = "t3", Date = "2026-01-05", Amount = -3500, Description = "Coffee Shop", AccountId = "a1", CategoryId = "c1" },
            new() { Id = "t4", Date = "2026-01-05", Amount = -3500, Description = "Coffee Shop", AccountId = "a1", CategoryId = "c1" },
            new() { Id = "t5", Date = "2026-01-06", Amount = -5000, Description = "Target Split", AccountId = "a1", CategoryId = "c1", GroupId = splitGroup },
            new() { Id = "t6", Date = "2026-01-06", Amount = -5000, Description = "Target Split", AccountId = "a1", CategoryId = "c1", GroupId = splitGroup },
            new() { Id = "t7", Date = "2026-01-07", Amount = -4000, Description = "Self Move", AccountId = "a1", TransferAccountId = "a1" },
            new() { Id = "t8", Date = "2026-01-08", Amount = -1200, Description = "Lonely Split", AccountId = "a1", CategoryId = "c1", GroupId = "orphan-grp" }
        };

        var rules = new List<Rule>
        {
            new() { Id = "r1", Name = "Rule Orphan", SortOrder = 0, MatchPattern = "coffee", ActionCategoryId = "missing-cat" }
        };

        var trades = new List<SecurityTransaction>
        {
            new() { Id = "st1", Date = "2026-01-01", Type = SecurityTransactionType.Buy, SecurityId = "s1", Units = 5_0000, PricePerUnit = 100_0000, Fees = 0 },
            new() { Id = "st2", Date = "2026-01-05", Type = SecurityTransactionType.Sell, SecurityId = "s1", Units = 10_0000, PricePerUnit = 110_0000, Fees = 0 }
        };

        var report = DataAuditEngine.Run(
            txns,
            [],
            [cat],
            [acc],
            rules,
            [sec],
            trades,
            [],
            [],
            today: new DateOnly(2026, 2, 1));

        Assert.Contains(report.Issues, i => i.Category == AuditCategory.UncategorizedTransactions && i.EntityId == "t1");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.OrphanedReferences && i.EntityId == "t2");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.OrphanedReferences && i.EntityId == "r1");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.DuplicateTransactions && i.EntityId == "t4");
        Assert.DoesNotContain(report.Issues, i => i.Category == AuditCategory.DuplicateTransactions && (i.EntityId == "t5" || i.EntityId == "t6"));
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.SplitAndTransferIntegrity && i.EntityId == "t7");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.SplitAndTransferIntegrity && i.EntityId == "t8");
        Assert.Contains(report.Issues, i => i.Category == AuditCategory.OversoldSecurities && i.EntityId == "s1");
    }
}
