using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels.Modals;

public sealed class PriceCacheRowViewModel
{
    public SecurityPriceCacheEntry Entry { get; }
    public string YearMonth => Entry.YearMonth;
    public long Price => Entry.Price;
    public string PriceDisplay { get; }
    public string FinalLabel => Entry.Final ? "Final" : "Provisional";
    public bool IsFinal => Entry.Final;

    public PriceCacheRowViewModel(SecurityPriceCacheEntry entry, string currency)
    {
        Entry = entry;
        PriceDisplay = SecuritiesMath.PriceToDisplay(entry.Price, currency);
    }
}

public sealed partial class PriceCacheViewModel : ObservableObject
{
    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private readonly Security _security;

    public string Title => $"Price Cache — {_security.Ticker}";
    public ObservableCollection<PriceCacheRowViewModel> Rows { get; } = [];

    [ObservableProperty] private string _newYearMonth = DateTime.Now.ToString("yyyy-MM");
    [ObservableProperty] private string _newPrice = string.Empty;
    [ObservableProperty] private bool _newIsFinal = true;
    [ObservableProperty] private string? _error;

    public event Action? RequestClose;

    public PriceCacheViewModel(SecuritiesStore store, SettingsStore settings, Security security)
    {
        _store = store;
        _settings = settings;
        _security = security;
        Refresh();
    }

    private void Refresh()
    {
        var currency = _settings.Currency;
        var entries = _store.SecurityPriceCache
            .Where(c => c.SecurityId == _security.Id)
            .OrderByDescending(c => c.YearMonth, StringComparer.Ordinal)
            .ToList();

        Rows.Clear();
        foreach (var e in entries) Rows.Add(new PriceCacheRowViewModel(e, currency));
    }

    [RelayCommand]
    private void AddOrOverride()
    {
        var ym = NewYearMonth.Trim();
        if (!Regex.IsMatch(ym, @"^\d{4}-(0[1-9]|1[0-2])$"))
        {
            Error = "Month must be formatted as YYYY-MM (e.g. 2026-05).";
            return;
        }

        if (!decimal.TryParse(NewPrice.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var priceDec) || priceDec < 0)
        {
            Error = "Enter a valid non-negative price (e.g. 123.45).";
            return;
        }

        Error = null;
        _store.SetSecurityPriceEntries(
        [
            new SecurityPriceCacheEntry
            {
                Id = $"{_security.Id}_{ym}",
                SecurityId = _security.Id,
                YearMonth = ym,
                Price = SecuritiesMath.ToScaledPrice(priceDec),
                Final = NewIsFinal
            }
        ]);

        NewPrice = string.Empty;
        Refresh();
    }

    [RelayCommand]
    private void DeleteEntry(PriceCacheRowViewModel row)
    {
        _store.DeletePriceCacheEntry(row.Entry.Id);
        Refresh();
    }

    [RelayCommand]
    private void Close() => RequestClose?.Invoke();
}
