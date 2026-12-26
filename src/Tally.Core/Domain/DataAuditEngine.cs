using System.Globalization;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public enum AuditSeverity
{
    Error,
    Warning,
    Info
}

public enum AuditCategory
{
    UncategorizedTransactions,
    OrphanedReferences,
    DuplicateTransactions,
    RuleIssues,
    PortfolioPriceGaps,
    OversoldSecurities,
    SplitAndTransferIntegrity
}

public enum AuditActionKind
{
    None,
    InspectTransaction,
    DeleteTransaction,
    ClearOrphanedCategory,
    ClearOrphanedTransfer,
    ClearOrphanedGroupId,
    OpenRules,
    OpenSecurities,
    OpenTrades,
    FetchMissingPrices
}

public sealed record AuditIssue(
    string Id,
    AuditSeverity Severity,
    AuditCategory Category,
    string CategoryLabel,
    string Title,
    string Detail,
    string? EntityId,
    string? DateOrKey,
    long? AmountCents,
    AuditActionKind ActionKind,
    string? ActionLabel);

public sealed record AuditCheckSummary(
    AuditCategory Category,
    string Name,
    int IssueCount,
    AuditSeverity? HighestSeverity);

public sealed record DataAuditReport(
    IReadOnlyList<AuditIssue> Issues,
    IReadOnlyList<AuditCheckSummary> Checks,
    int ErrorCount,
    int WarningCount,
    int InfoCount,
    int PassedCheckCount);

public static class DataAuditEngine
{
    public static DataAuditReport Run(
        IReadOnlyList<Transaction> transactions,
        IReadOnlyList<TriageTransaction> triageTransactions,
        IReadOnlyList<Category> categories,
        IReadOnlyList<Account> accounts,
        IReadOnlyList<Rule> rules,
        IReadOnlyList<Security> securities,
        IReadOnlyList<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPriceCacheEntry> monthlyPriceCache,
        IEnumerable<SecurityPerformancePrice> dailyPerformancePrices,
        DateOnly? today = null)
    {
        var issues = new List<AuditIssue>();

        var catIds = categories.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var accIds = accounts.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var secMap = securities.ToDictionary(s => s.Id, StringComparer.Ordinal);

        // 1. Uncategorized Transactions
        CheckUncategorizedTransactions(transactions, issues);

        // 2. Orphaned References
        CheckOrphanedReferences(transactions, rules, securityTransactions, catIds, accIds, secMap, issues);

        // 3. Duplicate Transactions (exact & near duplicates)
        CheckDuplicateTransactions(transactions, issues);

        // 4. Rule Issues (completely shadowed & 0-match unused rules)
        CheckRuleIssues(rules, transactions, triageTransactions, issues);

        // 5. Portfolio Price Gaps (monthly fallbacks & missing daily cache)
        CheckPortfolioPriceGaps(securities, securityTransactions, monthlyPriceCache, dailyPerformancePrices, today, issues);

        // 6. Oversold / Negative Security Units
        CheckOversoldSecurities(secMap, securityTransactions, issues);

        // 7. Transfer & Split Integrity
        CheckSplitAndTransferIntegrity(transactions, issues);

        // Order issues by severity (Error -> Warning -> Info), then category, then date desc
        issues.Sort((a, b) =>
        {
            int sev = a.Severity.CompareTo(b.Severity);
            if (sev != 0) return sev;
            int cat = a.Category.CompareTo(b.Category);
            if (cat != 0) return cat;
            return string.CompareOrdinal(b.DateOrKey ?? "", a.DateOrKey ?? "");
        });

        var checkMeta = new (AuditCategory Cat, string Name)[]
        {
            (AuditCategory.OrphanedReferences, "Orphaned References"),
            (AuditCategory.OversoldSecurities, "Security Unit Integrity"),
            (AuditCategory.UncategorizedTransactions, "Uncategorized Transactions"),
            (AuditCategory.DuplicateTransactions, "Duplicate Transactions"),
            (AuditCategory.PortfolioPriceGaps, "Portfolio Price Coverage"),
            (AuditCategory.RuleIssues, "Rule Diagnostics"),
            (AuditCategory.SplitAndTransferIntegrity, "Split & Transfer Integrity")
        };

        var checks = new List<AuditCheckSummary>(checkMeta.Length);
        int passed = 0;
        foreach (var (cat, name) in checkMeta)
        {
            var catIssues = issues.Where(i => i.Category == cat).ToList();
            AuditSeverity? highest = catIssues.Count > 0 ? catIssues.Min(i => i.Severity) : null;
            if (catIssues.Count == 0) passed++;
            checks.Add(new AuditCheckSummary(cat, name, catIssues.Count, highest));
        }

        int errors = issues.Count(i => i.Severity == AuditSeverity.Error);
        int warnings = issues.Count(i => i.Severity == AuditSeverity.Warning);
        int infos = issues.Count(i => i.Severity == AuditSeverity.Info);

        return new DataAuditReport(issues, checks, errors, warnings, infos, passed);
    }

    private static void CheckUncategorizedTransactions(
        IReadOnlyList<Transaction> transactions,
        List<AuditIssue> issues)
    {
        foreach (var t in transactions)
        {
            if (string.IsNullOrWhiteSpace(t.CategoryId) && string.IsNullOrWhiteSpace(t.TransferAccountId))
            {
                issues.Add(new AuditIssue(
                    $"uncat:{t.Id}",
                    AuditSeverity.Warning,
                    AuditCategory.UncategorizedTransactions,
                    "Uncategorized",
                    string.IsNullOrWhiteSpace(t.Description) ? "(No description)" : t.Description,
                    "Transaction has neither a category nor a transfer account assigned.",
                    t.Id,
                    t.Date,
                    t.Amount,
                    AuditActionKind.InspectTransaction,
                    "Edit in Transactions"));
            }
        }
    }

    private static void CheckOrphanedReferences(
        IReadOnlyList<Transaction> transactions,
        IReadOnlyList<Rule> rules,
        IReadOnlyList<SecurityTransaction> securityTransactions,
        HashSet<string> catIds,
        HashSet<string> accIds,
        Dictionary<string, Security> secMap,
        List<AuditIssue> issues)
    {
        foreach (var t in transactions)
        {
            if (!accIds.Contains(t.AccountId))
            {
                issues.Add(new AuditIssue(
                    $"orphan-acc:{t.Id}",
                    AuditSeverity.Error,
                    AuditCategory.OrphanedReferences,
                    "Orphaned Ref",
                    string.IsNullOrWhiteSpace(t.Description) ? "(No description)" : t.Description,
                    $"References deleted/missing account ID '{t.AccountId}'.",
                    t.Id,
                    t.Date,
                    t.Amount,
                    AuditActionKind.InspectTransaction,
                    "Edit in Transactions"));
            }

            if (!string.IsNullOrWhiteSpace(t.CategoryId) && !catIds.Contains(t.CategoryId))
            {
                issues.Add(new AuditIssue(
                    $"orphan-cat:{t.Id}",
                    AuditSeverity.Error,
                    AuditCategory.OrphanedReferences,
                    "Orphaned Ref",
                    string.IsNullOrWhiteSpace(t.Description) ? "(No description)" : t.Description,
                    $"References deleted/missing category ID '{t.CategoryId}'.",
                    t.Id,
                    t.Date,
                    t.Amount,
                    AuditActionKind.ClearOrphanedCategory,
                    "Clear Category"));
            }

            if (!string.IsNullOrWhiteSpace(t.TransferAccountId) && !accIds.Contains(t.TransferAccountId))
            {
                issues.Add(new AuditIssue(
                    $"orphan-xfer:{t.Id}",
                    AuditSeverity.Error,
                    AuditCategory.OrphanedReferences,
                    "Orphaned Ref",
                    string.IsNullOrWhiteSpace(t.Description) ? "(No description)" : t.Description,
                    $"References deleted/missing transfer account ID '{t.TransferAccountId}'.",
                    t.Id,
                    t.Date,
                    t.Amount,
                    AuditActionKind.ClearOrphanedTransfer,
                    "Clear Transfer"));
            }
        }

        foreach (var r in rules)
        {
            if (!string.IsNullOrWhiteSpace(r.ActionCategoryId) && !catIds.Contains(r.ActionCategoryId))
            {
                issues.Add(new AuditIssue(
                    $"orphan-rule-cat:{r.Id}",
                    AuditSeverity.Error,
                    AuditCategory.OrphanedReferences,
                    "Orphaned Ref",
                    $"Rule: {r.Name}",
                    "Rule assigns a category that no longer exists.",
                    r.Id,
                    null,
                    null,
                    AuditActionKind.OpenRules,
                    "Open Rules"));
            }

            if (!string.IsNullOrWhiteSpace(r.ActionTransferAccountId) && !accIds.Contains(r.ActionTransferAccountId))
            {
                issues.Add(new AuditIssue(
                    $"orphan-rule-xfer:{r.Id}",
                    AuditSeverity.Error,
                    AuditCategory.OrphanedReferences,
                    "Orphaned Ref",
                    $"Rule: {r.Name}",
                    "Rule transfers to an account that no longer exists.",
                    r.Id,
                    null,
                    null,
                    AuditActionKind.OpenRules,
                    "Open Rules"));
            }
        }

        foreach (var tr in securityTransactions)
        {
            if (!secMap.ContainsKey(tr.SecurityId))
            {
                issues.Add(new AuditIssue(
                    $"orphan-trade-sec:{tr.Id}",
                    AuditSeverity.Error,
                    AuditCategory.OrphanedReferences,
                    "Orphaned Ref",
                    $"Trade ({tr.Type})",
                    $"Trade on {tr.Date} references a deleted/missing security ID '{tr.SecurityId}'.",
                    tr.Id,
                    tr.Date,
                    SecuritiesMath.TxnTotalCents(tr),
                    AuditActionKind.OpenTrades,
                    "Open Trades"));
            }
        }
    }

    private static void CheckDuplicateTransactions(
        IReadOnlyList<Transaction> transactions,
        List<AuditIssue> issues)
    {
        // Group by (Amount, NormalizedDescription) to quickly locate exact and near-date duplicates
        var groups = transactions
            .GroupBy(t => (t.Amount, Norm: t.Description.Trim().ToLowerInvariant()))
            .Where(g => g.Count() >= 2);

        var flaggedIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var group in groups)
        {
            var ordered = group.OrderBy(t => t.Date, StringComparer.Ordinal).ThenBy(t => t.Id, StringComparer.Ordinal).ToList();
            for (int i = 1; i < ordered.Count; i++)
            {
                var prev = ordered[i - 1];
                var curr = ordered[i];

                // Ignore parts of the same intentional split transaction
                if (!string.IsNullOrWhiteSpace(prev.GroupId) &&
                    string.Equals(prev.GroupId, curr.GroupId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!DateOnly.TryParseExact(prev.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dPrev) ||
                    !DateOnly.TryParseExact(curr.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dCurr))
                {
                    continue;
                }

                int dayDiff = Math.Abs(dCurr.DayNumber - dPrev.DayNumber);
                if (dayDiff > 2) continue;

                if (!flaggedIds.Add(curr.Id)) continue;

                string kindDesc = dayDiff == 0
                    ? $"Exact duplicate of another transaction on {prev.Date} with identical amount and description."
                    : $"Near duplicate ({dayDiff} day{(dayDiff == 1 ? "" : "s")} after {prev.Date}) with identical amount and description.";

                issues.Add(new AuditIssue(
                    $"dup:{curr.Id}",
                    AuditSeverity.Warning,
                    AuditCategory.DuplicateTransactions,
                    "Duplicate",
                    string.IsNullOrWhiteSpace(curr.Description) ? "(No description)" : curr.Description,
                    kindDesc,
                    curr.Id,
                    curr.Date,
                    curr.Amount,
                    AuditActionKind.DeleteTransaction,
                    "Delete Duplicate"));
            }
        }
    }

    private static void CheckRuleIssues(
        IReadOnlyList<Rule> rules,
        IReadOnlyList<Transaction> transactions,
        IReadOnlyList<TriageTransaction> triageTransactions,
        List<AuditIssue> issues)
    {
        if (rules.Count == 0) return;

        var diags = RulesEngine.ComputeDiagnostics(rules, transactions, triageTransactions);
        foreach (var r in rules.OrderBy(x => x.SortOrder))
        {
            if (!diags.TryGetValue(r.Id, out var d)) continue;

            if (d.IsCompletelyShadowed)
            {
                issues.Add(new AuditIssue(
                    $"rule-shadowed:{r.Id}",
                    AuditSeverity.Warning,
                    AuditCategory.RuleIssues,
                    "Rule Shadowed",
                    $"Rule: {r.Name}",
                    $"Matched {d.RawTransactionMatches} transaction(s), but all were intercepted by higher-priority rule '{d.ShadowedByRuleName}'.",
                    r.Id,
                    null,
                    null,
                    AuditActionKind.OpenRules,
                    "Open Rules"));
            }
            else if (d.RawTransactionMatches == 0 && d.EffectiveTriageMatches == 0)
            {
                issues.Add(new AuditIssue(
                    $"rule-unused:{r.Id}",
                    AuditSeverity.Info,
                    AuditCategory.RuleIssues,
                    "Unused Rule",
                    $"Rule: {r.Name}",
                    "Matches 0 transactions in ledger and 0 items in triage.",
                    r.Id,
                    null,
                    null,
                    AuditActionKind.OpenRules,
                    "Open Rules"));
            }
        }
    }

    private static void CheckPortfolioPriceGaps(
        IReadOnlyList<Security> securities,
        IReadOnlyList<SecurityTransaction> securityTransactions,
        IEnumerable<SecurityPriceCacheEntry> monthlyPriceCache,
        IEnumerable<SecurityPerformancePrice> dailyPerformancePrices,
        DateOnly? today,
        List<AuditIssue> issues)
    {
        if (securityTransactions.Count == 0) return;

        var monthlySet = monthlyPriceCache
            .Where(c => c.Price > 0)
            .Select(c => $"{c.SecurityId}_{c.YearMonth}")
            .ToHashSet(StringComparer.Ordinal);

        var checkpoints = PortfolioCheckpoints.ComputeMonthlyCheckpoints(
            securities,
            securityTransactions,
            monthlyPriceCache,
            today);

        var missingBySec = new Dictionary<string, (string Ticker, List<string> Months)>(StringComparer.Ordinal);
        foreach (var cp in checkpoints)
        {
            foreach (var h in cp.Holdings)
            {
                if (!monthlySet.Contains($"{h.SecurityId}_{cp.YearMonth}"))
                {
                    if (!missingBySec.TryGetValue(h.SecurityId, out var entry))
                    {
                        entry = (h.Ticker, []);
                        missingBySec[h.SecurityId] = entry;
                    }
                    entry.Months.Add(cp.YearMonth);
                }
            }
        }

        foreach (var (secId, (ticker, months)) in missingBySec.OrderBy(kv => kv.Value.Ticker, StringComparer.OrdinalIgnoreCase))
        {
            var preview = string.Join(", ", months.Take(4));
            var suffix = months.Count > 4 ? $" (+{months.Count - 4} more)" : "";
            issues.Add(new AuditIssue(
                $"price-gap:{secId}",
                AuditSeverity.Warning,
                AuditCategory.PortfolioPriceGaps,
                "Price Gap",
                $"{ticker}: {months.Count} missing monthly price{(months.Count == 1 ? "" : "s")}",
                $"Monthly valuation fell back to trade price for: {preview}{suffix}.",
                secId,
                months[^1],
                null,
                AuditActionKind.FetchMissingPrices,
                "Fetch Prices"));
        }

        // Check active holdings lacking daily performance prices
        var dailyCounts = dailyPerformancePrices
            .GroupBy(p => p.SecurityId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var active = SecurityPerformance.GetActiveSecurities(securities, securityTransactions);
        foreach (var sec in active)
        {
            if (!dailyCounts.TryGetValue(sec.Id, out var cnt) || cnt < 2)
            {
                issues.Add(new AuditIssue(
                    $"daily-missing:{sec.Id}",
                    AuditSeverity.Info,
                    AuditCategory.PortfolioPriceGaps,
                    "Daily Prices",
                    $"{sec.Ticker}: No daily price history cached",
                    "Sync daily prices to enable daily-resolution TWR, drawdown, volatility, and 1D change.",
                    sec.Id,
                    null,
                    null,
                    AuditActionKind.FetchMissingPrices,
                    "Sync Daily Prices"));
            }
        }
    }

    private static void CheckOversoldSecurities(
        Dictionary<string, Security> secMap,
        IReadOnlyList<SecurityTransaction> securityTransactions,
        List<AuditIssue> issues)
    {
        var bySec = securityTransactions
            .GroupBy(t => t.SecurityId, StringComparer.Ordinal);

        foreach (var group in bySec)
        {
            var ordered = group
                .OrderBy(t => t.Date, StringComparer.Ordinal)
                .ThenBy(t => t.Type == SecurityTransactionType.Buy ? 0 : 1)
                .ToList();

            long runningUnits = 0;
            string? firstNegativeDate = null;
            long minUnits = 0;

            foreach (var t in ordered)
            {
                runningUnits += t.Type == SecurityTransactionType.Buy ? t.Units : -t.Units;
                if (runningUnits < -1 && (firstNegativeDate is null || runningUnits < minUnits))
                {
                    firstNegativeDate ??= t.Date;
                    minUnits = runningUnits;
                }
            }

            if (firstNegativeDate is not null)
            {
                string ticker = secMap.TryGetValue(group.Key, out var sec) ? sec.Ticker : group.Key;
                issues.Add(new AuditIssue(
                    $"oversold:{group.Key}",
                    AuditSeverity.Error,
                    AuditCategory.OversoldSecurities,
                    "Oversold",
                    $"{ticker}: Negative units detected",
                    $"Units dipped to {SecuritiesMath.UnitsToDisplay(minUnits)} on {firstNegativeDate}. Check for a missing Buy trade or reversed dates.",
                    group.Key,
                    firstNegativeDate,
                    null,
                    AuditActionKind.OpenTrades,
                    "Open Trades"));
            }
        }
    }

    private static void CheckSplitAndTransferIntegrity(
        IReadOnlyList<Transaction> transactions,
        List<AuditIssue> issues)
    {
        var groupCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var t in transactions)
        {
            if (!string.IsNullOrWhiteSpace(t.TransferAccountId) &&
                string.Equals(t.AccountId, t.TransferAccountId, StringComparison.Ordinal))
            {
                issues.Add(new AuditIssue(
                    $"self-xfer:{t.Id}",
                    AuditSeverity.Warning,
                    AuditCategory.SplitAndTransferIntegrity,
                    "Self-Transfer",
                    string.IsNullOrWhiteSpace(t.Description) ? "(No description)" : t.Description,
                    "Account and Transfer To account are identical.",
                    t.Id,
                    t.Date,
                    t.Amount,
                    AuditActionKind.InspectTransaction,
                    "Edit in Transactions"));
            }

            if (!string.IsNullOrWhiteSpace(t.GroupId))
            {
                groupCounts[t.GroupId] = groupCounts.TryGetValue(t.GroupId, out var c) ? c + 1 : 1;
            }
        }

        foreach (var t in transactions)
        {
            if (!string.IsNullOrWhiteSpace(t.GroupId) &&
                groupCounts.TryGetValue(t.GroupId, out var c) && c == 1)
            {
                issues.Add(new AuditIssue(
                    $"orphan-split:{t.Id}",
                    AuditSeverity.Info,
                    AuditCategory.SplitAndTransferIntegrity,
                    "Orphan Split",
                    string.IsNullOrWhiteSpace(t.Description) ? "(No description)" : t.Description,
                    "Marked as a split transaction, but no sibling split parts remain.",
                    t.Id,
                    t.Date,
                    t.Amount,
                    AuditActionKind.ClearOrphanedGroupId,
                    "Ungroup"));
            }
        }
    }
}
