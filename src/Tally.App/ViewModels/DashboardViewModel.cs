using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Tally.App.Controls;
using Tally.Core.Domain;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class DashboardViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;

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

    // Chart 2: Spending by Category per Year
    [ObservableProperty] private ISeries[] _yearlyCategorySeries = [];
    [ObservableProperty] private Axis[] _yearlyCategoryXAxes = [];
    [ObservableProperty] private Axis[] _yearlyCategoryYAxes = [];
    [ObservableProperty] private RectangularSection[] _yearlyCategorySections = [];
    [ObservableProperty] private Func<int, ChartTooltipData?>? _yearlyCategoryTooltipProvider;

    // Chart 3: Category Breakdown Donut
    [ObservableProperty] private ISeries[] _donutSeries = [];
    [ObservableProperty] private ChartLegendItem[] _donutLegend = [];
    [ObservableProperty] private Func<string, ChartTooltipData?>? _donutTooltipProvider;

    public DashboardViewModel(FinanceStore finance, SettingsStore settings)
    {
        _finance = finance;
        _settings = settings;

        _finance.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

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

        // 2. Monthly Expenses by Type
        BuildMonthlyExpensesChart(txns, cats, currency, privacy);

        // 3. Yearly Category Spending & Donut (top 8)
        BuildCategoryCharts(txns, cats, currency, privacy);
    }

    private void BuildMonthlyExpensesChart(
        IReadOnlyList<Core.Models.Transaction> txns,
        IReadOnlyList<Core.Models.Category> cats,
        string currency,
        bool privacy)
    {
        var monthly = PivotTableCalculator.ComputeMonthlyPivotTable(txns, cats);
        var yearMonths = monthly.Select(m => m.YearMonth).ToList();

        var fixedVals = monthly.Select(m => Math.Max(0.0, -m.FixedCents / 100.0)).ToArray();
        var cyclicalVals = monthly.Select(m => Math.Max(0.0, -m.CyclicalCents / 100.0)).ToArray();
        var irregularVals = monthly.Select(m => Math.Max(0.0, -m.IrregularCents / 100.0)).ToArray();

        double maxStack = 0;
        for (int i = 0; i < monthly.Count; i++)
        {
            double s = fixedVals[i] + cyclicalVals[i] + irregularVals[i];
            if (s > maxStack) maxStack = s;
        }

        MonthlyExpensesSeries =
        [
            new StackedColumnSeries<double>
            {
                Name = "Fixed",
                Values = fixedVals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#B33030")),
                Padding = 0.5,
                MaxBarWidth = 10,
                IsHoverable = false
            },
            new StackedColumnSeries<double>
            {
                Name = "Cyclical",
                Values = cyclicalVals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#1791E8")),
                Padding = 0.5,
                MaxBarWidth = 10,
                IsHoverable = false
            },
            new StackedColumnSeries<double>
            {
                Name = "Irregular",
                Values = irregularVals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#2D8E50")),
                Padding = 0.5,
                MaxBarWidth = 10,
                IsHoverable = false
            }
        ];

        var groups = ChartTickCalculator.ComputeYearGroups(yearMonths);
        MonthlyExpensesXAxes = ChartHelpers.BuildMonthlyDualXAxes(yearMonths, isLineChart: false);
        var (yAxes, minY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, maxStack);
        MonthlyExpensesYAxes = yAxes;
        MonthlyExpensesSections = ChartHelpers.BuildYearBandSections(
            groups,
            minX: -0.5,
            maxX: Math.Max(0.5, yearMonths.Count - 0.5),
            minY: minY).ToArray();

        var fixedBrush = ChartHelpers.ParseBrush("#B33030");
        var cycBrush = ChartHelpers.ParseBrush("#1791E8");
        var irrBrush = ChartHelpers.ParseBrush("#2D8E50");

        MonthlyExpensesTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= monthly.Count) return null;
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
        bool privacy)
    {
        var spending = TransactionAnalytics.ComputeYearlyCategorySpending(txns, cats)
            .Take(8)
            .ToList();

        var allYears = spending
            .SelectMany(c => c.YearlyBreakdown.Select(y => y.Year))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(y => y, StringComparer.Ordinal)
            .ToList();

        var seriesList = new List<ISeries>(spending.Count);
        var perCatValues = new List<(string Name, IBrush Brush, double[] Values)>(spending.Count);
        var yearTotals = new double[allYears.Count];

        for (int i = 0; i < spending.Count; i++)
        {
            var cat = spending[i];
            var hex = ChartHelpers.DashboardCategoryPalette[i % ChartHelpers.DashboardCategoryPalette.Length];
            var yearLookup = cat.YearlyBreakdown.ToDictionary(y => y.Year, y => Math.Max(0.0, y.SpendingCents / 100.0));
            var vals = allYears.Select(y => yearLookup.TryGetValue(y, out var v) ? v : 0.0).ToArray();
            for (int yIdx = 0; yIdx < vals.Length; yIdx++) yearTotals[yIdx] += vals[yIdx];

            perCatValues.Add((cat.CategoryName, ChartHelpers.ParseBrush(hex), vals));
            seriesList.Add(new StackedColumnSeries<double>
            {
                Name = cat.CategoryName,
                Values = vals,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor(hex)),
                Padding = 4,
                MaxBarWidth = 64,
                IsHoverable = false
            });
        }

        double maxYearTotal = yearTotals.Length > 0 ? yearTotals.Max() : 1;
        YearlyCategorySeries = seriesList.ToArray();
        YearlyCategoryXAxes = ChartHelpers.BuildCategoryXAxis(allYears, isLineChart: false);
        var (yAxes, minY) = ChartHelpers.BuildCurrencyYAxis(currency, privacy, maxYearTotal);
        YearlyCategoryYAxes = yAxes;
        YearlyCategorySections = ChartHelpers.BuildAxisSpineSections(minX: -0.5, minY: minY).ToArray();

        YearlyCategoryTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= allYears.Count) return null;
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
}
