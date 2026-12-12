using Avalonia.Controls;
using Tally.App.ViewModels.Modals;

namespace Tally.App.Views.Modals;

public partial class RulePreviewModal : Window
{
    public RulePreviewModal()
    {
        InitializeComponent();
    }

    public RulePreviewModal(RulePreviewViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose += Close;
    }
}
