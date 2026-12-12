using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Tally.App.ViewModels;

namespace Tally.App.Views;

public partial class ImportWizardView : UserControl
{
    public ImportWizardView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (DataContext is not ImportWizardViewModel vm) return;
        var files = e.DataTransfer.TryGetFiles();
        var path = files?.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(path))
        {
            await vm.LoadFileAsync(path);
        }
    }
}
