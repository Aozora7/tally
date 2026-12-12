using CommunityToolkit.Mvvm.ComponentModel;

namespace Tally.App.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    public virtual void OnNavigatedTo() { }
    public virtual void OnNavigatedFrom() { }
}
