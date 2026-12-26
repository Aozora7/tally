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

public sealed record RuleDiagnostic(
    string RuleId,
    int EffectiveTransactionMatches,
    int RawTransactionMatches,
    int EffectiveTriageMatches,
    int ShadowedCount,
    bool IsCompletelyShadowed,
    string? ShadowedByRuleName,
    string? LastMatchedDate);

public sealed record RuleLiveSample(
    string Date,
    long Amount,
    string Description,
    bool IsTriage);

public sealed record RuleLivePreview(
    int TransactionMatchCount,
    int TriageMatchCount,
    IReadOnlyList<RuleLiveSample> Samples);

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

    public static Dictionary<string, RuleDiagnostic> ComputeDiagnostics(
        IEnumerable<Rule> rules,
        IEnumerable<Transaction> transactions,
        IEnumerable<TriageTransaction> triageItems)
    {
        var ordered = rules.OrderBy(r => r.SortOrder).ToList();
        var txns = transactions as IReadOnlyList<Transaction> ?? transactions.ToList();
        var triage = triageItems as IReadOnlyList<TriageTransaction> ?? triageItems.ToList();

        var effectiveTxn = new int[ordered.Count];
        var rawTxn = new int[ordered.Count];
        var effectiveTriage = new int[ordered.Count];
        var lastDate = new string?[ordered.Count];
        var shadowedBy = new string?[ordered.Count];

        // Compile regexes once per rule for fast diagnostics over thousands of transactions
        var compiled = new Regex?[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(ordered[i].MatchPattern))
            {
                try
                {
                    compiled[i] = new Regex(ordered[i].MatchPattern!, RegexOptions.IgnoreCase | RegexOptions.Compiled);
                }
                catch
                {
                    compiled[i] = null;
                }
            }
        }

        bool MatchesCompiled(int idx, string date, long amount, string description)
        {
            var rule = ordered[idx];
            bool hasCondition = false;
            if (!string.IsNullOrWhiteSpace(rule.MatchPattern))
            {
                hasCondition = true;
                var rx = compiled[idx];
                if (rx is null || !rx.IsMatch(description)) return false;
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

        foreach (var t in txns)
        {
            int winnerIdx = -1;
            for (int i = 0; i < ordered.Count; i++)
            {
                if (!MatchesCompiled(i, t.Date, t.Amount, t.Description)) continue;
                rawTxn[i]++;
                if (winnerIdx < 0)
                {
                    winnerIdx = i;
                    effectiveTxn[i]++;
                    if (lastDate[i] is null || string.CompareOrdinal(t.Date, lastDate[i]) > 0)
                        lastDate[i] = t.Date;
                }
                else if (shadowedBy[i] is null)
                {
                    shadowedBy[i] = ordered[winnerIdx].Name;
                }
            }
        }

        foreach (var t in triage)
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                if (!MatchesCompiled(i, t.Date, t.Amount, t.Description)) continue;
                effectiveTriage[i]++;
                if (lastDate[i] is null || string.CompareOrdinal(t.Date, lastDate[i]) > 0)
                    lastDate[i] = t.Date;
                break;
            }
        }

        var result = new Dictionary<string, RuleDiagnostic>(ordered.Count, StringComparer.Ordinal);
        for (int i = 0; i < ordered.Count; i++)
        {
            int shadowed = rawTxn[i] - effectiveTxn[i];
            result[ordered[i].Id] = new RuleDiagnostic(
                ordered[i].Id,
                effectiveTxn[i],
                rawTxn[i],
                effectiveTriage[i],
                shadowed,
                IsCompletelyShadowed: rawTxn[i] > 0 && effectiveTxn[i] == 0,
                ShadowedByRuleName: shadowed > 0 ? shadowedBy[i] : null,
                LastMatchedDate: lastDate[i]);
        }

        return result;
    }

    public static RuleLivePreview PreviewSingleRuleLive(
        Rule candidate,
        IEnumerable<Transaction> transactions,
        IEnumerable<TriageTransaction> triageItems,
        int maxSamples = 5)
    {
        bool hasCondition =
            !string.IsNullOrWhiteSpace(candidate.MatchPattern) ||
            candidate.MatchMinAmount.HasValue ||
            candidate.MatchMaxAmount.HasValue ||
            !string.IsNullOrWhiteSpace(candidate.MatchMinDate) ||
            !string.IsNullOrWhiteSpace(candidate.MatchMaxDate);

        if (!hasCondition)
        {
            return new RuleLivePreview(0, 0, []);
        }

        Regex? rx = null;
        if (!string.IsNullOrWhiteSpace(candidate.MatchPattern))
        {
            try
            {
                rx = new Regex(candidate.MatchPattern, RegexOptions.IgnoreCase);
            }
            catch
            {
                return new RuleLivePreview(0, 0, []);
            }
        }

        bool Matches(string date, long amount, string desc)
        {
            if (rx is not null && !rx.IsMatch(desc)) return false;
            if (candidate.MatchMinAmount.HasValue && amount < candidate.MatchMinAmount.Value) return false;
            if (candidate.MatchMaxAmount.HasValue && amount > candidate.MatchMaxAmount.Value) return false;
            if (!string.IsNullOrWhiteSpace(candidate.MatchMinDate) && string.CompareOrdinal(date, candidate.MatchMinDate) < 0) return false;
            if (!string.IsNullOrWhiteSpace(candidate.MatchMaxDate) && string.CompareOrdinal(date, candidate.MatchMaxDate) > 0) return false;
            return true;
        }

        var samples = new List<RuleLiveSample>(maxSamples);
        int triageMatches = 0;
        foreach (var t in triageItems.OrderByDescending(x => x.Date, StringComparer.Ordinal))
        {
            if (!Matches(t.Date, t.Amount, t.Description)) continue;
            triageMatches++;
            if (samples.Count < maxSamples)
                samples.Add(new RuleLiveSample(t.Date, t.Amount, t.Description, IsTriage: true));
        }

        int txnMatches = 0;
        foreach (var t in transactions.OrderByDescending(x => x.Date, StringComparer.Ordinal))
        {
            if (!Matches(t.Date, t.Amount, t.Description)) continue;
            txnMatches++;
            if (samples.Count < maxSamples)
                samples.Add(new RuleLiveSample(t.Date, t.Amount, t.Description, IsTriage: false));
        }

        return new RuleLivePreview(txnMatches, triageMatches, samples);
    }
}
