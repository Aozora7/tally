using Avalonia.Controls;
using Tally.App.ViewModels.Modals;

namespace Tally.App.Views.Modals;

public partial class PriceCacheModal : Window
{
    public PriceCacheModal()
    {
        InitializeComponent();
    }

    public PriceCacheModal(PriceCacheViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose += Close;
    }
}
