using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Domain;
using Tally.Core.Models;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed class YearlyPivotRowViewModel
{
    private static readonly IBrush IncomeBrush = new SolidColorBrush(Color.Parse("#2D8E50"));
    private static readonly IBrush ExpenseBrush = new SolidColorBrush(Color.Parse("#E05252"));
    private static readonly IBrush NeutralBrush = new SolidColorBrush(Color.Parse("#C1C2C5"));

    public string Year { get; }
    public long IncomeCents { get; }
    public long FixedCents { get; }
    public long CyclicalCents { get; }
    public long IrregularCents { get; }
    public long TotalCents { get; }
    public double MonthlyAvgExpensesCents { get; }
    public double SavingsRatePercent { get; }
    public string Income { get; }
    public string Fixed { get; }
    public string Cyclical { get; }
    public string Irregular { get; }
    public string Total { get; }
    public IBrush TotalBrush { get; }
    public string ExpensesPerMonth { get; }
    public string SavingsRate { get; }
    public IBrush SavingsRateBrush { get; }

    public YearlyPivotRowViewModel(YearlyPivotRow row, string currency, bool privacyMode)
    {
        Year = row.Year;
        IncomeCents = row.IncomeCents;
        FixedCents = row.FixedCents;
        CyclicalCents = row.CyclicalCents;
        IrregularCents = row.IrregularCents;
        TotalCents = row.TotalCents;
        MonthlyAvgExpensesCents = row.MonthlyAvgExpensesCents;
        SavingsRatePercent = row.SavingsRatePercent;
        Income = CurrencyFormatter.FormatCents(row.IncomeCents, currency, noCents: true, privacyMode: privacyMode);
        Fixed = CurrencyFormatter.FormatCents(row.FixedCents, currency, noCents: true, privacyMode: privacyMode);
        Cyclical = CurrencyFormatter.FormatCents(row.CyclicalCents, currency, noCents: true, privacyMode: privacyMode);
        Irregular = CurrencyFormatter.FormatCents(row.IrregularCents, currency, noCents: true, privacyMode: privacyMode);
        Total = CurrencyFormatter.FormatCents(row.TotalCents, currency, noCents: true, privacyMode: privacyMode);
        TotalBrush = row.TotalCents > 0 ? IncomeBrush : row.TotalCents < 0 ? ExpenseBrush : NeutralBrush;

        ExpensesPerMonth = CurrencyFormatter.FormatCents(
            (long)Math.Round(row.MonthlyAvgExpensesCents, MidpointRounding.AwayFromZero),
            currency,
            noCents: true,
            privacyMode: privacyMode);

        SavingsRate = privacyMode
            ? "XX.X%"
            : $"{row.SavingsRatePercent.ToString("0.0", CultureInfo.InvariantCulture)}%";
        SavingsRateBrush = row.SavingsRatePercent >= 0 ? IncomeBrush : ExpenseBrush;
    }
}

public sealed class MonthlyPivotRowViewModel
{
    private static readonly IBrush IncomeBrush = new SolidColorBrush(Color.Parse("#2D8E50"));
    private static readonly IBrush ExpenseBrush = new SolidColorBrush(Color.Parse("#E05252"));
    private static readonly IBrush NeutralBrush = new SolidColorBrush(Color.Parse("#C1C2C5"));

    public string Month { get; }
    public long IncomeCents { get; }
    public long FixedCents { get; }
    public long CyclicalCents { get; }
    public long IrregularCents { get; }
    public long TotalCents { get; }
    public string Income { get; }
    public string Fixed { get; }
    public string Cyclical { get; }
    public string Irregular { get; }
    public string Total { get; }
    public IBrush TotalBrush { get; }

    public MonthlyPivotRowViewModel(MonthlyPivotRow row, string currency, bool privacyMode)
    {
        Month = row.YearMonth;
        IncomeCents = row.IncomeCents;
        FixedCents = row.FixedCents;
        CyclicalCents = row.CyclicalCents;
        IrregularCents = row.IrregularCents;
        TotalCents = row.TotalCents;
        Income = CurrencyFormatter.FormatCents(row.IncomeCents, currency, noCents: true, privacyMode: privacyMode);
        Fixed = CurrencyFormatter.FormatCents(row.FixedCents, currency, noCents: true, privacyMode: privacyMode);
        Cyclical = CurrencyFormatter.FormatCents(row.CyclicalCents, currency, noCents: true, privacyMode: privacyMode);
        Irregular = CurrencyFormatter.FormatCents(row.IrregularCents, currency, noCents: true, privacyMode: privacyMode);
        Total = CurrencyFormatter.FormatCents(row.TotalCents, currency, noCents: true, privacyMode: privacyMode);
        TotalBrush = row.TotalCents > 0 ? IncomeBrush : row.TotalCents < 0 ? ExpenseBrush : NeutralBrush;
    }
}

public sealed class CategoryPivotCellViewModel
{
    public string CategoryId { get; }
    public string? Period { get; } // YYYY or YYYY-MM, or null for all-time total
    public long AmountCents { get; }
    public string Text { get; }
    public IBrush Brush { get; }
    public bool IsClickable => AmountCents != 0;

    public CategoryPivotCellViewModel(string categoryId, string? period, long amountCents, string currency, bool privacyMode)
    {
        CategoryId = categoryId;
        Period = period;
        AmountCents = amountCents;
        if (amountCents == 0)
        {
            Text = "—";
            Brush = new SolidColorBrush(Color.Parse("#555860"));
        }
        else
        {
            Text = CurrencyFormatter.FormatCents(amountCents, currency, noCents: true, privacyMode: privacyMode);
            Brush = amountCents > 0
                ? new SolidColorBrush(Color.Parse("#2D8E50"))
                : new SolidColorBrush(Color.Parse("#E05252"));
        }
    }
}

public sealed class CategoryPivotRowViewModel
{
    public string CategoryId { get; }
    public string CategoryName { get; }
    public string TypeLabel { get; }
    public IBrush TypeBadgeBg { get; }
    public IBrush TypeBadgeFg { get; }
    public string AvgPerMonthDisplay { get; }
    public string TotalDisplay { get; }
    public IBrush TotalBrush { get; }
    public IReadOnlyList<CategoryPivotCellViewModel> Cells { get; }

    public CategoryPivotRowViewModel(
        CategoryPivotRow row,
        IReadOnlyList<string> periods,
        string currency,
        bool privacyMode)
    {
        CategoryId = row.CategoryId;
        CategoryName = row.CategoryName;
        TypeLabel = row.Type.ToString();

        (TypeBadgeBg, TypeBadgeFg) = row.Type switch
        {
            CategoryType.Income => (new SolidColorBrush(Color.Parse("#192E22")), new SolidColorBrush(Color.Parse("#52C478"))),
            CategoryType.Fixed => (new SolidColorBrush(Color.Parse("#331B1B")), new SolidColorBrush(Color.Parse("#E06666"))),
            CategoryType.Cyclical => (new SolidColorBrush(Color.Parse("#1A2C3E")), new SolidColorBrush(Color.Parse("#5CB2F5"))),
            _ => (new SolidColorBrush(Color.Parse("#252B23")), new SolidColorBrush(Color.Parse("#6CC085")))
        };

        AvgPerMonthDisplay = CurrencyFormatter.FormatCents(
            (long)Math.Round(row.MonthlyAverageCents, MidpointRounding.AwayFromZero),
            currency,
            noCents: true,
            privacyMode: privacyMode);

        TotalDisplay = CurrencyFormatter.FormatCents(row.TotalCents, currency, noCents: true, privacyMode: privacyMode);
        TotalBrush = row.TotalCents > 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : row.TotalCents < 0
                ? new SolidColorBrush(Color.Parse("#E05252"))
                : new SolidColorBrush(Color.Parse("#C1C2C5"));

        var cells = new List<CategoryPivotCellViewModel>(periods.Count);
        foreach (var p in periods)
        {
            long val = row.PeriodAmountsCents.TryGetValue(p, out var v) ? v : 0L;
            cells.Add(new CategoryPivotCellViewModel(row.CategoryId, p, val, currency, privacyMode));
        }
        Cells = cells;
    }
}

public sealed partial class PivotTableViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;
    private readonly INavigationService _navigation;
    private readonly TransactionsViewModel _transactionsVm;

    public ObservableCollection<YearlyPivotRowViewModel> YearlyRows { get; } = [];
    public ObservableCollection<MonthlyPivotRowViewModel> MonthlyRows { get; } = [];
    public ObservableCollection<string> CategoryPivotPeriods { get; } = [];
    public ObservableCollection<CategoryPivotRowViewModel> CategoryPivotRows { get; } = [];
    public ObservableCollection<CategoryPivotCellViewModel> CategoryPivotTotalCells { get; } = [];

    [ObservableProperty] private string _selectedTab = "Yearly"; // Yearly | Monthly | ByCategory
    [ObservableProperty] private bool _categoryPivotByMonth;
    [ObservableProperty] private string _categoryTypeFilter = "All"; // All | Income | Fixed | Cyclical | Irregular
    [ObservableProperty] private string _categoryPivotGrandTotalDisplay = "$0";
    [ObservableProperty] private IBrush _categoryPivotGrandTotalBrush = new SolidColorBrush(Color.Parse("#C1C2C5"));
    [ObservableProperty] private bool _hasCategoryPivotRows;

    public bool IsYearlyTab => SelectedTab == "Yearly";
    public bool IsMonthlyTab => SelectedTab == "Monthly";
    public bool IsByCategoryTab => SelectedTab == "ByCategory";

    public string ActiveTabHint => SelectedTab switch
    {
        "ByCategory" => "Click any category or non-zero amount cell to view the underlying transactions.",
        _ => "Double-click any cell to view the underlying transactions."
    };

    public bool IsCategoryPivotYearly => !CategoryPivotByMonth;
    public bool IsCategoryPivotMonthly => CategoryPivotByMonth;

    public bool IsTypeAll => CategoryTypeFilter == "All";
    public bool IsTypeIncome => CategoryTypeFilter == "Income";
    public bool IsTypeFixed => CategoryTypeFilter == "Fixed";
    public bool IsTypeCyclical => CategoryTypeFilter == "Cyclical";
    public bool IsTypeIrregular => CategoryTypeFilter == "Irregular";

    public PivotTableViewModel(
        FinanceStore finance,
        SettingsStore settings,
        INavigationService navigation,
        TransactionsViewModel transactionsVm)
    {
        _finance = finance;
        _settings = settings;
        _navigation = navigation;
        _transactionsVm = transactionsVm;

        _finance.Changed += Refresh;
        _settings.Changed += Refresh;
        Refresh();
    }

    public override void OnNavigatedTo() => Refresh();

    [RelayCommand]
    private void SelectTab(string tab)
    {
        if (SelectedTab == tab) return;
        SelectedTab = tab;
        OnPropertyChanged(nameof(IsYearlyTab));
        OnPropertyChanged(nameof(IsMonthlyTab));
        OnPropertyChanged(nameof(IsByCategoryTab));
        OnPropertyChanged(nameof(ActiveTabHint));
    }

    [RelayCommand]
    private void SetCategoryPivotGranularity(string mode)
    {
        CategoryPivotByMonth = string.Equals(mode, "Monthly", StringComparison.OrdinalIgnoreCase);
        OnPropertyChanged(nameof(IsCategoryPivotYearly));
        OnPropertyChanged(nameof(IsCategoryPivotMonthly));
        RebuildCategoryPivot();
    }

    [RelayCommand]
    private void SetCategoryTypeFilter(string type)
    {
        CategoryTypeFilter = type;
        OnPropertyChanged(nameof(IsTypeAll));
        OnPropertyChanged(nameof(IsTypeIncome));
        OnPropertyChanged(nameof(IsTypeFixed));
        OnPropertyChanged(nameof(IsTypeCyclical));
        OnPropertyChanged(nameof(IsTypeIrregular));
        RebuildCategoryPivot();
    }

    public void DrillIntoYearlyRow(YearlyPivotRowViewModel row, CategoryType? typeFilter = null)
    {
        _transactionsVm.ApplyDrillThroughFilter(
            dateFrom: $"{row.Year}-01-01",
            dateTo: $"{row.Year}-12-31",
            categoryType: typeFilter);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    public void DrillIntoMonthlyRow(MonthlyPivotRowViewModel row, CategoryType? typeFilter = null)
    {
        _transactionsVm.ApplyDrillThroughFilter(
            dateFrom: $"{row.Month}-01",
            dateTo: PortfolioCheckpoints.GetMonthEndIso(row.Month),
            categoryType: typeFilter);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    [RelayCommand]
    private void DrillIntoCategoryCell(CategoryPivotCellViewModel cell)
    {
        if (string.IsNullOrWhiteSpace(cell.CategoryId)) return;

        string? from = null;
        string? to = null;
        if (!string.IsNullOrWhiteSpace(cell.Period))
        {
            if (cell.Period.Length == 4)
            {
                from = $"{cell.Period}-01-01";
                to = $"{cell.Period}-12-31";
            }
            else if (cell.Period.Length == 7)
            {
                from = $"{cell.Period}-01";
                to = PortfolioCheckpoints.GetMonthEndIso(cell.Period);
            }
        }

        _transactionsVm.ApplyDrillThroughFilter(dateFrom: from, dateTo: to, categoryId: cell.CategoryId);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    [RelayCommand]
    private void DrillIntoCategoryAllTime(CategoryPivotRowViewModel row)
    {
        _transactionsVm.ApplyDrillThroughFilter(categoryId: row.CategoryId);
        _navigation.NavigateTo(NavRoute.Transactions);
    }

    private void Refresh()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var currency = _settings.Currency;
            var privacy = _settings.PrivacyMode;

            var yearly = PivotTableCalculator.ComputeYearlyPivotTable(_finance.Transactions, _finance.Categories);
            yearly.Reverse();

            YearlyRows.Clear();
            foreach (var r in yearly)
                YearlyRows.Add(new YearlyPivotRowViewModel(r, currency, privacy));

            var monthly = PivotTableCalculator.ComputeMonthlyPivotTable(_finance.Transactions, _finance.Categories);
            monthly.Reverse();

            MonthlyRows.Clear();
            foreach (var r in monthly)
                MonthlyRows.Add(new MonthlyPivotRowViewModel(r, currency, privacy));

            RebuildCategoryPivot();
        });
    }

    private void RebuildCategoryPivot()
    {
        var currency = _settings.Currency;
        var privacy = _settings.PrivacyMode;

        CategoryType? typeFilter = CategoryTypeFilter switch
        {
            "Income" => CategoryType.Income,
            "Fixed" => CategoryType.Fixed,
            "Cyclical" => CategoryType.Cyclical,
            "Irregular" => CategoryType.Irregular,
            _ => null
        };

        var pivot = PivotTableCalculator.ComputeCategoryPivot(
            _finance.Transactions,
            _finance.Categories,
            byMonth: CategoryPivotByMonth,
            filterType: typeFilter);

        // Cap monthly view to the most recent 24 months so horizontal scroll stays nimble
        var periods = CategoryPivotByMonth && pivot.Periods.Count > 24
            ? pivot.Periods.Take(24).ToList()
            : pivot.Periods;

        CategoryPivotPeriods.Clear();
        foreach (var p in periods) CategoryPivotPeriods.Add(p);

        CategoryPivotRows.Clear();
        foreach (var r in pivot.Rows)
            CategoryPivotRows.Add(new CategoryPivotRowViewModel(r, periods, currency, privacy));

        CategoryPivotTotalCells.Clear();
        foreach (var p in periods)
        {
            long sum = pivot.PeriodTotalsCents.TryGetValue(p, out var v) ? v : 0L;
            CategoryPivotTotalCells.Add(new CategoryPivotCellViewModel(string.Empty, p, sum, currency, privacy));
        }

        CategoryPivotGrandTotalDisplay = CurrencyFormatter.FormatCents(pivot.GrandTotalCents, currency, noCents: true, privacyMode: privacy);
        CategoryPivotGrandTotalBrush = pivot.GrandTotalCents > 0
            ? new SolidColorBrush(Color.Parse("#2D8E50"))
            : pivot.GrandTotalCents < 0
                ? new SolidColorBrush(Color.Parse("#E05252"))
                : new SolidColorBrush(Color.Parse("#C1C2C5"));

        HasCategoryPivotRows = CategoryPivotRows.Count > 0;
    }
}
