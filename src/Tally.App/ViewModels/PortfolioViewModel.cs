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
    public string YearDisplay { get; }
    public string StartingValueDisplay { get; }
    public string NetChangeDisplay { get; }
    public IBrush NetChangeBrush { get; }
    public string ContributionsDisplay { get; }
    public IBrush ContributionsBrush { get; }
    public string GainDisplay { get; }
    public IBrush GainBrush { get; }
    public FontWeight ValueFontWeight { get; }
    public bool IsTotalRow { get; }

    public YearlyPortfolioRowViewModel(
        int year,
        long startingValueCents,
        long netChangeCents,
        long contributionsCents,
        long gainCents,
        string yearDisplay,
        string startingValueDisplay,
        string netChangeDisplay,
        IBrush netChangeBrush,
        string contributionsDisplay,
        IBrush contributionsBrush,
        string gainDisplay,
        IBrush gainBrush,
        bool isTotalRow = false)
    {
        Year = year;
        StartingValueCents = startingValueCents;
        NetChangeCents = netChangeCents;
        ContributionsCents = contributionsCents;
        GainCents = gainCents;
        YearDisplay = yearDisplay;
        StartingValueDisplay = startingValueDisplay;
        NetChangeDisplay = netChangeDisplay;
        NetChangeBrush = netChangeBrush;
        ContributionsDisplay = contributionsDisplay;
        ContributionsBrush = contributionsBrush;
        GainDisplay = gainDisplay;
        GainBrush = gainBrush;
        ValueFontWeight = isTotalRow ? FontWeight.SemiBold : FontWeight.Normal;
        IsTotalRow = isTotalRow;
    }
}

public sealed class HoldingRowViewModel
{
    public double Percent { get; }
    public long Units { get; }
    public long Price { get; }
    public long ValueCents { get; }
    public string SecurityDisplay { get; }
    public string PercentDisplay { get; }
    public string UnitsDisplay { get; }
    public string PriceDisplay { get; }
    public string ValueDisplay { get; }
    public bool IsTotalRow { get; }

    public HoldingRowViewModel(
        double percent,
        long units,
        long price,
        long valueCents,
        string securityDisplay,
        string percentDisplay,
        string unitsDisplay,
        string priceDisplay,
        string valueDisplay,
        bool isTotalRow = false)
    {
        Percent = percent;
        Units = units;
        Price = price;
        ValueCents = valueCents;
        SecurityDisplay = securityDisplay;
        PercentDisplay = percentDisplay;
        UnitsDisplay = unitsDisplay;
        PriceDisplay = priceDisplay;
        ValueDisplay = valueDisplay;
        IsTotalRow = isTotalRow;
    }
}

public sealed partial class PortfolioViewModel : ViewModelBase
{
    private readonly SecuritiesStore _store;
    private readonly SettingsStore _settings;
    private readonly PriceRefreshService _priceRefresh;
    private readonly INotificationService _notifications;

    [ObservableProperty] private bool _isFetching;
    [ObservableProperty] private string _netInvestedDisplay = "$0.00";
    [ObservableProperty] private string _totalGainLossDisplay = "$0.00";
    [ObservableProperty] private string _totalGainLossPctDisplay = "—";
    [ObservableProperty] private IBrush _gainLossBrush = ChartHelpers.ParseBrush("#2D8E50");
    [ObservableProperty] private string _annReturnDisplay = "—";
    [ObservableProperty] private IBrush _annReturnBrush = ChartHelpers.ParseBrush("#2D8E50");
    [ObservableProperty] private string _maxDrawdownDisplay = "0.00%";
    [ObservableProperty] private string _holdingsHeader = "Current Holdings";

    // Chart 1: TWR Over Time
    [ObservableProperty] private ISeries[] _twrSeries = [];
    [ObservableProperty] private Axis[] _twrXAxes = [];
    [ObservableProperty] private Axis[] _twrYAxes = [];
    [ObservableProperty] private RectangularSection[] _twrSections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _twrTooltipProvider;

    // Chart 2: Portfolio Value Over Time
    [ObservableProperty] private ISeries[] _valueSeries = [];
    [ObservableProperty] private Axis[] _valueXAxes = [];
    [ObservableProperty] private Axis[] _valueYAxes = [];
    [ObservableProperty] private RectangularSection[] _valueSections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _valueTooltipProvider;

    [ObservableProperty] private YearlyPortfolioRowViewModel? _yearlySummaryTotal;
    [ObservableProperty] private HoldingRowViewModel? _holdingsTotal;

    public bool HasYearlySummaryTotal => YearlySummaryTotal is not null;
    public bool HasHoldingsTotal => HoldingsTotal is not null;

    partial void OnYearlySummaryTotalChanged(YearlyPortfolioRowViewModel? value) => OnPropertyChanged(nameof(HasYearlySummaryTotal));
    partial void OnHoldingsTotalChanged(HoldingRowViewModel? value) => OnPropertyChanged(nameof(HasHoldingsTotal));

    public ObservableCollection<YearlyPortfolioRowViewModel> YearlySummaryRows { get; } = [];
    public ObservableCollection<HoldingRowViewModel> Holdings { get; } = [];

    public PortfolioViewModel(
        SecuritiesStore store,
        SettingsStore settings,
        PriceRefreshService priceRefresh,
        INotificationService notifications)
    {
        _store = store;
        _settings = settings;
        _priceRefresh = priceRefresh;
        _notifications = notifications;

        _store.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    [RelayCommand]
    private async Task FetchCurrentPricesAsync()
    {
        if (IsFetching) return;
        IsFetching = true;
        try
        {
            var (updated, errors) = await _priceRefresh.FetchCurrentPortfolioPricesAsync();
            if (errors.Count > 0)
                _notifications.ShowWarning("Price Fetch Completed with Warnings", $"Updated {updated} security(s). Errors: {string.Join("; ", errors)}");
            else
                _notifications.ShowSuccess("Prices Updated", $"Fetched latest prices for {updated} active holding(s).");
        }
        finally
        {
            IsFetching = false;
        }
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(BuildPortfolio);
    }

    private void BuildPortfolio()
    {
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        var perf = PortfolioPerformance.Compute(
            _store.Securities,
            _store.SecurityTransactions,
            _store.SecurityPriceCache);

        NetInvestedDisplay = CurrencyFormatter.FormatCents(perf.NetInvestedCents, currency, false, privacy);
        TotalGainLossDisplay = CurrencyFormatter.FormatCents(perf.TotalGainLossCents, currency, false, privacy);
        TotalGainLossPctDisplay = perf.TotalGainLossPct.HasValue
            ? CurrencyFormatter.FormatPercent(perf.TotalGainLossPct.Value, signed: false, decimals: 2)
            : "—";
        GainLossBrush = perf.TotalGainLossCents >= 0
            ? ChartHelpers.ParseBrush("#2D8E50")
            : ChartHelpers.ParseBrush("#E05252");

        AnnReturnDisplay = perf.AnnualizedTwr.HasValue
            ? CurrencyFormatter.FormatPercent(perf.AnnualizedTwr.Value, signed: false, decimals: 2)
            : "—";
        AnnReturnBrush = (perf.AnnualizedTwr ?? 0) >= 0
            ? ChartHelpers.ParseBrush("#2D8E50")
            : ChartHelpers.ParseBrush("#E05252");

        MaxDrawdownDisplay = CurrencyFormatter.FormatPercent(perf.MaxDrawdown, signed: false, decimals: 2);

        // Chart 1: TWR Over Time (line starts flush at X=0, zero dots)
        var yearMonths = perf.Checkpoints.Select(c => c.YearMonth).ToList();
        var groups = ChartTickCalculator.ComputeYearGroups(yearMonths);
        var twrVals = perf.TwrOverTime.Select(p => p.Twr * 100.0).ToArray();
        double minTwr = twrVals.Length > 0 ? Math.Min(0, twrVals.Min()) : -10;
        double maxTwr = twrVals.Length > 0 ? Math.Max(10, twrVals.Max()) : 10;

        TwrSeries =
        [
            new LineSeries<double>
            {
                Name = "TWR",
                Values = twrVals,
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
        var (twrYAxes, twrMinY) = ChartHelpers.BuildPercentYAxis(minTwr, maxTwr);
        TwrYAxes = twrYAxes;
        TwrSections = ChartHelpers.BuildYearBandSections(
            groups,
            minX: 0,
            maxX: Math.Max(1, yearMonths.Count - 1),
            minY: twrMinY).ToArray();

        var greenBrush = ChartHelpers.ParseBrush("#2D8E50");
        var redBrush = ChartHelpers.ParseBrush("#E05252");
        TwrTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= perf.TwrOverTime.Count) return null;
            var pt = perf.TwrOverTime[idx];
            var valBrush = pt.Twr >= 0 ? greenBrush : redBrush;
            return new ChartTooltipData(
                pt.YearMonth,
                [new ChartTooltipRow(greenBrush, "TWR", CurrencyFormatter.FormatPercent(pt.Twr, signed: true, decimals: 2), valBrush)],
                LineMarkers: [new ChartHoverMarker(pt.Twr * 100.0, greenBrush)]);
        };

        // Chart 2: Portfolio Value Over Time (Cost Basis + Positive Gain green / Negative Loss red)
        var costBasisVals = perf.Checkpoints.Select(c => Math.Max(0.0, c.CostBasisCents / 100.0)).ToArray();
        var posGainVals = perf.Checkpoints.Select(c => c.GainLossCents > 0 ? c.GainLossCents / 100.0 : 0.0).ToArray();
        var negLossVals = perf.Checkpoints.Select(c => c.GainLossCents < 0 ? Math.Abs(c.GainLossCents) / 100.0 : 0.0).ToArray();

        double maxBarTotal = 0;
        for (int i = 0; i < perf.Checkpoints.Count; i++)
        {
            double s = costBasisVals[i] + posGainVals[i] + negLossVals[i];
            if (s > maxBarTotal) maxBarTotal = s;
        }

        ValueSeries =
        [
            new StackedColumnSeries<double>
            {
                Name = "Cost Basis",
                Values = costBasisVals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#1791E8")),
                Padding = 1.5,
                MaxBarWidth = 9,
                IsHoverable = false
            },
            new StackedColumnSeries<double>
            {
                Name = "Gain",
                Values = posGainVals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50")),
                Padding = 1.5,
                MaxBarWidth = 9,
                IsHoverable = false
            },
            new StackedColumnSeries<double>
            {
                Name = "Loss",
                Values = negLossVals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#E03131")),
                Padding = 1.5,
                MaxBarWidth = 9,
                IsHoverable = false
            }
        ];
        ValueXAxes = ChartHelpers.BuildMonthlyDualXAxes(yearMonths, isLineChart: false);
        var (valYAxes, valMinY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, maxBarTotal);
        ValueYAxes = valYAxes;
        ValueSections = ChartHelpers.BuildYearBandSections(
            groups,
            minX: -0.5,
            maxX: Math.Max(0.5, yearMonths.Count - 0.5),
            minY: valMinY).ToArray();

        var blueBrush = ChartHelpers.ParseBrush("#1791E8");
        var lossBrush = ChartHelpers.ParseBrush("#E03131");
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
                CurrencyFormatter.FormatCents(cp.TotalValueCents, currency, false, privacy));
        };

        // Yearly Summary Table
        var neutralBrush = ChartHelpers.ParseBrush("#C1C2C5");
        YearlySummaryRows.Clear();
        YearlySummaryTotal = null;
        if (perf.YearlySummary.Count > 0)
        {
            foreach (var r in perf.YearlySummary.Reverse())
            {
                YearlySummaryRows.Add(new YearlyPortfolioRowViewModel(
                    r.Year,
                    r.StartingValueCents,
                    r.NetChangeCents,
                    r.ContributionsCents,
                    r.GainCents,
                    r.Year.ToString(),
                    CurrencyFormatter.FormatCents(r.StartingValueCents, currency, false, privacy),
                    CurrencyFormatter.FormatCents(r.NetChangeCents, currency, false, privacy),
                    r.NetChangeCents > 0 ? greenBrush : r.NetChangeCents < 0 ? redBrush : neutralBrush,
                    CurrencyFormatter.FormatCents(r.ContributionsCents, currency, false, privacy),
                    r.ContributionsCents > 0 ? blueBrush : r.ContributionsCents < 0 ? redBrush : neutralBrush,
                    CurrencyFormatter.FormatCents(r.GainCents, currency, false, privacy),
                    r.GainCents > 0 ? greenBrush : r.GainCents < 0 ? redBrush : neutralBrush));
            }

            long totalNetChange = perf.YearlySummary.Sum(r => r.NetChangeCents);
            long totalContributions = perf.YearlySummary.Sum(r => r.ContributionsCents);
            long totalGain = perf.YearlySummary.Sum(r => r.GainCents);

            YearlySummaryTotal = new YearlyPortfolioRowViewModel(
                0,
                0,
                totalNetChange,
                totalContributions,
                totalGain,
                "Total",
                "—",
                CurrencyFormatter.FormatCents(totalNetChange, currency, false, privacy),
                totalNetChange > 0 ? greenBrush : totalNetChange < 0 ? redBrush : neutralBrush,
                CurrencyFormatter.FormatCents(totalContributions, currency, false, privacy),
                totalContributions > 0 ? blueBrush : totalContributions < 0 ? redBrush : neutralBrush,
                CurrencyFormatter.FormatCents(totalGain, currency, false, privacy),
                totalGain > 0 ? greenBrush : totalGain < 0 ? redBrush : neutralBrush,
                isTotalRow: true);
        }

        // Current Holdings Table
        Holdings.Clear();
        HoldingsTotal = null;
        if (perf.LatestCheckpoint is { } latest)
        {
            HoldingsHeader = $"Current Holdings ({latest.YearMonth})";
            long totalVal = latest.TotalValueCents;

            foreach (var h in latest.Holdings.OrderByDescending(x => x.ValueCents))
            {
                double pct = totalVal > 0 ? (double)h.ValueCents / totalVal : 0.0;
                var secDisp = string.IsNullOrWhiteSpace(h.Label) ? h.Ticker : $"{h.Ticker} — {h.Label}";
                Holdings.Add(new HoldingRowViewModel(
                    pct,
                    h.Units,
                    h.Price,
                    h.ValueCents,
                    secDisp,
                    CurrencyFormatter.FormatPercent(pct, signed: false, decimals: 2),
                    SecuritiesMath.UnitsToDisplay(h.Units, privacy),
                    SecuritiesMath.PriceToDisplay(h.Price, currency),
                    CurrencyFormatter.FormatCents(h.ValueCents, currency, false, privacy)));
            }

            if (latest.Holdings.Count > 0)
            {
                HoldingsTotal = new HoldingRowViewModel(
                    1.0,
                    0,
                    0,
                    totalVal,
                    "Total",
                    "100.00%",
                    "",
                    "",
                    CurrencyFormatter.FormatCents(totalVal, currency, false, privacy),
                    isTotalRow: true);
            }
        }
        else
        {
            HoldingsHeader = "Current Holdings";
        }
    }
}
