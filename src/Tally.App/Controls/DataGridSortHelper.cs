using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Tally.App.Controls;

/// <summary>
/// Attached properties for initializing a default column sort (with visible header indicator)
/// on an Avalonia <see cref="DataGrid"/>, and aligning header sort chevrons next to header text.
/// </summary>
public static class DataGridSortHelper
{
    public static readonly AttachedProperty<string?> DefaultSortMemberProperty =
        AvaloniaProperty.RegisterAttached<DataGrid, string?>(
            "DefaultSortMember",
            typeof(DataGridSortHelper));

    public static readonly AttachedProperty<ListSortDirection> DefaultSortDirectionProperty =
        AvaloniaProperty.RegisterAttached<DataGrid, ListSortDirection>(
            "DefaultSortDirection",
            typeof(DataGridSortHelper),
            defaultValue: ListSortDirection.Ascending);

    private static readonly AttachedProperty<bool> InitializedProperty =
        AvaloniaProperty.RegisterAttached<DataGrid, bool>(
            "Initialized",
            typeof(DataGridSortHelper));

    static DataGridSortHelper()
    {
        DefaultSortMemberProperty.Changed.AddClassHandler<DataGrid>(OnDefaultSortChanged);
        ContentControl.ContentProperty.Changed.AddClassHandler<DataGridColumnHeader>(OnHeaderContentChanged);
    }

    public static void Register() { }

    private static void OnHeaderContentChanged(DataGridColumnHeader header, AvaloniaPropertyChangedEventArgs e)
    {
        header.HorizontalContentAlignment = e.NewValue is Control c && c.HorizontalAlignment == HorizontalAlignment.Right
            ? HorizontalAlignment.Right
            : HorizontalAlignment.Left;
    }

    public static string? GetDefaultSortMember(DataGrid grid) => grid.GetValue(DefaultSortMemberProperty);
    public static void SetDefaultSortMember(DataGrid grid, string? value) => grid.SetValue(DefaultSortMemberProperty, value);

    public static ListSortDirection GetDefaultSortDirection(DataGrid grid) => grid.GetValue(DefaultSortDirectionProperty);
    public static void SetDefaultSortDirection(DataGrid grid, ListSortDirection value) => grid.SetValue(DefaultSortDirectionProperty, value);

    private static void OnDefaultSortChanged(DataGrid grid, AvaloniaPropertyChangedEventArgs e)
    {
        grid.Loaded -= OnGridLoaded;
        grid.LayoutUpdated -= OnGridLayoutUpdated;
        if (!string.IsNullOrWhiteSpace(e.NewValue as string))
        {
            grid.Loaded += OnGridLoaded;
        }
    }

    private static void OnGridLoaded(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not DataGrid grid) return;
        TryInitializeSort(grid);
    }

    private static void OnGridLayoutUpdated(object? sender, EventArgs e)
    {
        if (sender is not DataGrid grid) return;
        TryInitializeSort(grid);
    }

    private static void TryInitializeSort(DataGrid grid)
    {
        if (grid.GetValue(InitializedProperty)) return;

        // Defer until the grid is actually visible and laid out (e.g., inside an initially hidden tab)
        if (!grid.IsEffectivelyVisible || grid.Bounds.Width <= 0)
        {
            grid.LayoutUpdated -= OnGridLayoutUpdated;
            grid.LayoutUpdated += OnGridLayoutUpdated;
            return;
        }

        grid.LayoutUpdated -= OnGridLayoutUpdated;
        grid.SetValue(InitializedProperty, true);

        var member = GetDefaultSortMember(grid);
        if (string.IsNullOrWhiteSpace(member)) return;

        var direction = GetDefaultSortDirection(grid);

        Dispatcher.UIThread.Post(() =>
        {
            var col = FindColumnBySortMember(grid, member);
            if (col is not null && col.CanUserSort)
            {
                col.Sort(direction);
            }
        }, DispatcherPriority.Loaded);
    }

    private static DataGridColumn? FindColumnBySortMember(DataGrid grid, string member)
    {
        foreach (var col in grid.Columns)
        {
            if (string.Equals(col.SortMemberPath, member, StringComparison.Ordinal))
                return col;

            if (col is DataGridBoundColumn bound &&
                bound.Binding is Binding b &&
                string.Equals(b.Path, member, StringComparison.Ordinal))
            {
                return col;
            }
        }
        return null;
    }
}
