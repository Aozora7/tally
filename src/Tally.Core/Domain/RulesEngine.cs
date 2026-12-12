using System.Text.RegularExpressions;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public enum RuleChangeField
{
    Delete,
    CategoryId,
    TransferAccountId,
    ClearCategory,
    ClearTransfer
}

public sealed record RuleFieldChange(
    RuleChangeField Field,
    string? OldValue,
    string? NewValue);

public sealed record RulePreviewItem(
    string TransactionId,
    string Date,
    string Description,
    long Amount,
    Rule MatchedRule,
    IReadOnlyList<RuleFieldChange> Changes);

public sealed record RulePreviewResult(
    IReadOnlyList<RulePreviewItem> Items,
    int UpdateCount,
    int DeleteCount);

public sealed record TriageRuleApplyResult(
    IReadOnlyList<string> TriageIdsToDelete,
    IReadOnlyList<Transaction> TransactionsToAdd,
    int SkippedDuplicates);

public sealed record TransactionRuleApplyResult(
    IReadOnlyList<string> TransactionIdsToDelete,
    IReadOnlyList<Transaction> TransactionsToUpdate);

public static class RulesEngine
{
    public static string? ValidateRule(Rule rule)
    {
        if (string.IsNullOrWhiteSpace(rule.Name))
            return "Rule name is required.";

        bool hasCondition =
            !string.IsNullOrWhiteSpace(rule.MatchPattern) ||
            rule.MatchMinAmount.HasValue ||
            rule.MatchMaxAmount.HasValue ||
            !string.IsNullOrWhiteSpace(rule.MatchMinDate) ||
            !string.IsNullOrWhiteSpace(rule.MatchMaxDate);

        if (!hasCondition)
            return "At least one match condition must be specified.";

        if (!string.IsNullOrWhiteSpace(rule.MatchPattern))
        {
            try
            {
                _ = new Regex(rule.MatchPattern, RegexOptions.IgnoreCase);
            }
            catch (ArgumentException ex)
            {
                return $"Invalid regex pattern: {ex.Message}";
            }
        }

        if (rule.MatchMinAmount.HasValue && rule.MatchMaxAmount.HasValue &&
            rule.MatchMinAmount.Value > rule.MatchMaxAmount.Value)
        {
            return "Minimum amount must be less than or equal to maximum amount.";
        }

        if (!string.IsNullOrWhiteSpace(rule.MatchMinDate) &&
            !string.IsNullOrWhiteSpace(rule.MatchMaxDate) &&
            string.CompareOrdinal(rule.MatchMinDate, rule.MatchMaxDate) > 0)
        {
            return "Minimum date must be on or before maximum date.";
        }

        int actions = 0;
        if (!string.IsNullOrWhiteSpace(rule.ActionCategoryId)) actions++;
        if (!string.IsNullOrWhiteSpace(rule.ActionTransferAccountId)) actions++;
        if (rule.ActionDelete == true) actions++;

        if (actions != 1)
            return "Exactly one action must be selected (Category, Transfer, or Delete).";

        return null;
    }

    public static bool MatchesRule(Rule rule, string date, long amount, string description)
    {
        bool hasCondition = false;

        if (!string.IsNullOrWhiteSpace(rule.MatchPattern))
        {
            hasCondition = true;
            try
            {
                if (!Regex.IsMatch(description, rule.MatchPattern, RegexOptions.IgnoreCase))
                    return false;
            }
            catch
            {
                return false;
            }
        }

        if (rule.MatchMinAmount.HasValue)
        {
            hasCondition = true;
            if (amount < rule.MatchMinAmount.Value) return false;
        }

        if (rule.MatchMaxAmount.HasValue)
        {
            hasCondition = true;
            if (amount > rule.MatchMaxAmount.Value) return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.MatchMinDate))
        {
            hasCondition = true;
            if (string.CompareOrdinal(date, rule.MatchMinDate) < 0) return false;
        }

        if (!string.IsNullOrWhiteSpace(rule.MatchMaxDate))
        {
            hasCondition = true;
            if (string.CompareOrdinal(date, rule.MatchMaxDate) > 0) return false;
        }

        return hasCondition;
    }

    public static RulePreviewResult PreviewForTriage(
        IEnumerable<Rule> selectedRules,
        IEnumerable<TriageTransaction> triageItems)
    {
        var orderedRules = selectedRules.OrderBy(r => r.SortOrder).ToList();
        var items = new List<RulePreviewItem>();
        int updates = 0;
        int deletes = 0;

        foreach (var t in triageItems)
        {
            foreach (var rule in orderedRules)
            {
                if (!MatchesRule(rule, t.Date, t.Amount, t.Description)) continue;

                var changes = BuildChanges(rule, existingCategoryId: null, existingTransferAccountId: null);
                if (changes.Count == 0) break;

                if (rule.ActionDelete == true) deletes++;
                else updates++;

                items.Add(new RulePreviewItem(t.Id, t.Date, t.Description, t.Amount, rule, changes));
                break; // First match wins
            }
        }

        return new RulePreviewResult(items, updates, deletes);
    }

    public static RulePreviewResult PreviewForTransactions(
        IEnumerable<Rule> selectedRules,
        IEnumerable<Transaction> transactions)
    {
        var orderedRules = selectedRules.OrderBy(r => r.SortOrder).ToList();
        var items = new List<RulePreviewItem>();
        int updates = 0;
        int deletes = 0;

        foreach (var t in transactions)
        {
            foreach (var rule in orderedRules)
            {
                if (!MatchesRule(rule, t.Date, t.Amount, t.Description)) continue;

                var changes = BuildChanges(rule, t.CategoryId, t.TransferAccountId);
                if (changes.Count > 0)
                {
                    if (rule.ActionDelete == true) deletes++;
                    else updates++;

                    items.Add(new RulePreviewItem(t.Id, t.Date, t.Description, t.Amount, rule, changes));
                }
                break; // First match wins (do not let lower-priority rule override higher-priority intentional match)
            }
        }

        return new RulePreviewResult(items, updates, deletes);
    }

    private static List<RuleFieldChange> BuildChanges(Rule rule, string? existingCategoryId, string? existingTransferAccountId)
    {
        var changes = new List<RuleFieldChange>();

        if (rule.ActionDelete == true)
        {
            changes.Add(new RuleFieldChange(RuleChangeField.Delete, null, "Delete"));
            return changes;
        }

        if (!string.IsNullOrWhiteSpace(rule.ActionCategoryId))
        {
            if (!string.Equals(existingCategoryId, rule.ActionCategoryId, StringComparison.Ordinal))
            {
                changes.Add(new RuleFieldChange(RuleChangeField.CategoryId, existingCategoryId, rule.ActionCategoryId));
            }
            if (!string.IsNullOrWhiteSpace(existingTransferAccountId))
            {
                changes.Add(new RuleFieldChange(RuleChangeField.ClearTransfer, existingTransferAccountId, null));
            }
        }
        else if (!string.IsNullOrWhiteSpace(rule.ActionTransferAccountId))
        {
            if (!string.Equals(existingTransferAccountId, rule.ActionTransferAccountId, StringComparison.Ordinal))
            {
                changes.Add(new RuleFieldChange(RuleChangeField.TransferAccountId, existingTransferAccountId, rule.ActionTransferAccountId));
            }
            if (!string.IsNullOrWhiteSpace(existingCategoryId))
            {
                changes.Add(new RuleFieldChange(RuleChangeField.ClearCategory, existingCategoryId, null));
            }
        }

        return changes;
    }

    public static TriageRuleApplyResult ComputeTriageApply(
        RulePreviewResult preview,
        IReadOnlyList<TriageTransaction> triageItems,
        IEnumerable<Transaction> existingTransactions,
        string accountId)
    {
        var triageById = triageItems.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var seenKeys = existingTransactions
            .Select(t => BankCsvParser.BuildDedupKey(t.Date, t.Amount, t.Description))
            .ToHashSet(StringComparer.Ordinal);

        var toDelete = new List<string>();
        var toAdd = new List<Transaction>();
        int skipped = 0;

        foreach (var item in preview.Items)
        {
            if (!triageById.TryGetValue(item.TransactionId, out var triage)) continue;

            toDelete.Add(triage.Id);

            if (item.MatchedRule.ActionDelete == true) continue;

            var key = BankCsvParser.BuildDedupKey(triage.Date, triage.Amount, triage.Description);
            if (!seenKeys.Add(key))
            {
                skipped++;
                continue;
            }

            toAdd.Add(new Transaction
            {
                Id = Guid.NewGuid().ToString(),
                Date = triage.Date,
                Amount = triage.Amount,
                Description = triage.Description,
                AccountId = accountId,
                CategoryId = !string.IsNullOrWhiteSpace(item.MatchedRule.ActionCategoryId) ? item.MatchedRule.ActionCategoryId : null,
                TransferAccountId = !string.IsNullOrWhiteSpace(item.MatchedRule.ActionTransferAccountId) ? item.MatchedRule.ActionTransferAccountId : null
            });
        }

        return new TriageRuleApplyResult(toDelete, toAdd, skipped);
    }

    public static TransactionRuleApplyResult ComputeTransactionsApply(
        RulePreviewResult preview,
        IReadOnlyList<Transaction> transactions)
    {
        var txnById = transactions.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var toDelete = new List<string>();
        var toUpdate = new List<Transaction>();

        foreach (var item in preview.Items)
        {
            if (!txnById.TryGetValue(item.TransactionId, out var txn)) continue;

            if (item.MatchedRule.ActionDelete == true)
            {
                toDelete.Add(txn.Id);
            }
            else if (!string.IsNullOrWhiteSpace(item.MatchedRule.ActionCategoryId))
            {
                toUpdate.Add(txn with
                {
                    CategoryId = item.MatchedRule.ActionCategoryId,
                    TransferAccountId = null
                });
            }
            else if (!string.IsNullOrWhiteSpace(item.MatchedRule.ActionTransferAccountId))
            {
                toUpdate.Add(txn with
                {
                    CategoryId = null,
                    TransferAccountId = item.MatchedRule.ActionTransferAccountId
                });
            }
        }

        return new TransactionRuleApplyResult(toDelete, toUpdate);
    }
}
