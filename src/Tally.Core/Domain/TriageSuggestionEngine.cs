using System.Text.RegularExpressions;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public enum TriageSuggestionKind
{
    Category,
    Transfer
}

public sealed record TriageSuggestion(
    TriageSuggestionKind Kind,
    string TargetId,
    string TargetName,
    int MatchCount,
    string Reason,
    double Score);

public static partial class TriageSuggestionEngine
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "from", "pos", "card", "debit", "credit",
        "payment", "purchase", "transaction", "transfer", "online", "store",
        "inc", "ltd", "llc", "gmbh", "corp", "www", "com", "net", "org", "pay"
    };

    [GeneratedRegex(@"[^a-zA-Z]+")]
    private static partial Regex NonAlphaRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    public static string NormalizeDescription(string description)
    {
        if (string.IsNullOrWhiteSpace(description)) return string.Empty;
        var alpha = NonAlphaRegex().Replace(description.ToLowerInvariant(), " ");
        return MultiSpaceRegex().Replace(alpha, " ").Trim();
    }

    public static HashSet<string> ExtractTokens(string description)
    {
        var norm = NormalizeDescription(description);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(norm)) return result;

        foreach (var tok in norm.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (tok.Length >= 3 && !StopWords.Contains(tok))
            {
                result.Add(tok);
            }
        }

        // If every token was filtered out as a stop word or short word, keep tokens >= 2 chars
        if (result.Count == 0)
        {
            foreach (var tok in norm.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (tok.Length >= 2) result.Add(tok);
            }
        }

        return result;
    }

    public static List<TriageSuggestion> Suggest(
        TriageTransaction item,
        IEnumerable<Transaction> history,
        IEnumerable<Category> categories,
        IEnumerable<Account> accounts,
        IEnumerable<Rule>? rules = null,
        int maxSuggestions = 3)
    {
        var catMap = categories.ToDictionary(c => c.Id, c => c.Name, StringComparer.Ordinal);
        var accMap = accounts.ToDictionary(a => a.Id, a => a.Name, StringComparer.Ordinal);

        var suggestions = new List<TriageSuggestion>();
        var seenTargets = new HashSet<(TriageSuggestionKind, string)>();

        // 1. Check if an existing rule already matches this triage item
        if (rules is not null)
        {
            foreach (var rule in rules.OrderBy(r => r.SortOrder))
            {
                if (!RulesEngine.MatchesRule(rule, item.Date, item.Amount, item.Description))
                    continue;

                if (!string.IsNullOrWhiteSpace(rule.ActionCategoryId) &&
                    catMap.TryGetValue(rule.ActionCategoryId, out var cName))
                {
                    var key = (TriageSuggestionKind.Category, rule.ActionCategoryId);
                    seenTargets.Add(key);
                    suggestions.Add(new TriageSuggestion(
                        TriageSuggestionKind.Category,
                        rule.ActionCategoryId,
                        cName,
                        1,
                        $"Rule: {rule.Name}",
                        Score: 1000.0));
                }
                else if (!string.IsNullOrWhiteSpace(rule.ActionTransferAccountId) &&
                         accMap.TryGetValue(rule.ActionTransferAccountId, out var aName))
                {
                    var key = (TriageSuggestionKind.Transfer, rule.ActionTransferAccountId);
                    seenTargets.Add(key);
                    suggestions.Add(new TriageSuggestion(
                        TriageSuggestionKind.Transfer,
                        rule.ActionTransferAccountId,
                        aName,
                        1,
                        $"Rule: {rule.Name}",
                        Score: 1000.0));
                }

                break; // First-match-wins
            }
        }

        // 2. Score historical transactions by normalized description / token overlap
        var itemNorm = NormalizeDescription(item.Description);
        var itemTokens = ExtractTokens(item.Description);
        if (string.IsNullOrEmpty(itemNorm) && itemTokens.Count == 0)
        {
            return suggestions.Take(maxSuggestions).ToList();
        }

        var scores = new Dictionary<(TriageSuggestionKind Kind, string TargetId), (double TotalScore, int Count)>();

        foreach (var txn in history)
        {
            TriageSuggestionKind kind;
            string targetId;

            if (!string.IsNullOrWhiteSpace(txn.CategoryId) && catMap.ContainsKey(txn.CategoryId))
            {
                kind = TriageSuggestionKind.Category;
                targetId = txn.CategoryId;
            }
            else if (!string.IsNullOrWhiteSpace(txn.TransferAccountId) && accMap.ContainsKey(txn.TransferAccountId))
            {
                kind = TriageSuggestionKind.Transfer;
                targetId = txn.TransferAccountId;
            }
            else
            {
                continue;
            }

            double sim = ComputeSimilarity(itemNorm, itemTokens, txn.Description);
            if (sim < 0.35) continue;

            // Prefer same sign (expense vs income), but don't completely exclude refunds
            bool sameSign = (item.Amount < 0 && txn.Amount < 0) || (item.Amount >= 0 && txn.Amount >= 0);
            double weighted = sameSign ? sim * 1.15 : sim * 0.55;

            var key = (kind, targetId);
            if (scores.TryGetValue(key, out var existing))
            {
                scores[key] = (existing.TotalScore + weighted, existing.Count + 1);
            }
            else
            {
                scores[key] = (weighted, 1);
            }
        }

        var ranked = scores
            .Where(kv => !seenTargets.Contains(kv.Key))
            .OrderByDescending(kv => kv.Value.TotalScore)
            .ThenByDescending(kv => kv.Value.Count);

        foreach (var (key, (score, count)) in ranked)
        {
            if (suggestions.Count >= maxSuggestions) break;

            string name = key.Kind == TriageSuggestionKind.Category
                ? catMap[key.TargetId]
                : $"Transfer: {accMap[key.TargetId]}";

            suggestions.Add(new TriageSuggestion(
                key.Kind,
                key.TargetId,
                name,
                count,
                $"Seen {count}×",
                score));
        }

        return suggestions;
    }

    private static double ComputeSimilarity(string itemNorm, HashSet<string> itemTokens, string candidateDescription)
    {
        var candNorm = NormalizeDescription(candidateDescription);
        if (string.IsNullOrEmpty(candNorm)) return 0.0;

        if (string.Equals(itemNorm, candNorm, StringComparison.Ordinal))
            return 1.0;

        // Substring containment for descriptive merchant names (e.g. "whole foods market" in "whole foods market austin")
        if (itemNorm.Length >= 5 && candNorm.Length >= 5 &&
            (itemNorm.Contains(candNorm, StringComparison.Ordinal) || candNorm.Contains(itemNorm, StringComparison.Ordinal)))
        {
            double ratio = (double)Math.Min(itemNorm.Length, candNorm.Length) / Math.Max(itemNorm.Length, candNorm.Length);
            return 0.65 + 0.30 * ratio;
        }

        if (itemTokens.Count == 0) return 0.0;

        var candTokens = ExtractTokens(candidateDescription);
        if (candTokens.Count == 0) return 0.0;

        int shared = 0;
        foreach (var tok in itemTokens)
        {
            if (candTokens.Contains(tok)) shared++;
        }

        if (shared == 0) return 0.0;

        // Dice coefficient: 2 * |A ∩ B| / (|A| + |B|)
        return (2.0 * shared) / (itemTokens.Count + candTokens.Count);
    }
}
