using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;
using Tally.App.Controls;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class DashboardViewModel : ViewModelBase
{
    private const string TotalTrendKey = "__TOTAL__";
    private const string TrendLineHex = "#E9ECEF";
    private const byte DimmedBarAlpha = 64;

    private static readonly IBrush RisingBrush = ChartHelpers.ParseBrush("#E05252");
    private static readonly IBrush FallingBrush = ChartHelpers.ParseBrush("#2D8E50");
    private static readonly IBrush FlatBrush = ChartHelpers.ParseBrush("#909296");

    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly TransactionsViewModel _transactionsVm;

    private string? _monthlyTrendKey;
    private string? _yearlyCategoryTrendKey;
    private List<string> _lastMonthlyYearMonths = [];
    private List<string> _lastYearlyYears = [];
    private Dictionary<string, string> _categoryIdByName = new(StringComparer.Ordinal);

    // KPI values
    [ObservableProperty] private string _totalIncomeDisplay = "$0.00";
    [ObservableProperty] private string _totalExpensesDisplay = "$0.00";
    [ObservableProperty] private string _netCashflowDisplay = "$0.00";
    [ObservableProperty] private IBrush _netCashflowBrush = new SolidColorBrush(Color.Parse("#2D8E50"));
    [ObservableProperty] private string _transactionCountDisplay = "0";

    // Chart 1: Monthly Expenses by Type
    [ObservableProperty] private ISeries[] _monthlyExpensesSeries = [];
    [ObservableProperty] private Axis[] _monthlyExpensesXAxes = [];
    [ObservableProperty] private Axis[] _monthlyExpensesYAxes = [];
    [ObservableProperty] private RectangularSection[] _monthlyExpensesSections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _monthlyExpensesTooltipProvider;
    [ObservableProperty] private Action<ChartPlotClickInfo>? _monthlyExpensesClickHandler;
    [ObservableProperty] private Action<ChartPlotClickInfo>? _monthlyExpensesDoubleClickHandler;

    // Chart 2: Spending by Category per Year
    [ObservableProperty] private ISeries[] _yearlyCategorySeries = [];
    [ObservableProperty] private Axis[] _yearlyCategoryXAxes = [];
    [ObservableProperty] private Axis[] _yearlyCategoryYAxes = [];
    [ObservableProperty] private RectangularSection[] _yearlyCategorySections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _yearlyCategoryTooltipProvider;
    [ObservableProperty] private Action<ChartPlotClickInfo>? _yearlyCategoryClickHandler;
    [ObservableProperty] private Action<ChartPlotClickInfo>? _yearlyCategoryDoubleClickHandler;

    // Chart 3: Category Breakdown Donut
    [ObservableProperty] private ISeries[] _donutSeries = [];
    [ObservableProperty] private ChartLegendItem[] _donutLegend = [];
    [ObservableProperty] private Func<string, ChartTooltipData?>? _donutTooltipProvider;
    [ObservableProperty] private Action<string>? _donutSliceClickHandler;

    public DashboardViewModel(
        FinanceStore finance,
        SettingsStore settings,
        INavigationService navigation,
        TransactionsViewModel transactionsVm)
    {
        _finance = finance;
        _settings = settings;
        _navigation = navigation;
        _transactionsVm = transactionsVm;

        MonthlyExpensesClickHandler = OnMonthlyChartClicked;
        MonthlyExpensesDoubleClickHandler = OnMonthlyChartDoubleClicked;
        YearlyCategoryClickHandler = OnYearlyCategoryChartClicked;
        YearlyCategoryDoubleClickHandler = OnYearlyCategoryChartDoubleClicked;
        DonutSliceClickHandler = OnDonutSliceClicked;

        _finance.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    private void OnMonthlyChartClicked(ChartPlotClickInfo info)
    {
        string key = info.SeriesName is "Fixed" or "Cyclical" or "Irregular"
            ? info.SeriesName
            : TotalTrendKey;
        _monthlyTrendKey = string.Equals(_monthlyTrendKey, key, StringComparison.Ordinal) ? null : key;
        BuildDashboard();
    }

    private void OnYearlyCategoryChartClicked(ChartPlotClickInfo info)
    {
        string key = !string.IsNullOrWhiteSpace(info.SeriesName)
            ? info.SeriesName
            : TotalTrendKey;
        _yearlyCategoryTrendKey = string.Equals(_yearlyCategoryTrendKey, key, StringComparison.Ordinal) ? null : key;
        BuildDashboard();
    }

    private void OnMonthlyChartDoubleClicked(ChartPlotClickInfo info)
    {
        if (info.Index < 0 || info.Index >= _lastMonthlyYearMonths.Count) return;

        // Revert click-1 trend toggle so returning to Dashboard preserves previous state
        OnMonthlyChartClicked(info);

        var ym = _lastMonthlyYearMonths[info.Index];
        CategoryType? type = info.SeriesName switch
        {
            "Fixed" => CategoryType.Fixed,
            "Cyclical" => CategoryType.Cyclical,
            "Irregular" => CategoryType.Irregular,
            _ => null
        };

        _transactionsVm.ApplyDrillThroughFilter(
            dateFrom: $"{ym}-01",
            dateTo: PortfolioCheckpoints.GetMonthEndIso(ym),
            categoryType: type);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    private void OnYearlyCategoryChartDoubleClicked(ChartPlotClickInfo info)
    {
        if (info.Index < 0 || info.Index >= _lastYearlyYears.Count) return;

        // Revert click-1 trend toggle so returning to Dashboard preserves previous state
        OnYearlyCategoryChartClicked(info);

        var year = _lastYearlyYears[info.Index];
        string? catId = !string.IsNullOrWhiteSpace(info.SeriesName) &&
                        _categoryIdByName.TryGetValue(info.SeriesName, out var cid)
            ? cid
            : null;

        _transactionsVm.ApplyDrillThroughFilter(
            dateFrom: $"{year}-01-01",
            dateTo: $"{year}-12-31",
            categoryId: catId);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    private void OnDonutSliceClicked(string categoryName)
    {
        if (!_categoryIdByName.TryGetValue(categoryName, out var catId)) return;
        _transactionsVm.ApplyDrillThroughFilter(categoryId: catId);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(BuildDashboard);
    }

    private void BuildDashboard()
    {
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;
        var txns = _finance.Transactions;
        var cats = _finance.Categories;

        // 1. KPIs
        var summary = TransactionAnalytics.ComputeTransactionSummary(txns, cats);
        TotalIncomeDisplay = CurrencyFormatter.FormatCents(summary.TotalIncomeCents, currency, false, privacy);
        TotalExpensesDisplay = CurrencyFormatter.FormatCents(summary.TotalExpensesCents, currency, false, privacy);
        NetCashflowDisplay = CurrencyFormatter.FormatCents(summary.NetCents, currency, false, privacy);
        NetCashflowBrush = summary.NetCents >= 0
            ? ChartHelpers.ParseBrush("#2D8E50")
            : ChartHelpers.ParseBrush("#E05252");
        TransactionCountDisplay = summary.TransactionCount.ToString("N0", CultureInfo.InvariantCulture);

        var today = DateOnly.FromDateTime(DateTime.Now);
        var (firstDataDate, lastDataDate) = ComputeDatasetDateRange(txns, cats, today);

        // 2. Monthly Expenses by Type
        BuildMonthlyExpensesChart(txns, cats, currency, privacy, today, firstDataDate, lastDataDate);

        // 3. Yearly Category Spending & Donut (top 8)
        BuildCategoryCharts(txns, cats, currency, privacy, today, firstDataDate, lastDataDate);
    }

    private static (DateOnly? FirstDate, DateOnly? LastDate) ComputeDatasetDateRange(
        IReadOnlyList<Core.Models.Transaction> txns,
        IReadOnlyList<Core.Models.Category> cats,
        DateOnly today)
    {
        var excludedCatIds = cats
            .Where(c => c.ExcludeFromReports)
            .Select(c => c.Id)
            .ToHashSet(StringComparer.Ordinal);

        DateOnly? minDate = null;
        DateOnly? maxDate = null;

        foreach (var t in txns)
        {
            if (!string.IsNullOrEmpty(t.CategoryId) && excludedCatIds.Contains(t.CategoryId)) continue;
            if (!DateOnly.TryParseExact(t.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) continue;
            if (d > today) continue;

            if (minDate is null || d < minDate) minDate = d;
            if (maxDate is null || d > maxDate) maxDate = d;
        }

        return (minDate, maxDate);
    }

    private void BuildMonthlyExpensesChart(
        IReadOnlyList<Core.Models.Transaction> txns,
        IReadOnlyList<Core.Models.Category> cats,
        string currency,
        bool privacy,
        DateOnly today,
        DateOnly? firstDataDate,
        DateOnly? lastDataDate)
    {
        var monthly = PivotTableCalculator.ComputeMonthlyPivotTable(txns, cats);
        var yearMonths = monthly.Select(m => m.YearMonth).ToList();
        _lastMonthlyYearMonths = yearMonths;

        var fixedVals = monthly.Select(m => Math.Max(0.0, -m.FixedCents / 100.0)).ToArray();
        var cyclicalVals = monthly.Select(m => Math.Max(0.0, -m.CyclicalCents / 100.0)).ToArray();
        var irregularVals = monthly.Select(m => Math.Max(0.0, -m.IrregularCents / 100.0)).ToArray();

        double maxStack = 0;
        for (int i = 0; i < monthly.Count; i++)
        {
            double s = fixedVals[i] + cyclicalVals[i] + irregularVals[i];
            if (s > maxStack) maxStack = s;
        }

        var fixedBrush = ChartHelpers.ParseBrush("#B33030");
        var cycBrush = ChartHelpers.ParseBrush("#1791E8");
        var irrBrush = ChartHelpers.ParseBrush("#2D8E50");
        var trendBrush = ChartHelpers.ParseBrush(TrendLineHex);

        bool dimOthers = _monthlyTrendKey is not null && !string.Equals(_monthlyTrendKey, TotalTrendKey, StringComparison.Ordinal);

        var seriesList = new List<ISeries>(4)
        {
            new StackedColumnSeries<double>
            {
                Name = "Fixed",
                Values = fixedVals,
                Fill = new SolidColorPaint(ApplyAlpha("#B33030", dimOthers && _monthlyTrendKey != "Fixed" ? DimmedBarAlpha : (byte)255)),
                Padding = 1.6,
                MaxBarWidth = 8,
                IsHoverable = false
            },
            new StackedColumnSeries<double>
            {
                Name = "Cyclical",
                Values = cyclicalVals,
                Fill = new SolidColorPaint(ApplyAlpha("#1791E8", dimOthers && _monthlyTrendKey != "Cyclical" ? DimmedBarAlpha : (byte)255)),
                Padding = 1.6,
                MaxBarWidth = 8,
                IsHoverable = false
            },
            new StackedColumnSeries<double>
            {
                Name = "Irregular",
                Values = irregularVals,
                Fill = new SolidColorPaint(ApplyAlpha("#2D8E50", dimOthers && _monthlyTrendKey != "Irregular" ? DimmedBarAlpha : (byte)255)),
                Padding = 1.6,
                MaxBarWidth = 8,
                IsHoverable = false
            }
        };

        SpendingTrendResult? activeTrend = null;
        string activeTrendLabel = string.Empty;
        IBrush activeTrendSwatch = trendBrush;

        if (_monthlyTrendKey is not null && monthly.Count > 0)
        {
            bool hasCurrentYear = lastDataDate is { } ld && ld.Year == today.Year;

            var yearlySums = new Dictionary<int, double>();
            foreach (var m in monthly)
            {
                if (!TryParseYearMonth(m.YearMonth, out int y, out _)) continue;
                long cents = _monthlyTrendKey switch
                {
                    "Fixed" => -m.FixedCents,
                    "Cyclical" => -m.CyclicalCents,
                    "Irregular" => -m.IrregularCents,
                    _ => -(m.FixedCents + m.CyclicalCents + m.IrregularCents)
                };
                yearlySums[y] = yearlySums.TryGetValue(y, out var prev) ? prev + cents / 100.0 : cents / 100.0;
            }

            var points = yearlySums
                .OrderBy(kv => kv.Key)
                .Select(kv => new YearlySpendingPoint(kv.Key, kv.Value))
                .ToList();

            var (label, swatch) = _monthlyTrendKey switch
            {
                "Fixed" => ("Fixed", fixedBrush),
                "Cyclical" => ("Cyclical", cycBrush),
                "Irregular" => ("Irregular", irrBrush),
                _ => ("Total Expenses", trendBrush)
            };

            activeTrendLabel = label;
            activeTrendSwatch = swatch;
            activeTrend = SpendingTrendCalculator.Compute(points, hasCurrentYear, today, firstDataDate, lastDataDate);

            if (activeTrend.HasTrend)
            {
                double baselineOffset = 0.0;
                if (_monthlyTrendKey is "Cyclical" or "Irregular")
                {
                    var activeIndices = new List<int>(monthly.Count);
                    var fullActiveIndices = new List<int>(monthly.Count);
                    for (int i = 0; i < monthly.Count; i++)
                    {
                        if (!TryParseYearMonth(monthly[i].YearMonth, out int y, out int mo)) continue;
                        if (y < activeTrend.FirstActiveYear) continue;
                        activeIndices.Add(i);

                        bool isPartialStart = firstDataDate is { } fd && fd.Year == y && fd.Month == mo && fd.Day > 7;
                        int daysInMonth = DateTime.DaysInMonth(y, mo);
                        bool isPartialEnd = lastDataDate is { } ldt && ldt.Year == y && ldt.Month == mo && ldt.Day < daysInMonth - 4;
                        if (!isPartialStart && !isPartialEnd)
                        {
                            fullActiveIndices.Add(i);
                        }
                    }

                    var baseIndices = fullActiveIndices.Count > 0 ? fullActiveIndices : activeIndices;
                    if (baseIndices.Count > 0)
                    {
                        double baseSum = 0.0;
                        foreach (int idx in baseIndices)
                        {
                            baseSum += _monthlyTrendKey == "Cyclical"
                                ? fixedVals[idx]
                                : fixedVals[idx] + cyclicalVals[idx];
                        }
                        baselineOffset = baseSum / baseIndices.Count;
                    }
                }

                var trendPoints = new List<ObservablePoint>(monthly.Count);
                for (int i = 0; i < monthly.Count; i++)
                {
                    if (!TryParseYearMonth(monthly[i].YearMonth, out int y, out int mo)) continue;
                    if (y < activeTrend.FirstActiveYear) continue;
                    double ty = baselineOffset + activeTrend.EvaluateMonth(y, mo);
                    if (ty > maxStack) maxStack = ty;
                    trendPoints.Add(new ObservablePoint(i, ty));
                }

                if (trendPoints.Count > 0)
                {
                    seriesList.Add(CreateTrendLineSeries(trendPoints));
                }
            }
        }

        MonthlyExpensesSeries = seriesList.ToArray();

        var groups = ChartTickCalculator.ComputeYearGroups(yearMonths);
        MonthlyExpensesXAxes = ChartHelpers.BuildMonthlyDualXAxes(yearMonths, isLineChart: false);
        var (yAxes, minY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, maxStack);
        MonthlyExpensesYAxes = yAxes;
        MonthlyExpensesSections = ChartHelpers.BuildYearBandSections(
            groups,
            minX: -0.5,
            maxX: Math.Max(0.5, yearMonths.Count - 0.5),
            minY: minY).ToArray();

        var capturedTrend = activeTrend;
        var capturedLabel = activeTrendLabel;
        var capturedSwatch = activeTrendSwatch;

        MonthlyExpensesTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= monthly.Count) return null;
            if (capturedTrend is not null)
            {
                return BuildTrendTooltip(capturedLabel, capturedSwatch, capturedTrend, currency, privacy);
            }

            double f = fixedVals[idx], c = cyclicalVals[idx], irr = irregularVals[idx];
            double total = f + c + irr;
            return new ChartTooltipData(
                monthly[idx].YearMonth,
                [
                    new ChartTooltipRow(fixedBrush, "Fixed", CurrencyFormatter.FormatDollars(f, currency, false, privacy)),
                    new ChartTooltipRow(cycBrush, "Cyclical", CurrencyFormatter.FormatDollars(c, currency, false, privacy)),
                    new ChartTooltipRow(irrBrush, "Irregular", CurrencyFormatter.FormatDollars(irr, currency, false, privacy))
                ],
                "Total",
                CurrencyFormatter.FormatDollars(total, currency, false, privacy));
        };
    }

    private void BuildCategoryCharts(
        IReadOnlyList<Core.Models.Transaction> txns,
        IReadOnlyList<Core.Models.Category> cats,
        string currency,
        bool privacy,
        DateOnly today,
        DateOnly? firstDataDate,
        DateOnly? lastDataDate)
    {
        var allSpending = TransactionAnalytics.ComputeYearlyCategorySpending(txns, cats);
        var spending = allSpending.Take(8).ToList();
        _categoryIdByName = spending.ToDictionary(c => c.CategoryName, c => c.CategoryId, StringComparer.Ordinal);

        if (_yearlyCategoryTrendKey is not null &&
            !string.Equals(_yearlyCategoryTrendKey, TotalTrendKey, StringComparison.Ordinal) &&
            !spending.Any(c => string.Equals(c.CategoryName, _yearlyCategoryTrendKey, StringComparison.Ordinal)))
        {
            _yearlyCategoryTrendKey = null;
        }

        var allYears = allSpending
            .SelectMany(c => c.YearlyBreakdown.Select(y => y.Year))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(y => y, StringComparer.Ordinal)
            .ToList();
        _lastYearlyYears = allYears;

        bool dimOthers = _yearlyCategoryTrendKey is not null &&
                         !string.Equals(_yearlyCategoryTrendKey, TotalTrendKey, StringComparison.Ordinal);

        var seriesList = new List<ISeries>(spending.Count + 1);
        var perCatValues = new List<(string Name, IBrush Brush, double[] Values)>(spending.Count);
        var yearTotals = new double[allYears.Count];

        for (int i = 0; i < spending.Count; i++)
        {
            var cat = spending[i];
            var hex = ChartHelpers.DashboardCategoryPalette[i % ChartHelpers.DashboardCategoryPalette.Length];
            var yearLookup = cat.YearlyBreakdown.ToDictionary(y => y.Year, y => Math.Max(0.0, y.SpendingCents / 100.0));
            var vals = allYears.Select(y => yearLookup.TryGetValue(y, out var v) ? v : 0.0).ToArray();
            for (int yIdx = 0; yIdx < vals.Length; yIdx++) yearTotals[yIdx] += vals[yIdx];

            bool isSelected = !dimOthers || string.Equals(cat.CategoryName, _yearlyCategoryTrendKey, StringComparison.Ordinal);
            perCatValues.Add((cat.CategoryName, ChartHelpers.ParseBrush(hex), vals));
            seriesList.Add(new StackedColumnSeries<double>
            {
                Name = cat.CategoryName,
                Values = vals,
                Fill = new SolidColorPaint(ApplyAlpha(hex, isSelected ? (byte)255 : DimmedBarAlpha)),
                Padding = 4,
                MaxBarWidth = 64,
                IsHoverable = false
            });
        }

        double maxYearTotal = yearTotals.Length > 0 ? yearTotals.Max() : 1;
        var trendBrush = ChartHelpers.ParseBrush(TrendLineHex);
        SpendingTrendResult? activeTrend = null;
        string activeTrendLabel = string.Empty;
        IBrush activeTrendSwatch = trendBrush;

        if (_yearlyCategoryTrendKey is not null && allYears.Count > 0)
        {
            int currentYear = today.Year;
            bool hasCurrentYear = lastDataDate is { } ld && ld.Year == currentYear;

            List<YearlySpendingPoint> trendInput;
            string label;
            IBrush swatch;
            int selectedIdx = -1;

            if (string.Equals(_yearlyCategoryTrendKey, TotalTrendKey, StringComparison.Ordinal))
            {
                var totalsByYear = new Dictionary<int, double>();
                foreach (var c in allSpending)
                {
                    foreach (var yb in c.YearlyBreakdown)
                    {
                        if (!int.TryParse(yb.Year, CultureInfo.InvariantCulture, out int yr)) continue;
                        totalsByYear[yr] = totalsByYear.TryGetValue(yr, out var prev)
                            ? prev + yb.SpendingCents / 100.0
                            : yb.SpendingCents / 100.0;
                    }
                }
                trendInput = totalsByYear
                    .OrderBy(kv => kv.Key)
                    .Select(kv => new YearlySpendingPoint(kv.Key, kv.Value))
                    .ToList();
                label = "Total Expenses";
                swatch = trendBrush;
            }
            else
            {
                selectedIdx = spending.FindIndex(c => string.Equals(c.CategoryName, _yearlyCategoryTrendKey, StringComparison.Ordinal));
                var selectedCat = spending[selectedIdx];
                var catLookup = selectedCat.YearlyBreakdown.ToDictionary(y => y.Year, y => y.SpendingCents / 100.0, StringComparer.Ordinal);
                trendInput = [];
                foreach (var yStr in allYears)
                {
                    if (!int.TryParse(yStr, CultureInfo.InvariantCulture, out int yr)) continue;
                    trendInput.Add(new YearlySpendingPoint(yr, catLookup.TryGetValue(yStr, out var v) ? v : 0.0));
                }
                label = selectedCat.CategoryName;
                swatch = perCatValues[selectedIdx].Brush;
            }

            activeTrendLabel = label;
            activeTrendSwatch = swatch;
            activeTrend = SpendingTrendCalculator.Compute(trendInput, hasCurrentYear, today, firstDataDate, lastDataDate);

            if (activeTrend.HasTrend)
            {
                double baselineOffset = 0.0;
                if (!string.Equals(_yearlyCategoryTrendKey, TotalTrendKey, StringComparison.Ordinal) && selectedIdx > 0)
                {
                    var activeIndices = new List<int>(allYears.Count);
                    var fullActiveIndices = new List<int>(allYears.Count);
                    for (int i = 0; i < allYears.Count; i++)
                    {
                        if (!int.TryParse(allYears[i], CultureInfo.InvariantCulture, out int yr)) continue;
                        if (yr < activeTrend.FirstActiveYear) continue;
                        activeIndices.Add(i);
                        if (SpendingTrendCalculator.ComputeYearCoverage(yr, firstDataDate, lastDataDate, currentYear) >= 0.9999)
                        {
                            fullActiveIndices.Add(i);
                        }
                    }

                    var baseIndices = fullActiveIndices.Count > 0 ? fullActiveIndices : activeIndices;
                    if (baseIndices.Count > 0)
                    {
                        double baseSum = 0.0;
                        foreach (int idx in baseIndices)
                        {
                            for (int j = 0; j < selectedIdx; j++)
                            {
                                baseSum += perCatValues[j].Values[idx];
                            }
                        }
                        baselineOffset = baseSum / baseIndices.Count;
                    }
                }

                var trendPoints = new List<ObservablePoint>(allYears.Count);
                for (int i = 0; i < allYears.Count; i++)
                {
                    if (!int.TryParse(allYears[i], CultureInfo.InvariantCulture, out int yr)) continue;
                    if (yr < activeTrend.FirstActiveYear) continue;
                    double ty = baselineOffset + activeTrend.EvaluateYear(yr);
                    if (ty > maxYearTotal) maxYearTotal = ty;
                    trendPoints.Add(new ObservablePoint(i, ty));
                }

                if (trendPoints.Count > 0)
                {
                    seriesList.Add(CreateTrendLineSeries(trendPoints));
                }
            }
        }

        YearlyCategorySeries = seriesList.ToArray();
        YearlyCategoryXAxes = ChartHelpers.BuildCategoryXAxis(allYears, isLineChart: false);
        var (yAxes, minY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, maxYearTotal);
        YearlyCategoryYAxes = yAxes;
        YearlyCategorySections = ChartHelpers.BuildAxisSpineSections(minX: -0.5, minY: minY).ToArray();

        var capturedTrend = activeTrend;
        var capturedLabel = activeTrendLabel;
        var capturedSwatch = activeTrendSwatch;

        YearlyCategoryTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= allYears.Count) return null;
            if (capturedTrend is not null)
            {
                return BuildTrendTooltip(capturedLabel, capturedSwatch, capturedTrend, currency, privacy);
            }

            var rows = new List<ChartTooltipRow>(perCatValues.Count);
            double total = 0;
            foreach (var item in perCatValues)
            {
                double v = item.Values[idx];
                total += v;
                rows.Add(new ChartTooltipRow(item.Brush, item.Name, CurrencyFormatter.FormatDollars(v, currency, false, privacy)));
            }
            return new ChartTooltipData(
                allYears[idx],
                rows,
                "Total",
                CurrencyFormatter.FormatDollars(total, currency, false, privacy));
        };

        // Donut chart (top 8 categories)
        double top8Sum = spending.Sum(c => Math.Max(0.0, c.TotalSpendingCents / 100.0));
        var donutSeriesList = new List<ISeries>(spending.Count);
        var legendList = new List<ChartLegendItem>(spending.Count);
        var sliceMap = new Dictionary<string, (IBrush Brush, double Dollars, double Pct)>(StringComparer.Ordinal);

        for (int i = 0; i < spending.Count; i++)
        {
            var cat = spending[i];
            var hex = ChartHelpers.DashboardCategoryPalette[i % ChartHelpers.DashboardCategoryPalette.Length];
            double dollars = Math.Max(0.0, cat.TotalSpendingCents / 100.0);
            double pct = top8Sum > 0 ? dollars / top8Sum : 0.0;
            var brush = ChartHelpers.ParseBrush(hex);

            sliceMap[cat.CategoryName] = (brush, dollars, pct);
            legendList.Add(new ChartLegendItem(brush, cat.CategoryName));
            donutSeriesList.Add(new PieSeries<double>
            {
                Name = cat.CategoryName,
                Values = [dollars],
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor(hex)),
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#1A1B1E"), 2),
                InnerRadius = 56,
                Pushout = 0
            });
        }

        DonutSeries = donutSeriesList.ToArray();
        DonutLegend = legendList.OrderBy(l => l.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        DonutTooltipProvider = name =>
        {
            if (!sliceMap.TryGetValue(name, out var info)) return null;
            var amtText = CurrencyFormatter.FormatDollars(info.Dollars, currency, false, privacy);
            var pctText = privacy ? "XX.X%" : CurrencyFormatter.FormatPercent(info.Pct, signed: false, decimals: 1);
            return new ChartTooltipData(
                name,
                [new ChartTooltipRow(info.Brush, pctText, amtText)]);
        };
    }

    private static ChartTooltipData BuildTrendTooltip(
        string label,
        IBrush swatchBrush,
        SpendingTrendResult trend,
        string currency,
        bool privacy)
    {
        if (!trend.HasTrend)
        {
            return new ChartTooltipData(
                $"{label} Trend",
                [new ChartTooltipRow(swatchBrush, trend.InsufficientDataReason ?? "Need at least 2 years of data", "—")]);
        }

        var pctBrush = trend.AnnualizedGrowthFraction > 0.0005
            ? RisingBrush
            : trend.AnnualizedGrowthFraction < -0.0005
                ? FallingBrush
                : FlatBrush;

        return new ChartTooltipData(
            $"{label} Trend",
            [
                new ChartTooltipRow(
                    pctBrush,
                    "Annualized",
                    $"{CurrencyFormatter.FormatPercent(trend.AnnualizedGrowthFraction, signed: true, decimals: 1)}/yr",
                    pctBrush),
                new ChartTooltipRow(
                    swatchBrush,
                    $"{trend.CurrentYear} Est.",
                    CurrencyFormatter.FormatDollars(trend.CurrentYearEstimateDollars, currency, noCents: true, privacyMode: privacy)),
                new ChartTooltipRow(
                    swatchBrush,
                    $"{trend.NextYear} Est.",
                    CurrencyFormatter.FormatDollars(trend.NextYearEstimateDollars, currency, noCents: true, privacyMode: privacy))
            ]);
    }

    private static LineSeries<ObservablePoint> CreateTrendLineSeries(IReadOnlyList<ObservablePoint> points) =>
        new()
        {
            Name = "Trend",
            Values = points,
            Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor(TrendLineHex), 2.5f)
            {
                PathEffect = new DashEffect([6, 4])
            },
            Fill = null,
            GeometrySize = 0,
            GeometryFill = null,
            GeometryStroke = null,
            LineSmoothness = 0,
            IsHoverable = false,
            ZIndex = 10
        };

    private static SKColor ApplyAlpha(string hex, byte alpha) =>
        ChartHelpers.ParseSkColor(hex).WithAlpha(alpha);

    private static bool TryParseYearMonth(string yearMonth, out int year, out int month)
    {
        year = 0;
        month = 0;
        return yearMonth.Length >= 7 &&
               int.TryParse(yearMonth.AsSpan(0, 4), CultureInfo.InvariantCulture, out year) &&
               int.TryParse(yearMonth.AsSpan(5, 2), CultureInfo.InvariantCulture, out month) &&
               month is >= 1 and <= 12;
    }
}
