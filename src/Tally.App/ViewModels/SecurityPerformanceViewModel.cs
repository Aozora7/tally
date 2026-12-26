using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using Tally.App.Controls;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class FocusTickerOptionViewModel : ObservableObject
{
    public string? SecurityId { get; } // null = All
    public string Label { get; }
    [ObservableProperty] private bool _isSelected;

    public FocusTickerOptionViewModel(string? securityId, string label, bool isSelected)
    {
        SecurityId = securityId;
        Label = label;
        IsSelected = isSelected;
    }
}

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

public sealed class RiskMetricRowViewModel
{
    public string Label { get; }
    public IBrush ColorBrush { get; }
    public double TotalReturn { get; }
    public double AnnualizedVolatility { get; }
    public double MaxDrawdown { get; }
    public double ReturnToVolatility { get; }
    public int TradingDays { get; }

    public string TotalReturnDisplay { get; }
    public IBrush TotalReturnBrush { get; }
    public string VolatilityDisplay { get; }
    public string MaxDrawdownDisplay { get; }
    public string ReturnToVolatilityDisplay { get; }
    public string TradingDaysDisplay { get; }

    public RiskMetricRowViewModel(SecurityRiskMetricRow row, IBrush colorBrush)
    {
        var green = ChartHelpers.ParseBrush("#2D8E50");
        var red = ChartHelpers.ParseBrush("#E05252");
        var muted = ChartHelpers.ParseBrush("#909296");

        Label = row.Label;
        ColorBrush = colorBrush;
        TotalReturn = row.TotalReturn ?? double.NegativeInfinity;
        AnnualizedVolatility = row.AnnualizedVolatility ?? -1;
        MaxDrawdown = row.MaxDrawdown ?? 1;
        ReturnToVolatility = row.ReturnToVolatility ?? double.NegativeInfinity;
        TradingDays = row.ObservationCount;

        TotalReturnDisplay = row.TotalReturn.HasValue
            ? CurrencyFormatter.FormatPercent(row.TotalReturn.Value, signed: true, decimals: 2)
            : "—";
        TotalReturnBrush = row.TotalReturn.HasValue
            ? (row.TotalReturn.Value >= 0 ? green : red)
            : muted;

        VolatilityDisplay = row.AnnualizedVolatility.HasValue
            ? CurrencyFormatter.FormatPercent(row.AnnualizedVolatility.Value, signed: false, decimals: 2)
            : "—";
        MaxDrawdownDisplay = row.MaxDrawdown.HasValue
            ? CurrencyFormatter.FormatPercent(row.MaxDrawdown.Value, signed: false, decimals: 2)
            : "—";
        ReturnToVolatilityDisplay = row.ReturnToVolatility.HasValue
            ? row.ReturnToVolatility.Value.ToString("0.00", CultureInfo.InvariantCulture)
            : "—";
        TradingDaysDisplay = row.ObservationCount.ToString("N0", CultureInfo.InvariantCulture);
    }
}

public sealed class CorrelationCellViewModel
{
    public string Text { get; }
    public IBrush Background { get; }
    public IBrush Foreground { get; }

    public CorrelationCellViewModel(double? value, bool isDiagonal)
    {
        if (isDiagonal)
        {
            Text = "1.00";
            Background = new SolidColorBrush(Color.Parse("#25262B"));
            Foreground = new SolidColorBrush(Color.Parse("#6E7075"));
            return;
        }

        if (!value.HasValue)
        {
            Text = "—";
            Background = Brushes.Transparent;
            Foreground = new SolidColorBrush(Color.Parse("#6E7075"));
            return;
        }

        double v = value.Value;
        Text = v.ToString("0.00", CultureInfo.InvariantCulture);

        if (v >= 0.80)
        {
            Background = new SolidColorBrush(Color.Parse("#3A2424"));
            Foreground = new SolidColorBrush(Color.Parse("#E88080"));
        }
        else if (v >= 0.50)
        {
            Background = new SolidColorBrush(Color.Parse("#332C1E"));
            Foreground = new SolidColorBrush(Color.Parse("#DFA638"));
        }
        else if (v <= 0.15)
        {
            Background = new SolidColorBrush(Color.Parse("#192E22"));
            Foreground = new SolidColorBrush(Color.Parse("#52C478"));
        }
        else
        {
            Background = new SolidColorBrush(Color.Parse("#1F2329"));
            Foreground = new SolidColorBrush(Color.Parse("#C1C2C5"));
        }
    }
}

public sealed class CorrelationRowViewModel
{
    public string Label { get; }
    public IReadOnlyList<CorrelationCellViewModel> Cells { get; }

    public CorrelationRowViewModel(string label, IReadOnlyList<CorrelationCellViewModel> cells)
    {
        Label = label;
        Cells = cells;
    }
}

public sealed partial class SecurityPerformanceViewModel : ViewModelBase
{
    private const string PortfolioSeriesKey = "__PORTFOLIO__";
    private const string PortfolioColorHex = "#E9ECEF";

    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private readonly PriceRefreshService _priceRefresh;
    private readonly INotificationService _notifications;

    private DailyPortfolioResult? _cachedDailyPortfolio;
    private bool _isDataDirty = true;
    private bool _isActiveView;
    private int _computeGeneration;

    public ObservableCollection<PeriodOptionViewModel> PeriodOptions { get; } = [];
    public ObservableCollection<FocusTickerOptionViewModel> FocusOptions { get; } = [];
    public ObservableCollection<PerfHeaderColumnViewModel> TableHeaders { get; } = [];
    public ObservableCollection<PerfTableRowViewModel> TableRows { get; } = [];
    public ObservableCollection<RiskMetricRowViewModel> RiskRows { get; } = [];
    public ObservableCollection<string> CorrelationHeaders { get; } = [];
    public ObservableCollection<CorrelationRowViewModel> CorrelationRows { get; } = [];

    [ObservableProperty] private string _selectedPeriod = "1Y";
    [ObservableProperty] private string? _focusedSecurityId; // null = All
    [ObservableProperty] private bool _hasMultipleSecurities;
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _refreshButtonText = "Refresh Prices";
    [ObservableProperty] private bool _showPortfolioOverlay = true;
    [ObservableProperty] private bool _showTradeMarkers = true;
    [ObservableProperty] private bool _includeBenchmarks;
    [ObservableProperty] private bool _hasBenchmarkSecurities;
    [ObservableProperty] private bool _hasRiskMetrics;
    [ObservableProperty] private bool _hasCorrelationMatrix;
    [ObservableProperty] private string _riskSectionTitle = "Risk & Volatility (1Y)";
    [ObservableProperty] private string _correlationSectionTitle = "Return Correlation Matrix (1Y)";

    [ObservableProperty] private ISeries[] _chartSeries = [];
    [ObservableProperty] private Axis[] _chartXAxes = [];
    [ObservableProperty] private Axis[] _chartYAxes = [];
    [ObservableProperty] private RectangularSection[] _chartSections = [];
    [ObservableProperty] private ChartLegendItem[] _legendItems = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _chartTooltipProvider;

    public SecurityPerformanceViewModel(
        SecuritiesStore store,
        SettingsStore settings,
        PriceRefreshService priceRefresh,
        INotificationService notifications)
    {
        _store = store;
        _settings = settings;
        _priceRefresh = priceRefresh;
        _notifications = notifications;

        foreach (var p in SecurityPerformance.ChartPeriods)
        {
            PeriodOptions.Add(new PeriodOptionViewModel(p, p == SelectedPeriod));
        }

        _store.Changed += MarkDirtyAndRefreshIfActive;
        _settings.Changed += MarkDirtyAndRefreshIfActive;
    }

    public override void OnNavigatedTo()
    {
        _isActiveView = true;
        if (_isDataDirty || _cachedDailyPortfolio is null)
        {
            StartAsyncCompute();
        }
    }

    public override void OnNavigatedFrom()
    {
        _isActiveView = false;
    }

    [RelayCommand]
    private void SelectPeriod(string period)
    {
        if (string.Equals(SelectedPeriod, period, StringComparison.Ordinal)) return;
        SelectedPeriod = period;
        foreach (var opt in PeriodOptions) opt.IsSelected = opt.Period == period;
        StartAsyncCompute();
    }

    [RelayCommand]
    private void TogglePortfolioOverlay()
    {
        ShowPortfolioOverlay = !ShowPortfolioOverlay;
        StartAsyncCompute();
    }

    [RelayCommand]
    private void ToggleTradeMarkers()
    {
        ShowTradeMarkers = !ShowTradeMarkers;
        StartAsyncCompute();
    }

    [RelayCommand]
    private void SelectFocusSecurity(FocusTickerOptionViewModel option)
    {
        if (string.Equals(FocusedSecurityId, option.SecurityId, StringComparison.Ordinal)) return;
        FocusedSecurityId = option.SecurityId;
        foreach (var opt in FocusOptions)
            opt.IsSelected = string.Equals(opt.SecurityId, FocusedSecurityId, StringComparison.Ordinal);
        StartAsyncCompute();
    }

    [RelayCommand]
    private void ToggleBenchmarks()
    {
        IncludeBenchmarks = !IncludeBenchmarks;
        StartAsyncCompute();
    }

    [RelayCommand]
    private async Task RefreshPricesAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        RefreshButtonText = "Refreshing...";
        try
        {
            var progress = new Progress<string>(msg =>
                Dispatcher.UIThread.Post(() => RefreshButtonText = msg));

            var (count, errors) = await _priceRefresh.RefreshPerformancePricesAsync(
                includeBenchmarks: IncludeBenchmarks,
                progress: progress);

            if (errors.Count > 0)
                _notifications.ShowWarning("Performance Refresh Warnings", $"Refreshed {count} security(s). Errors: {string.Join("; ", errors)}");
            else
                _notifications.ShowSuccess("Performance Refreshed", $"Updated daily & intraday prices for {count} security(s).");
        }
        finally
        {
            RefreshButtonText = "Refresh Prices";
            IsRefreshing = false;
        }
    }

    private void MarkDirtyAndRefreshIfActive()
    {
        _isDataDirty = true;
        _cachedDailyPortfolio = null;
        if (_isActiveView)
        {
            Dispatcher.UIThread.Post(StartAsyncCompute);
        }
    }

    private void StartAsyncCompute()
    {
        int gen = Interlocked.Increment(ref _computeGeneration);
        IsLoading = true;

        var securities = _store.Securities.ToList();
        var trades = _store.SecurityTransactions.ToList();
        var dailyPrices = _store.SecurityPerformancePrices.ToList();
        var intradayPrices = _store.SecurityPerformanceIntradayPrices.ToList();
        var monthlyCache = _store.SecurityPriceCache.ToList();
        var metadata = _store.SecurityPerformanceMetadata.ToList();
        var periodSnapshot = SelectedPeriod;
        var focusedSecIdSnapshot = FocusedSecurityId;
        bool showPortfolioSnapshot = ShowPortfolioOverlay;
        bool showTradesSnapshot = ShowTradeMarkers;
        bool includeBenchmarksSnapshot = IncludeBenchmarks;
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;
        var cachedDailyPort = _isDataDirty ? null : _cachedDailyPortfolio;

        _ = Task.Run(() =>
        {
            var active = SecurityPerformance.GetActiveSecurities(securities, trades);
            var activeIds = active.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
            var tradedIds = trades.Select(t => t.SecurityId).ToHashSet(StringComparer.Ordinal);

            var benchmarks = securities
                .Where(s => !activeIds.Contains(s.Id) && !tradedIds.Contains(s.Id))
                .OrderBy(s => s.Ticker, StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool hasBenchmarks = benchmarks.Count > 0;
            var allDisplayed = includeBenchmarksSnapshot
                ? active.Concat(benchmarks).OrderBy(s => s.Ticker, StringComparer.OrdinalIgnoreCase).ToList()
                : active;

            // Validate focus selection against currently displayed securities
            string? effectiveFocusId = !string.IsNullOrWhiteSpace(focusedSecIdSnapshot) &&
                                       allDisplayed.Any(s => s.Id == focusedSecIdSnapshot)
                ? focusedSecIdSnapshot
                : null;

            var chartDisplayed = effectiveFocusId is not null
                ? allDisplayed.Where(s => s.Id == effectiveFocusId).ToList()
                : allDisplayed;

            var dailyBySec = dailyPrices
                .GroupBy(p => p.SecurityId)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var intradayBySec = intradayPrices
                .GroupBy(p => p.SecurityId)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            var metaBySec = metadata.ToDictionary(m => m.SecurityId, StringComparer.Ordinal);

            var dailyPortfolio = cachedDailyPort ?? DailyPortfolioPerformance.Compute(
                securities,
                trades,
                dailyPrices,
                monthlyCache);

            var posAnalytics = PositionAnalytics.Compute(
                securities,
                trades,
                monthlyCache,
                dailyPrices,
                intradayPrices);
            var avgCostBySec = posAnalytics.ActivePositions.ToDictionary(p => p.SecurityId, p => p.AvgCostPrice, StringComparer.Ordinal);

            bool includePortfolio = showPortfolioSnapshot && dailyPortfolio.HasDailyData && effectiveFocusId is null;
            bool includePortfolioInTable = showPortfolioSnapshot && dailyPortfolio.HasDailyData;

            var computedSeries = new List<(string Key, string Label, string Hex, bool IsPortfolio, IReadOnlyList<PerformancePoint> DailyPoints, Dictionary<string, double> PointMap)>();
            var timelineSet = new SortedSet<string>(StringComparer.Ordinal);

            if (includePortfolio)
            {
                var dailyPortPts = dailyPortfolio.ComputeTwrSeriesForPeriod(periodSnapshot);
                List<PerformancePoint> chartPortPts = dailyPortPts;
                if (periodSnapshot is "1M" or "3M")
                {
                    var hourlyPortPts = DailyPortfolioPerformance.ComputeHourlyTwrSeriesForPeriod(
                        periodSnapshot,
                        securities,
                        trades,
                        dailyPrices,
                        intradayPrices);
                    if (hourlyPortPts.Count >= 10)
                    {
                        chartPortPts = hourlyPortPts;
                    }
                }

                var map = new Dictionary<string, double>(chartPortPts.Count, StringComparer.Ordinal);
                foreach (var pt in chartPortPts)
                {
                    map[pt.Label] = pt.ReturnFraction * 100.0;
                    timelineSet.Add(pt.Label);
                }
                computedSeries.Add((PortfolioSeriesKey, "Portfolio", PortfolioColorHex, true, dailyPortPts, map));
            }

            // Preserve consistent color per security across All vs Focused modes
            var colorBySecId = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < allDisplayed.Count; i++)
            {
                colorBySecId[allDisplayed[i].Id] = ChartHelpers.SecurityPerformancePalette[i % ChartHelpers.SecurityPerformancePalette.Length];
            }

            foreach (var sec in chartDisplayed)
            {
                var hex = colorBySecId[sec.Id];

                dailyBySec.TryGetValue(sec.Id, out var daily);
                intradayBySec.TryGetValue(sec.Id, out var intraday);
                metaBySec.TryGetValue(sec.Id, out var meta);

                var chartPts = SecurityPerformance.ComputeSeriesForPeriod(
                    periodSnapshot,
                    daily ?? [],
                    intraday ?? [],
                    meta?.InceptionDate,
                    useHourlyForShortPeriods: true);

                var dailyPts = periodSnapshot is "1M" or "3M"
                    ? SecurityPerformance.ComputeSeriesForPeriod(
                        periodSnapshot,
                        daily ?? [],
                        intraday ?? [],
                        meta?.InceptionDate,
                        useHourlyForShortPeriods: false)
                    : chartPts;

                var map = new Dictionary<string, double>(chartPts.Count, StringComparer.Ordinal);
                foreach (var pt in chartPts)
                {
                    map[pt.Label] = pt.ReturnFraction * 100.0;
                    timelineSet.Add(pt.Label);
                }
                computedSeries.Add((sec.Id, sec.Ticker, hex, false, dailyPts, map));
            }

            // Compute Avg Cost horizontal reference level (%) when focused on a single active security
            double? focusedAvgCostPct = null;
            string? focusedAvgCostLegendLabel = null;
            if (effectiveFocusId is not null &&
                avgCostBySec.TryGetValue(effectiveFocusId, out var avgCostPrice) && avgCostPrice > 0 &&
                dailyBySec.TryGetValue(effectiveFocusId, out var focusDaily) && focusDaily.Count > 0)
            {
                var boundary = SecurityPerformance.GetBoundaryDate(periodSnapshot, DateOnly.FromDateTime(DateTime.UtcNow));
                var baseline = focusDaily
                    .Where(p => p.Price > 0 && string.CompareOrdinal(p.Date, boundary) <= 0)
                    .OrderBy(p => p.Date, StringComparer.Ordinal)
                    .LastOrDefault();
                if (baseline is not null && baseline.Price > 0)
                {
                    focusedAvgCostPct = ((double)avgCostPrice / baseline.Price - 1.0) * 100.0;
                    focusedAvgCostLegendLabel = $"Avg Cost ({SecuritiesMath.PriceToDisplay(avgCostPrice, currency)})";
                }
            }

            var tableData = SecurityPerformance.ComputePeriodTable(
                allDisplayed,
                trades,
                dailyPrices,
                intradayPrices,
                metadata);

            var riskItems = new List<(SecurityRiskMetricRow Metrics, string Hex)>();
            CorrelationMatrixResult? corrMatrix = null;
            if (periodSnapshot is not ("1D" or "5D"))
            {
                var corrInputs = new List<(string Label, IReadOnlyList<PerformancePoint> Series)>();
                foreach (var (key, label, hex, _, dailyPts, _) in computedSeries)
                {
                    if (dailyPts.Count < 6) continue;
                    riskItems.Add((SecurityRiskAnalytics.ComputeFromNormalizedSeries(key, label, dailyPts), hex));
                    corrInputs.Add((label, dailyPts));
                }
                if (corrInputs.Count >= 2)
                {
                    corrMatrix = SecurityRiskAnalytics.ComputeCorrelationMatrix(corrInputs);
                }
            }

            var timeline = timelineSet.ToList();

            Dispatcher.UIThread.Post(() =>
            {
                if (gen != _computeGeneration) return;
                _cachedDailyPortfolio = dailyPortfolio;
                _isDataDirty = false;
                FocusedSecurityId = effectiveFocusId;
                ApplyComputedView(
                    periodSnapshot,
                    hasBenchmarks,
                    includePortfolioInTable,
                    showTradesSnapshot,
                    allDisplayed,
                    colorBySecId,
                    trades,
                    dailyPortfolio,
                    computedSeries,
                    timeline,
                    tableData,
                    riskItems,
                    corrMatrix,
                    focusedAvgCostPct,
                    focusedAvgCostLegendLabel,
                    currency,
                    privacy);
                IsLoading = false;
            });
        });
    }

    private void ApplyComputedView(
        string periodSnapshot,
        bool hasBenchmarks,
        bool includePortfolioInTable,
        bool showTradeMarkers,
        List<Security> allDisplayed,
        Dictionary<string, string> colorBySecId,
        List<SecurityTransaction> allTrades,
        DailyPortfolioResult dailyPortfolio,
        List<(string Key, string Label, string Hex, bool IsPortfolio, IReadOnlyList<PerformancePoint> DailyPoints, Dictionary<string, double> PointMap)> computedSeries,
        List<string> timeline,
        List<SecurityPeriodTableRow> tableData,
        List<(SecurityRiskMetricRow Metrics, string Hex)> riskItems,
        CorrelationMatrixResult? corrMatrix,
        double? focusedAvgCostPct,
        string? focusedAvgCostLegendLabel,
        string currency,
        bool privacy)
    {
        HasBenchmarkSecurities = hasBenchmarks;
        HasMultipleSecurities = allDisplayed.Count >= 2;

        // Rebuild focus ticker selector pills
        FocusOptions.Clear();
        FocusOptions.Add(new FocusTickerOptionViewModel(null, "All", FocusedSecurityId is null));
        foreach (var sec in allDisplayed)
        {
            FocusOptions.Add(new FocusTickerOptionViewModel(sec.Id, sec.Ticker, FocusedSecurityId == sec.Id));
        }

        var legendList = new List<ChartLegendItem>(computedSeries.Count + 3);
        var liveSeries = new List<ISeries>(computedSeries.Count + 2);
        var alignedSeries = new List<(string Key, string Label, IBrush Brush, double?[] Values)>(computedSeries.Count);

        double minPct = 0, maxPct = 0;
        bool hasAnyVal = false;

        foreach (var (key, label, hex, isPortfolio, _, map) in computedSeries)
        {
            var brush = ChartHelpers.ParseBrush(hex);
            legendList.Add(new ChartLegendItem(brush, label));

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

            alignedSeries.Add((key, label, brush, vals));
            var stroke = new SolidColorPaint(ChartHelpers.ParseSkColor(hex), isPortfolio ? 2.4f : 2.0f);
            if (isPortfolio)
            {
                stroke.PathEffect = new DashEffect([6, 3]);
            }

            liveSeries.Add(new LineSeries<double?>
            {
                Name = label,
                Values = vals,
                Stroke = stroke,
                Fill = null,
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
                LineSmoothness = timeline.Count > 250 ? 0 : 0.15,
                ZIndex = isPortfolio ? 5 : 1
            });
        }

        // Trade execution markers (Buy green dots, Sell red dots) on displayed security curves
        var tradesByIndex = new Dictionary<int, List<(SecurityTransaction Trade, string Ticker)>>();
        if (showTradeMarkers && timeline.Count >= 2)
        {
            var buyPoints = new List<ObservablePoint>();
            var sellPoints = new List<ObservablePoint>();

            // Build date -> first timeline index lookup
            var timelineDates = timeline.Select(t => t.Length >= 10 ? t[..10] : t).ToArray();
            string firstDate = timelineDates[0];
            string lastDate = timelineDates[^1];

            var seriesBySecId = alignedSeries
                .Where(s => s.Key != PortfolioSeriesKey)
                .ToDictionary(s => s.Key, StringComparer.Ordinal);

            foreach (var trade in allTrades)
            {
                if (!seriesBySecId.TryGetValue(trade.SecurityId, out var secSeries)) continue;
                if (string.CompareOrdinal(trade.Date, firstDate) < 0 || string.CompareOrdinal(trade.Date, lastDate) > 0)
                    continue;

                int idx = FindNearestTimelineIndex(timelineDates, trade.Date);
                if (idx < 0 || idx >= secSeries.Values.Length) continue;
                var yVal = secSeries.Values[idx];
                if (!yVal.HasValue) continue;

                var pt = new ObservablePoint(idx, yVal.Value);
                if (trade.Type == SecurityTransactionType.Buy)
                    buyPoints.Add(pt);
                else
                    sellPoints.Add(pt);

                if (!tradesByIndex.TryGetValue(idx, out var list))
                {
                    list = [];
                    tradesByIndex[idx] = list;
                }
                list.Add((trade, secSeries.Label));
            }

            if (buyPoints.Count > 0)
            {
                liveSeries.Add(new ScatterSeries<ObservablePoint>
                {
                    Name = "Buy",
                    Values = buyPoints,
                    GeometrySize = 9,
                    Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50")),
                    Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#FFFFFF"), 1.5f),
                    IsHoverable = false,
                    ZIndex = 12
                });
                legendList.Add(new ChartLegendItem(ChartHelpers.ParseBrush("#2D8E50"), "Buy"));
            }

            if (sellPoints.Count > 0)
            {
                liveSeries.Add(new ScatterSeries<ObservablePoint>
                {
                    Name = "Sell",
                    Values = sellPoints,
                    GeometrySize = 9,
                    Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#E05252")),
                    Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#FFFFFF"), 1.5f),
                    IsHoverable = false,
                    ZIndex = 12
                });
                legendList.Add(new ChartLegendItem(ChartHelpers.ParseBrush("#E05252"), "Sell"));
            }
        }

        // Include Avg Cost line in Y bounds when focused on a single security (if within reasonable visual range)
        bool drawAvgCostLine = false;
        if (focusedAvgCostPct.HasValue && hasAnyVal)
        {
            double span = Math.Max(10.0, maxPct - minPct);
            if (focusedAvgCostPct.Value >= minPct - span * 1.5 && focusedAvgCostPct.Value <= maxPct + span * 1.5)
            {
                drawAvgCostLine = true;
                if (focusedAvgCostPct.Value < minPct) minPct = focusedAvgCostPct.Value;
                if (focusedAvgCostPct.Value > maxPct) maxPct = focusedAvgCostPct.Value;
                if (!string.IsNullOrWhiteSpace(focusedAvgCostLegendLabel))
                {
                    legendList.Add(new ChartLegendItem(ChartHelpers.ParseBrush("#DFA638"), focusedAvgCostLegendLabel));
                }
            }
        }

        LegendItems = legendList.ToArray();
        ChartSeries = liveSeries.ToArray();
        var tickLabels = ChartTickCalculator.ComputeSecurityPerformanceTickLabels(timeline, periodSnapshot);
        ChartXAxes = ChartHelpers.BuildCategoryXAxis(tickLabels, isLineChart: true, rotation: 0);
        var (yAxes, minY) = ChartHelpers.BuildPercentYAxis(minPct, maxPct);
        ChartYAxes = yAxes;

        var sections = periodSnapshot is "3Y" or "5Y" && timeline.Count > 0
            ? ChartHelpers.BuildYearBandSections(
                ChartTickCalculator.ComputeYearGroups(timeline),
                minX: 0,
                maxX: Math.Max(1, timeline.Count - 1),
                minY: minY)
            : ChartHelpers.BuildAxisSpineSections(minX: 0, minY: minY);

        if (drawAvgCostLine && focusedAvgCostPct.HasValue)
        {
            sections.Add(new RectangularSection
            {
                Yi = focusedAvgCostPct.Value,
                Yj = focusedAvgCostPct.Value,
                ZIndex = 4,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#DFA638"), 1.5f)
                {
                    PathEffect = new DashEffect([5, 4])
                }
            });
        }

        ChartSections = sections.ToArray();

        var buyBrush = ChartHelpers.ParseBrush("#52C478");
        var sellBrush = ChartHelpers.ParseBrush("#E06666");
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
                    s.Label,
                    CurrencyFormatter.FormatPercent(v.Value / 100.0, signed: true, decimals: 2),
                    s.Brush));
                markers.Add(new ChartHoverMarker(v.Value, s.Brush));
            }

            if (tradesByIndex.TryGetValue(idx, out var dayTrades))
            {
                foreach (var (tr, ticker) in dayTrades)
                {
                    var trBrush = tr.Type == SecurityTransactionType.Buy ? buyBrush : sellBrush;
                    var uStr = SecuritiesMath.UnitsToDisplay(tr.Units, privacy);
                    var pStr = SecuritiesMath.PriceToDisplay(tr.PricePerUnit, currency);
                    rows.Add(new ChartTooltipRow(trBrush, $"{tr.Type} {ticker}", $"{uStr} u @ {pStr}", trBrush));
                }
            }

            return rows.Count > 0 ? new ChartTooltipData(header, rows, LineMarkers: markers) : null;
        };

        // Period Table (always shows all active/displayed securities + Portfolio)
        TableHeaders.Clear();
        if (includePortfolioInTable)
        {
            TableHeaders.Add(new PerfHeaderColumnViewModel(PortfolioSeriesKey, "Portfolio", ChartHelpers.ParseBrush(PortfolioColorHex)));
        }
        foreach (var sec in allDisplayed)
        {
            TableHeaders.Add(new PerfHeaderColumnViewModel(sec.Id, sec.Ticker, ChartHelpers.ParseBrush(colorBySecId[sec.Id])));
        }

        TableRows.Clear();
        foreach (var row in tableData)
        {
            var cells = new List<PerfCellViewModel>(TableHeaders.Count);
            if (includePortfolioInTable)
            {
                double? portRet;
                if (int.TryParse(row.Period, CultureInfo.InvariantCulture, out int yr))
                {
                    portRet = dailyPortfolio.ComputeCalendarYearReturn(yr);
                }
                else
                {
                    var pSeries = dailyPortfolio.ComputeTwrSeriesForPeriod(row.Period);
                    portRet = pSeries.Count >= 2 ? pSeries[^1].ReturnFraction : null;
                }
                cells.Add(new PerfCellViewModel(portRet));
            }

            foreach (var s in allDisplayed)
            {
                row.ReturnsBySecurityId.TryGetValue(s.Id, out var ret);
                cells.Add(new PerfCellViewModel(ret));
            }
            TableRows.Add(new PerfTableRowViewModel(row.Period, cells));
        }

        RiskRows.Clear();
        CorrelationHeaders.Clear();
        CorrelationRows.Clear();

        RiskSectionTitle = $"Risk & Volatility ({periodSnapshot})";
        CorrelationSectionTitle = $"Return Correlation Matrix ({periodSnapshot})";

        foreach (var (metrics, hex) in riskItems)
        {
            RiskRows.Add(new RiskMetricRowViewModel(metrics, ChartHelpers.ParseBrush(hex)));
        }
        HasRiskMetrics = RiskRows.Count > 0;

        if (corrMatrix is not null)
        {
            foreach (var lbl in corrMatrix.Labels)
            {
                CorrelationHeaders.Add(lbl);
            }
            for (int r = 0; r < corrMatrix.Labels.Count; r++)
            {
                var cells = new List<CorrelationCellViewModel>(corrMatrix.Labels.Count);
                for (int c = 0; c < corrMatrix.Labels.Count; c++)
                {
                    cells.Add(new CorrelationCellViewModel(corrMatrix.Matrix[r, c], isDiagonal: r == c));
                }
                CorrelationRows.Add(new CorrelationRowViewModel(corrMatrix.Labels[r], cells));
            }
            HasCorrelationMatrix = true;
        }
        else
        {
            HasCorrelationMatrix = false;
        }
    }

    private static int FindNearestTimelineIndex(string[] timelineDates, string targetDate)
    {
        for (int i = 0; i < timelineDates.Length; i++)
        {
            if (string.CompareOrdinal(timelineDates[i], targetDate) >= 0)
            {
                return i;
            }
        }
        return -1;
    }

    private static string FormatTooltipDate(string rawLabel, string period)
    {
        if ((period is "1D" or "5D" || rawLabel.Contains('T')) &&
            DateTimeOffset.TryParse(rawLabel, out var dto))
        {
            return dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm") + " UTC";
        }
        return rawLabel;
    }
}
