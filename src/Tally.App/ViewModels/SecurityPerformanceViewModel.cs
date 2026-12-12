using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Tally.App.Controls;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class PeriodOptionViewModel : ObservableObject
{
    public string Period { get; }
    [ObservableProperty] private bool _isSelected;
    public PeriodOptionViewModel(string period, bool isSelected)
    {
        Period = period;
        IsSelected = isSelected;
    }
}

public sealed class PerfCellViewModel
{
    public string Text { get; }
    public IBrush Brush { get; }

    public PerfCellViewModel(double? returnFraction)
    {
        if (!returnFraction.HasValue)
        {
            Text = "—";
            Brush = new SolidColorBrush(Color.Parse("#6E7075"));
        }
        else
        {
            Text = CurrencyFormatter.FormatPercent(returnFraction.Value, signed: true, decimals: 2);
            Brush = returnFraction.Value >= 0
                ? new SolidColorBrush(Color.Parse("#2D8E50"))
                : new SolidColorBrush(Color.Parse("#E05252"));
        }
    }
}

public sealed class PerfHeaderColumnViewModel
{
    public string SecurityId { get; }
    public string Ticker { get; }
    public IBrush ColorBrush { get; }

    public PerfHeaderColumnViewModel(string securityId, string ticker, IBrush colorBrush)
    {
        SecurityId = securityId;
        Ticker = ticker;
        ColorBrush = colorBrush;
    }
}

public sealed class PerfTableRowViewModel
{
    public string Period { get; }
    public IReadOnlyList<PerfCellViewModel> Cells { get; }

    public PerfTableRowViewModel(string period, IReadOnlyList<PerfCellViewModel> cells)
    {
        Period = period;
        Cells = cells;
    }
}

public sealed partial class SecurityPerformanceViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly PriceRefreshService _priceRefresh;
    private readonly INotificationService _notifications;

    public ObservableCollection<PeriodOptionViewModel> PeriodOptions { get; } = [];
    public ObservableCollection<PerfHeaderColumnViewModel> TableHeaders { get; } = [];
    public ObservableCollection<PerfTableRowViewModel> TableRows { get; } = [];

    [ObservableProperty] private string _selectedPeriod = "1Y";
    [ObservableProperty] private bool _isRefreshing;

    [ObservableProperty] private ISeries[] _chartSeries = [];
    [ObservableProperty] private Axis[] _chartXAxes = [];
    [ObservableProperty] private Axis[] _chartYAxes = [];
    [ObservableProperty] private RectangularSection[] _chartSections = [];
    [ObservableProperty] private ChartLegendItem[] _legendItems = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _chartTooltipProvider;

    public SecurityPerformanceViewModel(
        SecuritiesStore store,
        PriceRefreshService priceRefresh,
        INotificationService notifications)
    {
        _store = store;
        _priceRefresh = priceRefresh;
        _notifications = notifications;

        foreach (var p in SecurityPerformance.ChartPeriods)
        {
            PeriodOptions.Add(new PeriodOptionViewModel(p, p == SelectedPeriod));
        }

        _store.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    [RelayCommand]
    private void SelectPeriod(string period)
    {
        SelectedPeriod = period;
        foreach (var opt in PeriodOptions) opt.IsSelected = opt.Period == period;
        Refresh();
    }

    [RelayCommand]
    private async Task RefreshPricesAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        try
        {
            var (count, errors) = await _priceRefresh.RefreshPerformancePricesAsync();
            if (errors.Count > 0)
                _notifications.ShowWarning("Performance Refresh Warnings", $"Refreshed {count} security(s). Errors: {string.Join("; ", errors)}");
            else
                _notifications.ShowSuccess("Performance Refreshed", $"Updated daily & intraday prices for {count} security(s).");
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(BuildView);
    }

    private void BuildView()
    {
        var active = SecurityPerformance.GetActiveSecurities(_store.Securities, _store.SecurityTransactions);
        var dailyBySec = _store.SecurityPerformancePrices
            .GroupBy(p => p.SecurityId)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var intradayBySec = _store.SecurityPerformanceIntradayPrices
            .GroupBy(p => p.SecurityId)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var perSecSeries = new List<(Security Sec, string Hex, IBrush Brush, Dictionary<string, double> PointMap)>();
        var timelineSet = new SortedSet<string>(StringComparer.Ordinal);
        var legendList = new List<ChartLegendItem>();

        TableHeaders.Clear();

        for (int i = 0; i < active.Count; i++)
        {
            var sec = active[i];
            var hex = ChartHelpers.SecurityPerformancePalette[i % ChartHelpers.SecurityPerformancePalette.Length];
            var brush = ChartHelpers.ParseBrush(hex);
            legendList.Add(new ChartLegendItem(brush, sec.Ticker));
            TableHeaders.Add(new PerfHeaderColumnViewModel(sec.Id, sec.Ticker, brush));

            dailyBySec.TryGetValue(sec.Id, out var daily);
            intradayBySec.TryGetValue(sec.Id, out var intraday);
            var meta = _store.GetPerformanceMetadata(sec.Id);

            var pts = SecurityPerformance.ComputeSeriesForPeriod(
                SelectedPeriod,
                daily ?? [],
                intraday ?? [],
                meta?.InceptionDate);

            var map = new Dictionary<string, double>(pts.Count, StringComparer.Ordinal);
            foreach (var pt in pts)
            {
                map[pt.Label] = pt.ReturnFraction * 100.0;
                timelineSet.Add(pt.Label);
            }
            perSecSeries.Add((sec, hex, brush, map));
        }

        LegendItems = legendList.ToArray();

        var timeline = timelineSet.ToList();
        var liveSeries = new List<ISeries>(perSecSeries.Count);
        var alignedSeries = new List<(string Ticker, IBrush Brush, double?[] Values)>(perSecSeries.Count);

        double minPct = 0, maxPct = 0;
        bool hasAnyVal = false;

        foreach (var (sec, hex, brush, map) in perSecSeries)
        {
            var vals = new double?[timeline.Count];
            double? lastKnown = null;
            for (int idx = 0; idx < timeline.Count; idx++)
            {
                if (map.TryGetValue(timeline[idx], out var v))
                {
                    vals[idx] = v;
                    lastKnown = v;
                    if (!hasAnyVal) { minPct = maxPct = v; hasAnyVal = true; }
                    else
                    {
                        if (v < minPct) minPct = v;
                        if (v > maxPct) maxPct = v;
                    }
                }
                else
                {
                    vals[idx] = lastKnown;
                }
            }

            alignedSeries.Add((sec.Ticker, brush, vals));
            liveSeries.Add(new LineSeries<double?>
            {
                Name = sec.Ticker,
                Values = vals,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor(hex), 2),
                Fill = null,
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
                LineSmoothness = 0.15
            });
        }

        ChartSeries = liveSeries.ToArray();
        var tickLabels = ChartTickCalculator.ComputeSecurityPerformanceTickLabels(timeline, SelectedPeriod);
        ChartXAxes = ChartHelpers.BuildCategoryXAxis(tickLabels, isLineChart: true, rotation: 0);
        var (yAxes, minY) = ChartHelpers.BuildPercentYAxis(minPct, maxPct);
        ChartYAxes = yAxes;

        if (SelectedPeriod is "3Y" or "5Y" && timeline.Count > 0)
        {
            var yearGroups = ChartTickCalculator.ComputeYearGroups(timeline);
            ChartSections = ChartHelpers.BuildYearBandSections(
                yearGroups,
                minX: 0,
                maxX: Math.Max(1, timeline.Count - 1),
                minY: minY).ToArray();
        }
        else
        {
            ChartSections = ChartHelpers.BuildAxisSpineSections(minX: 0, minY: minY).ToArray();
        }

        var periodSnapshot = SelectedPeriod;
        ChartTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= timeline.Count) return null;
            var header = FormatTooltipDate(timeline[idx], periodSnapshot);
            var rows = new List<ChartTooltipRow>();
            var markers = new List<ChartHoverMarker>();
            foreach (var s in alignedSeries)
            {
                var v = s.Values[idx];
                if (!v.HasValue) continue;
                rows.Add(new ChartTooltipRow(
                    s.Brush,
                    s.Ticker,
                    CurrencyFormatter.FormatPercent(v.Value / 100.0, signed: true, decimals: 2),
                    s.Brush));
                markers.Add(new ChartHoverMarker(v.Value, s.Brush));
            }
            return rows.Count > 0 ? new ChartTooltipData(header, rows, LineMarkers: markers) : null;
        };

        var tableData = SecurityPerformance.ComputePeriodTable(
            active,
            _store.SecurityTransactions,
            _store.SecurityPerformancePrices,
            _store.SecurityPerformanceIntradayPrices,
            _store.SecurityPerformanceMetadata);

        TableRows.Clear();
        foreach (var row in tableData)
        {
            var cells = active.Select(s =>
            {
                row.ReturnsBySecurityId.TryGetValue(s.Id, out var ret);
                return new PerfCellViewModel(ret);
            }).ToList();
            TableRows.Add(new PerfTableRowViewModel(row.Period, cells));
        }
    }

    private static string FormatTooltipDate(string rawLabel, string period)
    {
        if (period is "1D" or "5D" &&
            DateTimeOffset.TryParse(rawLabel, out var dto))
        {
            return dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm") + " UTC";
        }
        return rawLabel;
    }
}
