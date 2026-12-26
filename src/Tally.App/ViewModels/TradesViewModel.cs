using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class TradeRowViewModel
{
    public SecurityTransaction Trade { get; }
    public string Date => Trade.Date;
    public string TypeLabel => Trade.Type.ToString();
    public bool IsBuy => Trade.Type == SecurityTransactionType.Buy;
    public IBrush TypeBg { get; }
    public IBrush TypeFg { get; }
    public string Ticker { get; }
    public long Units => Trade.Units;
    public long PricePerUnit => Trade.PricePerUnit;
    public long Fees => Trade.Fees;
    public long TotalCents { get; }
    public string UnitsDisplay { get; }
    public string PriceDisplay { get; }
    public string FeesDisplay { get; }
    public string TotalDisplay { get; }

    public TradeRowViewModel(
        SecurityTransaction trade,
        string ticker,
        string currency,
        bool privacyMode)
    {
        Trade = trade;
        Ticker = ticker;
        TotalCents = SecuritiesMath.TxnTotalCents(trade);
        (TypeBg, TypeFg) = trade.Type == SecurityTransactionType.Buy
            ? (new SolidColorBrush(Color.Parse("#192E22")), new SolidColorBrush(Color.Parse("#52C478")))
            : (new SolidColorBrush(Color.Parse("#331B1B")), new SolidColorBrush(Color.Parse("#E06666")));

        UnitsDisplay = SecuritiesMath.UnitsToDisplay(trade.Units, privacyMode);
        PriceDisplay = SecuritiesMath.PriceToDisplay(trade.PricePerUnit, currency);
        FeesDisplay = CurrencyFormatter.FormatDecimal(SecuritiesMath.FromScaledPrice(trade.Fees), currency, noCents: false);
        TotalDisplay = CurrencyFormatter.FormatCents(TotalCents, currency, noCents: false, privacyMode: privacyMode);
    }
}

public sealed partial class TradesViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private readonly IDialogService _dialogs;
    private readonly INotificationService _notifications;

    public ObservableCollection<TradeRowViewModel> Rows { get; } = [];
    public ObservableCollection<Security> Securities { get; } = [];
    public ObservableCollection<FilterOption> FilterSecurityOptions { get; } = [];
    public IReadOnlyList<SecurityTransactionType> TradeTypes { get; } =
        [SecurityTransactionType.Buy, SecurityTransactionType.Sell];

    private static readonly FilterOption AllSecuritiesOption = new(null, "All Securities");
    private bool _suppressFilterRefresh;

    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private FilterOption? _filterSecurity = AllSecuritiesOption;
    [ObservableProperty] private string _filterType = "All"; // All | Buy | Sell

    public bool IsFilterAll => FilterType == "All";
    public bool IsFilterBuy => FilterType == "Buy";
    public bool IsFilterSell => FilterType == "Sell";

    // Add/Edit editor
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private string _editorTitle = "Add Trade";
    [ObservableProperty] private string? _editingId;
    [ObservableProperty] private string _editorDate = DateTime.Now.ToString("yyyy-MM-dd");
    [ObservableProperty] private SecurityTransactionType _editorType = SecurityTransactionType.Buy;
    [ObservableProperty] private Security? _editorSecurity;
    [ObservableProperty] private string _editorUnits = string.Empty;
    [ObservableProperty] private string _editorPrice = string.Empty;
    [ObservableProperty] private string _editorFees = "0";
    [ObservableProperty] private string? _editorError;

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressFilterRefresh) ApplyFilters();
    }

    partial void OnFilterSecurityChanged(FilterOption? value)
    {
        if (!_suppressFilterRefresh) ApplyFilters();
    }

    public TradesViewModel(
        SecuritiesStore store,
        SettingsStore settings,
        IDialogService dialogs,
        INotificationService notifications)
    {
        _store = store;
        _settings = settings;
        _dialogs = dialogs;
        _notifications = notifications;

        _store.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    [RelayCommand]
    private void SetTypeFilter(string type)
    {
        FilterType = type;
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterBuy));
        OnPropertyChanged(nameof(IsFilterSell));
        ApplyFilters();
    }

    public void FilterBySecurityId(string securityId)
    {
        if (FilterSecurityOptions.Count == 0)
            SyncCollections();

        _suppressFilterRefresh = true;
        try
        {
            SearchText = string.Empty;
            FilterType = "All";
            OnPropertyChanged(nameof(IsFilterAll));
            OnPropertyChanged(nameof(IsFilterBuy));
            OnPropertyChanged(nameof(IsFilterSell));
            FilterSecurity = FilterSecurityOptions.FirstOrDefault(o => o.Id == securityId) ?? AllSecuritiesOption;
        }
        finally
        {
            _suppressFilterRefresh = false;
        }
        ApplyFilters();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        _suppressFilterRefresh = true;
        try
        {
            SearchText = string.Empty;
            FilterSecurity = AllSecuritiesOption;
            FilterType = "All";
            OnPropertyChanged(nameof(IsFilterAll));
            OnPropertyChanged(nameof(IsFilterBuy));
            OnPropertyChanged(nameof(IsFilterSell));
        }
        finally
        {
            _suppressFilterRefresh = false;
        }
        ApplyFilters();
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SyncCollections();
            ApplyFilters();
        });
    }

    private void SyncCollections()
    {
        _suppressFilterRefresh = true;
        try
        {
            var selSecId = FilterSecurity?.Id;
            Securities.Clear();
            foreach (var s in _store.Securities.OrderBy(s => s.Ticker, StringComparer.OrdinalIgnoreCase))
                Securities.Add(s);

            FilterSecurityOptions.Clear();
            FilterSecurityOptions.Add(AllSecuritiesOption);
            foreach (var s in Securities)
                FilterSecurityOptions.Add(new FilterOption(s.Id, s.Ticker));

            FilterSecurity = FilterSecurityOptions.FirstOrDefault(o => o.Id == selSecId) ?? AllSecuritiesOption;
        }
        finally
        {
            _suppressFilterRefresh = false;
        }
    }

    private void ApplyFilters()
    {
        var secMap = _store.Securities.ToDictionary(s => s.Id, s => s.Ticker, StringComparer.Ordinal);
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;
        var q = SearchText.Trim();

        Rows.Clear();
        foreach (var t in _store.SecurityTransactions.OrderByDescending(x => x.Date, StringComparer.Ordinal))
        {
            if (FilterSecurity?.Id is not null && t.SecurityId != FilterSecurity.Id) continue;
            if (FilterType == "Buy" && t.Type != SecurityTransactionType.Buy) continue;
            if (FilterType == "Sell" && t.Type != SecurityTransactionType.Sell) continue;

            var ticker = secMap.TryGetValue(t.SecurityId, out var tk) ? tk : "(Unknown)";
            if (!string.IsNullOrEmpty(q) &&
                !ticker.Contains(q, StringComparison.OrdinalIgnoreCase) &&
                !t.Date.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Rows.Add(new TradeRowViewModel(t, ticker, currency, privacy));
        }
    }

    [RelayCommand]
    private void OpenAdd()
    {
        EditingId = null;
        EditorTitle = "Add Trade";
        EditorDate = DateTime.Now.ToString("yyyy-MM-dd");
        EditorType = SecurityTransactionType.Buy;
        EditorSecurity = Securities.FirstOrDefault();
        EditorUnits = string.Empty;
        EditorPrice = string.Empty;
        EditorFees = "0";
        EditorError = null;
        IsEditorOpen = true;
    }

    [RelayCommand]
    private void OpenEdit(TradeRowViewModel row)
    {
        var t = row.Trade;
        EditingId = t.Id;
        EditorTitle = "Edit Trade";
        EditorDate = t.Date;
        EditorType = t.Type;
        EditorSecurity = Securities.FirstOrDefault(s => s.Id == t.SecurityId);
        // Raw decimal values ONLY — never privacy-masked!
        EditorUnits = SecuritiesMath.FromScaledUnits(t.Units).ToString("0.####", CultureInfo.InvariantCulture);
        EditorPrice = SecuritiesMath.FromScaledPrice(t.PricePerUnit).ToString("0.####", CultureInfo.InvariantCulture);
        EditorFees = SecuritiesMath.FromScaledPrice(t.Fees).ToString("0.####", CultureInfo.InvariantCulture);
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
        var parsedDate = BankCsvParser.ParseDate(EditorDate);
        if (parsedDate is null)
        {
            EditorError = "Invalid date (expected YYYY-MM-DD).";
            return;
        }
        if (EditorSecurity is null)
        {
            EditorError = "Select a security.";
            return;
        }
        if (!SecuritiesCsvParser.TryParseDecimalFlexible(EditorUnits, out var units) || units <= 0)
        {
            EditorError = "Units must be a positive number.";
            return;
        }
        if (!SecuritiesCsvParser.TryParseDecimalFlexible(EditorPrice, out var price) || price < 0)
        {
            EditorError = "Price must be a valid non-negative number.";
            return;
        }
        decimal fees = 0m;
        if (!string.IsNullOrWhiteSpace(EditorFees) &&
            (!SecuritiesCsvParser.TryParseDecimalFlexible(EditorFees, out fees) || fees < 0))
        {
            EditorError = "Fees must be a valid non-negative number.";
            return;
        }

        var trade = new SecurityTransaction
        {
            Id = EditingId ?? Guid.NewGuid().ToString(),
            Date = parsedDate,
            Type = EditorType,
            SecurityId = EditorSecurity.Id,
            Units = SecuritiesMath.ToScaledUnits(units),
            PricePerUnit = SecuritiesMath.ToScaledPrice(price),
            Fees = SecuritiesMath.ToScaledPrice(fees)
        };

        if (EditingId is null)
        {
            _store.AddTrade(trade);
            _notifications.ShowSuccess("Trade Added", $"{trade.Type} {EditorSecurity.Ticker}");
        }
        else
        {
            _store.UpdateTrade(trade);
            _notifications.ShowSuccess("Trade Updated", $"{trade.Type} {EditorSecurity.Ticker}");
        }

        IsEditorOpen = false;
    }

    [RelayCommand]
    private void DeleteRow(TradeRowViewModel row)
    {
        var deleted = row.Trade;
        _store.DeleteTrade(deleted.Id);
        _notifications.ShowUndo("Trade Deleted", $"{row.TypeLabel} {row.Ticker} ({row.Date})", () => _store.AddTrade(deleted));
    }

    [RelayCommand]
    private async Task ImportTradesAsync()
    {
        var path = await _dialogs.OpenFileAsync("Import Trades CSV / TSV",
        [
            new FilePickerFileType("CSV / TSV / TXT") { Patterns = ["*.csv", "*.tsv", "*.txt"] }
        ]);
        if (string.IsNullOrWhiteSpace(path)) return;

        try
        {
            var content = await File.ReadAllTextAsync(path);
            var parsed = SecuritiesCsvParser.Parse(content, _store.Securities);
            if (parsed.ValidRows.Count == 0)
            {
                var errMsg = parsed.Errors.Count > 0 ? string.Join("\n", parsed.Errors.Take(5).Select(e => $"Row {e.RowNumber}: {e.Message}")) : "No valid trade rows found.";
                await _dialogs.ShowMessageAsync("Trade Import Failed", errMsg);
                return;
            }

            var newSecNote = parsed.NewTickers.Count > 0
                ? $"\nNew securities to auto-create: {string.Join(", ", parsed.NewTickers)}"
                : "";
            var errNote = parsed.Errors.Count > 0
                ? $"\nSkipped invalid rows: {parsed.Errors.Count}"
                : "";

            var confirmed = await _dialogs.ConfirmAsync(
                "Confirm Trade Import",
                $"Ready to import {parsed.ValidRows.Count} trade(s).{newSecNote}{errNote}\n\nProceed?",
                $"Import {parsed.ValidRows.Count} Trades");

            if (!confirmed) return;

            var secByTicker = _store.Securities.ToDictionary(s => s.Ticker, StringComparer.OrdinalIgnoreCase);
            foreach (var ticker in parsed.NewTickers)
            {
                if (!secByTicker.ContainsKey(ticker))
                {
                    var created = _store.AddSecurity(ticker);
                    secByTicker[created.Ticker] = created;
                }
            }

            var tradesToAdd = parsed.ValidRows.Select(r => new SecurityTransaction
            {
                Id = Guid.NewGuid().ToString(),
                Date = r.Date,
                Type = r.Type,
                SecurityId = secByTicker[r.Ticker].Id,
                Units = r.Units,
                PricePerUnit = r.PricePerUnit,
                Fees = r.Fees
            }).ToList();

            _store.AddTrades(tradesToAdd);
            _notifications.ShowSuccess("Trades Imported", $"Imported {tradesToAdd.Count} trade(s).");
        }
        catch (Exception ex)
        {
            _notifications.ShowError("Import Failed", ex.Message);
        }
    }
}
