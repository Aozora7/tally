# Tally — Agent Guide

Tally is a local-first Windows desktop personal finance and investment portfolio tracker built with **C# / .NET 10 + Avalonia UI 12**. All data is stored locally in SQLite with optional Google Drive sync (`ExportedState` v3 JSON) and Yahoo Finance price fetching.

---

## Automated QA & Git Hygiene (CRITICAL)

- **Build & Test Gate:** After completing any set of code changes, you MUST run `dotnet build` and `dotnet test` in the terminal (use `-c Release` if a Debug instance of `Tally.exe` is currently running). Fix all compiler warnings, nullable warnings, Avalonia XAML/compiled-binding errors, and test failures immediately and re-run to verify.
- **Visual QA (Screenshot Tool):** After making non-trivial UI/layout/style changes, capture and visually inspect screenshots using the built-in `tools/Tally.Screenshotter` harness (which runs against 100% synthetic data in an isolated temp directory and cleans up on exit):
  ```powershell
  # Capture all views, expanded editors, and modals into ./screenshots (gitignored)
  dotnet run --project tools/Tally.Screenshotter -- --out screenshots

  # Fast targeted capture while iterating on specific views
  dotnet run --project tools/Tally.Screenshotter -- --out screenshots --only Transactions,Trades,Settings

  # Optional flags: --scale xs|sm|md|lg|xl  --privacy  --width 960 --height 640
  ```
- **Privacy & Git Safety:** `/data/` contains real personal finance backup exports for local testing and is ignored by `.gitignore` (along with `/screenshots/`). **NEVER commit `/data/`, `/screenshots/`, `*.db`, `finance-backup-*.json`, or copy personal transaction text/amounts into source files, docs, or tests.** Integration tests that optionally read `data/` must skip gracefully when absent.
- **No Visual Studio / No C++ Build Tools:** Keep the project buildable purely from PowerShell/CLI (`dotnet build`, `dotnet test`, `dotnet run`, `.\publish.ps1`) using the `.NET 10 SDK`. Do **not** enable `PublishAot` (which requires MSVC C++ Build Tools on Windows).

---

## Solution Structure & Tech Stack

- **Projects (`Tally.sln`):**
  - `src/Tally.Core` (`net10.0`) — Pure .NET class library (models, SQLite persistence, stores, domain algorithms, Yahoo Finance client, Google OAuth & Drive sync). Zero Avalonia dependency.
  - `src/Tally.App` (`net10.0`, `WinExe`, `AssemblyName=Tally`) — Avalonia 12 desktop executable with DI, views, ViewModels, custom chart controls, and modals.
  - `tests/Tally.Tests` (`net10.0`, xUnit) — Unit and optional local-fixture integration tests.
  - `tools/Tally.Screenshotter` (`net10.0`, `Exe`) — Automated visual QA screenshot runner that seeds synthetic sample data into a temp DB and renders all views, inline editors, and modals to PNGs.
  - `publish.ps1` — Cleans old release outputs and publishes a compressed self-contained single-file `publish\Tally.exe`.
- **Runtime & UI:**
  - **.NET 10** (`net10.0`), strict C# (`<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`).
  - **Avalonia UI 12.2** (`Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, `Avalonia.Controls.DataGrid`).
  - **MVVM:** `CommunityToolkit.Mvvm` (`[ObservableObject]`, `[ObservableProperty]`, `[RelayCommand]`). Keep code-behind minimal (pure view wiring like focus, dialogs, drag-and-drop, and chart hover overlay positioning).
  - **Compiled Bindings:** `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` is enabled; declare `x:DataType` on every View and `DataTemplate`.
  - **Charts:** `LiveChartsCore.SkiaSharpView.Avalonia` (LiveCharts2) wrapped in reusable `CartesianChartCard` and `PieChartCard` controls with custom XAML hover tooltip overlays, bar hover highlight bands, and line crosshair + value circle overlays.
  - **Local Storage:** SQLite via `Microsoft.Data.Sqlite` (WAL mode, `Foreign Keys=OFF`, parameterized SQL, 12 tables).
  - **CSV:** Built-in RFC-4180 parser in `BankCsvParser` and `SecuritiesCsvParser` with auto-delimiter detection (`,`, `\t`, `;`, `|`).
  - **JSON:** `System.Text.Json` with camelCase naming, `JsonIgnoreCondition.WhenWritingNull`, and silent skipping of unknown properties for `ExportedState` v3 wire compatibility.

---

## Theme, Visual & Behavioral Consistency

- Dark mode is forced (`RequestedThemeVariant="Dark"`).
- Theme tokens, Tabler SVG icon geometries, and control styles live in `src/Tally.App/Styles/` (`ThemeColors.axaml`, `Icons.axaml`, `ControlStyles.axaml`):
  - Canvas: `#141517`, Card/Surface: `#1A1B1E` / `#25262B`, Hover: `#2C2E33`, Border: `#373A40`, Text: `#C1C2C5`, Muted: `#909296`
  - `Brand` (primary actions, Cyclical, Cost Basis): `#1791E8`
  - `Income` / `Accent` (positive amounts, TWR, positive gain): `#2D8E50`
  - `Warning`: `#C4841A` / `#DFA638`
  - `Expense` / `Danger` (negative amounts, destructive actions): `#B33030` (negative portfolio gain bar: `#E03131`)
- **Typography & Input Classes:**
  - **Inter** (`UiFont`) for UI text; **Inter with OpenType tabular numerals (`tnum`)** (`NumFont`) for dates, financial amounts, units, prices, and percentages.
  - On `TextBlock`: use `Classes="mono"` for tabular numeric/date display.
  - On `TextBox`: use `Classes="num"` (`NumFont` + `tnum`) for dates, amounts, units, prices, fees, tickers, and ISINs so they visually match adjacent Inter inputs. Reserve `Classes="mono"` (`MonoFont` = Cascadia Code/Consolas) strictly for code/formula inputs (regex patterns and target allocation equations).
  - Global UI scale (`fontSize` setting: `xs`=0.8x, `sm`=0.9x, `md`=1.0x, `lg`=1.15x, `xl`=1.3x) applied via `LayoutTransformControl`.
- **Unified Control Sizing & Styling:**
  - All standard toolbar/form controls (`TextBox`, `ComboBox`, `NumericUpDown`, `ToggleButton`, `Button.pill`, and action buttons `primary`/`secondary`/`subtle`/`danger`/`danger-subtle`) share `MinHeight="34"`, `CornerRadius="6"`, `BorderThickness="1"`, `FontSize="13"`, and `VerticalContentAlignment="Center"` in `ControlStyles.axaml`. Avoid ad-hoc `Padding`/`FontSize` overrides on standard buttons or inputs.
  - Use the `.compact` modifier (`Classes="subtle compact"`, `Classes="secondary compact"`, `Classes="danger-subtle compact"`) for inline table row buttons (`MinHeight="26"`, `FontSize="12"`), and `Classes="pill compact"` for dense pill selectors and segmented bars.
  - Avoid combining `HorizontalAlignment="Left"` with `MaxWidth` on multi-column `Grid` forms (Avalonia collapses `*` columns to placeholder width); let multi-column editor cards stretch full width, and give standalone narrow inputs an explicit `Width` so they do not resize while typing.
- **Tables & Sorting Standards:**
  - **Card Clipping:** Always wrap `DataGrid` and custom table cards in `<Border Classes="card" Padding="0" ClipToBounds="True">` so header bars respect the 8px rounded card corners.
  - **Header-Click Sorting Only:** Standardize all `DataGrid` tables on column-header sorting (`CanUserSortColumns="True"`). Never add separate "Sort: Newest/Oldest" toggle buttons. Intentional exceptions: drag-and-drop priority tables (`CategoriesView`, `RulesView`), the fixed-timeframe `Performance by Period` matrix (`SecurityPerformanceView`), and CSV column mapping (`ImportWizardView` Step 2).
  - **Raw Sort Keys (`SortMemberPath`):** `DataGridTemplateColumn` does not infer a sort path—always set `SortMemberPath` explicitly to a raw numeric/date/boolean property (e.g., `AmountCents`, `Units`, `PricePerUnit`, `TotalCents`, `Percent`, `Year`, `Date`, `SizeBytes`), never a formatted currency/percent display string. Mark non-data columns (checkboxes, action buttons) with `CanUserSort="False"`.
  - **Default Sort Indicator:** Attach `controls:DataGridSortHelper.DefaultSortMember` and `DefaultSortDirection` on every sortable `DataGrid` so the active sort chevron is shown on load and toggles cleanly on first click.
  - **Right-Aligned Numeric Columns:** Right-align both numeric cell values and headers via `<DataGridTemplateColumn.Header><TextBlock Text="..." HorizontalAlignment="Right" /></DataGridTemplateColumn.Header>`. `DataGridSortHelper` automatically aligns the header and places the sort chevron immediately next to the label.
  - **Pinned Total Rows:** Never mix a `"Total"` summary row into a sortable `DataGrid`'s `ItemsSource`. Render it as a pinned `<Border Classes="table-total-row">` footer below the `DataGrid` inside the same card `Border` with matching `ColumnDefinitions` and `12px` horizontal cell margin.
  - **Column Widths & Trimming:** Size `YYYY-MM-DD` Date columns to at least `Width="115"`–`120` (with `Classes="mono"` tabular numerals). When pairing a badge with trimmed text inside a cell, use `<Grid ColumnDefinitions="Auto,*">` rather than a horizontal `StackPanel` so `TextTrimming="CharacterEllipsis"` actually triggers.

---

## Data & Numeric Scale Invariants (NON-NEGOTIABLE)

- **IDs:** Always `Guid.NewGuid().ToString()` (lowercase hyphenated UUID v4 string). Never use sequential integers.
- **Dates:** Always stored as strict `YYYY-MM-DD` strings (`"yyyy-MM-dd"`). Monthly keys are `YYYY-MM`. Timestamps in `ExportedState.exportedAt` and `lastSyncedAt` are ISO-8601 UTC (`yyyy-MM-ddTHH:mm:ss.fffZ`).
- **Banking Money (`long`):** `transactions.amount`, `triageTransactions.amount`, and `rules.matchMinAmount`/`matchMaxAmount` are **integer cents** (`dollars × 100`). `$10.50 → 1050`.
- **Banking Signage:** Positive = Credit/Income, Negative = Debit/Expense. **Never blindly apply `Math.Abs()` to bank amounts** when computing category or type spending—a positive amount in an expense category is a refund and must reduce expenses.
- **Securities Scale (`long`):** `securityTransactions.units`, `securityTransactions.pricePerUnit`, `securityTransactions.fees`, `securityPriceCache.price`, `securityPerformancePrices.price`, and `securityPerformanceIntradayPrices.price` are ALL stored as **integers × 10,000** (4 decimal places). `$10.50 → 105000`, `4 units → 40000`.
- **Banking / Securities Isolation:** The two subsystems never cross-reference and their numeric scales (`×100` vs `×10,000`) must never be mixed.
- **Single Currency & No Dividends/Splits:** Single display currency symbol (setting `currency`, default `$`). Dividends and stock splits are intentionally unsupported.
- **Privacy Mode Is View-Only:** Privacy masking (`privacyMode == "true"`) must ONLY be applied in display formatters—never written into editable ViewModel properties, input boxes, or saved data.

---

## Architecture Boundaries & Sync

- **In-Memory Primary + Background SQLite:**
  - In-memory domain stores (`FinanceStore`, `SecuritiesStore`, `SettingsStore`) are the instant source of truth for UI and calculations.
  - On mutation: update in-memory state immediately, enqueue an asynchronous write to the serialized single-consumer `SqliteWriteQueue`, and trigger `SyncCoordinator.NotifyDataMutated()` (5-second debounce).
  - Never block the Avalonia UI thread on async DB/sync work while `AvaloniaSynchronizationContext` is active—use `.ConfigureAwait(false)` in `Tally.Core` and offload any startup/shutdown waits via `Task.Run(...)`.
  - On application exit: flush pending Google Drive sync (short timeout) and `SqliteWriteQueue` cleanly before terminating.
- **JSON & Google Drive Sync:**
  - Reads `ExportedState` v1/v2/v3 and writes v3 JSON with exact camelCase property names across all 12 tables.
  - Google OAuth 2.0 desktop loopback flow runs over raw `TcpListener` on `127.0.0.1:0` with cancellation support; Drive sync targets `appDataFolder` (`current.json` + daily rotating `backup-YYYY-MM-DD.json` keyed by unique Drive file ID).
  - **Sensitive Settings Exclusion:** Never export or overwrite `google_client_id`, `google_client_secret`, `google_refresh_token`, `google_access_token`, or `google_token_expires_at` during JSON export, JSON import, or Drive sync.
  - Never overwrite Google Drive with an empty local state.

---

## Reference Specs (`docs/`)

Design specifications for the data schema, domain algorithms, and UI behavior are stored in `docs/`:

| Document | Contents |
| :--- | :--- |
| [docs/01-architecture.md](docs/01-architecture.md) | Solution architecture, SQLite 12-table DDL, and background write queue design |
| [docs/02-data-schema-and-sync.md](docs/02-data-schema-and-sync.md) | `ExportedState` v3 JSON spec, settings keys, Google OAuth/Drive protocol, and Yahoo Finance v8 endpoints |
| [docs/03-domain-algorithms.md](docs/03-domain-algorithms.md) | CSV import, rules engine, banking analytics & pivots, securities math, Modified Dietz TWR, security performance, and allocation solver |
| [docs/04-ui-charts-and-ux.md](docs/04-ui-charts-and-ux.md) | Theme tokens, LiveCharts2 chart specifications, and all 14 views & modals |
