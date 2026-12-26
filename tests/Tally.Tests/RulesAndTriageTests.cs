using Tally.Core.Domain;
using Tally.Core.Models;

namespace Tally.Tests;

public sealed class RulesAndTriageTests
{
    [Fact]
    public void RulesEngine_ComputeDiagnostics_DetectsShadowedAndUnusedRules_AndLivePreview()
    {
        var rules = new List<Rule>
        {
            new() { Id = "r1", Name = "All Supermarkets", SortOrder = 0, MatchPattern = "freshmart|whole foods", ActionCategoryId = "c1" },
            new() { Id = "r2", Name = "FreshMart Only", SortOrder = 1, MatchPattern = "freshmart", ActionCategoryId = "c2" },
            new() { Id = "r3", Name = "Unused Rule", SortOrder = 2, MatchPattern = "never_matches_anything", ActionCategoryId = "c3" }
        };

        var txns = new List<Transaction>
        {
            new() { Id = "tx1", Date = "2026-01-10", Amount = -5000, Description = "FreshMart #1", AccountId = "a1", CategoryId = "c1" },
            new() { Id = "tx2", Date = "2026-01-15", Amount = -6000, Description = "Whole Foods", AccountId = "a1", CategoryId = "c1" }
        };

        var triage = new List<TriageTransaction>
        {
            new() { Id = "tr1", Date = "2026-01-20", Amount = -4500, Description = "FreshMart #2" }
        };

        var diags = RulesEngine.ComputeDiagnostics(rules, txns, triage);

        Assert.Equal(2, diags["r1"].EffectiveTransactionMatches);
        Assert.Equal(1, diags["r1"].EffectiveTriageMatches);
        Assert.False(diags["r1"].IsCompletelyShadowed);

        Assert.Equal(0, diags["r2"].EffectiveTransactionMatches);
        Assert.Equal(1, diags["r2"].RawTransactionMatches);
        Assert.True(diags["r2"].IsCompletelyShadowed);
        Assert.Equal("All Supermarkets", diags["r2"].ShadowedByRuleName);

        Assert.Equal(0, diags["r3"].RawTransactionMatches);

        var live = RulesEngine.PreviewSingleRuleLive(rules[1], txns, triage, maxSamples: 5);
        Assert.Equal(1, live.TransactionMatchCount);
        Assert.Equal(1, live.TriageMatchCount);
        Assert.Equal(2, live.Samples.Count);
    }

    [Fact]
    public void TriageSuggestionEngine_SuggestsMatchingRuleAndHistoricalCategory()
    {
        var cats = new List<Category>
        {
            new() { Id = "c1", Name = "Groceries", Type = CategoryType.Cyclical },
            new() { Id = "c2", Name = "Dining", Type = CategoryType.Cyclical }
        };
        var accs = new List<Account> { new() { Id = "a1", Name = "Checking", IsDefault = true } };
        var history = new List<Transaction>
        {
            new() { Id = "h1", Date = "2026-01-05", Amount = -1250, Description = "Blue Bottle Coffee Midtown", AccountId = "a1", CategoryId = "c2" },
            new() { Id = "h2", Date = "2026-01-12", Amount = -1400, Description = "Blue Bottle Coffee Airport", AccountId = "a1", CategoryId = "c2" },
            new() { Id = "h3", Date = "2026-01-15", Amount = -6500, Description = "FreshMart Supermarket", AccountId = "a1", CategoryId = "c1" }
        };

        var item = new TriageTransaction
        {
            Id = "tr1",
            Date = "2026-01-20",
            Amount = -1325,
            Description = "BLUE BOTTLE COFFEE #441"
        };

        var suggestions = TriageSuggestionEngine.Suggest(item, history, cats, accs);
        var top = Assert.Single(suggestions);
        Assert.Equal(TriageSuggestionKind.Category, top.Kind);
        Assert.Equal("c2", top.TargetId);
        Assert.Equal(2, top.MatchCount);
    }
}
