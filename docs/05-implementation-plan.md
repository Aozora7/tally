# 05 — Phased Implementation Plan

Build in vertical, runnable slices. Run `dotnet build` and `dotnet test` at the end of every phase. Keep `/data/` strictly untracked in Git; use `data/finance-backup-2026-12-12.json` as an optional local integration fixture (skip test gracefully if file does not exist).

---

## Phase 0 — Solution Scaffold & Shell
**Goal:** Runnable dark-themed Avalonia 11 desktop shell with DI, navigation, theme tokens, and passing test harness.
- [ ] Create `Tally.sln`, `src/Tally.Core` (`net10.0`), `src/Tally.App` (`net10.0`, WinExe), and `tests/Tally.Tests` (`net10.0`, xUnit).
- [ ] Install NuGet packages (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, `Avalonia.Controls.DataGrid`, `CommunityToolkit.Mvvm`, `LiveChartsCore.SkiaSharpView.Avalonia`, `Microsoft.Data.Sqlite`, `CsvHelper`, `Microsoft.Extensions.DependencyInjection`).
- [ ] Enable `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` and `<Nullable>enable</Nullable>`.
- [ ] Build `ThemeColors.axaml`, `ControlStyles.axaml`, `Icons.axaml`, and `MainWindow` with 220px left sidebar (all 14 nav items, Triage count badge, Privacy Mode toggle, `SyncIndicatorControl` footer), `WindowNotificationManager`, and placeholder views.
- [ ] **Verify:** `dotnet build`, `dotnet test`, `dotnet run --project src/Tally.App` launches cleanly in <300ms with dark theme.

## Phase 1 — Data Models, SQLite Persistence & JSON v3 Compatibility
**Goal:** 100% lossless round-trip of `ExportedState` v3 JSON and SQLite storage.
- [ ] Implement all 12 domain models + `ExportedState` in `Tally.Core/Models/`.
- [ ] Implement `DataDirectoryProvider`, `TallyDatabase` (12-table DDL, WAL mode), `SqliteWriteQueue` (single-consumer `Channel`), and `StateSerializer` (JSON v3 read/write + `SensitiveSettingKeys` filtering + graceful unknown property skip).
- [ ] Implement `SettingsStore`, `FinanceStore`, and `SecuritiesStore` with instant in-memory mutation + background SQLite enqueue + full-replace reload across all 3 stores.
- [ ] **Verify (Tests):**
  - Unit tests for JSON v1/v2/v3 compatibility, null omission, sensitive key exclusion, and store invariants.
  - Optional local integration test loading `data/finance-backup-2026-12-12.json` → import into temp SQLite DB → export back to JSON → assert exact record counts (9 categories, 4 accounts, 2141 transactions, 12 rules, 11 securities, 278 trades, 792 monthly prices, 6550 daily prices, 1312 intraday prices) and field fidelity.

## Phase 2 — Core Domain Algorithms (`Tally.Core.Domain`)
**Goal:** All pure business logic implemented and exhaustively unit-tested before wiring complex views.
- [ ] `CurrencyFormatter` & `SecuritiesMath` (display, axis compact, tooltip, privacy, `TxnCostCents`/`TxnProceedsCents`).
- [ ] `BankCsvParser` (auto-header, column scoring, US/EU amounts, dates, dedup) & `SecuritiesCsvParser`.
- [ ] `RulesEngine` (validation, regex/amount/date matching, priority preview, apply to triage & transactions).
- [ ] `TransactionAnalytics` & `PivotTableCalculator` (account balances, summaries, yearly category spending, yearly/monthly pivots).
- [ ] `PortfolioCheckpoints`, `PortfolioPerformance` (Modified Dietz TWR, annualized TWR, max drawdown), and `SecurityPerformance` (1D/5D intraday, 1M..5Y/YTD, completed years).
- [ ] `AllocationSolver` (equation DSL tokenizer/parser, Gaussian elimination, single-security rebalancer).
- [ ] `ChartTickCalculator` (year groups, calendar-aligned month ticks, year midpoints, security perf ticks).
- [ ] **Verify (Tests):** Comprehensive xUnit test suite covering edge cases (refunds without `Math.Abs`, transfers, `excludeFromReports`, split transactions, `10,000×` scaling, leap years, underdetermined/inconsistent equations, Yahoo spike filter).

## Phase 3 — Setup Pages & Settings (Data Import/Export First!)
**Goal:** Load real data via UI and manage configuration immediately.
- [ ] **Settings View:** Export/Import Full State (with preview modal showing all 12 collection counts), Clear actions, Open Data Directory, Display settings (`Font Size`, `Privacy Mode`, `Currency`).
- [ ] **Accounts View:** Balances table, Add/Edit (default uniqueness), Delete (in-use guard).
- [ ] **Categories View:** Drag/button reorderable table with `Excluded` badge, Add/Edit, Delete.
- [ ] **Rules View:** Drag/button reorderable table, Add/Edit modal (privacy-safe numeric inputs, regex validation, mutually exclusive action).
- [ ] **Verify:** Import `data/finance-backup-2026-12-12.json` through Settings UI, verify account balances, categories, and rules render accurately.

## Phase 4 — Banking Data Flows (Transactions, Triage, Import, Pivot)
**Goal:** Full daily banking workflow with keyboard-first desktop ergonomics.
- [ ] **Transactions View:** Filter bar (search, date pickers, type pills, category, account, transfers, clear), inline-editable `DataGrid`, bulk actions, Add Transaction modal, Create Rule context menu, Undo toast.
- [ ] **Triage View:** Resizable `GridSplitter`, keyboard-navigable `TriageGrid` + editable detail panel, 2-part auto-balancing split mode (`groupId`), `RulePreviewModal` (shared with Transactions, defaults to Select All).
- [ ] **CSV Import Wizard:** 4-step wizard with native file picker + drag-and-drop, column mapping, duplicate-aware preview, `"Go to Triage"` CTA.
- [ ] **Pivot Table View:** Yearly & Monthly tables with frozen first column, sort toggles, monospace right-aligned values.
- [ ] **Verify:** Test CSV import → Triage (single + split + Apply Rules) → Transactions inline edit → Pivot Table updates.

## Phase 5 — Reusable Charts & Dashboard
**Goal:** Nail the visual & interactive quality of charts matching Recharts.
- [ ] Build reusable `ChartCard` control with LiveCharts2 (`CartesianChart` / `PieChart`), alternating odd-year `RectangularSection` bands, dual X-axes, dashed horizontal gridlines, and **custom floating Avalonia XAML tooltip overlay**.
- [ ] **Dashboard View:** 4 KPI summary cards (Income, Expenses, Net, Count) + `Monthly Expenses by Type` stacked bar + `Spending by Category per Year` stacked bar + `Category Breakdown` donut.
- [ ] **Verify:** Visually test hover responsiveness, tooltip clamping, privacy mode toggling, UI scaling (`xs`–`xl`), and window resizing against loaded backup data.

## Phase 6 — Securities, Trades, Portfolio, Performance & Allocation
**Goal:** Full investment subsystem + Yahoo Finance integration.
- [ ] Implement `YahooFinanceClient` (daily + spike filter, 5m/5d intraday, monthly, current) and wire to `SecuritiesStore`.
- [ ] **Securities View:** Inline-editable grid, per-row price fetch spinner, `PriceCacheModal` (with manual price override), Delete.
- [ ] **Trades View:** Inline-editable grid, Trade CSV import (with preview confirmation), Add Trade modal, filters.
- [ ] **Portfolio View:** `"Fetch Current Prices"`, 4 KPI cards, `TWR Over Time` line chart, `Portfolio Value Over Time` stacked bar (positive green / negative red), `Current Holdings` table.
- [ ] **Securities Performance View:** `"Refresh Prices"`, period segmented bar (`1D`–`5Y`), multi-series line chart, `Performance by Period` frozen-column table.
- [ ] **Target Allocation View:** Equation rules editor, current vs target drift table, live single-trade rebalance calculator.
- [ ] **Verify:** Verify portfolio KPIs, charts, allocation solver, and live Yahoo Finance refresh on real holdings.

## Phase 7 — Google Drive Sync & OAuth 2.0
**Goal:** Seamless cloud sync compatible with existing Tally v1 Drive `appDataFolder`.
- [ ] Implement `GoogleOAuthService` (`TcpListener` loopback on `127.0.0.1:0`, dark HTML callback page, token exchange & 60s-buffer refresh, env var override).
- [ ] Implement `GoogleDriveClient` (Drive API v3 `appDataFolder` list/multipart POST/media PATCH/download/delete), `BackupManager` (daily `backup-YYYY-MM-DD.json` & pruning), and `SyncCoordinator` (5s debounce, empty-state guard, startup conflict check, clean shutdown flush).
- [ ] Wire `SyncIndicatorControl` + popover, `GoogleDriveSettings` section in Settings, `RemoteDataModal`, and `RestoreBackupModal`.
- [ ] **Verify:** Unit tests with mocked `HttpMessageHandler` for multipart upload, conflict detection, empty-state guard, and backup rotation; manual live test connecting to Google Drive.

## Phase 8 — Polish, Performance & Release Packaging
**Goal:** Snappy, production-ready Windows desktop build.
- [ ] Audit keyboard shortcuts (`Ctrl+N`, `Ctrl+F`, `Ctrl+Shift+P`, `F5`, Triage keys), tab order, focus rings, and empty states across all 14 views.
- [ ] Verify Privacy Mode never leaks into editable inputs or saved files.
- [ ] Test framework-dependent ReadyToRun release publish (`dotnet publish src/Tally.App -c Release -r win-x64 --self-contained false -p:PublishReadyToRun=true`), verify startup time, binary size, and zero WebView/cache footprint.
- [ ] Verify `git status` confirms `/data/` and `*.db` are completely ignored.
