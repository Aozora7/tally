using Avalonia.Controls;
using Tally.App.ViewModels.Modals;

namespace Tally.App.Views.Modals;

public partial class RestoreBackupModal : Window
{
    public RestoreBackupModal()
    {
        InitializeComponent();
    }

    public RestoreBackupModal(RestoreBackupViewModel vm) : this()
    {
        DataContext = vm;
        vm.RequestClose += Close;
    }
}
