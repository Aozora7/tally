using System.Diagnostics;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Persistence;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly TallyDataService _data;
    private readonly SettingsStore _settings;
    private readonly FinanceStore _finance;
    private readonly DataDirectoryProvider _dirProvider;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;

    private CancellationTokenSource? _currencyDebounceCts;
    private bool _suppressCurrencySave;

    [ObservableProperty] private string _dataDirectoryPath = string.Empty;
    [ObservableProperty] private string _selectedFontSize = "md";
    [ObservableProperty] private bool _privacyMode;
    [ObservableProperty] private string _currencySymbol = "$";

    // Google Drive Sync section
    [ObservableProperty] private string _googleClientId = string.Empty;
    [ObservableProperty] private string _googleClientSecret = string.Empty;
    [ObservableProperty] private bool _hasEnvCredentials;
    [ObservableProperty] private bool _isDriveConnected;
    [ObservableProperty] private int _backupCount = 7;
    [ObservableProperty] private string _lastSyncedText = "Never synced";
    [ObservableProperty] private bool _isSyncBusy;
    [ObservableProperty] private bool _isConnectingDrive;

    public bool IsFontXs => SelectedFontSize == "xs";
    public bool IsFontSm => SelectedFontSize == "sm";
    public bool IsFontMd => SelectedFontSize == "md";
    public bool IsFontLg => SelectedFontSize == "lg";
    public bool IsFontXl => SelectedFontSize == "xl";

    public event Func<Task>? ConnectDriveRequested;
    public event Action? CancelConnectDriveRequested;
    public event Func<Task>? DisconnectDriveRequested;
    public event Func<Task>? SyncNowRequested;
    public event Func<Task>? ViewBackupsRequested;

    public SettingsViewModel(
        TallyDataService data,
        SettingsStore settings,
        FinanceStore finance,
        DataDirectoryProvider dirProvider,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _data = data;
        _settings = settings;
        _finance = finance;
        _dirProvider = dirProvider;
        _dialogs = dialogs;
        _notifications = notifications;

        _settings.Changed += LoadFromSettings;
        DataDirectoryPath = _dirProvider.GetDataDirectory();
        LoadFromSettings();
    }

    public override void OnNavigatedTo() => LoadFromSettings();

    private void LoadFromSettings()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SelectedFontSize = _settings.FontSize;
            OnPropertyChanged(nameof(IsFontXs));
            OnPropertyChanged(nameof(IsFontSm));
            OnPropertyChanged(nameof(IsFontMd));
            OnPropertyChanged(nameof(IsFontLg));
            OnPropertyChanged(nameof(IsFontXl));

            PrivacyMode = _settings.PrivacyMode;

            _suppressCurrencySave = true;
            CurrencySymbol = _settings.Currency;
            _suppressCurrencySave = false;

            HasEnvCredentials = _settings.HasEnvGoogleCredentials;
            if (!HasEnvCredentials)
            {
                GoogleClientId = _settings.Get("google_client_id") ?? string.Empty;
                GoogleClientSecret = _settings.Get("google_client_secret") ?? string.Empty;
            }
            IsDriveConnected = _settings.IsGoogleDriveConnected;
            BackupCount = _settings.BackupCount;
            LastSyncedText = _settings.LastSyncedAt is { Length: > 0 } ts
                ? $"Last synced: {ts}"
                : "Never synced";
        });
    }

    partial void OnPrivacyModeChanged(bool value)
    {
        if (_settings.PrivacyMode != value)
        {
            _settings.SetPrivacyMode(value);
        }
    }

    partial void OnCurrencySymbolChanged(string value)
    {
        if (_suppressCurrencySave) return;

        _currencyDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _currencyDebounceCts = cts;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, cts.Token);
                var trimmed = string.IsNullOrWhiteSpace(value) ? "$" : value.Trim();
                Dispatcher.UIThread.Post(() =>
                {
                    if (_settings.Currency != trimmed)
                    {
                        _settings.SetCurrency(trimmed);
                    }
                });
            }
            catch (TaskCanceledException) { }
        });
    }

    partial void OnBackupCountChanged(int value)
    {
        var clamped = Math.Clamp(value, 1, 30);
        if (_settings.BackupCount != clamped)
        {
            _settings.SetBackupCount(clamped);
        }
    }

    [RelayCommand]
    private void SetFontSize(string size)
    {
        _settings.SetFontSize(size);
    }

    [RelayCommand]
    private async Task ExportFullStateAsync()
    {
        var suggested = $"finance-backup-{DateTime.Now:yyyy-MM-dd}.json";
        var path = await _dialogs.SaveFileAsync("Export Full State", suggested,
        [
            new FilePickerFileType("JSON Backup") { Patterns = ["*.json"] }
        ]);

        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var state = _data.BuildExportedState(includeSensitiveSettings: false);
            var json = StateSerializer.Serialize(state, indented: true);
            await File.WriteAllTextAsync(path, json);
            _notifications.ShowSuccess("Export Complete", $"Saved backup to {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Export Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ImportFullStateAsync()
    {
        var path = await _dialogs.OpenFileAsync("Import Full State",
        [
            new FilePickerFileType("JSON Backup") { Patterns = ["*.json"] }
        ]);

        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var json = await File.ReadAllTextAsync(path);
            var state = StateSerializer.Deserialize(json);

            var summary =
                $"Backup exported at: {state.ExportedAt}\n" +
                $"Format version: v{state.Version}\n\n" +
                $"• Categories: {state.Categories.Count}\n" +
                $"• Accounts: {state.Accounts.Count}\n" +
                $"• Transactions: {state.Transactions.Count}\n" +
                $"• Triage Queue: {state.TriageTransactions.Count}\n" +
                $"• Rules: {state.Rules.Count}\n" +
                $"• Settings: {state.Settings?.Count ?? 0}\n" +
                $"• Securities: {state.Securities?.Count ?? 0}\n" +
                $"• Trades: {state.SecurityTransactions?.Count ?? 0}\n" +
                $"• Monthly Prices: {state.SecurityPriceCache?.Count ?? 0}\n" +
                $"• Daily Perf Prices: {state.SecurityPerformancePrices?.Count ?? 0}\n" +
                $"• Intraday Prices: {state.SecurityPerformanceIntradayPrices?.Count ?? 0}\n\n" +
                "This will replace all existing local data (OAuth credentials are preserved).";

            var confirmed = await _dialogs.ConfirmAsync("Import & Replace All Data", summary, "Import & Replace", isDanger: true);
            if (!confirmed) return;

            await _data.ImportFullStateAsync(state);
            _notifications.ShowSuccess("Import Complete", $"Imported {state.Transactions.Count} transactions and {state.SecurityTransactions?.Count ?? 0} trades.");
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Import Failed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task ClearTransactionsAsync()
    {
        if (!await _dialogs.ConfirmAsync(
            "Clear Transactions",
            $"Delete all {_finance.Transactions.Count} transactions? Categories, accounts, rules, and securities will be kept.",
            "Clear Transactions",
            isDanger: true))
        {
            return;
        }

        _finance.ClearTransactions();
        _notifications.ShowInfo("Transactions Cleared", "All banking transactions have been removed.");
    }

    [RelayCommand]
    private async Task ClearTriageAsync()
    {
        if (!await _dialogs.ConfirmAsync(
            "Clear Triage Queue",
            $"Delete all {_finance.TriageTransactions.Count} pending triage transactions?",
            "Clear Triage",
            isDanger: true))
        {
            return;
        }

        _finance.ClearTriage();
        _notifications.ShowInfo("Triage Cleared", "All triage transactions have been removed.");
    }

    [RelayCommand]
    private async Task ClearAllDataAsync()
    {
        if (!await _dialogs.ConfirmAsync(
            "Clear All Data",
            "Permanently delete ALL banking data, securities, trades, caches, and display settings? Google Drive OAuth credentials will be preserved.",
            "Clear All Data",
            isDanger: true))
        {
            return;
        }

        await _data.ClearAllDataAsync();
        _notifications.ShowWarning("All Data Cleared", "Local database has been reset.");
    }

    [RelayCommand]
    private void OpenDataDirectory()
    {
        try
        {
            var dir = _dirProvider.GetDataDirectory();
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Open Folder Failed", ex.Message);
        }
    }

    [RelayCommand]
    private void SaveGoogleCredentials()
    {
        if (HasEnvCredentials) return;
        _settings.SetGoogleCredentials(GoogleClientId, GoogleClientSecret);
        _notifications.ShowSuccess("Credentials Saved", "Google OAuth credentials saved locally.");
    }

    [RelayCommand]
    private async Task ConnectDriveAsync()
    {
        if (ConnectDriveRequested is not null)
        {
            await ConnectDriveRequested.Invoke();
        }
    }

    [RelayCommand]
    private void CancelConnectDrive()
    {
        CancelConnectDriveRequested?.Invoke();
    }

    [RelayCommand]
    private async Task DisconnectDriveAsync()
    {
        if (DisconnectDriveRequested is not null)
        {
            await DisconnectDriveRequested.Invoke();
        }
    }

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        if (SyncNowRequested is not null)
        {
            await SyncNowRequested.Invoke();
        }
    }

    [RelayCommand]
    private async Task ViewBackupsAsync()
    {
        if (ViewBackupsRequested is not null)
        {
            await ViewBackupsRequested.Invoke();
        }
    }
}
