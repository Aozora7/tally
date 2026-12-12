using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Tally.App.Services;
using Tally.App.ViewModels;
using Tally.App.Views;
using Tally.Core.Persistence;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        Services = services.BuildServiceProvider();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var dataService = Services.GetRequiredService<TallyDataService>();
            var notifService = (NotificationService)Services.GetRequiredService<INotificationService>();
            var dialogService = (DialogService)Services.GetRequiredService<IDialogService>();

            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                notifService.ShowError("Unexpected Error", e.Exception.Message);
            };

            // Load initial SQLite state synchronously before showing main window (~20ms)
            dataService.LoadAllAsync().GetAwaiter().GetResult();

            var mainVm = Services.GetRequiredService<MainWindowViewModel>();
            var mainWindow = new MainWindow { DataContext = mainVm };

            notifService.Attach(mainWindow);
            dialogService.Attach(mainWindow);

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) =>
            {
                try
                {
                    dataService.FlushAsync().Wait(TimeSpan.FromSeconds(5));
                    var queue = Services.GetRequiredService<SqliteWriteQueue>();
                    queue.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
                }
                catch
                {
                    // Best-effort flush on exit
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        // Persistence & Stores
        services.AddSingleton<DataDirectoryProvider>();
        services.AddSingleton<TallyDatabase>();
        services.AddSingleton<SqliteWriteQueue>();
        services.AddSingleton<SettingsStore>();
        services.AddSingleton<FinanceStore>();
        services.AddSingleton<SecuritiesStore>();
        services.AddSingleton<TallyDataService>();

        // UI Services
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IDialogService, DialogService>();

        // External API Services
        services.AddSingleton<YahooFinanceClient>();
        services.AddSingleton<PriceRefreshService>();

        // Page ViewModels (all 14 views!)
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<PivotTableViewModel>();
        services.AddSingleton<TransactionsViewModel>();
        services.AddSingleton<TriageViewModel>();
        services.AddSingleton<ImportWizardViewModel>();
        services.AddSingleton<PortfolioViewModel>();
        services.AddSingleton<SecurityPerformanceViewModel>();
        services.AddSingleton<SecuritiesViewModel>();
        services.AddSingleton<TradesViewModel>();
        services.AddSingleton<AllocationViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AccountsViewModel>();
        services.AddSingleton<CategoriesViewModel>();
        services.AddSingleton<RulesViewModel>();

        // Route ViewModel Factory
        services.AddSingleton<Func<NavRoute, ViewModelBase>>(sp => route => route switch
        {
            NavRoute.Dashboard => sp.GetRequiredService<DashboardViewModel>(),
            NavRoute.PivotTable => sp.GetRequiredService<PivotTableViewModel>(),
            NavRoute.Transactions => sp.GetRequiredService<TransactionsViewModel>(),
            NavRoute.Triage => sp.GetRequiredService<TriageViewModel>(),
            NavRoute.Import => sp.GetRequiredService<ImportWizardViewModel>(),
            NavRoute.Portfolio => sp.GetRequiredService<PortfolioViewModel>(),
            NavRoute.Performance => sp.GetRequiredService<SecurityPerformanceViewModel>(),
            NavRoute.Securities => sp.GetRequiredService<SecuritiesViewModel>(),
            NavRoute.Trades => sp.GetRequiredService<TradesViewModel>(),
            NavRoute.Allocation => sp.GetRequiredService<AllocationViewModel>(),
            NavRoute.Settings => sp.GetRequiredService<SettingsViewModel>(),
            NavRoute.Accounts => sp.GetRequiredService<AccountsViewModel>(),
            NavRoute.Categories => sp.GetRequiredService<CategoriesViewModel>(),
            NavRoute.Rules => sp.GetRequiredService<RulesViewModel>(),
            _ => sp.GetRequiredService<DashboardViewModel>()
        });

        services.AddSingleton<MainWindowViewModel>();
    }
}
