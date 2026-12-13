# 01 — Architecture & Solution Structure

## 1. Solution Layout

Keep pure business logic, math, parsing, serialization, and sync protocols completely decoupled from Avalonia UI so they can be exhaustively unit-tested without starting a GUI.

```text
D:\Code\tally2\
├── AGENTS.md
├── .gitignore
├── Tally.sln
├── docs/
│   ├── 01-architecture.md
│   ├── 02-data-schema-and-sync.md
│   ├── 03-domain-algorithms.md
│   ├── 04-ui-charts-and-ux.md
│   └── 05-implementation-plan.md
├── src/
│   ├── Tally.Core/                          # Pure .NET 10 class library (no Avalonia dependency)
│   │   ├── Models/                          # Records/classes for all 12 domain entities + ExportedState
│   │   ├── Persistence/
│   │   │   ├── TallyDatabase.cs             # SQLite connection, DDL migrations, WAL setup
│   │   │   ├── SqliteWriteQueue.cs          # Single-consumer Channel<Func<SqliteConnection, Task>> writer
│   │   │   ├── StateSerializer.cs           # ExportedState v3 JSON export/import & sensitive key filter
│   │   │   └── DataDirectoryProvider.cs     # TALLY_DATA_DIR_NEAR_EXE vs %LOCALAPPDATA%\Tally
│   │   ├── Stores/
│   │   │   ├── SettingsStore.cs             # In-memory settings + change events
│   │   │   ├── FinanceStore.cs              # Categories, Accounts, Triage, Transactions, Rules
│   │   │   └── SecuritiesStore.cs           # Securities, Trades, Monthly/Daily/Intraday price caches
│   │   ├── Domain/
│   │   │   ├── BankCsvParser.cs             # Auto-header, column scoring, parsing, dedup
│   │   │   ├── RulesEngine.cs               # Matching, validation, preview diffs, application
│   │   │   ├── TransactionAnalytics.cs      # Summaries, balances, yearly category spending
│   │   │   ├── PivotTableCalculator.cs      # Yearly & monthly pivot tables
│   │   │   ├── SecuritiesMath.cs            # Scaling, display helpers, cost/proceeds
│   │   │   ├── SecuritiesCsvParser.cs       # Trade CSV/TSV parser
│   │   │   ├── PortfolioCheckpoints.cs      # Monthly valuation checkpoints
│   │   │   ├── PortfolioPerformance.cs      # Modified Dietz TWR, annualized TWR, max drawdown
│   │   │   ├── SecurityPerformance.cs       # 1D/5D intraday + 1M..5Y/YTD + calendar years
│   │   │   ├── AllocationSolver.cs          # Equation tokenizer/parser, Gaussian elimination, rebalancer
│   │   │   ├── CurrencyFormatter.cs         # Display, axis compact, tooltip, privacy formatting
│   │   │   └── ChartTickCalculator.cs       # Year groups, calendar-aligned month ticks, year midpoints
│   │   └── Services/
│   │       ├── YahooFinanceClient.cs        # Daily, intraday, monthly, current prices + spike filter
│   │       ├── GoogleOAuthService.cs        # Localhost HttpListener OAuth 2.0 + token refresh
│   │       ├── GoogleDriveClient.cs         # Drive API v3 appDataFolder CRUD
│   │       ├── BackupManager.cs             # Daily rotating backup-YYYY-MM-DD.json & pruning
│   │       └── SyncCoordinator.cs           # 5s debounce, startup conflict check, flush-on-close
│   └── Tally.App/                           # Avalonia 12 Windows desktop executable
│       ├── Program.cs
│       ├── App.axaml / App.axaml.cs         # DI bootstrap, theme, unhandled exception handling
│       ├── Styles/
│       │   ├── ThemeColors.axaml            # Exact palette brushes & font resources
│       │   └── ControlStyles.axaml          # Cards, badges, DataGrid, buttons, typography
│       ├── Converters/                      # Currency/Privacy/Date/SignColor/Bool converters
│       ├── Services/
│       │   ├── INavigationService.cs        # Active route/ViewModel switching
│       │   ├── IDialogService.cs            # Modals, confirmations, native StorageProvider file pickers
│       │   └── INotificationService.cs      # Top-right toast notifications (WindowNotificationManager)
│       ├── Controls/
│       │   ├── ChartCard.axaml              # Reusable card wrapper + LiveCharts2 + floating XAML tooltip
│       │   └── SyncIndicatorControl.axaml   # Sidebar footer sync status + popover
│       ├── ViewModels/
│       │   ├── MainWindowViewModel.cs
│       │   ├── DashboardViewModel.cs
│       │   ├── PivotTableViewModel.cs
│       │   ├── TransactionsViewModel.cs
│       │   ├── TriageViewModel.cs
│       │   ├── ImportWizardViewModel.cs
│       │   ├── PortfolioViewModel.cs
│       │   ├── SecurityPerformanceViewModel.cs
│       │   ├── SecuritiesViewModel.cs
│       │   ├── TradesViewModel.cs
│       │   ├── AllocationViewModel.cs
│       │   ├── AccountsViewModel.cs
│       │   ├── CategoriesViewModel.cs
│       │   ├── RulesViewModel.cs
│       │   ├── SettingsViewModel.cs
│       │   └── Modals/                      # RulePreview, RemoteData, RestoreBackup, PriceCache, Forms
│       └── Views/                           # Matching AXAML views for each ViewModel
└── tests/
    └── Tally.Tests/                         # xUnit test project for Tally.Core + ViewModel logic
```

---

## 2. NuGet Packages

### `Tally.Core`
- `Microsoft.Data.Sqlite` — fast, embedded SQLite (single native `e_sqlite3.dll`, ~1.5 MB).
- `CsvHelper` — RFC-4180 CSV/TSV parsing with delimiter detection.
- `Microsoft.Extensions.DependencyInjection.Abstractions` (if registering services via extension method).

### `Tally.App`
- `Avalonia` + `Avalonia.Desktop`
- `Avalonia.Themes.Fluent`
- `Avalonia.Fonts.Inter`
- `Avalonia.Controls.DataGrid`
- `Avalonia.Diagnostics` (Debug builds only, for F12 DevTools inspector)
- `CommunityToolkit.Mvvm`
- `LiveChartsCore.SkiaSharpView.Avalonia` (LiveCharts2)
- `Microsoft.Extensions.DependencyInjection`
- Icon library: lightweight SVG path resource dictionary (Tabler icon paths in `Icons.axaml`) or `Projektanker.Icons.Avalonia` / `FluentIcons.Avalonia` — a static `StreamGeometry` dictionary in `Icons.axaml` adds zero extra package bloat and lets us use exact Tabler icons (`stroke=1.5`).

### `Tally.Tests`
- `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`

---

## 3. Data Directory & SQLite Persistence

### Data Directory Resolution (`DataDirectoryProvider`)
Preserves Tauri's portable-mode behavior:
1. If environment variable `TALLY_DATA_DIR_NEAR_EXE` is `"1"` or `"true"` (case-insensitive): `<AppContext.BaseDirectory>\data`
2. Otherwise: `%LOCALAPPDATA%\Tally` (`Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)`)
3. Database file: `<DataDir>\tally.db`. Ensure `<DataDir>` is created on startup.
4. "Open Data Directory" in Settings launches `Process.Start(new ProcessStartInfo { FileName = dataDir, UseShellExecute = true })`.

### SQLite Configuration
- Open with `Journal Mode=WAL; Synchronous=Normal; Foreign Keys=OFF;` (foreign keys OFF matches IndexedDB/Dexie behavior so legacy backups with orphaned `categoryId` or `securityId` import cleanly without throwing FK constraint failures).
- Store schema version in `PRAGMA user_version = 3`.

### SQLite DDL (12 Tables)

```sql
CREATE TABLE IF NOT EXISTS categories (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    type TEXT NOT NULL,
    sort_order INTEGER NOT NULL,
    exclude_from_reports INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS accounts (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    is_default INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS triage_transactions (
    id TEXT PRIMARY KEY,
    date TEXT NOT NULL,
    amount INTEGER NOT NULL,
    description TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS transactions (
    id TEXT PRIMARY KEY,
    date TEXT NOT NULL,
    amount INTEGER NOT NULL,
    description TEXT NOT NULL,
    account_id TEXT NOT NULL,
    category_id TEXT NULL,
    transfer_account_id TEXT NULL,
    group_id TEXT NULL
);
CREATE INDEX IF NOT EXISTS idx_transactions_date ON transactions(date);
CREATE INDEX IF NOT EXISTS idx_transactions_account ON transactions(account_id);

CREATE TABLE IF NOT EXISTS rules (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    sort_order INTEGER NOT NULL,
    match_pattern TEXT NULL,
    match_min_amount INTEGER NULL,
    match_max_amount INTEGER NULL,
    match_min_date TEXT NULL,
    match_max_date TEXT NULL,
    action_category_id TEXT NULL,
    action_transfer_account_id TEXT NULL,
    action_delete INTEGER NULL
);

CREATE TABLE IF NOT EXISTS settings (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS securities (
    id TEXT PRIMARY KEY,
    ticker TEXT NOT NULL,
    isin TEXT NULL,
    label TEXT NULL
);

CREATE TABLE IF NOT EXISTS security_transactions (
    id TEXT PRIMARY KEY,
    date TEXT NOT NULL,
    type TEXT NOT NULL,
    security_id TEXT NOT NULL,
    units INTEGER NOT NULL,
    price_per_unit INTEGER NOT NULL,
    fees INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_sec_txns_security ON security_transactions(security_id);

CREATE TABLE IF NOT EXISTS security_price_cache (
    id TEXT PRIMARY KEY,
    security_id TEXT NOT NULL,
    year_month TEXT NOT NULL,
    price INTEGER NOT NULL,
    is_final INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_price_cache_security ON security_price_cache(security_id);

CREATE TABLE IF NOT EXISTS security_performance_prices (
    security_id TEXT NOT NULL,
    date TEXT NOT NULL,
    price INTEGER NOT NULL,
    PRIMARY KEY (security_id, date)
);
CREATE INDEX IF NOT EXISTS idx_perf_prices_date ON security_performance_prices(date);

CREATE TABLE IF NOT EXISTS security_performance_metadata (
    security_id TEXT PRIMARY KEY,
    inception_date TEXT NOT NULL,
    cache_version INTEGER NULL
);

CREATE TABLE IF NOT EXISTS security_performance_intraday_prices (
    security_id TEXT NOT NULL,
    timestamp INTEGER NOT NULL,
    price INTEGER NOT NULL,
    PRIMARY KEY (security_id, timestamp)
);
CREATE INDEX IF NOT EXISTS idx_perf_intraday_ts ON security_performance_intraday_prices(timestamp);
```

---

## 4. In-Memory Primary Pattern & Background Writer

To replicate Tally's instant UI responsiveness without blocking the Avalonia UI thread on disk I/O (and without SQLite concurrent-write lock errors):

1. **Startup:** Load all 12 tables from `tally.db` into `SettingsStore`, `FinanceStore`, and `SecuritiesStore` (with ~10,000 rows total across all tables, this takes ~15–40 ms in SQLite).
2. **Mutations:**
   - Update the in-memory collections immediately on the UI thread and raise store change events.
   - Push the persistence delegate onto `SqliteWriteQueue` (an unbounded single-reader `System.Threading.Channels.Channel<Func<SqliteConnection, Task>>` running on a dedicated background task). Because writes execute strictly in FIFO order on a single connection, fire-and-forget mutations are both non-blocking and race-free.
   - Call `SyncCoordinator.NotifyDataMutated()` (except for OAuth token updates and internal sync timestamp updates, which should not re-trigger sync).
3. **Full Replace (`ImportFullState`):**
   - Await `SqliteWriteQueue.FlushAsync()` first, run the full 12-table replace in a single SQLite transaction (preserving local sensitive OAuth keys), then reload **all three stores** (`SettingsStore`, `FinanceStore`, `SecuritiesStore` — fixing Tally v1's bug where `AppContext` settings weren't reloaded after import).
4. **Window Close (`Closing` / `ShutdownRequested`):**
   - Flush `SqliteWriteQueue.FlushAsync()`.
   - If a Google Drive sync debounce is pending, cancel the timer and run an immediate final sync (with a short timeout, e.g., 5s, so shutdown never hangs offline).

---

## 5. Build, Performance & Publishing Targets

- **Development loop:** `dotnet build`, `dotnet test`, `dotnet run --project src/Tally.App`, or `dotnet watch --project src/Tally.App`.
- **Release publish (Windows x64, framework-dependent — smallest & fastest):**
  ```powershell
  dotnet publish src/Tally.App -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true
  ```
  - Output size: ~25–35 MB (includes Avalonia, SkiaSharp, LiveCharts2, SQLite).
  - Cold startup: ~150–300 ms.
  - Runtime cache overhead: **0 MB** (only `tally.db`, ~1–2 MB).
  - Build artifacts (`bin`/`obj`): ~30–80 MB.
