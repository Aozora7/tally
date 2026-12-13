using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using Tally.App.ViewModels;

namespace Tally.App.Views;

public partial class CategoriesView : UserControl
{
    private static readonly DataFormat<string> DragFormat = DataFormat.CreateStringApplicationFormat("tally.category.index");
    private static readonly IBrush DropHighlightBrush = new SolidColorBrush(Color.Parse("#1791E8"));
    private static readonly IBrush DefaultRowBorderBrush = new SolidColorBrush(Color.Parse("#2C2E33"));

    private Point? _dragStartPoint;
    private PointerPressedEventArgs? _dragPressedEvent;
    private CategoryRowViewModel? _dragCandidate;
    private Border? _highlightedRow;

    public CategoriesView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnRowPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.Source is Control src && src.FindAncestorOfType<Button>() is not null) return;

        if (sender is Border border && border.DataContext is CategoryRowViewModel row)
        {
            _dragStartPoint = e.GetPosition(this);
            _dragPressedEvent = e;
            _dragCandidate = row;
        }
    }

    private async void OnRowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStartPoint is null || _dragPressedEvent is null || _dragCandidate is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _dragStartPoint = null;
            _dragPressedEvent = null;
            _dragCandidate = null;
            return;
        }

        var delta = e.GetPosition(this) - _dragStartPoint.Value;
        if (Math.Abs(delta.Y) < 6 && Math.Abs(delta.X) < 6) return;

        var dragged = _dragCandidate;
        var pressedEvent = _dragPressedEvent;
        _dragStartPoint = null;
        _dragPressedEvent = null;
        _dragCandidate = null;

        var transfer = new DataTransfer();
        transfer.Add(DataTransferItem.Create(DragFormat, dragged.Index.ToString()));
        await DragDrop.DoDragDropAsync(pressedEvent, transfer, DragDropEffects.Move);
        ClearHighlight();
    }

    private void OnRowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        _dragStartPoint = null;
        _dragPressedEvent = null;
        _dragCandidate = null;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DragFormat))
        {
            e.DragEffects = DragDropEffects.None;
            return;
        }

        e.DragEffects = DragDropEffects.Move;
        var rowBorder = FindRowBorder(e.Source as Visual);
        if (rowBorder != _highlightedRow)
        {
            ClearHighlight();
            if (rowBorder is not null)
            {
                _highlightedRow = rowBorder;
                _highlightedRow.BorderBrush = DropHighlightBrush;
                _highlightedRow.BorderThickness = new Thickness(0, 2, 0, 1);
            }
        }
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        ClearHighlight();
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        ClearHighlight();
        if (DataContext is not CategoriesViewModel vm) return;
        var raw = e.DataTransfer.TryGetValue(DragFormat);
        if (string.IsNullOrEmpty(raw) || !int.TryParse(raw, out int fromIndex)) return;

        var rowBorder = FindRowBorder(e.Source as Visual);
        if (rowBorder?.DataContext is CategoryRowViewModel targetRow)
        {
            vm.MoveCategory(fromIndex, targetRow.Index);
        }
    }

    private static Border? FindRowBorder(Visual? visual) =>
        visual as Border is { DataContext: CategoryRowViewModel } b
            ? b
            : visual?.GetVisualAncestors().OfType<Border>().FirstOrDefault(x => x.DataContext is CategoryRowViewModel);

    private void ClearHighlight()
    {
        if (_highlightedRow is not null)
        {
            _highlightedRow.BorderBrush = DefaultRowBorderBrush;
            _highlightedRow.BorderThickness = new Thickness(0, 0, 0, 1);
            _highlightedRow = null;
        }
    }
}
