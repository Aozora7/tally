using Tally.Core.Models;
using Tally.Core.Persistence;

namespace Tally.Core.Stores;

public sealed class TallyDataService
{
    private readonly SqliteWriteQueue _writeQueue;
    public SettingsStore Settings { get; }
    public FinanceStore Finance { get; }
    public SecuritiesStore Securities { get; }

    public event Action? FullStateReloaded;

    public TallyDataService(
        SqliteWriteQueue writeQueue,
        SettingsStore settings,
        FinanceStore finance,
        SecuritiesStore securities)
    {
        _writeQueue = writeQueue;
        Settings = settings;
        Finance = finance;
        Securities = securities;
    }

    public async Task LoadAllAsync(CancellationToken ct = default)
    {
        var state = await _writeQueue.ExecuteAsync(
            conn => TallyDatabase.ReadAllAsync(conn, includeSensitiveSettings: true, ct),
            ct).ConfigureAwait(false);

        ApplyToStores(state);
    }

    public ExportedState BuildExportedState(bool includeSensitiveSettings = false)
    {
        return new ExportedState
        {
            Version = 3,
            ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            Categories = Finance.Categories.ToList(),
            Accounts = Finance.Accounts.ToList(),
            TriageTransactions = Finance.TriageTransactions.ToList(),
            Transactions = Finance.Transactions.ToList(),
            Rules = Finance.Rules.ToList(),
            Settings = Settings.GetAll(includeSensitiveSettings),
            Securities = Securities.Securities.ToList(),
            SecurityTransactions = Securities.SecurityTransactions.ToList(),
            SecurityPriceCache = Securities.SecurityPriceCache.ToList(),
            SecurityPerformancePrices = Securities.SecurityPerformancePrices.ToList(),
            SecurityPerformanceMetadata = Securities.SecurityPerformanceMetadata.ToList(),
            SecurityPerformanceIntradayPrices = Securities.SecurityPerformanceIntradayPrices.ToList()
        };
    }

    public async Task ImportFullStateAsync(ExportedState incoming, CancellationToken ct = default)
    {
        StateSerializer.Validate(incoming);

        await _writeQueue.ExecuteAsync(
            conn => TallyDatabase.ReplaceAllDataAsync(conn, incoming, preserveSensitiveSettings: true, ct),
            ct).ConfigureAwait(false);

        var reloaded = await _writeQueue.ExecuteAsync(
            conn => TallyDatabase.ReadAllAsync(conn, includeSensitiveSettings: true, ct),
            ct).ConfigureAwait(false);

        ApplyToStores(reloaded);
    }

    public async Task ClearAllDataAsync(CancellationToken ct = default)
    {
        var empty = new ExportedState
        {
            Version = 3,
            ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
        };

        await ImportFullStateAsync(empty, ct);
    }

    public Task FlushAsync(CancellationToken ct = default) => _writeQueue.FlushAsync(ct);

    private void ApplyToStores(ExportedState state)
    {
        Settings.LoadFromState(state.Settings);
        Finance.LoadFromState(state);
        Securities.LoadFromState(state);
        FullStateReloaded?.Invoke();
    }
}
