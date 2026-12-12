using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.App.ViewModels.Modals;
using Tally.App.Views.Modals;
using Tally.Core.Models;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class SecurityRowViewModel : ObservableObject
{
    public Security Security { get; }
    public string Ticker => Security.Ticker;
    public string Isin => Security.Isin ?? "";
    public string Label => Security.Label ?? "";
    public int CachedMonthCount { get; }
    [ObservableProperty] private bool _isFetching;

    public SecurityRowViewModel(Security security, int cachedMonthCount)
    {
        Security = security;
        CachedMonthCount = cachedMonthCount;
    }
}

public sealed partial class SecuritiesViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private readonly PriceRefreshService _priceRefresh;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;

    public ObservableCollection<SecurityRowViewModel> Rows { get; } = [];

    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = "Add Security";
    [ObservableProperty] private string? _editingId;
    [ObservableProperty] private string _editorTicker = string.Empty;
    [ObservableProperty] private string _editorIsin = string.Empty;
    [ObservableProperty] private string _editorLabel = string.Empty;
    [ObservableProperty] private string? _editorError;

    public SecuritiesViewModel(
        SecuritiesStore store,
        SettingsStore settings,
        PriceRefreshService priceRefresh,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _store = store;
        _settings = settings;
        _priceRefresh = priceRefresh;
        _dialogs = dialogs;
        _notifications = notifications;

        _store.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var counts = _store.SecurityPriceCache
                .GroupBy(c => c.SecurityId)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

            Rows.Clear();
            foreach (var s in _store.Securities.OrderBy(s => s.Ticker, StringComparer.OrdinalIgnoreCase))
            {
                Rows.Add(new SecurityRowViewModel(s, counts.TryGetValue(s.Id, out var c) ? c : 0));
            }
        });
    }

    [RelayCommand]
    private void OpenAdd()
    {
        EditingId = null;
        EditorTitle = "Add Security";
        EditorTicker = string.Empty;
        EditorIsin = string.Empty;
        EditorLabel = string.Empty;
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEdit(SecurityRowViewModel row)
    {
        EditingId = row.Security.Id;
        EditorTitle = "Edit Security";
        EditorTicker = row.Security.Ticker;
        EditorIsin = row.Security.Isin ?? string.Empty;
        EditorLabel = row.Security.Label ?? string.Empty;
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
        if (string.IsNullOrWhiteSpace(EditorTicker))
        {
            EditorError = "Ticker symbol is required (e.g. IWDA.AS).";
            return;
        }

        if (EditingId is null)
        {
            _store.AddSecurity(EditorTicker, EditorIsin, EditorLabel);
            _notifications.ShowSuccess("Security Added", $"Added '{EditorTicker.Trim()}'.");
        }
        else
        {
            _store.UpdateSecurity(new Security
            {
                Id = EditingId,
                Ticker = EditorTicker.Trim(),
                Isin = string.IsNullOrWhiteSpace(EditorIsin) ? null : EditorIsin.Trim(),
                Label = string.IsNullOrWhiteSpace(EditorLabel) ? null : EditorLabel.Trim()
            });
            _notifications.ShowSuccess("Security Updated", $"Saved changes to '{EditorTicker.Trim()}'.");
        }

        IsEditorOpen = false;
    }

    [RelayCommand]
    private async Task FetchPricesAsync(SecurityRowViewModel row)
    {
        if (row.IsFetching) return;
        row.IsFetching = true;
        try
        {
            var (count, errors) = await _priceRefresh.FetchMonthlyAndCurrentForSecurityAsync(row.Security);
            if (errors.Count > 0)
                _notifications.ShowWarning($"Fetch {row.Ticker}", $"Updated {count} price(s) with errors: {string.Join("; ", errors)}");
            else
                _notifications.ShowSuccess($"Fetched {row.Ticker}", $"Updated {count} monthly/current price entry(s).");
        }
        finally
        {
            row.IsFetching = false;
        }
    }

    [RelayCommand]
    private async Task OpenPriceCacheAsync(SecurityRowViewModel row)
    {
        var vm = new PriceCacheViewModel(_store, _settings, row.Security);
        var modal = new PriceCacheModal(vm);
        await _dialogs.ShowModalAsync<object>(modal);
    }

    [RelayCommand]
    private async Task DeleteAsync(SecurityRowViewModel row)
    {
        int trades = _store.CountTradesForSecurity(row.Security.Id);
        var msg = trades > 0
            ? $"'{row.Ticker}' is referenced by {trades} trade(s). Deleting it will also delete all cached prices for this security. Delete anyway?"
            : $"Delete security '{row.Ticker}' and its cached prices?";

        if (!await _dialogs.ConfirmAsync("Delete Security", msg, "Delete", isDanger: true))
            return;

        _store.DeleteSecurity(row.Security.Id);
        _notifications.ShowInfo("Security Deleted", $"Removed '{row.Ticker}'.");
    }
}
