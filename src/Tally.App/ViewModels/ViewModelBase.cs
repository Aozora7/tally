using CommunityToolkit.Mvvm.ComponentModel;

namespace Tally.App.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    public virtual void OnNavigatedTo() { }
    public virtual void OnNavigatedFrom() { }
}

public sealed partial class PlaceholderViewModel : ViewModelBase
{
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _subtitle;

    public PlaceholderViewModel(string title, string subtitle)
    {
        _title = title;
        _subtitle = subtitle;
    }
}
