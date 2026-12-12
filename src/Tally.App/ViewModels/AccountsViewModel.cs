using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class AccountRowViewModel
{
    public Account Account { get; }
    public string Name => Account.Name;
    public bool IsDefault => Account.IsDefault;
    public long BalanceCents { get; }
    public string BalanceDisplay { get; }
    public IBrush BalanceBrush { get; }

    public AccountRowViewModel(Account account, long balanceCents, string currency, bool privacyMode)
    {
        Account = account;
        BalanceCents = balanceCents;
        BalanceDisplay = CurrencyFormatter.FormatCents(balanceCents, currency, noCents: false, privacyMode: privacyMode);
        BalanceBrush = balanceCents >= 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : new SolidColorBrush(Color.Parse("#E05252"));
    }
}

public sealed partial class AccountsViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;

    public ObservableCollection<AccountRowViewModel> Rows { get; } = [];

    // Inline editor panel state
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = "Add Account";
    [ObservableProperty] private string? _editingAccountId;
    [ObservableProperty] private string _editorName = string.Empty;
    [ObservableProperty] private bool _editorIsDefault;
    [ObservableProperty] private string? _editorError;

    public AccountsViewModel(
        FinanceStore finance,
        SettingsStore settings,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _finance = finance;
        _settings = settings;
        _dialogs = dialogs;
        _notifications = notifications;

        _finance.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var balances = TransactionAnalytics.ComputeAccountBalances(_finance.Transactions, _finance.Accounts);
            var currency = _settings.Currency;
            var privacy = _settings.PrivacyMode;

            Rows.Clear();
            foreach (var b in balances)
            {
                Rows.Add(new AccountRowViewModel(b.Account, b.BalanceCents, currency, privacy));
            }
        });
    }

    [RelayCommand]
    private void OpenAdd()
    {
        EditingAccountId = null;
        EditorTitle = "Add Account";
        EditorName = string.Empty;
        EditorIsDefault = _finance.Accounts.Count == 0;
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEdit(AccountRowViewModel row)
    {
        EditingAccountId = row.Account.Id;
        EditorTitle = "Edit Account";
        EditorName = row.Account.Name;
        EditorIsDefault = row.Account.IsDefault;
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        IsEditorOpen = false;
        EditorError = null;
    }

    [RelayCommand]
    private void SaveEdit()
    {
        if (string.IsNullOrWhiteSpace(EditorName))
        {
            EditorError = "Account name is required.";
            return;
        }

        if (EditingAccountId is null)
        {
            _finance.AddAccount(EditorName, EditorIsDefault);
            _notifications.ShowSuccess("Account Added", $"Created account '{EditorName.Trim()}'.");
        }
        else
        {
            _finance.UpdateAccount(new Account
            {
                Id = EditingAccountId,
                Name = EditorName.Trim(),
                IsDefault = EditorIsDefault
            });
            _notifications.ShowSuccess("Account Updated", $"Saved changes to '{EditorName.Trim()}'.");
        }

        IsEditorOpen = false;
    }

    [RelayCommand]
    private async Task DeleteAsync(AccountRowViewModel row)
    {
        int refs = _finance.CountAccountReferences(row.Account.Id);
        if (refs > 0)
        {
            await _dialogs.ShowMessageAsync(
                "Cannot Delete Account",
                $"'{row.Name}' is referenced by {refs} transaction(s) (as account or transfer target). Reassign or delete those transactions first.");
            return;
        }

        if (!await _dialogs.ConfirmAsync(
            "Delete Account",
            $"Delete account '{row.Name}'?",
            "Delete",
            isDanger: true))
        {
            return;
        }

        _finance.DeleteAccount(row.Account.Id);
        _notifications.ShowInfo("Account Deleted", $"Removed '{row.Name}'.");
    }
}
