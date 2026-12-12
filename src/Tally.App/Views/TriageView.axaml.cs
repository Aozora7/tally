using Avalonia.Controls;
using Avalonia.Input;
using Tally.App.ViewModels;

namespace Tally.App.Views;

public partial class TriageView : UserControl
{
    public TriageView()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not TriageViewModel vm) return;
        // Don't hijack typing inside TextBox
        if (e.Source is TextBox) return;

        switch (e.Key)
        {
            case Key.Enter when vm.CanSave:
                vm.SaveCurrentCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Delete when vm.HasSelection:
                vm.DeleteCurrentCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down:
                vm.SelectNextRowCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Up:
                vm.SelectPreviousRowCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }
}
