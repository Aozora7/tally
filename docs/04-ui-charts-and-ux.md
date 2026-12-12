# 04 — UI Theme, Interactive Charts & Page/UX Specifications

---

## 1. Visual Theme & Typography

Forced Dark Mode (`RequestedThemeVariant="Dark"`), matching Tally v1's refined dark aesthetic:

### Color Tokens (`Styles/ThemeColors.axaml`)
- **Surfaces & Text:**
  - Window / Canvas background: `#141517`
  - Card / Grid background: `#1A1B1E`
  - Elevated Surface / Card Header / Input / Modal: `#25262B`
  - Row Hover / Subtle Pill: `#2C2E33`
  - Border / Divider: `#373A40`
  - Primary Text: `#C1C2C5`
  - Secondary Text: `#A6A7AB`
  - Muted / Label Text: `#909296`
- **Semantic Accents:**
  - `Brand` (Primary action, active nav, Cyclical, Cost Basis): `#1791E8` (hover `#1A9FFF`, pressed `#137CC9`)
  - `Income` / `Accent` (Positive money, Irregular, TWR line, Positive Gain): `#2D8E50` (selection tint `rgba(45, 142, 80, 0.18)`)
  - `Expense` / `Danger` (Negative money, Fixed, Destructive actions): `#B33030` (hover `#C43A3A`; Portfolio negative gain bar `#E03131`)
  - `Warning` (Cautions, allocation drift `>= 0.5%`): `#C4841A` / `#DFA638`
- **Multi-Series Chart Palettes:**
  - **Dashboard Categories (10):** `#7950F2` (violet), `#4C6EF5` (indigo), `#15AABF` (cyan), `#12B886` (teal), `#82C91E` (lime), `#FD7E14` (orange), `#BE4BDB` (grape), `#E64980` (pink), `#228BE6` (blue), `#FAB005` (yellow).
  - **Security Performance (10):** `#1791E8`, `#2D8E50`, `#DFA638`, `#D45050`, `#9775FA`, `#22B8CF`, `#F06595`, `#74B816`, `#FD7E14`, `#5C7CFA`.
  - **Alternating Year Band Shading:** `#14808080` (`rgba(128, 128, 128, 0.08)`).

### Typography & Scaling
- **UI Font:** Inter (`Avalonia.Fonts.Inter`), headings `SemiBold` (600).
- **Monospace Font (ALL numbers, currency, units, prices, percentages, equations):** `JetBrains Mono, Cascadia Mono, Consolas, monospace` with right alignment in tables.
- **Global UI Scale (`fontSize` setting):** Apply `LayoutTransformControl` or dynamic font-size resource scaling (`xs`=0.8, `sm`=0.9, `md`=1.0, `lg`=1.15, `xl`=1.3).

---

## 2. Charting Guide — Matching Tally's Recharts Look & Responsiveness (LiveCharts2)

Charts are a **top priority**. Use `LiveChartsCore.SkiaSharpView.Avalonia` (`CartesianChart` and `PieChart`) with the following design pattern so charts look sleek and respond smoothly at 60 FPS:

### 2.1 Reusable `ChartCard` + Custom XAML Hover Tooltip Overlay
LiveCharts2's default Skia tooltip is plain text; to match Tally v1's polished Recharts tooltips (dark card with `#373A40` border, drop shadow, date header, colored circles, left-aligned series names, right-aligned monospace values, and gray-dot `Total` row):
1. Set `TooltipPosition="Hidden"` on `CartesianChart` / `PieChart`.
2. Wrap the chart in a `Grid` with a floating `Border` overlay (`IsHitTestVisible="False"`, `ZIndex="10"`).
3. On pointer move over the chart, call `chart.GetPointsAt(pointerPoint, FindingStrategy.CompareOnlyX)` (for stacked bars / multi-line charts) or `FindingStrategy.ExactMatch` (for donut slices).
4. Populate the overlay's `ChartTooltipViewModel` (`Header`, `Rows: [{ ColorBrush, Label, FormattedValue, ValueBrush }]`, optional `TotalRow`) and position the `Border` via `TranslateTransform`, clamping inside chart bounds so it never clips off the right/bottom edge.
5. For `CartesianChart`, also show a subtle vertical hover crosshair (`CrosshairPaint` or vertical `RectangularSection` snapped to the hovered X index) for crisp Recharts-style tracking.

### 2.2 Reproducing Every Tally Chart Detail in LiveCharts2
1. **Alternating Shaded Year Bands:** Add `RectangularSection` items to `Sections` for each odd `YearGroup`: `Xi = group.StartIndex - 0.5`, `Xj = group.EndIndex + 0.5`, `Fill = new SolidColorPaint(new SKColor(128, 128, 128, 20))`.
2. **Dual X-Axes (Months bottom + Years top):**
   - Primary bottom `Axis`: `Labels` from month abbreviations (`Jan`..`Dec` on `monthTicks`, `""` elsewhere), `LabelsRotation = -45`, `MinStep = 1`, `ForceStepToMin = true`, `TextSize = 12`, muted `#909296`.
   - Secondary top `Axis`: `Position = AxisPosition.End`, `Labels` with `YYYY` at each year's midpoint index (`""` elsewhere), `TextSize = 12`, bold/semi-bold, no separators/ticks.
3. **Horizontal Dashed Gridlines:** Set `YAxes[0].SeparatorsPaint = new SolidColorPaint(new SKColor(193, 194, 197, 35)) { PathEffect = new DashEffect([3, 3]) }`; set `XAxes[0].SeparatorsPaint = null`.
4. **Stacked Bars with Per-Bar Conditional Colors (`PortfolioValueChart`):**
   - Use `StackedColumnSeries<double>` for `Cost Basis` (`#1791E8`) and `StackedColumnSeries<double>` for `Gain/Loss` using `PointMeasured` / `OnPointMeasured` (or split into positive-gain `#2D8E50` and negative-loss `#E03131` stacked series) so positive gains stack green above cost basis and losses render red cleanly.
5. **Smooth Monotone Lines (`TWRChart`, `SecurityPerformance`):**
   - `LineSeries<ObservablePoint>` with `GeometrySize = 0` (no dots), `Stroke = new SolidColorPaint(color, 2)`, `Fill = null`, `LineSmoothness = 0.4`.
6. **Padded Donut (`CategoryBreakdownChart`):**
   - `PieChart` with `PieSeries<double>` per category, `InnerRadius = 55` (proportional to height), `Pushout = 0`, subtle dark stroke (`#1A1B1E`, `StrokeThickness = 2`) to create crisp slice spacing (`paddingAngle`), plus an Avalonia XAML legend below/beside the donut (cleaner wrapping than Skia legend).
7. **Smooth Animations:** Keep `AnimationsSpeed = TimeSpan.FromMilliseconds(250)` with `EasingFunctions.QuadraticOut`.

---

## 3. Desktop Shell & Navigation

- **Fixed Left Sidebar (`220px`):**
  - App title header (`Tally`) + **1-click Privacy Mode toggle** (`Eye` / `EyeOff` icon + `Ctrl+Shift+P` shortcut) right in the sidebar header/footer so you never have to dig into Settings.
  - Grouped navigation links (14 views):
    - **VIEWS:** Dashboard, Pivot Table
    - **DATA:** Transactions, Triage (with live badge showing remaining count!), Import
    - **PORTFOLIO:** Portfolio, Performance, Securities, Trades, Allocation
    - **SETUP:** Accounts, Categories, Rules
    - **APP:** Settings
  - **Bottom pinned footer:** `SyncIndicatorControl` (cloud icon + status text; click opens `Flyout` with last synced timestamp, error details, and `"Sync Now"` button).
- **Main Content Area:** Clean `ContentControl` (no mobile burger header!).
- **Top-Right Notifications:** Avalonia `WindowNotificationManager` (toasts for sync, price fetches, imports, undo actions).
- **Global Error Handling:** Catch unhandled exceptions in `App.axaml.cs` / `Dispatcher.UIThread.UnhandledException` and show a friendly recovery dialog instead of silently crashing.

---

## 4. Page-by-Page Feature Parity & Native Desktop UX Improvements

### 4.1 Dashboard
- **KPI Row (4 cards — completing v1's half-empty row):**
  - `Total Income` (`Income`), `Total Expenses` (`Expense`), `Net Cashflow` (`Income`/`Expense`), `Transactions` (count) — with optional quick date-range filter (`All Time`, `This Year`, `Last 12M`, `Custom`).
- **Charts:**
  1. `Monthly Expenses by Type` (stacked bar: Fixed `#B33030`, Cyclical `#1791E8`, Irregular `#2D8E50`, dual X-axis, shaded year bands, custom tooltip w/ Total).
  2. `Spending by Category per Year` (2/3 width, stacked bar for top 8 categories, custom tooltip w/ Total).
  3. `Category Breakdown` (1/3 width, donut of top 8 categories, legend, tooltip with `% + amount`, percentage hidden in privacy mode).

### 4.2 Pivot Table
- **Yearly Table** & **Monthly Table** using `DataGrid` with `FrozenColumnCount="1"` (sticky Year/Month column), clickable sort toggle, right-aligned monospace numbers (`noCents: true`), semantic income/expense coloring.
- Yearly columns: `Year`, `Income`, `Fixed`, `Cyclical`, `Irregular`, `Total`, `Expenses/m`, `SR` (`0.0%`).
- Monthly columns: `Month`, `Income`, `Fixed`, `Cyclical`, `Irregular`, `Total`.

### 4.3 Transactions
- **Toolbar:** `"Add Transaction"` (`Ctrl+N`), `"Apply Rules"` (opens `RulePreviewModal`), bulk selection toolbar when >= 2 rows selected (Bulk Categorize / Bulk Delete).
- **Filter Bar:** Search box (`Ctrl+F`, searches date, amount, description, account, category, transfer), native `CalendarDatePicker` Date From / Date To, CategoryType toggle pills (`Income`, `Fixed`, `Cyclical`, `Irregular`), Category dropdown, **Account dropdown**, **Transfers toggle**, and `"Clear Filters"` button.
- **DataGrid:** Default sort `Date desc`, inline editing (`Date`, `Amount`, `Description`, `Account`, `Category`, `Transfer To`), mutual exclusivity enforced on edit, subtle visual indicator when `groupId != null`, delete action with Undo toast (or confirmation), right-click context menu including **"Create Rule from Transaction"**.
- **Add Transaction Modal:** Native date picker (default today), decimal amount input, description, account (default `isDefault`), mutually exclusive category/transfer.

### 4.4 Triage (Keyboard-First Native Upgrade!)
- **Header:** `"Triage (N remaining)"`, `"Apply Rules"` button, search/filter box.
- **Resizable Split Layout (`GridSplitter`):** Detail editor on top/right + `TriageGrid` on bottom/left (consistent `YYYY-MM-DD` date format, right-aligned monospace amount).
- **Detail Panel:**
  - Editable `Date` and `Description` (improvement over v1 read-only header!) + formatted amount.
  - Fast selection for `Account`, `Category`, and `Transfer To`: pill buttons (or searchable `ComboBox` when >12 categories).
  - **Split Mode:** Clicking `"Split Transaction"` immediately initializes **2 parts** (instead of 0) with live remaining-balance display and 2-way auto-balance using raw `long` cents (never privacy-masked strings!). Assigns shared `groupId = Guid.NewGuid()`.
  - **Keyboard shortcuts:** `Up`/`Down` navigate rows, `Enter` saves & advances, `Delete` discards (with Undo toast), `Ctrl+R` opens Apply Rules.

### 4.5 CSV Import Wizard
- 4-step wizard (`Upload` → `Map Columns` → `Preview` → `Complete`) with **native file picker AND drag-and-drop** onto the drop zone (`.csv`, `.tsv`).
- Step 2: Column mapping table (`CSV Column`, `Map To: Date | Amount | Description | Ignore`, `Sample Values`).
- Step 3: Summary counts including **detected duplicates** before importing, plus valid/invalid row tables.
- Step 4: Success summary + `"Go to Triage"` CTA button + `"Import Another File"`.

### 4.6 Portfolio
- **Header:** `"Portfolio"` + `"Fetch Current Prices"` button (always available—no `isTauri()` gate! Progress indicator + toast).
- **KPI Row (4 cards):** `Net Invested`, `Total Gain / Loss` (with `%` subvalue), `Ann. Return (TWR)`, `Max Drawdown`.
- **Chart 1:** `TWR Over Time` (monotone `#2D8E50` line, dual X-axis, shaded year bands, `%` Y-axis, custom tooltip).
- **Chart 2:** `Portfolio Value Over Time` (stacked `Cost Basis` `#1791E8` + `Gain/Loss` `#2D8E50`/`#E03131`, dual X-axis, shaded year bands, custom tooltip showing Cost Basis / Gain-Loss / Total).
- **Current Holdings Table:** `Security`, `% of Total`, `Units` (masked in privacy mode), `Price`, `Value` + bold `Total` footer row.

### 4.7 Securities Performance
- **Header:** `"Securities Performance"` + `"Refresh Prices"` button (fetches daily + 5m/5d intraday, toast summary).
- **Period Selector:** `1D`, `5D`, `1M`, `3M`, `6M`, `YTD`, `1Y` (default), `3Y`, `5Y`.
- **Chart:** Multi-series monotone line chart (sorted alphabetically by ticker, 10-color palette, `3Y`/`5Y` year bands, dynamic period tick labels, legend, custom tooltip with date/UTC time + colored `+X.XX%` per ticker).
- **Performance by Period Table:** Frozen left `Period` column (`1D`..`5Y`, `YTD`, completed calendar years) + one right-aligned monospace column per security with colored header dot.

### 4.8 Securities
- **Header:** `"Securities"` + `"Add Security"` button.
- **DataGrid:** Inline-editable `Ticker`, `ISIN`, `Label`; row actions: **Fetch Monthly Prices** (per-row spinner), **View/Edit Price Cache** (`PriceCacheModal` — allow manual add/override of a missing monthly price in addition to viewing!), **Delete** (confirmation if trades exist).

### 4.9 Trades
- **Header:** `"Trades"` + `"Import"` (native file picker `.csv/.tsv/.txt` with quick preview confirmation before inserting) + `"Add Trade"`.
- **Filter bar:** Search/filter by security or Buy/Sell type.
- **DataGrid:** Default sort `Date desc`, inline-editable `Date`, `Type` (`Buy`/`Sell`), `Security`, `Units` (masked in privacy mode), `Price`, `Fees`, read-only computed `Total` (masked in privacy mode), Delete action (with confirmation/undo).

### 4.10 Target Allocation
- **Rules Editor:** Dynamic monospace equation inputs (`Example: Total * 0.60 = AAPL`) + `"Add Rule"` + delete button (debounced save to `settings["allocationRules"]`), live solver error banner.
- **Allocation Table:** `Ticker`, `Current Value`, `Current %`, `Target %`, `Deviation` (`Warning` if `|dev| >= 0.5%`), `Target Value`, `Deviation Value` (`Income`/`Expense` if `>= $1`) + `Total` footer row.
- **Rebalance Calculator:** Numeric input `"Transaction Amount"` (+ deposit / - withdrawal), live recommendation card (`Buy`/`Sell {amount} of {ticker}`), and resulting allocation preview table.

### 4.11 Accounts
- Table: `Name`, computed `Balance` (right monospace, colored), `Default` badge, Edit & Delete actions.
- Add/Edit modal (`Name`, `Set as default account`).
- Delete modal blocks deletion with clear message if referenced by any transaction (`accountId` or `transferAccountId`).

### 4.12 Categories
- Reorderable table (up/down move buttons AND drag-handle grip icon so text remains selectable and reordering works effortlessly with keyboard or mouse).
- Columns: Drag handle, `Name`, `Type`, **`Reports` badge** (`Excluded` badge shown when `excludeFromReports == true` — fixing v1 omission!), Edit & Delete actions (warn if referenced by transactions/rules).

### 4.13 Rules
- Reorderable table (drag handle + up/down buttons for `sortOrder` priority).
- Columns: Priority `#`, `Name`, `Conditions` summary, `Action` colored badge (`Delete`, `Category: X`, `Transfer: Y`), Edit & Delete (with confirmation/undo).
- Add/Edit modal: Name, Regex pattern (with live regex validity indicator), numeric Min/Max Amount (**never corrupted by Privacy Mode!**), Min/Max Date pickers, mutually exclusive Action selector.

### 4.14 Settings
- **Data Management:** Export Full State (`finance-backup-YYYY-MM-DD.json`), Import Full State (preview modal showing counts for ALL collections including securities & trades, `"Import & Replace"`), Clear Transactions, Clear Triage, Clear All Data (each with confirmation modal).
- **Storage:** Display resolved data directory path + `"Open Data Directory"` button.
- **Google Drive Sync:** Client ID & Secret inputs (hidden/read-only if set via env vars) + `"Save Credentials"`, `"Connect Google Drive"` / `"Connected"` badge + `"Sync Now"` + `"Disconnect"`, `"Rotating Backup Count"` (1–30, default 7), `"View Backups"` (`RestoreBackupModal`).
- **Display Settings:** `Font Size` (`XS`..`XL`), `Privacy Mode` toggle, `Currency` symbol input (debounced save — no toast on every keystroke!).

### 4.15 Shared Modals
- **`RulePreviewModal`:** Rule checklist (**default all rules selected** — fixing v1 extra click!), summary badges (`N updates`, `M deletions`), diff preview table (`Date`, `Description`, `Amount`, `Field`, `Old Value`, `New Value`), required `Account` selector when `source == Triage`, `"Apply N Changes"`.
- **`RemoteDataModal`:** Startup conflict dialog (`Keep Local` vs `Use Remote`).
- **`RestoreBackupModal`:** Drive backup list (`Date`, `Size`, `Modified`) + `"Restore Selected Backup"`.
- **`PriceCacheModal`:** Monthly price cache table (`Month desc`, `Price`, `Final` badge) + optional manual price override/add.
