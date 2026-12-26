using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Tally.App;
using Tally.App.Services;
using Tally.App.ViewModels;
using Tally.App.ViewModels.Modals;
using Tally.App.Views;
using Tally.App.Views.Modals;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Services;
using Tally.Core.Stores;

namespace Tally.Screenshotter;

internal sealed record CaptureOptions(
    string OutputDir,
    HashSet<string>? OnlyShots,
    string FontScale,
    bool PrivacyMode,
    int Width,
    int Height);

internal static class Program
{
    private static CaptureOptions _options = new(
        Path.Combine(Environment.CurrentDirectory, "screenshots"),
        null,
        "md",
        false,
        1360,
        860);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a is "-h" or "--help"))
        {
            PrintUsage();
            return 0;
        }

        _options = ParseArgs(args);
        Directory.CreateDirectory(_options.OutputDir);

        AppBuilder.Configure<ScreenshotApp>()
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime([]);

        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            Tally.Screenshotter — Captures screenshots of Tally views with synthetic sample data.

            Usage:
              dotnet run --project tools/Tally.Screenshotter -- [options]

            Options:
              --out <dir>            Output directory (default: ./screenshots)
              --only <a,b,c>         Comma-separated shot names to capture (case-insensitive)
              --scale <xs|sm|md|lg|xl>  UI font scale (default: md)
              --privacy              Enable Privacy Mode masking
              --width <px>           Window width in DIPs (default: 1360)
              --height <px>          Window height in DIPs (default: 860)

            Available shots:
              Views:   Dashboard, PivotTable, Transactions, Triage, Import, Audit,
                       Portfolio, Performance, Securities, Trades, Allocation,
                       Accounts, Categories, Rules, Settings
              States:  Transactions_Editor, Rules_Editor, Trades_Editor, Triage_Split,
                       Allocation_Rebalance, Portfolio_Tables, Performance_Tables
              Modals:  Modal_RulePreview, Modal_PriceCache
            """);
    }

    private static CaptureOptions ParseArgs(string[] args)
    {
        string outDir = Path.Combine(Environment.CurrentDirectory, "screenshots");
        HashSet<string>? only = null;
        string scale = "md";
        bool privacy = false;
        int width = 1360;
        int height = 860;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--out" when i + 1 < args.Length:
                    outDir = Path.GetFullPath(args[++i]);
                    break;
                case "--only" when i + 1 < args.Length:
                    only = new HashSet<string>(
                        args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                        StringComparer.OrdinalIgnoreCase);
                    break;
                case "--scale" when i + 1 < args.Length:
                    scale = args[++i].Trim().ToLowerInvariant();
                    break;
                case "--privacy":
                    privacy = true;
                    break;
                case "--width" when i + 1 < args.Length && int.TryParse(args[++i], out var w):
                    width = Math.Max(960, w);
                    break;
                case "--height" when i + 1 < args.Length && int.TryParse(args[++i], out var h):
                    height = Math.Max(640, h);
                    break;
                default:
                    if (!args[i].StartsWith('-'))
                        outDir = Path.GetFullPath(args[i]);
                    break;
            }
        }

        return new CaptureOptions(outDir, only, scale, privacy, width, height);
    }

    private sealed class ScreenshotApp : global::Tally.App.App
    {
        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
                return;

            var tempDir = Path.Combine(Path.GetTempPath(), "tally-shot-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tempDir);

            var services = new ServiceCollection();
            services.AddSingleton(new DataDirectoryProvider(tempDir));
            services.AddSingleton<TallyDatabase>();
            services.AddSingleton<SqliteWriteQueue>();
            services.AddSingleton<SettingsStore>();
            services.AddSingleton<FinanceStore>();
            services.AddSingleton<SecuritiesStore>();
            services.AddSingleton<TallyDataService>();
            services.AddSingleton<YahooFinanceClient>();
            services.AddSingleton<PriceRefreshService>();
            services.AddSingleton<GoogleOAuthService>();
            services.AddSingleton<GoogleDriveClient>();
            services.AddSingleton<BackupManager>();
            services.AddSingleton<SyncCoordinator>();
            services.AddSingleton<INavigationService, NavigationService>();
            services.AddSingleton<INotificationService, NotificationService>();
            services.AddSingleton<IDialogService, DialogService>();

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

            var sp = services.BuildServiceProvider();
            var dataService = sp.GetRequiredService<TallyDataService>();
            Task.Run(() => dataService.LoadAllAsync()).GetAwaiter().GetResult();

            SeedSyntheticData(sp, _options);

            var mainVm = sp.GetRequiredService<MainWindowViewModel>();
            var mainWindow = new MainWindow
            {
                DataContext = mainVm,
                Width = _options.Width,
                Height = _options.Height
            };
            ((NotificationService)sp.GetRequiredService<INotificationService>()).Attach(mainWindow);
            ((DialogService)sp.GetRequiredService<IDialogService>()).Attach(mainWindow);

            desktop.MainWindow = mainWindow;

            mainWindow.Opened += async (_, _) =>
            {
                try
                {
                    await CaptureAllAsync(mainWindow, sp);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine(ex);
                    Environment.ExitCode = 1;
                }
                finally
                {
                    desktop.Shutdown();
                    try
                    {
                        var queue = sp.GetRequiredService<SqliteWriteQueue>();
                        Task.Run(() => queue.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(2));
                    }
                    catch { }
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            };
        }

        private static bool ShouldCapture(string name) =>
            _options.OnlyShots is null || _options.OnlyShots.Contains(name);

        private static void SeedSyntheticData(IServiceProvider sp, CaptureOptions opts)
        {
            var finance = sp.GetRequiredService<FinanceStore>();
            var securities = sp.GetRequiredService<SecuritiesStore>();
            var settings = sp.GetRequiredService<SettingsStore>();

            var accChecking = new Account { Id = Guid.NewGuid().ToString(), Name = "Main Checking", IsDefault = true };
            var accSavings = new Account { Id = Guid.NewGuid().ToString(), Name = "High-Yield Savings", IsDefault = false };
            var accCard = new Account { Id = Guid.NewGuid().ToString(), Name = "Travel Credit Card", IsDefault = false };

            var catSalary = new Category { Id = Guid.NewGuid().ToString(), Name = "Salary", Type = CategoryType.Income, SortOrder = 0 };
            var catRent = new Category { Id = Guid.NewGuid().ToString(), Name = "Housing & Rent", Type = CategoryType.Fixed, SortOrder = 1 };
            var catGroceries = new Category { Id = Guid.NewGuid().ToString(), Name = "Groceries", Type = CategoryType.Cyclical, SortOrder = 2 };
            var catDining = new Category { Id = Guid.NewGuid().ToString(), Name = "Dining & Coffee", Type = CategoryType.Cyclical, SortOrder = 3 };
            var catTravel = new Category { Id = Guid.NewGuid().ToString(), Name = "Travel & Vacation", Type = CategoryType.Irregular, SortOrder = 4 };
            var catReimb = new Category { Id = Guid.NewGuid().ToString(), Name = "Reimbursable", Type = CategoryType.Irregular, SortOrder = 5, ExcludeFromReports = true };

            var txs = new List<Transaction>();
            for (int m = 1; m <= 12; m++)
            {
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2025-{m:00}-01", Amount = 540000, Description = "ACME Corp Monthly Payroll", AccountId = accChecking.Id, CategoryId = catSalary.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2025-{m:00}-03", Amount = -185000, Description = "Oakwood Apartments Rent", AccountId = accChecking.Id, CategoryId = catRent.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2025-{m:00}-10", Amount = -42550 - (m * 1200), Description = "FreshMart Supermarket", AccountId = accCard.Id, CategoryId = catGroceries.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2025-{m:00}-18", Amount = -14825, Description = "Blue Bottle Coffee & Bistro", AccountId = accCard.Id, CategoryId = catDining.Id });
                if (m % 3 == 0)
                    txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2025-{m:00}-22", Amount = -95000, Description = "Nordic Air Flight Booking", AccountId = accCard.Id, CategoryId = catTravel.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2025-{m:00}-25", Amount = -60000, Description = "Monthly Savings Transfer", AccountId = accChecking.Id, TransferAccountId = accSavings.Id });
            }
            for (int m = 1; m <= 6; m++)
            {
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2026-{m:00}-01", Amount = 565000, Description = "ACME Corp Monthly Payroll", AccountId = accChecking.Id, CategoryId = catSalary.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2026-{m:00}-03", Amount = -190000, Description = "Oakwood Apartments Rent", AccountId = accChecking.Id, CategoryId = catRent.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2026-{m:00}-12", Amount = -46200, Description = "FreshMart Supermarket", AccountId = accCard.Id, CategoryId = catGroceries.Id });
                txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = $"2026-{m:00}-20", Amount = -16500, Description = "Corner Bakery & Cafe", AccountId = accCard.Id, CategoryId = catDining.Id });
            }

            var splitGroup = Guid.NewGuid().ToString();
            txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = "2026-06-21", Amount = -8500, Description = "Target Groceries Portion", AccountId = accCard.Id, CategoryId = catGroceries.Id, GroupId = splitGroup });
            txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = "2026-06-21", Amount = -3500, Description = "Target Coffee Portion", AccountId = accCard.Id, CategoryId = catDining.Id, GroupId = splitGroup });
            // Synthetic audit examples: 1 uncategorized txn and 1 duplicate
            txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = "2026-06-22", Amount = -2999, Description = "Cloud Storage Annual Renewal", AccountId = accCard.Id });
            txs.Add(new Transaction { Id = Guid.NewGuid().ToString(), Date = "2026-06-20", Amount = -16500, Description = "Corner Bakery & Cafe", AccountId = accCard.Id, CategoryId = catDining.Id });

            var triage = new List<TriageTransaction>
            {
                new() { Id = Guid.NewGuid().ToString(), Date = "2026-06-24", Amount = -5490, Description = "FRESHMART SUPERMARKET #1042" },
                new() { Id = Guid.NewGuid().ToString(), Date = "2026-06-25", Amount = -1299, Description = "BLUE BOTTLE COFFEE DOWNTOWN" },
                new() { Id = Guid.NewGuid().ToString(), Date = "2026-06-26", Amount = 24500, Description = "CLIENT CONSULTING REFUND" },
            };

            var rules = new List<Rule>
            {
                new() { Id = Guid.NewGuid().ToString(), Name = "Supermarket Groceries", SortOrder = 0, MatchPattern = "freshmart|whole foods", ActionCategoryId = catGroceries.Id },
                new() { Id = Guid.NewGuid().ToString(), Name = "FreshMart Legacy Rule", SortOrder = 1, MatchPattern = "freshmart", ActionCategoryId = catGroceries.Id },
                new() { Id = Guid.NewGuid().ToString(), Name = "Apartment Rent", SortOrder = 2, MatchPattern = "oakwood apartments", MatchMinAmount = -250000, MatchMaxAmount = -150000, MatchMinDate = "2024-01-01", ActionCategoryId = catRent.Id },
                new() { Id = Guid.NewGuid().ToString(), Name = "Savings Transfer", SortOrder = 3, MatchPattern = "savings transfer", ActionTransferAccountId = accSavings.Id },
                new() { Id = Guid.NewGuid().ToString(), Name = "Drop Pending Holds", SortOrder = 4, MatchPattern = "pending hold", ActionDelete = true },
            };

            var sec1 = new Security { Id = Guid.NewGuid().ToString(), Ticker = "VWCE.DE", Isin = "IE00BK5BQT80", Label = "Vanguard FTSE All-World" };
            var sec2 = new Security { Id = Guid.NewGuid().ToString(), Ticker = "AGGH.AS", Isin = "IE00BDBRDM35", Label = "iShares Global Aggregate Bond" };
            var sec3 = new Security { Id = Guid.NewGuid().ToString(), Ticker = "MSFT", Isin = "US5949181045", Label = "Microsoft Corporation" };
            var sec4 = new Security { Id = Guid.NewGuid().ToString(), Ticker = "AAPL", Isin = "US0378331005", Label = "Apple Inc. (Closed)" };

            var trades = new List<SecurityTransaction>
            {
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec1.Id, Type = SecurityTransactionType.Buy, Date = "2025-01-15", Units = 100_0000, PricePerUnit = 112_5000, Fees = 4_5000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec2.Id, Type = SecurityTransactionType.Buy, Date = "2025-01-15", Units = 80_0000, PricePerUnit = 48_2500, Fees = 3_0000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec4.Id, Type = SecurityTransactionType.Buy, Date = "2025-02-10", Units = 25_0000, PricePerUnit = 215_0000, Fees = 2_5000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec1.Id, Type = SecurityTransactionType.Buy, Date = "2025-07-10", Units = 50_0000, PricePerUnit = 121_0000, Fees = 4_5000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec3.Id, Type = SecurityTransactionType.Buy, Date = "2025-10-05", Units = 15_0000, PricePerUnit = 415_0000, Fees = 2_0000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec4.Id, Type = SecurityTransactionType.Sell, Date = "2025-11-20", Units = 25_0000, PricePerUnit = 242_5000, Fees = 2_5000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec2.Id, Type = SecurityTransactionType.Sell, Date = "2026-02-12", Units = 20_0000, PricePerUnit = 49_8000, Fees = 3_0000 },
                new() { Id = Guid.NewGuid().ToString(), SecurityId = sec1.Id, Type = SecurityTransactionType.Buy, Date = "2026-06-15", Units = 25_0000, PricePerUnit = 128_0000, Fees = 4_5000 },
            };

            var priceCache = new List<SecurityPriceCacheEntry>();
            for (int i = 0; i < 18; i++)
            {
                var dt = new DateTime(2025, 1, 1).AddMonths(i);
                var ym = dt.ToString("yyyy-MM");
                priceCache.Add(new() { Id = $"{sec1.Id}_{ym}", SecurityId = sec1.Id, YearMonth = ym, Price = (long)((112.5 + i * 1.45) * 10000), Final = i < 17 });
                priceCache.Add(new() { Id = $"{sec2.Id}_{ym}", SecurityId = sec2.Id, YearMonth = ym, Price = (long)((48.2 + i * 0.18) * 10000), Final = i < 17 });
                priceCache.Add(new() { Id = $"{sec3.Id}_{ym}", SecurityId = sec3.Id, YearMonth = ym, Price = (long)((395.0 + i * 4.2) * 10000), Final = i < 17 });
            }

            var perfPrices = new List<SecurityPerformancePrice>();
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var start = today.AddDays(-400);
            int totalDays = today.DayNumber - start.DayNumber;
            for (int d = 0; d <= totalDays; d++)
            {
                var dt = start.AddDays(d);
                if (dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                var date = dt.ToString("yyyy-MM-dd");
                perfPrices.Add(new() { SecurityId = sec1.Id, Date = date, Price = (long)((118.0 + d * 0.055 + Math.Sin(d * 0.09) * 3.0) * 10000) });
                perfPrices.Add(new() { SecurityId = sec2.Id, Date = date, Price = (long)((48.8 + d * 0.008 + Math.Cos(d * 0.07) * 0.6) * 10000) });
                perfPrices.Add(new() { SecurityId = sec3.Id, Date = date, Price = (long)((405.0 + d * 0.14 + Math.Sin(d * 0.11) * 12.0) * 10000) });
            }

            var intradayPrices = new List<SecurityPerformanceIntradayPrice>();
            var intraStart = today.AddMonths(-3).AddDays(-2);
            for (var dt = intraStart; dt <= today; dt = dt.AddDays(1))
            {
                if (dt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
                int d = dt.DayNumber - start.DayNumber;
                for (int h = 9; h <= 16; h++)
                {
                    var ts = new DateTimeOffset(dt.Year, dt.Month, dt.Day, h, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
                    double frac = d + (h - 9) / 8.0;
                    intradayPrices.Add(new() { SecurityId = sec1.Id, Timestamp = ts, Price = (long)((118.0 + frac * 0.055 + Math.Sin(frac * 0.09) * 3.0 + Math.Sin(frac * 1.4) * 0.45) * 10000) });
                    intradayPrices.Add(new() { SecurityId = sec2.Id, Timestamp = ts, Price = (long)((48.8 + frac * 0.008 + Math.Cos(frac * 0.07) * 0.6 + Math.Cos(frac * 1.1) * 0.12) * 10000) });
                    intradayPrices.Add(new() { SecurityId = sec3.Id, Timestamp = ts, Price = (long)((405.0 + frac * 0.14 + Math.Sin(frac * 0.11) * 12.0 + Math.Sin(frac * 1.7) * 2.1) * 10000) });
                }
            }

            var state = new ExportedState
            {
                Version = 3,
                ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                Accounts = [accChecking, accSavings, accCard],
                Categories = [catSalary, catRent, catGroceries, catDining, catTravel, catReimb],
                Transactions = txs,
                TriageTransactions = triage,
                Rules = rules,
                Securities = [sec1, sec2, sec3, sec4],
                SecurityTransactions = trades,
                SecurityPriceCache = priceCache,
                SecurityPerformancePrices = perfPrices,
                SecurityPerformanceIntradayPrices = intradayPrices,
                Settings =
                [
                    new() { Key = "currency", Value = "$" },
                    new() { Key = "fontSize", Value = opts.FontScale },
                    new() { Key = "privacyMode", Value = opts.PrivacyMode ? "true" : "false" },
                    new() { Key = "allocationRules", Value = "[\"Total * 0.65 = VWCE.DE\",\"Total * 0.20 = AGGH.AS\",\"Total * 0.15 = MSFT\"]" },
                ]
            };

            settings.LoadFromState(state.Settings);
            finance.LoadFromState(state);
            securities.LoadFromState(state);
        }

        private static async Task CaptureAllAsync(MainWindow win, IServiceProvider sp)
        {
            var nav = sp.GetRequiredService<INavigationService>();
            var routes = new[]
            {
                NavRoute.Dashboard,
                NavRoute.PivotTable,
                NavRoute.Transactions,
                NavRoute.Triage,
                NavRoute.Import,
                NavRoute.Audit,
                NavRoute.Portfolio,
                NavRoute.Performance,
                NavRoute.Securities,
                NavRoute.Trades,
                NavRoute.Allocation,
                NavRoute.Accounts,
                NavRoute.Categories,
                NavRoute.Rules,
                NavRoute.Settings,
            };

            foreach (var route in routes)
            {
                var name = route.ToString();
                if (!ShouldCapture(name)) continue;

                nav.NavigateTo(route);
                await WaitRenderAsync(450);
                SaveShot(win, $"{name}.png");
            }

            if (ShouldCapture("PivotTable_Monthly"))
            {
                nav.NavigateTo(NavRoute.PivotTable);
                await WaitRenderAsync(200);
                var pivotVm = sp.GetRequiredService<PivotTableViewModel>();
                pivotVm.SelectTabCommand.Execute("Monthly");
                await WaitRenderAsync(250);
                SaveShot(win, "PivotTable_Monthly.png");
                pivotVm.SelectTabCommand.Execute("Yearly");
            }

            if (ShouldCapture("PivotTable_ByCategory"))
            {
                nav.NavigateTo(NavRoute.PivotTable);
                await WaitRenderAsync(200);
                var pivotVm = sp.GetRequiredService<PivotTableViewModel>();
                pivotVm.SelectTabCommand.Execute("ByCategory");
                await WaitRenderAsync(250);
                SaveShot(win, "PivotTable_ByCategory.png");
                pivotVm.SelectTabCommand.Execute("Yearly");
            }

            if (ShouldCapture("Transactions_Editor"))
            {
                nav.NavigateTo(NavRoute.Transactions);
                await WaitRenderAsync(250);
                var txVm = sp.GetRequiredService<TransactionsViewModel>();
                txVm.OpenAddCommand.Execute(null);
                txVm.FilterTransfersOnly = true;
                if (txVm.Rows.Count > 0) txVm.Rows[0].IsChecked = true;
                await WaitRenderAsync(250);
                SaveShot(win, "Transactions_Editor.png");
                txVm.CancelEditCommand.Execute(null);
                txVm.FilterTransfersOnly = false;
                if (txVm.Rows.Count > 0) txVm.Rows[0].IsChecked = false;
            }

            if (ShouldCapture("Rules_Editor"))
            {
                nav.NavigateTo(NavRoute.Rules);
                await WaitRenderAsync(200);
                var rulesVm = sp.GetRequiredService<RulesViewModel>();
                rulesVm.OpenAddCommand.Execute(null);
                rulesVm.EditorName = "FreshMart";
                rulesVm.EditorPattern = "freshmart";
                await WaitRenderAsync(250);
                SaveShot(win, "Rules_Editor.png");
                rulesVm.CancelEditCommand.Execute(null);
            }

            if (ShouldCapture("Trades_Editor"))
            {
                nav.NavigateTo(NavRoute.Trades);
                await WaitRenderAsync(200);
                var tradesVm = sp.GetRequiredService<TradesViewModel>();
                tradesVm.OpenAddCommand.Execute(null);
                await WaitRenderAsync(250);
                SaveShot(win, "Trades_Editor.png");
                tradesVm.CancelEditCommand.Execute(null);
            }

            if (ShouldCapture("Triage_Split"))
            {
                nav.NavigateTo(NavRoute.Triage);
                await WaitRenderAsync(300);
                var triageVm = sp.GetRequiredService<TriageViewModel>();
                if (triageVm.SelectedRow is null && triageVm.Rows.Count > 0)
                    triageVm.SelectedRow = triageVm.Rows[0];
                triageVm.ToggleSplitModeCommand.Execute(null);
                await WaitRenderAsync(250);
                SaveShot(win, "Triage_Split.png");
                triageVm.ToggleSplitModeCommand.Execute(null);
            }

            if (ShouldCapture("Allocation_Rebalance"))
            {
                nav.NavigateTo(NavRoute.Allocation);
                await WaitRenderAsync(250);
                var allocVm = sp.GetRequiredService<AllocationViewModel>();
                allocVm.RebalanceAmountText = "1500";
                await WaitRenderAsync(250);
                SaveShot(win, "Allocation_Rebalance.png");
            }

            if (ShouldCapture("Portfolio_Tables"))
            {
                nav.NavigateTo(NavRoute.Portfolio);
                await WaitRenderAsync(350);
                var sv = win.GetVisualDescendants()
                    .OfType<ScrollViewer>()
                    .FirstOrDefault(s => s.Extent.Height > s.Viewport.Height + 50);
                if (sv is not null)
                {
                    sv.Offset = new Vector(0, sv.Extent.Height);
                    await WaitRenderAsync(250);
                    SaveShot(win, "Portfolio_Tables.png");
                }
            }

            if (ShouldCapture("Performance_1M"))
            {
                nav.NavigateTo(NavRoute.Performance);
                await WaitRenderAsync(350);
                var perfVm = sp.GetRequiredService<SecurityPerformanceViewModel>();
                perfVm.SelectPeriodCommand.Execute("1M");
                await WaitRenderAsync(700);
                SaveShot(win, "Performance_1M.png");
                perfVm.SelectPeriodCommand.Execute("1Y");
            }

            if (ShouldCapture("Performance_Focus"))
            {
                nav.NavigateTo(NavRoute.Performance);
                await WaitRenderAsync(400);
                var perfVm = sp.GetRequiredService<SecurityPerformanceViewModel>();
                var vwce = perfVm.FocusOptions.FirstOrDefault(o => o.Label == "VWCE.DE");
                if (vwce is not null)
                {
                    perfVm.SelectFocusSecurityCommand.Execute(vwce);
                    await WaitRenderAsync(600);
                    SaveShot(win, "Performance_Focus.png");
                    perfVm.SelectFocusSecurityCommand.Execute(perfVm.FocusOptions[0]);
                }
            }

            if (ShouldCapture("Performance_Tables"))
            {
                nav.NavigateTo(NavRoute.Performance);
                await WaitRenderAsync(350);
                var sv = win.GetVisualDescendants()
                    .OfType<ScrollViewer>()
                    .FirstOrDefault(s => s.Extent.Height > s.Viewport.Height + 50);
                if (sv is not null)
                {
                    sv.Offset = new Vector(0, sv.Extent.Height);
                    await WaitRenderAsync(250);
                    SaveShot(win, "Performance_Tables.png");
                }
            }

            if (ShouldCapture("Modal_RulePreview"))
            {
                var finance = sp.GetRequiredService<FinanceStore>();
                var settings = sp.GetRequiredService<SettingsStore>();
                var previewVm = new RulePreviewViewModel(finance, settings, isTriageSource: true);
                var previewModal = new RulePreviewModal(previewVm);
                previewModal.Show(win);
                await WaitRenderAsync(300);
                SaveShot(previewModal, "Modal_RulePreview.png");
                previewModal.Close();
            }

            if (ShouldCapture("Modal_PriceCache"))
            {
                var securities = sp.GetRequiredService<SecuritiesStore>();
                var settings = sp.GetRequiredService<SettingsStore>();
                var firstSec = securities.Securities[0];
                var priceVm = new PriceCacheViewModel(securities, settings, firstSec);
                var priceModal = new PriceCacheModal(priceVm);
                priceModal.Show(win);
                await WaitRenderAsync(300);
                SaveShot(priceModal, "Modal_PriceCache.png");
                priceModal.Close();
            }

            if (ShouldCapture("Audit_AllClear"))
            {
                var finance = sp.GetRequiredService<FinanceStore>();
                var securities = sp.GetRequiredService<SecuritiesStore>();
                var cleanState = new ExportedState
                {
                    Version = 3,
                    ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                    Accounts = finance.Accounts.ToList(),
                    Categories = finance.Categories.ToList(),
                    Transactions = finance.Transactions.Take(5).ToList(),
                    TriageTransactions = [],
                    Rules = [],
                    Securities = [],
                    SecurityTransactions = []
                };
                finance.LoadFromState(cleanState);
                securities.LoadFromState(cleanState);
                nav.NavigateTo(NavRoute.Audit);
                await WaitRenderAsync(300);
                SaveShot(win, "Audit_AllClear.png");
            }
        }

        private static async Task WaitRenderAsync(int ms)
        {
            await Task.Delay(ms);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
            await Task.Delay(50);
        }

        private static void SaveShot(Window win, string fileName)
        {
            var size = win.ClientSize;
            var w = Math.Max(1, (int)Math.Round(size.Width));
            var h = Math.Max(1, (int)Math.Round(size.Height));
            using var rtb = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
            rtb.Render(win);
            var path = Path.Combine(_options.OutputDir, fileName);
            rtb.Save(path, new PngBitmapEncoderOptions());
            Console.WriteLine($"Saved {fileName} ({w}x{h})");
        }
    }
}
