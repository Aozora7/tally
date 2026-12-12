# Tally (Avalonia / .NET 10) — Agent Guide

Tally is a local-first Windows desktop personal finance & investment portfolio tracker rewritten in **C# / .NET 10 + Avalonia UI 11** from the original React/Tauri app (`D:\Code\tally`). It maintains **100% data & Google Drive sync compatibility** (`ExportedState` v3 JSON) with the original app while delivering a compact toolchain, near-instant startup, zero WebView overhead, and improved native desktop UX.

---

## Automated QA & Git Hygiene (CRITICAL)

- **Build & Test Gate:** After completing any set of code changes, you MUST run `dotnet build` and `dotnet test` in the terminal. Fix all compiler warnings, nullable warnings, Avalonia XAML/compiled-binding errors, and test failures immediately and re-run to verify.
- **Privacy & Git Safety:** `/data/` contains real personal finance backup exports for local testing and is ignored by `.gitignore`. **NEVER commit `/data/`, `*.db`, `finance-backup-*.json`, or copy personal transaction text/amounts into source files, docs, or tests.** Integration tests that optionally read `data/` must skip gracefully when absent.
- **No Visual Studio / No C++ Build Tools:** Keep the project buildable purely from PowerShell/CLI (`dotnet build`, `dotnet test`, `dotnet run`, `dotnet publish`) using the `.NET 10 SDK` and VS Code. Do **not** enable `PublishAot` (which requires MSVC C++ Build Tools on Windows).

---

## Tech Stack & Strict Coding Constraints

1. **Runtime & UI:**
   - **.NET 10** (`net10.0`, Windows desktop target), strict C# (`<Nullable>enable</Nullable>`, `<ImplicitUsings>enable</ImplicitUsings>`, `<TreatWarningsAsErrors>` recommended once scaffolded).
   - **Avalonia UI 11** (`Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`, `Avalonia.Controls.DataGrid`).
   - **MVVM:** `CommunityToolkit.Mvvm` (`[ObservableObject]`, `[ObservableProperty]`, `[RelayCommand]`). Keep code-behind minimal (pure view wiring like focus, dialogs, drag-and-drop, chart tooltip overlay positioning).
   - **Compiled Bindings:** Always enable `<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>` and declare `x:DataType` on every View and `DataTemplate`.
   - **Charts:** `LiveChartsCore.SkiaSharpView.Avalonia` (LiveCharts2) with custom XAML hover tooltip overlays so charts match or exceed the responsiveness and polish of the original Recharts views.
   - **Local Storage:** SQLite via `Microsoft.Data.Sqlite` (WAL mode, parameterized SQL — no heavy ORM required).
   - **CSV:** `CsvHelper` (or lightweight RFC-4180 parser matching the auto-detection spec).
   - **JSON:** `System.Text.Json` with camelCase naming and `JsonIgnoreCondition.WhenWritingNull` for exact `ExportedState` v3 wire compatibility.

2. **Theme & Styling:**
   - Dark mode is forced (`RequestedThemeVariant="Dark"`).
   - Match the original semantic palette (defined in `AppResources.axaml`):
     - Canvas: `#141517`, Card/Surface: `#1A1B1E` / `#25262B`, Hover: `#2C2E33`, Border: `#373A40`, Text: `#C1C2C5`, Muted: `#909296`
     - `Brand` (primary actions): `#1791E8`
     - `Accent` / `Income` (positive amounts): `#2D8E50`
     - `Warning`: `#C4841A`
     - `Danger` / `Expense` (negative amounts, destructive actions): `#B33030` (negative portfolio gain bar: `#E03131`)
   - Use **Inter** for UI text and a **monospace font** (`JetBrains Mono` / `Cascadia Mono` / `Consolas`) with right-alignment for all financial amounts, units, prices, percentages, and equations.
   - Support global UI scale (`fontSize` setting: `xs`=0.8x, `sm`=0.9x, `md`=1.0x, `lg`=1.15x, `xl`=1.3x).

3. **Data & Numeric Scale Invariants (NON-NEGOTIABLE):**
   - **IDs:** Always `Guid.NewGuid().ToString()` (lowercase hyphenated UUID v4 string). Never use sequential integers.
   - **Dates:** Always stored as strict `YYYY-MM-DD` strings (`"yyyy-MM-dd"`). Monthly keys are `YYYY-MM`. Timestamps in `ExportedState.exportedAt` and `lastSyncedAt` are ISO-8601 UTC (`"O"` / `yyyy-MM-ddTHH:mm:ss.fffZ`).
   - **Banking Money (`long`):** `transactions.amount`, `triageTransactions.amount`, and `rules.matchMinAmount`/`matchMaxAmount` are **integer cents** (`dollars × 100`). `$10.50 → 1050`.
   - **Banking Signage:** Positive = Credit/Income, Negative = Debit/Expense. **Never blindly apply `Math.Abs()` to bank amounts** when computing category or type spending—a positive amount in an expense category is a refund and must reduce expenses. See `docs/03-domain-algorithms.md` for exact per-report rules.
   - **Securities Scale (`long`):** `securityTransactions.units`, `securityTransactions.pricePerUnit`, `securityTransactions.fees`, `securityPriceCache.price`, `securityPerformancePrices.price`, and `securityPerformanceIntradayPrices.price` are ALL stored as **integers × 10,000** (4 decimal places). `$10.50 → 105000`, `4 units → 40000`.
   - **Banking / Securities Isolation:** The two subsystems never cross-reference and their numeric scales (`×100` vs `×10,000`) must never be mixed.
   - **Single Currency & No Dividends/Splits:** Single display currency symbol (setting `currency`, default `$`). Dividends and stock splits are intentionally unsupported.
   - **Privacy Mode Is View-Only:** Privacy masking (`privacyMode == "true"`) must ONLY be applied in display formatters / value converters—never written into editable ViewModel properties, input boxes, or saved data.

4. **Architecture Boundaries (In-Memory Primary + Background SQLite):**
   - In-memory domain stores (`FinanceStore`, `SecuritiesStore`, `SettingsStore`) are the instant source of truth for UI and calculations.
   - On mutation: update in-memory state on the UI thread immediately, enqueue an asynchronous write to a serialized background SQLite writer (`SqliteWriteQueue`), and trigger `SyncCoordinator.NotifyDataMutated()` (5-second debounce).
   - On application exit: flush any pending SQLite writes and pending Google Drive sync cleanly before terminating.

5. **JSON & Google Drive Sync Compatibility:**
   - Must read and write `ExportedState` **version 3** JSON with exact camelCase property names across all 12 tables.
   - Unknown/legacy properties (such as `categories[].frequency` present in older backups) must be ignored cleanly on import without errors.
   - **Sensitive Settings Exclusion:** Never export or overwrite `google_client_id`, `google_client_secret`, `google_refresh_token`, `google_access_token`, or `google_token_expires_at` during JSON export, JSON import, or Drive sync.
   - Never overwrite Google Drive with an empty local state.

---

## Documentation Index

Read the relevant specification document in `docs/` before implementing any subsystem:

| Document | Contents |
| :--- | :--- |
| [docs/01-architecture.md](docs/01-architecture.md) | Solution structure (`Tally.Core`, `Tally.App`, `Tally.Tests`), NuGet packages, SQLite schema, background persistence queue, DI & shell layout |
| [docs/02-data-schema-and-sync.md](docs/02-data-schema-and-sync.md) | Exact `ExportedState` v3 JSON spec, all 12 tables & settings keys, Google OAuth 2.0 flow (`HttpListener`), Google Drive API v3 & backup rotation, Yahoo Finance v8 API & caching |
| [docs/03-domain-algorithms.md](docs/03-domain-algorithms.md) | Pure C# specifications for CSV import, rules engine, banking analytics & pivot tables, securities math & trade import, monthly checkpoints & Modified Dietz TWR, security performance, linear allocation solver & rebalance recommender, formatters & chart ticks |
| [docs/04-ui-charts-and-ux.md](docs/04-ui-charts-and-ux.md) | Theme tokens, LiveCharts2 + custom XAML tooltip guide, complete spec of all 14 views & modals, and native desktop UX improvements over v1 |
| [docs/05-implementation-plan.md](docs/05-implementation-plan.md) | Phased build roadmap (Phases 0–8) with verification gates and test checklist |
