using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.Core.Models;

namespace Tally.App.ViewModels.Modals;

public enum RemoteConflictDecision
{
    Cancel,
    KeepLocal,
    UseRemote
}

public sealed partial class RemoteDataViewModel : ObservableObject
{
    public string RemoteTimestamp { get; }
    public string LocalSummary { get; }
    public string RemoteSummary { get; }
    public RemoteConflictDecision Decision { get; private set; } = RemoteConflictDecision.Cancel;

    public event Action? RequestClose;

    public RemoteDataViewModel(ExportedState localState, ExportedState remoteState)
    {
        RemoteTimestamp = remoteState.ExportedAt;
        LocalSummary = FormatSummary(localState);
        RemoteSummary = FormatSummary(remoteState);
    }

    private static string FormatSummary(ExportedState s) =>
        $"{s.Transactions.Count} transactions · {s.TriageTransactions.Count} triage · " +
        $"{s.Categories.Count} categories · {s.Accounts.Count} accounts · " +
        $"{s.Securities?.Count ?? 0} securities · {s.SecurityTransactions?.Count ?? 0} trades";

    [RelayCommand]
    private void KeepLocal()
    {
        Decision = RemoteConflictDecision.KeepLocal;
        RequestClose?.Invoke();
    }

    [RelayCommand]
    private void UseRemote()
    {
        Decision = RemoteConflictDecision.UseRemote;
        RequestClose?.Invoke();
    }
}
