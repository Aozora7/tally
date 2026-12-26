using System.Collections.ObjectModel;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using Tally.App.Controls;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class YearlyPortfolioRowViewModel
{
    public int Year { get; }
    public long StartingValueCents { get; }
    public long NetChangeCents { get; }
    public long ContributionsCents { get; }
    public long GainCents { get; }
    public double DeployedSortKey { get; }
    public string YearDisplay { get; }
    public string StartingValueDisplay { get; }
    public string NetChangeDisplay { get; }
    public IBrush NetChangeBrush { get; }
    public string ContributionsDisplay { get; }
    public IBrush ContributionsBrush { get; }
    public string GainDisplay { get; }
    public IBrush GainBrush { get; }
    public string DeployedDisplay { get; }
    public IBrush DeployedBrush { get; }
    public FontWeight ValueFontWeight { get; }
    public bool IsTotalRow { get; }

    public YearlyPortfolioRowViewModel(
        int year,
        long startingValueCents,
        long netChangeCents,
        long contributionsCents,
        long gainCents,
        double deployedSortKey,
        string yearDisplay,
        string startingValueDisplay,
        string netChangeDisplay,
        IBrush netChangeBrush,
        string contributionsDisplay,
        IBrush contributionsBrush,
        string gainDisplay,
        IBrush gainBrush,
        string deployedDisplay,
        IBrush deployedBrush,
        bool isTotalRow = false)
    {
        Year = year;
        StartingValueCents = startingValueCents;
        NetChangeCents = netChangeCents;
        ContributionsCents = contributionsCents;
        GainCents = gainCents;
        DeployedSortKey = deployedSortKey;
        YearDisplay = yearDisplay;
        StartingValueDisplay = startingValueDisplay;
        NetChangeDisplay = netChangeDisplay;
        NetChangeBrush = netChangeBrush;
        ContributionsDisplay = contributionsDisplay;
        ContributionsBrush = contributionsBrush;
        GainDisplay = gainDisplay;
        GainBrush = gainBrush;
        DeployedDisplay = deployedDisplay;
        DeployedBrush = deployedBrush;
        ValueFontWeight = isTotalRow ? FontWeight.SemiBold : FontWeight.Normal;
        IsTotalRow = isTotalRow;
    }
}

public sealed class HoldingRowViewModel
{
    public double Percent { get; }
    public long Units { get; }
    public long AvgCost { get; }
    public long Price { get; }
    public long CostBasisCents { get; }
    public long ValueCents { get; }
    public long UnrealizedGainCents { get; }
    public double UnrealizedGainPct { get; }
    public string SecurityDisplay { get; }
    public string PercentDisplay { get; }
    public string UnitsDisplay { get; }
    public string AvgCostDisplay { get; }
    public string PriceDisplay { get; }
    public string CostBasisDisplay { get; }
    public string ValueDisplay { get; }
    public string UnrealizedGainDisplay { get; }
    public string UnrealizedGainPctDisplay { get; }
    public IBrush GainBrush { get; }
    public bool IsTotalRow { get; }

    public HoldingRowViewModel(
        double percent,
        long units,
        long avgCost,
        long price,
        long costBasisCents,
        long valueCents,
        long unrealizedGainCents,
        double unrealizedGainPct,
        string securityDisplay,
        string percentDisplay,
        string unitsDisplay,
        string avgCostDisplay,
        string priceDisplay,
        string costBasisDisplay,
        string valueDisplay,
        string unrealizedGainDisplay,
        string unrealizedGainPctDisplay,
        IBrush gainBrush,
        bool isTotalRow = false)
    {
        Percent = percent;
        Units = units;
        AvgCost = avgCost;
        Price = price;
        CostBasisCents = costBasisCents;
        ValueCents = valueCents;
        UnrealizedGainCents = unrealizedGainCents;
        UnrealizedGainPct = unrealizedGainPct;
        SecurityDisplay = securityDisplay;
        PercentDisplay = percentDisplay;
        UnitsDisplay = unitsDisplay;
        AvgCostDisplay = avgCostDisplay;
        PriceDisplay = priceDisplay;
        CostBasisDisplay = costBasisDisplay;
        ValueDisplay = valueDisplay;
        UnrealizedGainDisplay = unrealizedGainDisplay;
        UnrealizedGainPctDisplay = unrealizedGainPctDisplay;
        GainBrush = gainBrush;
        IsTotalRow = isTotalRow;
    }
}

public sealed class ClosedPositionRowViewModel
{
    public string SecurityDisplay { get; }
    public string PeriodDisplay { get; }
    public string LastTradeDate { get; }
    public long TotalBoughtCents { get; }
    public long TotalSoldCents { get; }
    public long TotalFeesCents { get; }
    public long RealizedGainCents { get; }
    public double RealizedGainPct { get; }
    public string BoughtDisplay { get; }
    public string SoldDisplay { get; }
    public string FeesDisplay { get; }
    public string RealizedGainDisplay { get; }
    public string RealizedGainPctDisplay { get; }
    public IBrush GainBrush { get; }

    public ClosedPositionRowViewModel(
        string securityDisplay,
        string periodDisplay,
        string lastTradeDate,
        long totalBoughtCents,
        long totalSoldCents,
        long totalFeesCents,
        long realizedGainCents,
        double realizedGainPct,
        string boughtDisplay,
        string soldDisplay,
        string feesDisplay,
        string realizedGainDisplay,
        string realizedGainPctDisplay,
        IBrush gainBrush)
    {
        SecurityDisplay = securityDisplay;
        PeriodDisplay = periodDisplay;
        LastTradeDate = lastTradeDate;
        TotalBoughtCents = totalBoughtCents;
        TotalSoldCents = totalSoldCents;
        TotalFeesCents = totalFeesCents;
        RealizedGainCents = realizedGainCents;
        RealizedGainPct = realizedGainPct;
        BoughtDisplay = boughtDisplay;
        SoldDisplay = soldDisplay;
        FeesDisplay = feesDisplay;
        RealizedGainDisplay = realizedGainDisplay;
        RealizedGainPctDisplay = realizedGainPctDisplay;
        GainBrush = gainBrush;
    }
}

public sealed partial class PortfolioViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly PriceRefreshService _priceRefresh;
    private readonly INotificationService _notifications;

    private sealed record PortfolioSnapshot(
        PortfolioPerformanceResult Perf,
        PositionAnalyticsResult Positions,
        DailyPortfolioResult DailyPerf,
        PortfolioCoverageResult Coverage,
        string Currency,
        bool Privacy);

    private PortfolioSnapshot? _cachedSnapshot;
    private bool _isDirty = true;
    private bool _isActiveView;
    private int _computeGeneration;

    [ObservableProperty] private bool _isFetching;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _fetchButtonText = "Refresh Prices";

    // Expense Coverage & Savings Deployment (Portfolio-only vs banking expenses)
    [ObservableProperty] private double _selectedSwrRate = 0.04;
    [ObservableProperty] private bool _hasExpenseCoverage;
    [ObservableProperty] private string _yearsInvestedDisplay = "—";
    [ObservableProperty] private string _yearsInvestedSubDisplay = string.Empty;
    [ObservableProperty] private string _swrHeaderLabel = "SWR MONTHLY (4.0%)";
    [ObservableProperty] private string _swrMonthlyDisplay = "$0";
    [ObservableProperty] private string _swrCoverageSubDisplay = string.Empty;
    [ObservableProperty] private string _savingsDeployedDisplay = "—";
    [ObservableProperty] private string _savingsDeployedSubDisplay = string.Empty;

    public bool IsSwr30 => Math.Abs(SelectedSwrRate - 0.03) < 0.001;
    public bool IsSwr35 => Math.Abs(SelectedSwrRate - 0.035) < 0.001;
    public bool IsSwr40 => Math.Abs(SelectedSwrRate - 0.04) < 0.001;

    // KPI Card 1: Portfolio Value + Net Invested / 1D Change
    [ObservableProperty] private string _portfolioValueDisplay = "$0.00";
    [ObservableProperty] private string _netInvestedSubDisplay = "Invested: $0.00";
    [ObservableProperty] private string _dayChangeSubDisplay = string.Empty;
    [ObservableProperty] private IBrush _dayChangeBrush = ChartHelpers.ParseBrush("#909296");
    [ObservableProperty] private bool _hasDayChange;

    // KPI Card 2: Total Gain / Loss + Unrealized / Realized
    [ObservableProperty] private string _totalGainLossDisplay = "$0.00";
    [ObservableProperty] private string _totalGainLossPctDisplay = "—";
    [ObservableProperty] private string _gainBreakdownDisplay = string.Empty;
    [ObservableProperty] private IBrush _gainLossBrush = ChartHelpers.ParseBrush("#2D8E50");

    // KPI Card 3: Ann. Return (TWR) + XIRR
    [ObservableProperty] private string _annReturnDisplay = "—";
    [ObservableProperty] private IBrush _annReturnBrush = ChartHelpers.ParseBrush("#2D8E50");
    [ObservableProperty] private string _xirrSubDisplay = "XIRR: —";

    // KPI Card 4: Max Drawdown + Fees
    [ObservableProperty] private string _maxDrawdownDisplay = "0.00%";
    [ObservableProperty] private string _feesSubDisplay = "Fees: $0.00";

    // Resolution selector for TWR & Drawdown charts
    [ObservableProperty] private string _selectedResolution = "Daily"; // Daily | Weekly | Monthly
    [ObservableProperty] private bool _hasDailyData;
    [ObservableProperty] private string _resolutionNote = string.Empty;

    public bool IsResolutionDaily => EffectiveResolution == "Daily";
    public bool IsResolutionWeekly => EffectiveResolution == "Weekly";
    public bool IsResolutionMonthly => EffectiveResolution == "Monthly";

    private string EffectiveResolution => HasDailyData ? SelectedResolution : "Monthly";

    [ObservableProperty] private string _holdingsHeader = "Current Holdings";

    // Chart 1: TWR Over Time
    [ObservableProperty] private ISeries[] _twrSeries = [];
    [ObservableProperty] private Axis[] _twrXAxes = [];
    [ObservableProperty] private Axis[] _twrYAxes = [];
    [ObservableProperty] private RectangularSection[] _twrSections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _twrTooltipProvider;

    // Chart 2: Drawdown (Underwater) Over Time
    [ObservableProperty] private ISeries[] _drawdownSeries = [];
    [ObservableProperty] private Axis[] _drawdownXAxes = [];
    [ObservableProperty] private Axis[] _drawdownYAxes = [];
    [ObservableProperty] private RectangularSection[] _drawdownSections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _drawdownTooltipProvider;

    // Chart 3: Portfolio Value Over Time (Line + Area)
    [ObservableProperty] private ISeries[] _valueSeries = [];
    [ObservableProperty] private Axis[] _valueXAxes = [];
    [ObservableProperty] private Axis[] _valueYAxes = [];
    [ObservableProperty] private RectangularSection[] _valueSections = [];
    [ObservableProperty] private ChartLegendItem[] _valueLegendItems = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _valueTooltipProvider;

    [ObservableProperty] private YearlyPortfolioRowViewModel? _yearlySummaryTotal;
    [ObservableProperty] private HoldingRowViewModel? _holdingsTotal;
    [ObservableProperty] private ClosedPositionRowViewModel? _closedPositionsTotal;

    public bool HasYearlySummaryTotal => YearlySummaryTotal is not null;
    public bool HasHoldingsTotal => HoldingsTotal is not null;
    public bool HasClosedPositions => ClosedPositions.Count > 0;
    public bool HasClosedPositionsTotal => ClosedPositionsTotal is not null;

    partial void OnYearlySummaryTotalChanged(YearlyPortfolioRowViewModel? value) => OnPropertyChanged(nameof(HasYearlySummaryTotal));
    partial void OnHoldingsTotalChanged(HoldingRowViewModel? value) => OnPropertyChanged(nameof(HasHoldingsTotal));
    partial void OnClosedPositionsTotalChanged(ClosedPositionRowViewModel? value) => OnPropertyChanged(nameof(HasClosedPositionsTotal));

    public ObservableCollection<YearlyPortfolioRowViewModel> YearlySummaryRows { get; } = [];
    public ObservableCollection<HoldingRowViewModel> Holdings { get; } = [];
    public ObservableCollection<ClosedPositionRowViewModel> ClosedPositions { get; } = [];

    public PortfolioViewModel(
        SecuritiesStore store,
        FinanceStore finance,
        SettingsStore settings,
        PriceRefreshService priceRefresh,
        INotificationService notifications)
    {
        _store = store;
        _finance = finance;
        _settings = settings;
        _priceRefresh = priceRefresh;
        _notifications = notifications;

        _store.Changed += MarkDirtyAndRefreshIfActive;
        _finance.Changed += MarkDirtyAndRefreshIfActive;
        _settings.Changed += MarkDirtyAndRefreshIfActive;
    }

    [RelayCommand]
    private void SelectSwrRate(string rateStr)
    {
        if (!double.TryParse(rateStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rate))
            return;
        SelectedSwrRate = rate;
        OnPropertyChanged(nameof(IsSwr30));
        OnPropertyChanged(nameof(IsSwr35));
        OnPropertyChanged(nameof(IsSwr40));
        if (_cachedSnapshot is not null)
        {
            ApplyCoverageMetrics(_cachedSnapshot);
        }
    }

    public override void OnNavigatedTo()
    {
        _isActiveView = true;
        if (_isDirty || _cachedSnapshot is null)
        {
            StartAsyncCompute();
        }
    }

    public override void OnNavigatedFrom()
    {
        _isActiveView = false;
    }

    [RelayCommand]
    private void SelectResolution(string resolution)
    {
        if (!HasDailyData && resolution != "Monthly") return;
        if (string.Equals(SelectedResolution, resolution, StringComparison.Ordinal)) return;

        SelectedResolution = resolution;
        NotifyResolutionFlags();

        if (_cachedSnapshot is not null && !_isDirty)
        {
            ApplyChartsOnly(_cachedSnapshot);
        }
        else
        {
            StartAsyncCompute();
        }
    }

    private void NotifyResolutionFlags()
    {
        OnPropertyChanged(nameof(IsResolutionDaily));
        OnPropertyChanged(nameof(IsResolutionWeekly));
        OnPropertyChanged(nameof(IsResolutionMonthly));
    }

    [RelayCommand]
    private async Task FetchCurrentPricesAsync()
    {
        if (IsFetching) return;
        IsFetching = true;
        FetchButtonText = "Refreshing...";
        try
        {
            var progress = new Progress<string>(msg =>
                Dispatcher.UIThread.Post(() => FetchButtonText = msg));

            // Rate-limit-safe incremental daily + intraday refresh (also derives monthly closes with zero extra HTTP calls)
            var (updated, errors) = await _priceRefresh.RefreshPerformancePricesAsync(
                includeBenchmarks: false,
                progress: progress);

            if (errors.Count > 0)
                _notifications.ShowWarning("Price Refresh Completed with Warnings", $"Updated {updated} security(s). Errors: {string.Join("; ", errors)}");
            else
                _notifications.ShowSuccess("Prices Updated", $"Refreshed daily, intraday & monthly prices for {updated} security(s).");
        }
        finally
        {
            FetchButtonText = "Refresh Prices";
            IsFetching = false;
        }
    }

    private void MarkDirtyAndRefreshIfActive()
    {
        _isDirty = true;
        _cachedSnapshot = null;
        if (_isActiveView)
        {
            Dispatcher.UIThread.Post(StartAsyncCompute);
        }
    }

    private void StartAsyncCompute()
    {
        int gen = Interlocked.Increment(ref _computeGeneration);
        IsLoading = true;

        // Capture immutable snapshots on the UI thread so background work is completely thread-safe
        var securities = _store.Securities.ToList();
        var trades = _store.SecurityTransactions.ToList();
        var monthlyCache = _store.SecurityPriceCache.ToList();
        var dailyPrices = _store.SecurityPerformancePrices.ToList();
        var intradayPrices = _store.SecurityPerformanceIntradayPrices.ToList();
        var bankTxns = _finance.Transactions.ToList();
        var categories = _finance.Categories.ToList();
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        _ = Task.Run(() =>
        {
            var perf = PortfolioPerformance.Compute(securities, trades, monthlyCache);
            var pos = PositionAnalytics.Compute(securities, trades, monthlyCache, dailyPrices, intradayPrices);
            var dailyPerf = DailyPortfolioPerformance.Compute(securities, trades, dailyPrices, monthlyCache);
            long currentVal = pos.ActivePositions.Count > 0 ? pos.TotalCurrentValueCents : perf.CurrentValueCents;
            var coverage = PortfolioCoverageAnalytics.Compute(currentVal, perf.YearlySummary, bankTxns, categories);
            var snapshot = new PortfolioSnapshot(perf, pos, dailyPerf, coverage, currency, privacy);

            Dispatcher.UIThread.Post(() =>
            {
                if (gen != _computeGeneration) return;
                _cachedSnapshot = snapshot;
                _isDirty = false;
                ApplySnapshot(snapshot);
                IsLoading = false;
            });
        });
    }

    private void ApplyChartsOnly(PortfolioSnapshot snapshot)
    {
        var greenBrush = ChartHelpers.ParseBrush("#2D8E50");
        var redBrush = ChartHelpers.ParseBrush("#E05252");
        var blueBrush = ChartHelpers.ParseBrush("#1791E8");
        var lossBrush = ChartHelpers.ParseBrush("#E03131");

        BuildTwrAndDrawdownCharts(snapshot.Perf, snapshot.DailyPerf, greenBrush, redBrush);
        BuildValueChart(snapshot.Perf, snapshot.DailyPerf, snapshot.Currency, snapshot.Privacy, blueBrush, greenBrush, lossBrush);
    }

    private void ApplySnapshot(PortfolioSnapshot snapshot)
    {
        var currency = snapshot.Currency;
        var privacy = snapshot.Privacy;
        var perf = snapshot.Perf;
        var pos = snapshot.Positions;
        var dailyPerf = snapshot.DailyPerf;

        var greenBrush = ChartHelpers.ParseBrush("#2D8E50");
        var redBrush = ChartHelpers.ParseBrush("#E05252");
        var blueBrush = ChartHelpers.ParseBrush("#1791E8");
        var lossBrush = ChartHelpers.ParseBrush("#E03131");
        var neutralBrush = ChartHelpers.ParseBrush("#C1C2C5");

        HasDailyData = dailyPerf.HasDailyData;
        NotifyResolutionFlags();

        // Portfolio Value & Gain/Loss (using freshest position valuation)
        long currentValueCents = pos.ActivePositions.Count > 0 ? pos.TotalCurrentValueCents : perf.CurrentValueCents;
        long totalGainCents = currentValueCents - perf.NetInvestedCents;
        double? totalGainPct = perf.NetInvestedCents != 0
            ? (double)totalGainCents / perf.NetInvestedCents
            : perf.TotalGainLossPct;

        PortfolioValueDisplay = CurrencyFormatter.FormatCents(currentValueCents, currency, false, privacy);
        NetInvestedSubDisplay = $"Invested: {CurrencyFormatter.FormatCents(perf.NetInvestedCents, currency, false, privacy)}";

        if (pos.PortfolioDayChangeCents.HasValue && pos.PortfolioDayChangePct.HasValue)
        {
            HasDayChange = true;
            var sign = pos.PortfolioDayChangeCents.Value > 0 ? "+" : "";
            var amtStr = CurrencyFormatter.FormatCents(pos.PortfolioDayChangeCents.Value, currency, false, privacy);
            var pctStr = CurrencyFormatter.FormatPercent(pos.PortfolioDayChangePct.Value, signed: true, decimals: 2);
            DayChangeSubDisplay = $"1D: {sign}{amtStr} ({pctStr})";
            DayChangeBrush = pos.PortfolioDayChangeCents.Value >= 0 ? greenBrush : redBrush;
        }
        else
        {
            HasDayChange = false;
            DayChangeSubDisplay = string.Empty;
        }

        TotalGainLossDisplay = CurrencyFormatter.FormatCents(totalGainCents, currency, false, privacy);
        TotalGainLossPctDisplay = totalGainPct.HasValue
            ? CurrencyFormatter.FormatPercent(totalGainPct.Value, signed: true, decimals: 2)
            : "—";
        GainLossBrush = totalGainCents >= 0 ? greenBrush : redBrush;

        if (pos.TotalRealizedGainCents != 0)
        {
            var unr = CurrencyFormatter.FormatCents(pos.TotalUnrealizedGainCents, currency, true, privacy);
            var rel = CurrencyFormatter.FormatCents(pos.TotalRealizedGainCents, currency, true, privacy);
            GainBreakdownDisplay = $"Unrl {unr} · Rlzd {rel}";
        }
        else
        {
            GainBreakdownDisplay = string.Empty;
        }

        // Annualized TWR + XIRR
        double? annTwr = dailyPerf.HasDailyData && dailyPerf.AnnualizedTwr.HasValue
            ? dailyPerf.AnnualizedTwr
            : perf.AnnualizedTwr;

        AnnReturnDisplay = annTwr.HasValue
            ? CurrencyFormatter.FormatPercent(annTwr.Value, signed: false, decimals: 2)
            : "—";
        AnnReturnBrush = (annTwr ?? 0) >= 0 ? greenBrush : redBrush;

        XirrSubDisplay = pos.Xirr.HasValue
            ? $"XIRR: {CurrencyFormatter.FormatPercent(pos.Xirr.Value, signed: false, decimals: 2)}"
            : "XIRR: —";

        // Max Drawdown (daily if available, else monthly) + Fees
        double maxDd = dailyPerf.HasDailyData ? dailyPerf.MaxDrawdown : perf.MaxDrawdown;
        MaxDrawdownDisplay = CurrencyFormatter.FormatPercent(maxDd, signed: false, decimals: 2);

        var feeStr = CurrencyFormatter.FormatCents(pos.TotalFeesCents, currency, false, privacy);
        FeesSubDisplay = pos.FeeDragPct.HasValue
            ? $"Fees: {feeStr} ({CurrencyFormatter.FormatPercent(pos.FeeDragPct.Value, signed: false, decimals: 2)})"
            : $"Fees: {feeStr}";

        // Chart 1 & Chart 2: TWR + Drawdown (Daily / Weekly / Monthly)
        BuildTwrAndDrawdownCharts(perf, dailyPerf, greenBrush, redBrush);

        // Chart 3: Portfolio Value Over Time (Line + Area, synced to Daily/Weekly/Monthly)
        BuildValueChart(perf, dailyPerf, currency, privacy, blueBrush, greenBrush, lossBrush);

        // Expense Coverage & Savings Deployment card
        ApplyCoverageMetrics(snapshot);

        // Yearly Summary Table
        BuildYearlySummaryTable(perf, snapshot.Coverage, currency, privacy, greenBrush, redBrush, blueBrush, neutralBrush);

        // Current Holdings Table (with avg cost, cost basis, unrealized P&L)
        BuildHoldingsTable(pos, perf, currency, privacy, greenBrush, redBrush, neutralBrush);

        // Closed Positions Table
        BuildClosedPositionsTable(pos, currency, privacy, greenBrush, redBrush, neutralBrush);
    }

    private void BuildTwrAndDrawdownCharts(
        PortfolioPerformanceResult monthlyPerf,
        DailyPortfolioResult dailyPerf,
        IBrush greenBrush,
        IBrush redBrush)
    {
        var res = EffectiveResolution;

        if (dailyPerf.HasDailyData && res is "Daily" or "Weekly")
        {
            var pts = res == "Weekly" ? dailyPerf.WeeklyPoints : dailyPerf.DailyPoints;
            var dates = pts.Select(p => p.Date).ToList();
            var groups = ChartTickCalculator.ComputeYearGroups(dates);
            var twrVals = pts.Select(p => p.Twr * 100.0).ToArray();
            var ddVals = pts.Select(p => p.Drawdown * 100.0).ToArray();

            ResolutionNote = res == "Daily"
                ? $"Daily resolution ({pts.Count:N0} trading days)"
                : $"Weekly resolution ({pts.Count:N0} weeks)";

            double minTwr = twrVals.Length > 0 ? Math.Min(0, twrVals.Min()) : -10;
            double maxTwr = twrVals.Length > 0 ? Math.Max(10, twrVals.Max()) : 10;

            TwrSeries =
            [
                new LineSeries<double>
                {
                    Name = "TWR",
                    Values = twrVals,
                    Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50"), 1.8f),
                    Fill = null,
                    GeometrySize = 0,
                    GeometryFill = null,
                    GeometryStroke = null,
                    IsHoverable = false,
                    LineSmoothness = 0
                }
            ];
            TwrXAxes = ChartHelpers.BuildDailyDualXAxes(dates, isLineChart: true);
            var (twrYAxes, twrMinY) = ChartHelpers.BuildPercentYAxis(minTwr, maxTwr);
            TwrYAxes = twrYAxes;
            TwrSections = ChartHelpers.BuildYearBandSections(
                groups,
                minX: 0,
                maxX: Math.Max(1, dates.Count - 1),
                minY: twrMinY).ToArray();

            TwrTooltipProvider = idx =>
            {
                if (idx < 0 || idx >= pts.Count) return null;
                var pt = pts[idx];
                var valBrush = pt.Twr >= 0 ? greenBrush : redBrush;
                return new ChartTooltipData(
                    pt.Date,
                    [new ChartTooltipRow(greenBrush, "TWR", CurrencyFormatter.FormatPercent(pt.Twr, signed: true, decimals: 2), valBrush)],
                    LineMarkers: [new ChartHoverMarker(pt.Twr * 100.0, greenBrush)]);
            };

            // Underwater / Drawdown Chart
            double minDd = ddVals.Length > 0 ? ddVals.Min() : -5.0;
            DrawdownSeries =
            [
                new LineSeries<double>
                {
                    Name = "Drawdown",
                    Values = ddVals,
                    Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#E05252"), 1.6f),
                    Fill = new SolidColorPaint(new SKColor(224, 82, 82, 42)),
                    GeometrySize = 0,
                    GeometryFill = null,
                    GeometryStroke = null,
                    IsHoverable = false,
                    LineSmoothness = 0
                }
            ];
            DrawdownXAxes = ChartHelpers.BuildDailyDualXAxes(dates, isLineChart: true);
            var (ddYAxes, ddMinY) = ChartHelpers.BuildDrawdownYAxis(minDd);
            DrawdownYAxes = ddYAxes;
            DrawdownSections = ChartHelpers.BuildYearBandSections(
                groups,
                minX: 0,
                maxX: Math.Max(1, dates.Count - 1),
                minY: ddMinY).ToArray();

            DrawdownTooltipProvider = idx =>
            {
                if (idx < 0 || idx >= pts.Count) return null;
                var pt = pts[idx];
                return new ChartTooltipData(
                    pt.Date,
                    [new ChartTooltipRow(redBrush, "Drawdown", CurrencyFormatter.FormatPercent(pt.Drawdown, signed: false, decimals: 2), redBrush)],
                    LineMarkers: [new ChartHoverMarker(pt.Drawdown * 100.0, redBrush)]);
            };
            return;
        }

        // Monthly fallback / selection
        var yearMonths = monthlyPerf.Checkpoints.Select(c => c.YearMonth).ToList();
        var mGroups = ChartTickCalculator.ComputeYearGroups(yearMonths);
        var mTwrVals = monthlyPerf.TwrOverTime.Select(p => p.Twr * 100.0).ToArray();

        ResolutionNote = dailyPerf.HasDailyData
            ? $"Monthly resolution ({yearMonths.Count} months)"
            : $"Monthly resolution ({yearMonths.Count} months · Refresh prices for daily data)";

        // Compute monthly drawdown series from TWR index
        var mDdVals = new double[monthlyPerf.TwrOverTime.Count];
        double mPeak = 1.0;
        for (int i = 0; i < monthlyPerf.TwrOverTime.Count; i++)
        {
            double w = 1.0 + monthlyPerf.TwrOverTime[i].Twr;
            if (w > mPeak) mPeak = w;
            mDdVals[i] = mPeak > 0 ? ((w - mPeak) / mPeak) * 100.0 : 0.0;
        }

        double mMinTwr = mTwrVals.Length > 0 ? Math.Min(0, mTwrVals.Min()) : -10;
        double mMaxTwr = mTwrVals.Length > 0 ? Math.Max(10, mTwrVals.Max()) : 10;

        TwrSeries =
        [
            new LineSeries<double>
            {
                Name = "TWR",
                Values = mTwrVals,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50"), 2),
                Fill = null,
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
                LineSmoothness = 0.35
            }
        ];
        TwrXAxes = ChartHelpers.BuildMonthlyDualXAxes(yearMonths, isLineChart: true);
        var (mTwrYAxes, mTwrMinY) = ChartHelpers.BuildPercentYAxis(mMinTwr, mMaxTwr);
        TwrYAxes = mTwrYAxes;
        TwrSections = ChartHelpers.BuildYearBandSections(
            mGroups,
            minX: 0,
            maxX: Math.Max(1, yearMonths.Count - 1),
            minY: mTwrMinY).ToArray();

        TwrTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= monthlyPerf.TwrOverTime.Count) return null;
            var pt = monthlyPerf.TwrOverTime[idx];
            var valBrush = pt.Twr >= 0 ? greenBrush : redBrush;
            return new ChartTooltipData(
                pt.YearMonth,
                [new ChartTooltipRow(greenBrush, "TWR", CurrencyFormatter.FormatPercent(pt.Twr, signed: true, decimals: 2), valBrush)],
                LineMarkers: [new ChartHoverMarker(pt.Twr * 100.0, greenBrush)]);
        };

        double mMinDd = mDdVals.Length > 0 ? mDdVals.Min() : -5.0;
        DrawdownSeries =
        [
            new LineSeries<double>
            {
                Name = "Drawdown",
                Values = mDdVals,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#E05252"), 1.8f),
                Fill = new SolidColorPaint(new SKColor(224, 82, 82, 42)),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
                LineSmoothness = 0.25
            }
        ];
        DrawdownXAxes = ChartHelpers.BuildMonthlyDualXAxes(yearMonths, isLineChart: true);
        var (mDdYAxes, mDdMinY) = ChartHelpers.BuildDrawdownYAxis(mMinDd);
        DrawdownYAxes = mDdYAxes;
        DrawdownSections = ChartHelpers.BuildYearBandSections(
            mGroups,
            minX: 0,
            maxX: Math.Max(1, yearMonths.Count - 1),
            minY: mDdMinY).ToArray();

        DrawdownTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= monthlyPerf.TwrOverTime.Count) return null;
            var ym = monthlyPerf.TwrOverTime[idx].YearMonth;
            double ddFrac = mDdVals[idx] / 100.0;
            return new ChartTooltipData(
                ym,
                [new ChartTooltipRow(redBrush, "Drawdown", CurrencyFormatter.FormatPercent(ddFrac, signed: false, decimals: 2), redBrush)],
                LineMarkers: [new ChartHoverMarker(mDdVals[idx], redBrush)]);
        };
    }

    private void BuildValueChart(
        PortfolioPerformanceResult perf,
        DailyPortfolioResult dailyPerf,
        string currency,
        bool privacy,
        IBrush blueBrush,
        IBrush greenBrush,
        IBrush lossBrush)
    {
        ValueLegendItems =
        [
            new ChartLegendItem(greenBrush, "Portfolio Value"),
            new ChartLegendItem(blueBrush, "Cost Basis")
        ];

        var res = EffectiveResolution;

        if (dailyPerf.HasDailyData && res is "Daily" or "Weekly")
        {
            var rawPts = res == "Weekly" ? dailyPerf.WeeklyPoints : dailyPerf.DailyPoints;
            // Exclude transient 0-value full-liquidation transition days so brokerage switches don't draw a 1-day needle to 0
            var pts = rawPts.Where(p => p.TotalValueCents > 0).ToList();
            if (pts.Count == 0) pts = rawPts.ToList();

            var dates = pts.Select(p => p.Date).ToList();
            var groups = ChartTickCalculator.ComputeYearGroups(dates);

            var totalVals = pts.Select(p => Math.Max(0.0, p.TotalValueCents / 100.0)).ToArray();
            var costBasisVals = pts.Select(p => Math.Max(0.0, p.CostBasisCents / 100.0)).ToArray();

            double maxVal = 0;
            for (int i = 0; i < pts.Count; i++)
            {
                if (totalVals[i] > maxVal) maxVal = totalVals[i];
                if (costBasisVals[i] > maxVal) maxVal = costBasisVals[i];
            }

            ValueSeries =
            [
                new LineSeries<double>
                {
                    Name = "Portfolio Value",
                    Values = totalVals,
                    Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50"), 1.8f),
                    Fill = new SolidColorPaint(new SKColor(45, 142, 80, 46)),
                    GeometrySize = 0,
                    GeometryFill = null,
                    GeometryStroke = null,
                    IsHoverable = false,
                    LineSmoothness = 0,
                    ZIndex = 2
                },
                new LineSeries<double>
                {
                    Name = "Cost Basis",
                    Values = costBasisVals,
                    Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#1791E8"), 1.6f),
                    Fill = new SolidColorPaint(new SKColor(23, 145, 232, 56)),
                    GeometrySize = 0,
                    GeometryFill = null,
                    GeometryStroke = null,
                    IsHoverable = false,
                    LineSmoothness = 0,
                    ZIndex = 3
                }
            ];
            ValueXAxes = ChartHelpers.BuildDailyDualXAxes(dates, isLineChart: true);
            var (valYAxes, valMinY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, maxVal);
            ValueYAxes = valYAxes;
            ValueSections = ChartHelpers.BuildYearBandSections(
                groups,
                minX: 0,
                maxX: Math.Max(1, dates.Count - 1),
                minY: valMinY).ToArray();

            ValueTooltipProvider = idx =>
            {
                if (idx < 0 || idx >= pts.Count) return null;
                var pt = pts[idx];
                long gainLoss = pt.TotalValueCents - pt.CostBasisCents;
                var glBrush = gainLoss >= 0 ? greenBrush : lossBrush;
                return new ChartTooltipData(
                    pt.Date,
                    [
                        new ChartTooltipRow(blueBrush, "Cost Basis", CurrencyFormatter.FormatCents(pt.CostBasisCents, currency, false, privacy), blueBrush),
                        new ChartTooltipRow(glBrush, "Gain/Loss", CurrencyFormatter.FormatCents(gainLoss, currency, false, privacy), glBrush)
                    ],
                    "Total",
                    CurrencyFormatter.FormatCents(pt.TotalValueCents, currency, false, privacy),
                    LineMarkers:
                    [
                        new ChartHoverMarker(totalVals[idx], greenBrush),
                        new ChartHoverMarker(costBasisVals[idx], blueBrush)
                    ]);
            };
            return;
        }

        // Monthly line + area fallback / selection
        var yearMonths = perf.Checkpoints.Select(c => c.YearMonth).ToList();
        var mGroups = ChartTickCalculator.ComputeYearGroups(yearMonths);

        var mTotalVals = perf.Checkpoints.Select(c => Math.Max(0.0, c.TotalValueCents / 100.0)).ToArray();
        var mCostBasisVals = perf.Checkpoints.Select(c => Math.Max(0.0, c.CostBasisCents / 100.0)).ToArray();

        double mMaxVal = 0;
        for (int i = 0; i < perf.Checkpoints.Count; i++)
        {
            if (mTotalVals[i] > mMaxVal) mMaxVal = mTotalVals[i];
            if (mCostBasisVals[i] > mMaxVal) mMaxVal = mCostBasisVals[i];
        }

        ValueSeries =
        [
            new LineSeries<double>
            {
                Name = "Portfolio Value",
                Values = mTotalVals,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50"), 2),
                Fill = new SolidColorPaint(new SKColor(45, 142, 80, 46)),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
                LineSmoothness = 0.25,
                ZIndex = 2
            },
            new LineSeries<double>
            {
                Name = "Cost Basis",
                Values = mCostBasisVals,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#1791E8"), 1.8f),
                Fill = new SolidColorPaint(new SKColor(23, 145, 232, 56)),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                IsHoverable = false,
                LineSmoothness = 0.25,
                ZIndex = 3
            }
        ];
        ValueXAxes = ChartHelpers.BuildMonthlyDualXAxes(yearMonths, isLineChart: true);
        var (mValYAxes, mValMinY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, mMaxVal);
        ValueYAxes = mValYAxes;
        ValueSections = ChartHelpers.BuildYearBandSections(
            mGroups,
            minX: 0,
            maxX: Math.Max(1, yearMonths.Count - 1),
            minY: mValMinY).ToArray();

        ValueTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= perf.Checkpoints.Count) return null;
            var cp = perf.Checkpoints[idx];
            var glBrush = cp.GainLossCents >= 0 ? greenBrush : lossBrush;
            return new ChartTooltipData(
                cp.YearMonth,
                [
                    new ChartTooltipRow(blueBrush, "Cost Basis", CurrencyFormatter.FormatCents(cp.CostBasisCents, currency, false, privacy), blueBrush),
                    new ChartTooltipRow(glBrush, "Gain/Loss", CurrencyFormatter.FormatCents(cp.GainLossCents, currency, false, privacy), glBrush)
                ],
                "Total",
                CurrencyFormatter.FormatCents(cp.TotalValueCents, currency, false, privacy),
                LineMarkers:
                [
                    new ChartHoverMarker(mTotalVals[idx], greenBrush),
                    new ChartHoverMarker(mCostBasisVals[idx], blueBrush)
                ]);
        };
    }

    private void ApplyCoverageMetrics(PortfolioSnapshot snapshot)
    {
        var cov = snapshot.Coverage;
        var currency = snapshot.Currency;
        var privacy = snapshot.Privacy;

        long currentVal = snapshot.Positions.ActivePositions.Count > 0
            ? snapshot.Positions.TotalCurrentValueCents
            : snapshot.Perf.CurrentValueCents;

        HasExpenseCoverage = cov.HasExpenseData && currentVal > 0;
        if (!HasExpenseCoverage) return;

        YearsInvestedDisplay = cov.YearsOfExpensesInvested.HasValue
            ? $"{cov.YearsOfExpensesInvested.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} yrs"
            : "—";

        var fixedYearsPart = cov.YearsOfFixedExpensesInvested.HasValue
            ? $"Fixed only: {cov.YearsOfFixedExpensesInvested.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} yrs · "
            : "";
        var avgMoStr = CurrencyFormatter.FormatCents(cov.TrailingMonthlyAvgExpensesCents, currency, true, privacy);
        YearsInvestedSubDisplay = $"{fixedYearsPart}Avg spend: {avgMoStr}/mo ({cov.TrailingMonthsUsed}m)";

        SwrHeaderLabel = $"SWR MONTHLY ({(SelectedSwrRate * 100.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%)";
        long swrMonthly = cov.ComputeSwrMonthlyCents(currentVal, SelectedSwrRate);
        SwrMonthlyDisplay = $"{CurrencyFormatter.FormatCents(swrMonthly, currency, true, privacy)}/mo";

        var covPct = cov.ComputeSwrExpenseCoveragePct(currentVal, SelectedSwrRate);
        var fixedPct = cov.ComputeSwrFixedCoveragePct(currentVal, SelectedSwrRate);
        var covParts = new List<string>(2);
        if (covPct.HasValue)
            covParts.Add($"{CurrencyFormatter.FormatPercent(covPct.Value, signed: false, decimals: 1)} of expenses");
        if (fixedPct.HasValue)
            covParts.Add($"{CurrencyFormatter.FormatPercent(fixedPct.Value, signed: false, decimals: 0)} of fixed");
        SwrCoverageSubDisplay = string.Join(" · ", covParts);

        SavingsDeployedDisplay = cov.OverallSavingsDeployedPct.HasValue
            ? CurrencyFormatter.FormatPercent(cov.OverallSavingsDeployedPct.Value, signed: false, decimals: 1)
            : "—";
        SavingsDeployedSubDisplay = cov.TotalBankingNetCashflowCents > 0
            ? $"{CurrencyFormatter.FormatCents(cov.TotalPortfolioContributionsCents, currency, true, privacy)} of {CurrencyFormatter.FormatCents(cov.TotalBankingNetCashflowCents, currency, true, privacy)} cashflow"
            : "No overlapping positive cashflow years";
    }

    private void BuildYearlySummaryTable(
        PortfolioPerformanceResult perf,
        PortfolioCoverageResult coverage,
        string currency,
        bool privacy,
        IBrush greenBrush,
        IBrush redBrush,
        IBrush blueBrush,
        IBrush neutralBrush)
    {
        var mutedBrush = ChartHelpers.ParseBrush("#6E7075");
        YearlySummaryRows.Clear();
        YearlySummaryTotal = null;
        if (perf.YearlySummary.Count == 0) return;

        foreach (var r in perf.YearlySummary.Reverse())
        {
            double? dep = coverage.DeploymentByYear.TryGetValue(r.Year, out var d) ? d : null;
            string depDisp = dep.HasValue
                ? CurrencyFormatter.FormatPercent(dep.Value, signed: false, decimals: 1)
                : "—";
            var depBrush = dep.HasValue ? blueBrush : mutedBrush;

            YearlySummaryRows.Add(new YearlyPortfolioRowViewModel(
                r.Year,
                r.StartingValueCents,
                r.NetChangeCents,
                r.ContributionsCents,
                r.GainCents,
                dep ?? double.NegativeInfinity,
                r.Year.ToString(),
                CurrencyFormatter.FormatCents(r.StartingValueCents, currency, false, privacy),
                CurrencyFormatter.FormatCents(r.NetChangeCents, currency, false, privacy),
                r.NetChangeCents > 0 ? greenBrush : r.NetChangeCents < 0 ? redBrush : neutralBrush,
                CurrencyFormatter.FormatCents(r.ContributionsCents, currency, false, privacy),
                r.ContributionsCents > 0 ? blueBrush : r.ContributionsCents < 0 ? redBrush : neutralBrush,
                CurrencyFormatter.FormatCents(r.GainCents, currency, false, privacy),
                r.GainCents > 0 ? greenBrush : r.GainCents < 0 ? redBrush : neutralBrush,
                depDisp,
                depBrush));
        }

        long totalNetChange = perf.YearlySummary.Sum(r => r.NetChangeCents);
        long totalContributions = perf.YearlySummary.Sum(r => r.ContributionsCents);
        long totalGain = perf.YearlySummary.Sum(r => r.GainCents);
        string totalDepDisp = coverage.OverallSavingsDeployedPct.HasValue
            ? CurrencyFormatter.FormatPercent(coverage.OverallSavingsDeployedPct.Value, signed: false, decimals: 1)
            : "—";

        YearlySummaryTotal = new YearlyPortfolioRowViewModel(
            0,
            0,
            totalNetChange,
            totalContributions,
            totalGain,
            coverage.OverallSavingsDeployedPct ?? 0.0,
            "Total",
            "—",
            CurrencyFormatter.FormatCents(totalNetChange, currency, false, privacy),
            totalNetChange > 0 ? greenBrush : totalNetChange < 0 ? redBrush : neutralBrush,
            CurrencyFormatter.FormatCents(totalContributions, currency, false, privacy),
            totalContributions > 0 ? blueBrush : totalContributions < 0 ? redBrush : neutralBrush,
            CurrencyFormatter.FormatCents(totalGain, currency, false, privacy),
            totalGain > 0 ? greenBrush : totalGain < 0 ? redBrush : neutralBrush,
            totalDepDisp,
            coverage.OverallSavingsDeployedPct.HasValue ? blueBrush : mutedBrush,
            isTotalRow: true);
    }

    private void BuildHoldingsTable(
        PositionAnalyticsResult pos,
        PortfolioPerformanceResult perf,
        string currency,
        bool privacy,
        IBrush greenBrush,
        IBrush redBrush,
        IBrush neutralBrush)
    {
        Holdings.Clear();
        HoldingsTotal = null;

        if (pos.ActivePositions.Count == 0)
        {
            HoldingsHeader = "Current Holdings";
            return;
        }

        var asOf = pos.ValuationDate ?? perf.LatestCheckpoint?.YearMonth;
        HoldingsHeader = string.IsNullOrWhiteSpace(asOf)
            ? "Current Holdings"
            : $"Current Holdings (as of {asOf})";

        long totalVal = pos.TotalCurrentValueCents;
        foreach (var h in pos.ActivePositions)
        {
            double pct = totalVal > 0 ? (double)h.CurrentValueCents / totalVal : 0.0;
            var secDisp = string.IsNullOrWhiteSpace(h.Label) ? h.Ticker : $"{h.Ticker} — {h.Label}";
            var gBrush = h.UnrealizedGainCents > 0 ? greenBrush : h.UnrealizedGainCents < 0 ? redBrush : neutralBrush;

            Holdings.Add(new HoldingRowViewModel(
                pct,
                h.Units,
                h.AvgCostPrice,
                h.CurrentPrice,
                h.CostBasisCents,
                h.CurrentValueCents,
                h.UnrealizedGainCents,
                h.UnrealizedGainPct ?? 0.0,
                secDisp,
                CurrencyFormatter.FormatPercent(pct, signed: false, decimals: 1),
                SecuritiesMath.UnitsToDisplay(h.Units, privacy),
                SecuritiesMath.PriceToDisplay(h.AvgCostPrice, currency),
                SecuritiesMath.PriceToDisplay(h.CurrentPrice, currency),
                CurrencyFormatter.FormatCents(h.CostBasisCents, currency, false, privacy),
                CurrencyFormatter.FormatCents(h.CurrentValueCents, currency, false, privacy),
                CurrencyFormatter.FormatCents(h.UnrealizedGainCents, currency, false, privacy),
                h.UnrealizedGainPct.HasValue
                    ? CurrencyFormatter.FormatPercent(h.UnrealizedGainPct.Value, signed: true, decimals: 1)
                    : "—",
                gBrush));
        }

        double totalUnrlPct = pos.TotalCostBasisCents > 0
            ? (double)pos.TotalUnrealizedGainCents / pos.TotalCostBasisCents
            : 0.0;
        var totalGainBrush = pos.TotalUnrealizedGainCents > 0 ? greenBrush : pos.TotalUnrealizedGainCents < 0 ? redBrush : neutralBrush;

        HoldingsTotal = new HoldingRowViewModel(
            1.0,
            0,
            0,
            0,
            pos.TotalCostBasisCents,
            totalVal,
            pos.TotalUnrealizedGainCents,
            totalUnrlPct,
            "Total",
            "100.0%",
            "",
            "",
            "",
            CurrencyFormatter.FormatCents(pos.TotalCostBasisCents, currency, false, privacy),
            CurrencyFormatter.FormatCents(totalVal, currency, false, privacy),
            CurrencyFormatter.FormatCents(pos.TotalUnrealizedGainCents, currency, false, privacy),
            pos.TotalCostBasisCents > 0
                ? CurrencyFormatter.FormatPercent(totalUnrlPct, signed: true, decimals: 1)
                : "—",
            totalGainBrush,
            isTotalRow: true);
    }

    private void BuildClosedPositionsTable(
        PositionAnalyticsResult pos,
        string currency,
        bool privacy,
        IBrush greenBrush,
        IBrush redBrush,
        IBrush neutralBrush)
    {
        ClosedPositions.Clear();
        ClosedPositionsTotal = null;

        foreach (var c in pos.ClosedPositions)
        {
            var secDisp = string.IsNullOrWhiteSpace(c.Label) ? c.Ticker : $"{c.Ticker} — {c.Label}";
            var gBrush = c.RealizedGainCents > 0 ? greenBrush : c.RealizedGainCents < 0 ? redBrush : neutralBrush;

            ClosedPositions.Add(new ClosedPositionRowViewModel(
                secDisp,
                $"{c.FirstTradeDate} → {c.LastTradeDate}",
                c.LastTradeDate,
                c.TotalBoughtCents,
                c.TotalSoldCents,
                c.TotalFeesCents,
                c.RealizedGainCents,
                c.RealizedGainPct ?? 0.0,
                CurrencyFormatter.FormatCents(c.TotalBoughtCents, currency, false, privacy),
                CurrencyFormatter.FormatCents(c.TotalSoldCents, currency, false, privacy),
                CurrencyFormatter.FormatCents(c.TotalFeesCents, currency, false, privacy),
                CurrencyFormatter.FormatCents(c.RealizedGainCents, currency, false, privacy),
                c.RealizedGainPct.HasValue
                    ? CurrencyFormatter.FormatPercent(c.RealizedGainPct.Value, signed: true, decimals: 1)
                    : "—",
                gBrush));
        }

        OnPropertyChanged(nameof(HasClosedPositions));

        if (pos.ClosedPositions.Count > 0)
        {
            long sumBought = pos.ClosedPositions.Sum(c => c.TotalBoughtCents);
            long sumSold = pos.ClosedPositions.Sum(c => c.TotalSoldCents);
            long sumFees = pos.ClosedPositions.Sum(c => c.TotalFeesCents);
            long sumRealized = pos.ClosedPositions.Sum(c => c.RealizedGainCents);
            double sumPct = sumBought > 0 ? (double)sumRealized / sumBought : 0.0;
            var totalBrush = sumRealized > 0 ? greenBrush : sumRealized < 0 ? redBrush : neutralBrush;

            ClosedPositionsTotal = new ClosedPositionRowViewModel(
                "Total",
                "",
                "",
                sumBought,
                sumSold,
                sumFees,
                sumRealized,
                sumPct,
                CurrencyFormatter.FormatCents(sumBought, currency, false, privacy),
                CurrencyFormatter.FormatCents(sumSold, currency, false, privacy),
                CurrencyFormatter.FormatCents(sumFees, currency, false, privacy),
                CurrencyFormatter.FormatCents(sumRealized, currency, false, privacy),
                sumBought > 0 ? CurrencyFormatter.FormatPercent(sumPct, signed: true, decimals: 1) : "—",
                totalBrush);
        }
    }
}
