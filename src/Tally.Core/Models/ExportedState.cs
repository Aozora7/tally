namespace Tally.Core.Models;

public sealed record ExportedState
{
    public int Version { get; init; } = 3;
    public required string ExportedAt { get; init; }
    public List<Category> Categories { get; init; } = [];
    public List<Account> Accounts { get; init; } = [];
    public List<TriageTransaction> TriageTransactions { get; init; } = [];
    public List<Transaction> Transactions { get; init; } = [];
    public List<Rule> Rules { get; init; } = [];
    public List<SettingEntry>? Settings { get; init; }
    public List<Security>? Securities { get; init; }
    public List<SecurityTransaction>? SecurityTransactions { get; init; }
    public List<SecurityPriceCacheEntry>? SecurityPriceCache { get; init; }
    public List<SecurityPerformancePrice>? SecurityPerformancePrices { get; init; }
    public List<SecurityPerformanceMetadata>? SecurityPerformanceMetadata { get; init; }
    public List<SecurityPerformanceIntradayPrice>? SecurityPerformanceIntradayPrices { get; init; }
}
