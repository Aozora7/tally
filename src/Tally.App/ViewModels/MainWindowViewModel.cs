using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Tally.App.Services;
using Tally.Core.Stores;

namespace Tally.App.ViewModels;

public sealed partial class NavItemViewModel : ObservableObject
{
    public NavRoute Route { get; }
    public string Label { get; }
    public string IconKey { get; }
    public StreamGeometry? IconGeometry { get; }

    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private int _badgeCount;

    public bool HasBadge => BadgeCount > 0;

    partial void OnBadgeCountChanged(int value) => OnPropertyChanged(nameof(HasBadge));

    public NavItemViewModel(NavRoute route, string label, string iconKey)
    {
        Route = route;
        Label = label;
        IconKey = iconKey;
        if (Application.Current?.TryFindResource(iconKey, out var res) == true && res is StreamGeometry geo)
        {
            IconGeometry = geo;
        }
    }
}

public sealed class NavGroupViewModel
{
    public string Header { get; }
    public IReadOnlyList<NavItemViewModel> Items { get; }

    public NavGroupViewModel(string header, IReadOnlyList<NavItemViewModel> items)
    {
        Header = header;
        Items = items;
    }
}

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly INavigationService _navigation;
    private readonly SettingsStore _settings;
    private readonly FinanceStore _finance;
    private readonly Func<NavRoute, ViewModelBase> _viewFactory;
    private readonly NavItemViewModel _triageNavItem;

    [ObservableProperty] private ViewModelBase _currentView;
    [ObservableProperty] private bool _isPrivacyMode;
    [ObservableProperty] private double _fontScale = 1.0;
    [ObservableProperty] private string _syncStatusText = "Not connected";
    [ObservableProperty] private string _syncLastSyncedText = "Never synced";
    [ObservableProperty] private string? _syncErrorText;
    [ObservableProperty] private bool _isSyncing;
    [ObservableProperty] private bool _isSyncConnected;

    public IReadOnlyList<NavGroupViewModel> NavGroups { get; }
    private readonly List<NavItemViewModel> _allNavItems;

    public event Func<Task>? ManualSyncRequested;

    public MainWindowViewModel(
        INavigationService navigation,
        SettingsStore settings,
        FinanceStore finance,
        Func<NavRoute, ViewModelBase> viewFactory)
    {
        _navigation = navigation;
        _settings = settings;
        _finance = finance;
        _viewFactory = viewFactory;

        _triageNavItem = new NavItemViewModel(NavRoute.Triage, "Triage", "IconTriage");

        NavGroups =
        [
            new NavGroupViewModel("VIEWS",
            [
                new NavItemViewModel(NavRoute.Dashboard, "Dashboard", "IconDashboard"),
                new NavItemViewModel(NavRoute.PivotTable, "Pivot Table", "IconPivotTable")
            ]),
            new NavGroupViewModel("DATA",
            [
                new NavItemViewModel(NavRoute.Transactions, "Transactions", "IconTransactions"),
                _triageNavItem,
                new NavItemViewModel(NavRoute.Import, "Import", "IconImport")
            ]),
            new NavGroupViewModel("PORTFOLIO",
            [
                new NavItemViewModel(NavRoute.Portfolio, "Portfolio", "IconPortfolio"),
                new NavItemViewModel(NavRoute.Performance, "Performance", "IconPerformance"),
                new NavItemViewModel(NavRoute.Securities, "Securities", "IconSecurities"),
                new NavItemViewModel(NavRoute.Trades, "Trades", "IconTrades"),
                new NavItemViewModel(NavRoute.Allocation, "Allocation", "IconAllocation")
            ]),
            new NavGroupViewModel("SETUP",
            [
                new NavItemViewModel(NavRoute.Accounts, "Accounts", "IconAccounts"),
                new NavItemViewModel(NavRoute.Categories, "Categories", "IconCategories"),
                new NavItemViewModel(NavRoute.Rules, "Rules", "IconRules")
            ]),
            new NavGroupViewModel("APP",
            [
                new NavItemViewModel(NavRoute.Settings, "Settings", "IconSettings")
            ])
        ];

        _allNavItems = NavGroups.SelectMany(g => g.Items).ToList();

        _navigation.Navigated += OnNavigated;
        _settings.Changed += SyncFromSettings;
        _finance.TriageChanged += SyncTriageBadge;

        _currentView = _viewFactory(NavRoute.Dashboard);
        UpdateActiveNav(NavRoute.Dashboard);
        SyncFromSettings();
        SyncTriageBadge();
    }

    [RelayCommand]
    private void Navigate(NavRoute route)
    {
        _navigation.NavigateTo(route);
    }

    [RelayCommand]
    private void TogglePrivacyMode()
    {
        _settings.TogglePrivacyMode();
    }

    [RelayCommand]
    private void RefreshCurrentView()
    {
        CurrentView?.OnNavigatedTo();
    }

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        if (ManualSyncRequested is not null)
        {
            await ManualSyncRequested.Invoke();
        }
    }

    private void OnNavigated(NavRoute route)
    {
        CurrentView?.OnNavigatedFrom();
        UpdateActiveNav(route);
        CurrentView = _viewFactory(route);
        CurrentView.OnNavigatedTo();
    }

    private void UpdateActiveNav(NavRoute route)
    {
        foreach (var item in _allNavItems)
        {
            item.IsActive = item.Route == route;
        }
    }

    public void SyncFromSettings()
    {
        IsPrivacyMode = _settings.PrivacyMode;
        FontScale = _settings.FontScaleFactor;
        IsSyncConnected = _settings.IsGoogleDriveConnected;
        if (!IsSyncConnected)
        {
            SyncStatusText = "Not connected";
        }
        else if (!IsSyncing && string.IsNullOrEmpty(SyncErrorText))
        {
            SyncStatusText = FormatLastSynced(_settings.LastSyncedAt);
        }
        SyncLastSyncedText = _settings.LastSyncedAt is { Length: > 0 } ts
            ? $"Last synced: {ts}"
            : "Never synced";
    }

    public void SyncTriageBadge()
    {
        _triageNavItem.BadgeCount = _finance.TriageTransactions.Count;
    }

    public static string FormatLastSynced(string? isoUtc)
    {
        if (string.IsNullOrWhiteSpace(isoUtc) || !DateTimeOffset.TryParse(isoUtc, out var dt))
            return "Connected";

        var age = DateTimeOffset.UtcNow - dt;
        if (age.TotalMinutes < 1) return "Synced just now";
        if (age.TotalHours < 1) return $"Synced {(int)age.TotalMinutes}m ago";
        if (age.TotalDays < 1) return $"Synced {(int)age.TotalHours}h ago";
        return $"Synced {(int)age.TotalDays}d ago";
    }
}
