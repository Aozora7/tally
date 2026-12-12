using Avalonia.Controls;
using Tally.App.ViewModels.Modals;

namespace Tally.App.Views.Modals;

public partial class RemoteDataModal : Window
{
    public RemoteDataModal()
    {
        InitializeComponent();
    }

    public RemoteDataModal(RemoteDataViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose += Close;
    }
}
