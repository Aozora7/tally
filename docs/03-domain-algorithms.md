# 03 — Domain Logic & Algorithms Specification

All algorithms below live in `Tally.Core.Domain` as pure, deterministic classes with comprehensive xUnit tests in `Tally.Tests`.

---

## 1. Bank CSV Import & Deduplication (`BankCsvParser`)

### 1.1 Parsing & Header Detection
- Parse CSV/TSV with auto-detected delimiter (`,`, `\t`, `;`, `|`), skipping empty lines, reading raw rows (`string[][]`).
- **Header row detection:** Inspect first `min(rows.Count, 10)` rows; pick the earliest row with the maximum count of non-empty trimmed cells.
- **Data rows:** Rows after header with `row.Length >= headers.Length - 1` and at least one non-empty trimmed cell.

### 1.2 Column Auto-Detection Heuristics
For each column, take up to 10 non-empty sample values:
- `scoreDateColumn` = fraction matching any of:
  - `^\d{4}-\d{2}-\d{2}$` (`YYYY-MM-DD`)
  - `^\d{2}\.\d{2}\.\d{4}$` (`DD.MM.YYYY`)
  - `^\d{1,2}/\d{1,2}/\d{4}$` (`M/D/YYYY`)
  - `^\d{4}/\d{1,2}/\d{1,2}$` (`YYYY/M/D`)
- `scoreAmountColumn` = fraction matching:
  - `^[€$£¥]?\s*-?\d{1,3}(?:[.,]\d{3})*(?:[.,]\d{2})?[€$£¥]?\s*$`
- Classification:
  - `dateScore > 0.7 && dateScore >= amountScore` → `Date`
  - else if `amountScore > 0.7` → `Amount`
  - else → `Description`

### 1.3 Field Mapping & Parsing
- Pick first column mapped to `Date` and first column mapped to `Amount`.
- Join all non-empty trimmed values from columns mapped to `Description` with `" | "`.
  - **Fix from v1:** Columns mapped to `null` (`(ignore)`) MUST actually be ignored (v1 accidentally appended ignored columns into description!).
- **Date parsing** (all normalize to `YYYY-MM-DD`, validating real calendar dates):
  1. `DD.MM.YYYY`
  2. `M/D/YYYY` (US order)
  3. `YYYY-MM-DD`
  4. `YYYY/M/D` *(fix from v1 where detector matched it but parser didn't)*
- **Amount parsing → integer cents (`long`):**
  1. Strip whitespace and currency symbols (`€$£¥`).
  2. Support both US (`1,234.56`) and EU (`1.234,56`) formats:
     - If both `.` and `,` appear: whichever is rightmost is the decimal separator; strip the other.
     - If only one separator appears and there are exactly 1–2 digits after its last occurrence: treat it as decimal separator; if there are exactly 3 digits after it and multiple separators or thousands pattern (e.g., `1,234`): treat as thousands separator *(fix from v1 where `"1,234"` became `123` cents!)*.
  3. Parse as `decimal` (InvariantCulture) and `Math.Round(val * 100m, MidpointRounding.AwayFromZero)` → `long`.

### 1.4 Deduplication
- Dedup key: `$"{date}|{amount}|{description.Trim().ToLowerInvariant()}"`
- Compare against `[...triageTransactions, ...transactions]` AND deduplicate intra-file duplicates (keeping first occurrence).
- Show duplicate count and highlight duplicates directly in the Preview step (improvement over v1).

---

## 2. Rules Engine (`RulesEngine`)

### 2.1 Validation (`ValidateRule`)
Returns first error or `null`:
1. `Name` is required (non-whitespace).
2. At least one condition is set (`MatchPattern`, `MatchMinAmount`, `MatchMaxAmount`, `MatchMinDate`, `MatchMaxDate`).
3. If `MatchPattern` is set, must compile as valid `Regex(..., RegexOptions.IgnoreCase)`.
4. If both min/max amount set: `Min <= Max`.
5. If both min/max date set: `string.CompareOrdinal(Min, Max) <= 0`.
6. Exactly one action is set among `ActionCategoryId`, `ActionTransferAccountId`, `ActionDelete == true`.

### 2.2 Matching (`MatchesRule`)
- Returns `false` if no conditions are specified.
- All specified conditions are ANDed:
  - `MatchPattern`: case-insensitive regex match on `description` (invalid regex returns `false`, never throws).
  - `MatchMinAmount` / `MatchMaxAmount`: **inclusive** `>=` / `<=` on integer cents.
  - `MatchMinDate` / `MatchMaxDate`: **inclusive** ordinal string compare `>=` / `<=` on `YYYY-MM-DD`.

### 2.3 Priority & Preview (`PreviewRules`)
- Rules are evaluated in ascending `SortOrder`; **first match wins** per transaction ID.
- For a matched rule:
  - `ActionDelete == true` → change `{ Field = Delete }`.
  - `ActionCategoryId`: if `existingCategoryId != actionCategoryId` emit `{ Field = CategoryId }`; if `existingTransferAccountId != null` emit `{ Field = ClearTransfer }`.
  - `ActionTransferAccountId`: if `existingTransferAccountId != actionTransferAccountId` emit `{ Field = TransferAccountId }`; if `existingCategoryId != null` emit `{ Field = ClearCategory }`.
- **Important nuance:** Mark transaction as matched as soon as a rule matches it (or suppress no-op changes without letting a lower-priority rule override an intentional higher-priority match—preserve v1's no-op suppression in preview UI, and mark matched when `changes.Count > 0` or document clearly; in v1 only non-empty change sets added to `matchedIds`).
- **Applying to Triage:**
  - `Delete`: remove triage item.
  - Category/Transfer: create `Transaction` with new UUID + selected `accountId` + category/transfer; skip insert if duplicate of existing or newly created transactions; always remove triage item.
- **Applying to Existing Transactions:**
  - `Delete`: remove transaction.
  - Category/Transfer: update in place (clearing the opposite field).

---

## 3. Banking Analytics & Pivot Tables (`TransactionAnalytics`, `PivotTableCalculator`)

### 3.1 `ComputeAccountBalances(transactions, accounts)`
- Unfiltered across ALL `transactions`:
  - `balance[t.AccountId] += t.Amount`
  - If `t.TransferAccountId != null`: `balance[t.TransferAccountId] -= t.Amount`
- Returns balances in `accounts` list order.

### 3.2 `ComputeTransactionSummary(transactions, categories, startDate?, endDate?)`
- Filter out categories with `ExcludeFromReports == true`; apply inclusive date bounds if provided.
- Skip transfers (`t.TransferAccountId != null`) from monetary sums.
- If `category?.Type == CategoryType.Income`: `totalIncome += t.Amount`.
- Else (Fixed, Cyclical, Irregular, uncategorized): `totalExpenses += t.Amount` (signed; refunds reduce negative expense sum).
- `net = totalIncome + totalExpenses`.

### 3.3 `ComputeYearlyCategorySpending(transactions, categories, startDate?, endDate?)`
- Exclude transfers, uncategorized, `ExcludeFromReports == true`, and `CategoryType.Income`.
- Accumulate per `(categoryId, year)`: `spending += -t.Amount` (negation, NO `Math.Abs` — expenses become positive spending, refunds subtract from spending).
- Sort each category's years ascending; sort categories descending by total spending.
- Dashboard takes **top 8** categories (`Take(8)`), divides by `100m` for display dollars, computes donut percentages against the top-8 sum.

### 3.4 `ComputeYearlyPivotTable` & `ComputeMonthlyPivotTable`
- Exclude transfers and `ExcludeFromReports == true` categories.
- Fixed type order: `[Income, Fixed, Cyclical, Irregular]`.
- Group by `year` (`YYYY`) or `month` (`YYYY-MM`), sorted ascending:
  - Per `CategoryType` column (`typeTotals`): **signed sum** `+= t.Amount` (refunds in an expense category reduce the negative expense total).
  - Track distinct active `YYYY-MM` months per year (`monthsInYear`).
  - `totalIncome`: sum of `t.Amount` where `t.Amount >= 0` (or `type == Income` — note v1 uses `t.Amount >= 0` for yearly `totalIncome` and `t.Amount < 0` with `Math.Abs` for `totalExpenses`, which includes uncategorized transactions; preserve this behavior or verify against sample backup in tests).
  - `monthlyAvgExpenses = monthsInYear > 0 ? totalExpenses / (double)monthsInYear : 0` (displayed rounded to nearest whole unit without cents).
  - `savingsRate = totalIncome > 0 ? ((totalIncome - totalExpenses) / (double)totalIncome) * 100.0 : 0.0`.
- Dashboard "Monthly Expenses by Type" chart plots `Math.Abs(typeTotal) / 100m` (clamped `>= 0` if a month had net refunds) for `Fixed`, `Cyclical`, `Irregular`.

---

## 4. Securities Scaling, Math & Trade CSV Import (`SecuritiesMath`, `SecuritiesCsvParser`)

### 4.1 Scaling Constants
- `UnitsMultiplier = 10_000L` (4 decimal places)
- `PriceMultiplier = 10_000L` (4 decimal places; applies to `pricePerUnit`, `fees`, and all cached prices)
- `UnitsToDisplay(long units)`: `(units / 10000m).ToString("0.####", CultureInfo.InvariantCulture)`
- `PriceToDisplay(long price, string symbol)`: `$"{sign}{symbol}{whole}.{frac:D4}"` (4 decimals)
- **Transaction Cost / Proceeds in Cents:**
  - Exact formula using `decimal` to avoid `long` overflow and preserve fee precision:
    ```csharp
    // units is ×10^4, pricePerUnit is ×10^4, fees is ×10^4
    // tradeValueDollars = (units / 10_000m) * (pricePerUnit / 10_000m)
    // feesDollars       = fees / 10_000m
    long TxnCostCents(SecurityTransaction t) =>
        (long)Math.Round(((t.Units / 10_000m) * (t.PricePerUnit / 10_000m) + (t.Fees / 10_000m)) * 100m, MidpointRounding.AwayFromZero);

    long TxnProceedsCents(SecurityTransaction t) =>
        (long)Math.Round(((t.Units / 10_000m) * (t.PricePerUnit / 10_000m) - (t.Fees / 10_000m)) * 100m, MidpointRounding.AwayFromZero);
    ```
  - *(Note: Tally v1 had a bug dividing `fees` by `1_000_000` instead of `100` in `txnCostCents`/`txnProceedsCents` while `Trades.tsx` displayed fees correctly. Use the dimensionally correct formula above so portfolio cost basis and Trades total agree.)*

### 4.2 Trade CSV Import (`SecuritiesCsvParser`)
- Expected headers (case-sensitive match, fallback case-insensitive): `Date`, `Type`, `Stock`, `Units`, `Price`, `Fees` (optional, default `0`).
- Auto-detect delimiter (`.csv`, `.tsv`, `.txt`).
- `Type`: `"buy"` → `Buy`, `"sell"` → `Sell` (case-insensitive).
- `Date`: `YYYY-MM-DD` or `DD.MM.YYYY` → `YYYY-MM-DD`.
- Auto-create missing `Security { Id = new UUID, Ticker = stock.Trim() }` when ticker is not yet in `SecuritiesStore`.
- Show a preview/confirmation summary before committing (improvement over v1).

---

## 5. Monthly Portfolio Checkpoints & TWR (`PortfolioCheckpoints`, `PortfolioPerformance`)

### 5.1 Monthly Checkpoints
1. If no `securityTransactions` → empty list.
2. Sort trades ascending by `date`.
3. `firstYearMonth = sortedTxns[0].Date[..7]`.
4. `currentYearMonth = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM")`.
5. `includeCurrentMonth = priceCache.Any(c => c.YearMonth == currentYearMonth)`.
6. `lastIncludedMonth = includeCurrentMonth ? currentYearMonth : PreviousMonth(currentYearMonth)`.
7. Generate contiguous `YYYY-MM` list from `firstYearMonth` through `lastIncludedMonth`.
8. For each `yearMonth`:
   - `monthEnd` = last calendar day of `yearMonth` (`YYYY-MM-DD`).
   - Accumulate all trades with `txn.Date <= monthEnd`:
     - `unitsBySecurity[secId] += Buy ? +txn.Units : -txn.Units`
     - `costBasis += Buy ? +TxnCostCents(txn) : -TxnProceedsCents(txn)` (cumulative net cash invested in cents)
   - For each security with `units > 0` present in `securities`:
     - **Price resolution:**
       1. Exact match `priceCache["{securityId}_{yearMonth}"]`
       2. Else most recent trade `pricePerUnit` for that `securityId` in a month `<= yearMonth`
       3. Else `0`
     - `valueCents = (long)Math.Round((units / 10_000m) * (price / 10_000m) * 100m, MidpointRounding.AwayFromZero)`
   - Emit checkpoint only if `holdings.Count > 0`.

### 5.2 TWR, Annualized Return & Max Drawdown
1. `totalInvestedCents` = sum across all trades (`+TxnCostCents` for Buy, `-TxnProceedsCents` for Sell).
2. `totalGainLossCents = lastCheckpoint.TotalValue - totalInvestedCents`.
3. `totalGainLossPct = totalInvestedCents != 0 ? (double)totalGainLossCents / totalInvestedCents : null`.
4. **Modified Dietz monthly TWR chaining:**
   - Start `twrOverTime = [(checkpoints[0].YearMonth, 0.0)]`, `cumulative = 1.0`.
   - For `i = 1 .. checkpoints.Count - 1`:
     - `cf` = sum of `Buy ? +TxnCostCents : -TxnProceedsCents` for trades in `checkpoints[i].YearMonth`.
     - `denom = checkpoints[i - 1].TotalValue + 0.5 * cf`.
     - If `denom > 0` (or `!= 0`): `monthReturn = (checkpoints[i].TotalValue - checkpoints[i - 1].TotalValue - cf) / denom`; `cumulative *= (1.0 + monthReturn)`.
     - Append `(checkpoints[i].YearMonth, cumulative - 1.0)`.
5. **Annualized TWR:** `numMonths = checkpoints.Count - 1`; if `numMonths >= 1`: `Math.Pow(cumulative, 12.0 / numMonths) - 1.0` (else `null`).
6. **Max Drawdown (on TWR index `1 + twr`):**
   - Track running `peak = max(peak, 1 + pt.Twr)`; `dd = (1 + pt.Twr - peak) / peak`; `maxDrawdown = min(maxDrawdown, dd)` (non-positive fraction, e.g., `-0.25` for -25%).

---

## 6. Individual Security Performance (`SecurityPerformance`)

- **Periods:** Chart selector `["1D", "5D", "1M", "3M", "6M", "YTD", "1Y", "3Y", "5Y"]` (default `"1Y"`). Table rows: `1D, 5D, 1M, 3M, 6M, 1Y, 3Y, 5Y, YTD` + descending completed calendar years (`currentYear - 1` down to `portfolioInceptionYear`).
- **Active securities:** Those with net `units > 0`, sorted alphabetically by `Ticker`.
- **Boundary dates** (from `today`): `5D` (`-5d`), `1M` (`-1mo`), `3M` (`-3mo`), `6M` (`-6mo`), `YTD` (`YYYY-01-01`), `1Y` (`-1y`), `3Y` (`-3y`), `5Y` (`-5y`).
- **Required history start:** `min(firstPortfolioYear-01-01, today - 5y) - 10 days`.
- **Daily normalized series (`NormalizedFromBoundary`):**
  1. If `inceptionDate != null && inceptionDate > boundary` → empty.
  2. Filter prices `date <= endDate && price > 0`, sort ascending.
  3. `baseline` = last price with `date <= boundary`; `following` = prices with `date > boundary`. If either missing → empty.
  4. Emit `(boundary, 0.0)` followed by `(p.Date, (double)p.Price / baseline.Price - 1.0)`.
- **Intraday series (`1D` or `5D` when intraday points exist):**
  1. Filter intraday points `price > 0`, sort by `timestamp`. Group by distinct UTC `YYYY-MM-DD`; take last 1 date (`1D`) or last 5 dates (`5D`).
  2. `baseline` = latest daily price with `date < selectedDates[0] && price > 0` (fallback: `selected[0].Price`).
  3. Emit `(isoUtc(selected[0].Timestamp - 1), 0.0)` + `(isoUtc(p.Timestamp), (double)p.Price / baseline - 1.0)`.
- **Fallback `1D` without intraday:** Last two daily closes `<= today`.
- **Calendar year return:** `NormalizedFromBoundary(prices, "{year}-01-01", "{year}-12-31", inceptionDate)` → last value (or `null` if `< 2` points).

---

## 7. Target Allocation Solver & Rebalancer (`AllocationSolver`)

### 7.1 Equation DSL & Gaussian Elimination
- **Supported tokens:** `(`, `)`, `+`, `*`, `=`, `NUMBER` (`[0-9.]+`), `IDENT` (`[A-Za-z_][A-Za-z0-9_.]*`; also consider allowing `-` inside tickers only if needed, though keep standard grammar clean: `expr = term ('+' term)*`, `term = atom ('*' atom)*`, `atom = NUMBER | IDENT | '(' expr ')'`).
- Multiplication requires at least one operand to be a pure constant scalar.
- Split each non-blank line on `=`; convert `lhs = rhs` into linear form `lhs - rhs = 0`.
- Validate every identifier is `"Total"` or exists in `knownTickers`.
- Substitute `"Total"` with `sum(tickersReferencedInEquations)` in every equation.
- Append normalization equation `sum(tickersReferencedInEquations) = 1`.
- Solve `m × (n + 1)` augmented system via **Gaussian elimination with partial pivoting** (zero pivot tolerance `1e-12`, inconsistency tolerance `1e-10`).
- Reject underdetermined (`m < n` or `rank < n`), inconsistent, negative weights (`< -1e-10`), or sum drift (`|sum - 1| > 1e-6`).

### 7.2 Single-Security Rebalance Recommender
- Inputs: current holdings `{ ticker, valueCents }`, solved `targetAllocations`, `depositCents` (`> 0` Buy, `< 0` Sell).
- `newTotal = sum(holdings) + depositCents` (must be `> 0`).
- Evaluate applying 100% of `depositCents` to each candidate ticker in `targetAllocations` (for withdrawals, skip candidates where `holding.value + depositCents < 0` so we never recommend selling more than held!).
- Pick candidate minimizing Sum of Squared Deviations: `sum((newPct_i - targetPct_i)^2)`.
- Return `{ Ticker, Action (Buy/Sell), AmountCents, ResultingDeviations, TotalDeviation }`.

---

## 8. Formatters & Chart Tick Rules (`CurrencyFormatter`, `ChartTickCalculator`)

- **`FormatCents(long cents, string symbol, bool noCents, bool privacyMode)`:**
  - If `privacyMode`: `$"{symbol}{(noCents ? "XXXX" : "XXXX.XX")}"`.
  - Otherwise: formatted with optional thousands separator (`N2` / `N0` or clean locale-independent grouping like `$12,345.67` — keep consistent across all views!).
- **`FormatChartAxisTick(double dollars, string symbol, bool privacyMode)`:**
  - If `privacyMode`: `$"{symbol}XXXX"`.
  - `>= 1M` → `1.5M` (<10) or `12M` (>=10); `>= 1k` → `1.5k` (<10) or `12k` (>=10); `< 1k` → integer.
- **Monthly Chart Ticks & Year Bands (`ChartTickCalculator`):**
  - `YearGroups`: contiguous index spans `[StartIndex, EndIndex]` per `YYYY`. Odd-indexed groups (`idx % 2 == 1`) get alternating background shading.
  - Calendar-aligned month step by datum count `n`: `<= 24 → 1`, `<= 48 → 2`, `<= 120 → 3`, `<= 180 → 6`, `> 180 → 12`. Keep months where `(monthNumber - 1) % step == 0`.
  - `YearTicks`: one label per `YearGroup` centered at `(StartIndex + EndIndex) / 2`.
- **Security Performance X-Axis Ticks:** up to 8 evenly spaced indices across the series, formatted by period (`HH:mm` for `1D`, `MM-dd HH:00` for `5D`, `yyyy-MM` for `3Y`/`5Y`, `MM/yy` otherwise).
