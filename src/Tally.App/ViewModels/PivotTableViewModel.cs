using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.Core.Domain;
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

public sealed partial class PivotTableViewModel : ViewModelBase
{
    private readonly FinanceStore _finance;
    private readonly SettingsStore _settings;

    public ObservableCollection<YearlyPivotRowViewModel> YearlyRows { get; } = [];
    public ObservableCollection<MonthlyPivotRowViewModel> MonthlyRows { get; } = [];

    public PivotTableViewModel(FinanceStore finance, SettingsStore settings)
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
        });
    }
}
