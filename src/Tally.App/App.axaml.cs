using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Tally.App.Services;
using Tally.App.ViewModels;
using Tally.App.ViewModels.Modals;
using Tally.App.Views;
using Tally.App.Views.Modals;
using Tally.Core.Persistence;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.App;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        Controls.DataGridSortHelper.Register();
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
            var settingsStore = Services.GetRequiredService<SettingsStore>();
            var financeStore = Services.GetRequiredService<FinanceStore>();
            var securitiesStore = Services.GetRequiredService<SecuritiesStore>();
            var oauthService = Services.GetRequiredService<GoogleOAuthService>();
            var syncCoordinator = Services.GetRequiredService<SyncCoordinator>();
            var notifService = (NotificationService)Services.GetRequiredService<INotificationService>();
            var dialogService = (DialogService)Services.GetRequiredService<IDialogService>();

            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                notifService.ShowError("Unexpected Error", e.Exception.Message);
            };

            // Load initial SQLite state on thread pool (avoids AvaloniaSynchronizationContext deadlock)
            Task.Run(() => dataService.LoadAllAsync()).GetAwaiter().GetResult();

            // Wire mutations to debounced Google Drive sync
            settingsStore.DataMutated += syncCoordinator.NotifyDataMutated;
            financeStore.DataMutated += syncCoordinator.NotifyDataMutated;
            securitiesStore.DataMutated += syncCoordinator.NotifyDataMutated;

            var mainVm = Services.GetRequiredService<MainWindowViewModel>();
            var settingsVm = Services.GetRequiredService<SettingsViewModel>();
            var mainWindow = new MainWindow { DataContext = mainVm };

            notifService.Attach(mainWindow);
            dialogService.Attach(mainWindow);

            // Wire SyncCoordinator status -> sidebar indicator
            syncCoordinator.StatusChanged += (state, err) =>
            {
                Dispatcher.UIThread.Post(() =>
                {
                    mainVm.IsSyncing = state == SyncState.Syncing;
                    mainVm.SyncErrorText = err;
                    mainVm.IsSyncConnected = settingsStore.IsGoogleDriveConnected;
                    mainVm.SyncStatusText = state switch
                    {
                        SyncState.NotConfigured => "Not connected",
                        SyncState.Syncing => "Syncing...",
                        SyncState.Synced => "Synced just now",
                        SyncState.Error => "Sync error",
                        _ => MainWindowViewModel.FormatLastSynced(settingsStore.LastSyncedAt)
                    };
                    mainVm.SyncLastSyncedText = settingsStore.LastSyncedAt is { Length: > 0 } ts
                        ? $"Last synced: {ts}"
                        : "Never synced";
                });
            };

            async Task RunConflictCheckAsync()
            {
                var result = await syncCoordinator.CheckStartupConflictAsync();
                if (result.Outcome == ConflictCheckOutcome.SilentImported)
                {
                    notifService.ShowSuccess("Google Drive Synced", "Downloaded your data from Google Drive.");
                }
                else if (result.Outcome == ConflictCheckOutcome.ConflictDetected && result.RemoteState is not null)
                {
                    await Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        var localState = dataService.BuildExportedState(includeSensitiveSettings: false);
                        var vm = new RemoteDataViewModel(localState, result.RemoteState);
                        var modal = new RemoteDataModal(vm);
                        await dialogService.ShowModalAsync<object>(modal);

                        if (vm.Decision == RemoteConflictDecision.UseRemote)
                        {
                            await syncCoordinator.ResolveConflictUseRemoteAsync(result.RemoteState);
                            notifService.ShowSuccess("Remote Data Loaded", "Replaced local state with Google Drive data.");
                        }
                        else if (vm.Decision == RemoteConflictDecision.KeepLocal)
                        {
                            await syncCoordinator.ResolveConflictKeepLocalAsync(result.RemoteState.ExportedAt);
                            notifService.ShowSuccess("Local Data Uploaded", "Synced your local state to Google Drive.");
                        }
                    });
                }
            }

            mainVm.ManualSyncRequested += async () =>
            {
                var ok = await syncCoordinator.PerformSyncAsync();
                if (ok) notifService.ShowSuccess("Synced", "Uploaded latest data to Google Drive.");
            };

            settingsVm.ConnectDriveRequested += async () =>
            {
                settingsVm.IsSyncBusy = true;
                settingsVm.IsConnectingDrive = true;
                try
                {
                    await oauthService.AuthenticateAsync();
                    notifService.ShowSuccess("Connected", "Google Drive connected successfully.");
                    await RunConflictCheckAsync();
                }
                catch (OperationCanceledException)
                {
                    notifService.ShowInfo("Sign-In Cancelled", "Google Drive sign-in was cancelled. You can try connecting again anytime.");
                }
                catch (Exception ex)
                {
                    notifService.ShowError("Google Drive Connect Failed", ex.Message);
                }
                finally
                {
                    settingsVm.IsConnectingDrive = false;
                    settingsVm.IsSyncBusy = false;
                }
            };

            settingsVm.CancelConnectDriveRequested += () =>
            {
                oauthService.CancelAuthentication();
            };

            settingsVm.DisconnectDriveRequested += async () =>
            {
                if (!await dialogService.ConfirmAsync("Disconnect Google Drive", "Disconnect Google Drive sync? Your local data and Drive files will remain untouched.", "Disconnect"))
                    return;

                oauthService.Disconnect();
                syncCoordinator.ResetCachedState();
                notifService.ShowInfo("Disconnected", "Google Drive sync has been disconnected.");
            };

            settingsVm.SyncNowRequested += async () =>
            {
                settingsVm.IsSyncBusy = true;
                try
                {
                    var ok = await syncCoordinator.PerformSyncAsync();
                    if (ok) notifService.ShowSuccess("Sync Complete", "Uploaded latest data to Google Drive.");
                    else if (syncCoordinator.LastError is not null) notifService.ShowError("Sync Failed", syncCoordinator.LastError);
                }
                finally
                {
                    settingsVm.IsSyncBusy = false;
                }
            };

            settingsVm.ViewBackupsRequested += async () =>
            {
                settingsVm.IsSyncBusy = true;
                try
                {
                    var backups = await syncCoordinator.ListBackupsAsync();
                    if (backups.Count == 0)
                    {
                        notifService.ShowInfo("No Backups", "No rotating daily backups were found on Google Drive.");
                        return;
                    }

                    var vm = new RestoreBackupViewModel(backups);
                    var modal = new RestoreBackupModal(vm);
                    await dialogService.ShowModalAsync<object>(modal);

                    if (vm.ConfirmedBackup is not null)
                    {
                        await syncCoordinator.RestoreBackupAsync(vm.ConfirmedBackup);
                        notifService.ShowSuccess("Backup Restored", $"Restored {vm.ConfirmedBackup.Name}.");
                    }
                }
                catch (Exception ex)
                {
                    notifService.ShowError("Backups Error", ex.Message);
                }
                finally
                {
                    settingsVm.IsSyncBusy = false;
                }
            };

            mainWindow.Opened += (_, _) =>
            {
                if (settingsStore.IsGoogleDriveConnected)
                {
                    _ = Task.Run(RunConflictCheckAsync);
                }
            };

            desktop.MainWindow = mainWindow;
            desktop.ShutdownRequested += (_, _) =>
            {
                try
                {
                    Task.Run(() => syncCoordinator.FlushPendingSyncOnCloseAsync(TimeSpan.FromSeconds(5))).Wait(TimeSpan.FromSeconds(5));
                    Task.Run(() => dataService.FlushAsync()).Wait(TimeSpan.FromSeconds(5));
                    var queue = Services.GetRequiredService<SqliteWriteQueue>();
                    Task.Run(() => queue.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(5));
                    syncCoordinator.Dispose();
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

        // External API & Sync Services
        services.AddSingleton<YahooFinanceClient>();
        services.AddSingleton<PriceRefreshService>();
        services.AddSingleton<GoogleOAuthService>();
        services.AddSingleton<GoogleDriveClient>();
        services.AddSingleton<BackupManager>();
        services.AddSingleton<SyncCoordinator>();

        // UI Services
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<INotificationService, NotificationService>();
        services.AddSingleton<IDialogService, DialogService>();

        // Page ViewModels (all 14 views!)
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<PivotTableViewModel>();
        services.AddSingleton<TransactionsViewModel>();
        services.AddSingleton<TriageViewModel>();
        services.AddSingleton<ImportWizardViewModel>();
        services.AddSingleton<AuditViewModel>();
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
            NavRoute.Audit => sp.GetRequiredService<AuditViewModel>(),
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
