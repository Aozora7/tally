using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Tally.App.Services;

public enum NavRoute
{
    Dashboard,
    PivotTable,
    Transactions,
    Triage,
    Import,
    Audit,
    Portfolio,
    Performance,
    Securities,
    Trades,
    Allocation,
    Accounts,
    Categories,
    Rules,
    Settings
}

public interface INavigationService
{
    NavRoute CurrentRoute { get; }
    event Action<NavRoute>? Navigated;
    void NavigateTo(NavRoute route);
}

public sealed class NavigationService : INavigationService
{
    public NavRoute CurrentRoute { get; private set; } = NavRoute.Dashboard;
    public event Action<NavRoute>? Navigated;

    public void NavigateTo(NavRoute route)
    {
        CurrentRoute = route;
        Navigated?.Invoke(route);
    }
}

public interface INotificationService
{
    void ShowInfo(string title, string message);
    void ShowSuccess(string title, string message);
    void ShowWarning(string title, string message);
    void ShowError(string title, string message);
    void ShowUndo(string title, string message, Action onUndo);
}

public sealed class NotificationService : INotificationService
{
    private WindowNotificationManager? _manager;

    public void Attach(TopLevel topLevel)
    {
        _manager = new WindowNotificationManager(topLevel)
        {
            Position = NotificationPosition.TopRight,
            MaxItems = 4
        };
    }

    public void ShowInfo(string title, string message) => Show(title, message, NotificationType.Information);
    public void ShowSuccess(string title, string message) => Show(title, message, NotificationType.Success);
    public void ShowWarning(string title, string message) => Show(title, message, NotificationType.Warning);
    public void ShowError(string title, string message) => Show(title, message, NotificationType.Error);

    public void ShowUndo(string title, string message, Action onUndo)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _manager?.Show(new Notification(title, $"{message} (click to undo)", NotificationType.Information, TimeSpan.FromSeconds(6), onClick: onUndo));
        });
    }

    private void Show(string title, string message, NotificationType type)
    {
        Dispatcher.UIThread.Post(() =>
        {
            _manager?.Show(new Notification(title, message, type, TimeSpan.FromSeconds(4)));
        });
    }
}

public interface IDialogService
{
    Task<string?> OpenFileAsync(string title, IReadOnlyList<FilePickerFileType> fileTypes);
    Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FilePickerFileType> fileTypes);
    Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", bool isDanger = false);
    Task ShowMessageAsync(string title, string message);
    Task<TResult?> ShowModalAsync<TResult>(Window dialog);
}

public sealed class DialogService : IDialogService
{
    private Window? _owner;

    public void Attach(Window owner) => _owner = owner;

    public async Task<string?> OpenFileAsync(string title, IReadOnlyList<FilePickerFileType> fileTypes)
    {
        if (_owner is null) return null;
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = fileTypes
        });
        return files.FirstOrDefault()?.TryGetLocalPath();
    }

    public async Task<string?> SaveFileAsync(string title, string suggestedFileName, IReadOnlyList<FilePickerFileType> fileTypes)
    {
        if (_owner is null) return null;
        var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            FileTypeChoices = fileTypes
        });
        return file?.TryGetLocalPath();
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmLabel = "Confirm", bool isDanger = false)
    {
        if (_owner is null) return false;

        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false
        };

        bool confirmed = false;

        var cancelBtn = new Button { Content = "Cancel" };
        cancelBtn.Classes.Add("subtle");
        cancelBtn.Click += (_, _) => dialog.Close();

        var okBtn = new Button { Content = confirmLabel };
        okBtn.Classes.Add(isDanger ? "danger" : "primary");
        okBtn.Click += (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        };

        var buttons = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Avalonia.Thickness(0, 16, 0, 0),
            Children = { cancelBtn, okBtn }
        };

        dialog.Content = new Border
        {
            Padding = new Avalonia.Thickness(20),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.85 },
                    buttons
                }
            }
        };

        await dialog.ShowDialog(_owner);
        return confirmed;
    }

    public async Task ShowMessageAsync(string title, string message)
    {
        if (_owner is null) return;

        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = false,
            ShowInTaskbar = false
        };

        var okBtn = new Button
        {
            Content = "OK",
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Margin = new Avalonia.Thickness(0, 16, 0, 0)
        };
        okBtn.Classes.Add("primary");
        okBtn.Click += (_, _) => dialog.Close();

        dialog.Content = new Border
        {
            Padding = new Avalonia.Thickness(20),
            Child = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 16, FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.85 },
                    okBtn
                }
            }
        };

        await dialog.ShowDialog(_owner);
    }

    public async Task<TResult?> ShowModalAsync<TResult>(Window dialog)
    {
        if (_owner is null) return default;
        dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        dialog.ShowInTaskbar = false;
        return await dialog.ShowDialog<TResult?>(_owner);
    }
}
