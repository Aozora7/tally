using Avalonia.Controls;
using Avalonia.Input;
using Tally.App.ViewModels;
using Tally.Core.Models;

namespace Tally.App.Views;

public partial class PivotTableView : UserControl
{
    public PivotTableView()
    {
        InitializeComponent();
    }

    private void OnYearlyGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not PivotTableViewModel vm) return;
        if (YearlyGrid.SelectedItem is not YearlyPivotRowViewModel row) return;

        var type = ResolveColumnCategoryType(YearlyGrid.CurrentColumn);
        vm.DrillIntoYearlyRow(row, type);
    }

    private void OnMonthlyGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is not PivotTableViewModel vm) return;
        if (MonthlyGrid.SelectedItem is not MonthlyPivotRowViewModel row) return;

        var type = ResolveColumnCategoryType(MonthlyGrid.CurrentColumn);
        vm.DrillIntoMonthlyRow(row, type);
    }

    private static CategoryType? ResolveColumnCategoryType(DataGridColumn? col)
    {
        return col?.SortMemberPath switch
        {
            "IncomeCents" => CategoryType.Income,
            "FixedCents" => CategoryType.Fixed,
            "CyclicalCents" => CategoryType.Cyclical,
            "IrregularCents" => CategoryType.Irregular,
            _ => null
        };
    }
}
