# 02 — Data Schema, JSON v3 Wire Format, Sync & External APIs

Tally v2 MUST remain **bidirectionally compatible** with existing Tally v1 backups (`ExportedState` version 3) and Google Drive `appDataFolder` sync files (`current.json`, `backup-YYYY-MM-DD.json`).

---

## 1. Exact `ExportedState` v3 JSON Schema

Serialize with `System.Text.Json`:
- `PropertyNamingPolicy = JsonNamingPolicy.CamelCase`
- `DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull`
- `PropertyNameCaseInsensitive = true` (on read)
- Unknown/legacy properties (such as `categories[].frequency` found in older backups) MUST be silently skipped on deserialization.
- Manual file exports: pretty-printed (`WriteIndented = true`), default filename `finance-backup-YYYY-MM-DD.json`.
- Google Drive uploads (`current.json`, `backup-YYYY-MM-DD.json`): compact (`WriteIndented = false`).

```json
{
  "version": 3,
  "exportedAt": "2026-12-12T18:25:01.000Z",
  "categories": [ ... ],
  "accounts": [ ... ],
  "triageTransactions": [ ... ],
  "transactions": [ ... ],
  "rules": [ ... ],
  "settings": [ ... ],
  "securities": [ ... ],
  "securityTransactions": [ ... ],
  "securityPriceCache": [ ... ],
  "securityPerformancePrices": [ ... ],
  "securityPerformanceMetadata": [ ... ],
  "securityPerformanceIntradayPrices": [ ... ]
}
```

### 1.1 Entity Field Reference (Exact JSON Keys & Scales)

| Entity / JSON Array | JSON Property | C# Type | Required | Scale / Rules |
|---|---|---|---|---|
| **Root** | `version` | `int` | Yes | Always write `3`. Accept `1`, `2`, or `3` on import. |
| | `exportedAt` | `string` | Yes | ISO-8601 UTC string (`yyyy-MM-ddTHH:mm:ss.fffZ`) |
| **`categories`** | `id` | `string` | Yes | UUID v4 |
| | `name` | `string` | Yes | Display name |
| | `type` | `string` (`CategoryType`) | Yes | `"Income" \| "Fixed" \| "Cyclical" \| "Irregular"` |
| | `sortOrder` | `int` | Yes | 0-based display order |
| | `excludeFromReports` | `bool` | Yes | Default `false` |
| **`accounts`** | `id` | `string` | Yes | UUID v4 |
| | `name` | `string` | Yes | Account name |
| | `isDefault` | `bool` | Yes | Only one account should be `true` |
| **`triageTransactions`** | `id` | `string` | Yes | UUID v4 |
| | `date` | `string` | Yes | `YYYY-MM-DD` |
| | `amount` | `long` | Yes | Integer **cents** (`dollars × 100`), signed |
| | `description` | `string` | Yes | Description |
| **`transactions`** | `id` | `string` | Yes | UUID v4 |
| | `date` | `string` | Yes | `YYYY-MM-DD` |
| | `amount` | `long` | Yes | Integer **cents** (`dollars × 100`), signed |
| | `description` | `string` | Yes | Description |
| | `accountId` | `string` | Yes | FK → `accounts.id` |
| | `categoryId` | `string?` | Optional | Omit when null. Mutually exclusive with `transferAccountId` |
| | `transferAccountId` | `string?` | Optional | Omit when null. Mutually exclusive with `categoryId` |
| | `groupId` | `string?` | Optional | Omit when null. Shared UUID for split transactions |
| **`rules`** | `id` | `string` | Yes | UUID v4 |
| | `name` | `string` | Yes | Rule name |
| | `sortOrder` | `int` | Yes | 0-based ascending priority (first match wins) |
| | `matchPattern` | `string?` | Optional | Regex applied to `description` (case-insensitive) |
| | `matchMinAmount` | `long?` | Optional | Integer **cents** (inclusive) |
| | `matchMaxAmount` | `long?` | Optional | Integer **cents** (inclusive) |
| | `matchMinDate` | `string?` | Optional | `YYYY-MM-DD` (inclusive) |
| | `matchMaxDate` | `string?` | Optional | `YYYY-MM-DD` (inclusive) |
| | `actionCategoryId` | `string?` | Optional | Mutually exclusive with other actions |
| | `actionTransferAccountId` | `string?` | Optional | Mutually exclusive with other actions |
| | `actionDelete` | `bool?` | Optional | Mutually exclusive with other actions (`true` or omitted) |
| **`settings`** *(optional array)* | `key` | `string` | Yes | Setting key |
| | `value` | `string` | Yes | Always serialized as string (note: accept non-string primitives gracefully on read if ever encountered) |
| **`securities`** *(optional array)* | `id` | `string` | Yes | UUID v4 |
| | `ticker` | `string` | Yes | Yahoo Finance ticker (e.g., `"IWDA.AS"`) |
| | `isin` | `string?` | Optional | Optional ISIN |
| | `label` | `string?` | Optional | Optional display name |
| **`securityTransactions`** *(optional)* | `id` | `string` | Yes | UUID v4 |
| | `date` | `string` | Yes | `YYYY-MM-DD` |
| | `type` | `string` (`SecurityTransactionType`) | Yes | `"Buy" \| "Sell"` |
| | `securityId` | `string` | Yes | FK → `securities.id` |
| | `units` | `long` | Yes | Integer **`units × 10,000`** (4 decimals) |
| | `pricePerUnit` | `long` | Yes | Integer **`dollars × 10,000`** (4 decimals) |
| | `fees` | `long` | Yes | Integer **`dollars × 10,000`** (4 decimals) |
| **`securityPriceCache`** *(optional)* | `id` | `string` | Yes | Composite `"{securityId}_{YYYY-MM}"` |
| | `securityId` | `string` | Yes | FK → `securities.id` |
| | `yearMonth` | `string` | Yes | `YYYY-MM` |
| | `price` | `long` | Yes | Integer **`dollars × 10,000`** |
| | `final` | `bool` | Yes | `true` = historical monthly close; `false` = current/provisional |
| **`securityPerformancePrices`** *(optional)* | `securityId` | `string` | Yes | Composite PK with `date` |
| | `date` | `string` | Yes | `YYYY-MM-DD` |
| | `price` | `long` | Yes | Integer **`dollars × 10,000`** |
| **`securityPerformanceMetadata`** *(optional)* | `securityId` | `string` | Yes | PK |
| | `inceptionDate` | `string` | Yes | `YYYY-MM-DD` |
| | `cacheVersion` | `int?` | Optional | Current version = `3` |
| **`securityPerformanceIntradayPrices`** *(optional)* | `securityId` | `string` | Yes | Composite PK with `timestamp` |
| | `timestamp` | `long` | Yes | Unix epoch **seconds** |
| | `price` | `long` | Yes | Integer **`dollars × 10,000`** |

> **Enum serialization:** Serialize `CategoryType` and `SecurityTransactionType` using `JsonStringEnumConverter` so they write exact PascalCase strings (`"Income"`, `"Fixed"`, `"Cyclical"`, `"Irregular"`, `"Buy"`, `"Sell"`).

---

## 2. Settings Keys & Sensitive Key Filtering

### Sensitive Keys (NEVER exported, NEVER overwritten on import)
```csharp
public static readonly HashSet<string> SensitiveSettingKeys = new(StringComparer.Ordinal)
{
    "google_client_id",
    "google_client_secret",
    "google_refresh_token",
    "google_access_token",
    "google_token_expires_at",
};
```

### Complete Settings Table Reference

| Key | Format | Default | Exported? | Notes |
|---|---|---|---|---|
| `fontSize` | `"xs" \| "sm" \| "md" \| "lg" \| "xl"` | `"md"` | Yes | UI scale factor (`0.8, 0.9, 1.0, 1.15, 1.3`) |
| `currency` | Symbol string (`"$"`, `"€"`, etc.) | `"$"` | Yes | Single currency display prefix |
| `privacyMode` | `"true" \| "false"` | `"false"` | Yes | View-only masking flag |
| `allocationRules` | JSON `string[]` | `"[]"` | Yes | Equations for Target Allocation page |
| `lastSyncedAt` | ISO-8601 UTC timestamp | unset | Yes | Used for startup conflict detection |
| `lastBackupDate` | `YYYY-MM-DD` (UTC) | unset | Yes | Guards 1 daily backup/day |
| `backupCount` | Integer string `"1"`–`"30"` | `"7"` (UI) / `"30"` (fallback) | Yes | Standardize default to `"7"` consistently across UI & `BackupManager` |
| `google_client_id` | OAuth Client ID | Env `TALLY_GOOGLE_CLIENT_ID` / `VITE_GOOGLE_CLIENT_ID` | **No** | Env var overrides stored setting if set |
| `google_client_secret` | OAuth Client Secret | Env `TALLY_GOOGLE_CLIENT_SECRET` / `VITE_GOOGLE_CLIENT_SECRET` | **No** | Env var overrides stored setting if set |
| `google_refresh_token` | OAuth Refresh Token | unset | **No** | Preserved across imports |
| `google_access_token` | OAuth Access Token | unset | **No** | Cached token |
| `google_token_expires_at` | Epoch milliseconds string | unset | **No** | Refresh when `Now >= expiresAt - 60_000` |

### Import Semantics (`ImportFullStateAsync`)
1. Validate `version >= 1` and `!string.IsNullOrWhiteSpace(exportedAt)` (and non-null required arrays).
2. Read existing local `SensitiveSettingKeys` rows from SQLite before clearing.
3. Strip any `SensitiveSettingKeys` from incoming `data.Settings`.
4. In a single SQLite transaction: `DELETE` all 12 tables, then insert incoming rows (defaulting omitted optional arrays to empty) plus preserved local sensitive settings.
5. Reload **all three stores** (`SettingsStore`, `FinanceStore`, `SecuritiesStore`) so UI, theme scale, currency, privacy mode, banking, and securities update immediately.

### Clear Semantics
- `ClearTransactions`: empties `transactions`, triggers sync.
- `ClearTriage`: empties `triage_transactions`, triggers sync.
- `ClearAllData`: clears banking + securities + non-sensitive settings (preserve OAuth tokens so clearing data doesn't silently break Drive credentials unless user disconnects—note Tally v1 cleared OAuth tokens too; preserving sensitive keys on Clear All is safer, or provide explicit note in confirmation dialog).

---

## 3. Store Invariants & Cascade Rules

- **Default account uniqueness:** When adding/updating an account with `isDefault == true`, automatically set `isDefault = false` on all other accounts in the same operation.
- **Delete account guard:** Block deletion if any transaction references `account.id` via `accountId` or `transferAccountId`.
- **Category vs Transfer mutual exclusivity:** Whenever `categoryId` is set on a transaction, clear `transferAccountId = null`, and vice versa.
- **Security ticker change:** When `UpdateSecurity` changes `ticker`, delete all `securityPerformancePrices`, `securityPerformanceMetadata`, and `securityPerformanceIntradayPrices` for that `securityId`.
- **Delete security:** Warn/confirm if trades reference it; cascade delete its performance caches (and `securityPriceCache`).
- **Monthly price cache merge (`SetSecurityPriceEntries`):**
  - `final == true`: always overwrites existing entry (in both memory and SQLite).
  - `final == false`: writes ONLY if no entry exists or existing entry has `final == false` (apply this rule consistently to BOTH memory AND SQLite—fixing v1's inconsistency).

---

## 4. Google OAuth 2.0 & Google Drive Sync Protocol

### 4.1 OAuth 2.0 Authorization Code Flow (`GoogleOAuthService`)
Tally uses standard OAuth 2.0 Authorization Code flow with `client_id` + `client_secret` (Desktop App OAuth client in Google Cloud Console).

- **Auth URL:** `https://accounts.google.com/o/oauth2/v2/auth`
- **Token URL:** `https://oauth2.googleapis.com/token`
- **Scope:** `https://www.googleapis.com/auth/drive.appdata`
- **Loopback flow:**
  1. Find an available ephemeral loopback port (bind temporary `TcpListener` on `IPAddress.Loopback, 0`, read port, stop it, and start `HttpListener` on `http://127.0.0.1:{port}/` — or use raw `TcpListener` directly like the Rust implementation to avoid Windows `HttpListener` ACL quirks!).
     - **Tip:** Using `TcpListener` on `127.0.0.1:0` in C# requires **zero** admin/URLACL permissions on Windows, exactly matching Tauri's Rust implementation.
  2. Build auth URL with `client_id`, `redirect_uri=http://127.0.0.1:{port}`, `response_type=code`, `scope=https://www.googleapis.com/auth/drive.appdata`, `access_type=offline`, `prompt=consent`, plus a random `state` parameter (verify `state` on callback for CSRF safety).
  3. Open system browser (`Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })`).
  4. Wait for callback (with cancellation/5-minute timeout), parse & URL-decode `code` (and check `error` / `state`), reply with `200 OK` dark-themed HTML (`#1a1b1e` bg, `#25262b` card: `"Authentication Complete — You can close this tab and return to Tally."`).
  5. `POST https://oauth2.googleapis.com/token` (`application/x-www-form-urlencoded`): `grant_type=authorization_code`, `code`, `client_id`, `client_secret`, `redirect_uri`.
  6. Store `google_access_token`, `google_refresh_token` (if returned), and `google_token_expires_at = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + expires_in * 1000).ToString()`.
- **Token Refresh (`GetValidAccessTokenAsync`):**
  - Use cached `google_access_token` while `UtcNowMs < expiresAt - 60_000` (60-second buffer).
  - Otherwise `POST` `grant_type=refresh_token` with `refresh_token`, `client_id`, `client_secret`, and update stored tokens.
- **Disconnect:** Clear `google_access_token`, `google_refresh_token`, `google_token_expires_at` (set to `""` or delete); preserve `google_client_id` & `google_client_secret`.

### 4.2 Google Drive API v3 (`GoogleDriveClient`)
All requests send `Authorization: Bearer {accessToken}`.

- **List files:**
  `GET https://www.googleapis.com/drive/v3/files?spaces=appDataFolder&fields=files(id,name,modifiedTime,size)&pageSize=100&orderBy=name`
- **Update existing file (`existingFileId != null`):**
  `PATCH https://www.googleapis.com/upload/drive/v3/files/{existingFileId}?uploadType=media&fields=id,name,modifiedTime`
  Body: compact JSON string (`application/json`).
- **Create new file (`existingFileId == null`):**
  `POST https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields=id,name,modifiedTime`
  Content-Type: `multipart/related; boundary=drive_sync_boundary`
  - Part 1 (`application/json; charset=UTF-8`): `{"name":"<fileName>","parents":["appDataFolder"]}`
  - Part 2 (`application/json`): raw JSON content
- **Download file:**
  `GET https://www.googleapis.com/drive/v3/files/{fileId}?alt=media`
- **Delete file:**
  `DELETE https://www.googleapis.com/drive/v3/files/{fileId}`

### 4.3 Sync Orchestration & Backup Rotation (`SyncCoordinator`, `BackupManager`)
- **Empty-state guard:** Never upload if all 7 core arrays (`categories`, `accounts`, `transactions`, `triageTransactions`, `rules`, `securities`, `securityTransactions`) are empty.
- **Cache `current.json` file ID** in memory; reset cached ID on 401/token error or disconnect.
- **Debounced sync:** `NotifyDataMutated()` resets a **5-second** timer; fires `PerformSyncAsync()` (single-flight lock so concurrent syncs never overlap).
- **Daily rotating backups:**
  - Filename: `backup-YYYY-MM-DD.json` (UTC date).
  - At most 1 backup per UTC day (checked via `lastBackupDate == today`).
  - After creating today's backup, sort all `backup-*.json` files ascending by name and delete oldest files beyond `backupCount` (1–30).
  - Update `lastBackupDate` and `lastSyncedAt`.
- **Status lifecycle:** `NotConfigured` / `Idle` → `Syncing` → `Synced` (transitions back to `Idle` after 10s) or `Error`.
- **Startup conflict check** (runs once when OAuth is configured on startup or after connecting):
  - Download `current.json` if present.
  - If local state is completely empty → silently import remote state, reload all stores, set `lastSyncedAt = remote.exportedAt`.
  - If local state is non-empty and (`lastSyncedAt` is missing OR `string.CompareOrdinal(remote.exportedAt, lastSyncedAt) > 0`) → show **`RemoteDataModal`**:
    - **Use Remote:** import remote state, reload all stores, set `lastSyncedAt = remote.exportedAt`.
    - **Keep Local:** set `lastSyncedAt = remote.exportedAt` and immediately upload local state to Drive.
- **Restore Backup (`RestoreBackupModal`):**
  - Lists `backup-*.json` sorted descending by date, shows date/size/modified time, downloads selected backup, calls `ImportFullStateAsync`, reloads all stores.

---

## 5. Yahoo Finance v8 API (`YahooFinanceClient`)

Base URL: `https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(ticker)}`
Send a standard desktop browser `User-Agent` header (Yahoo Finance occasionally returns 429/403 to default .NET empty User-Agent). All returned prices are scaled by `Math.Round(close * 10000m, MidpointRounding.AwayFromZero)` → `long`.

### 5.1 Endpoints

1. **Daily Prices (`FetchDailyPricesAsync(ticker, startDate?, endDate?)`):**
   - With dates: `?interval=1d&period1={unixSec(startDate 00:00:00Z)}&period2={unixSec(endDate 00:00:00Z)}`
   - Without dates: `?interval=1d&range=max`
   - Convert each `timestamp` to `YYYY-MM-DD` in `meta.exchangeTimezoneName` (IANA timezone via `TimeZoneInfo.FindSystemTimeZoneById`, falling back to UTC on failure).
   - Drop bars with null `close`.
   - Apply **Isolated Invalid Bar Spike Filter** (`IsIsolatedInvalidDailyBar`): drop bar `i` (requiring `i-1` and `i+1`) if ALL hold:
     - `current.volume == 0`
     - `open`, `high`, `low` are non-null and all within `current.close * 1e-6` of `current.close`
     - `Math.Abs(next.close / prev.close - 1) <= 0.05`
     - `Math.Abs(current.close / prev.close - 1) >= 0.10` AND `Math.Abs(current.close / next.close - 1) >= 0.10`
   - Return `{ Prices, InceptionDate }` where `InceptionDate` is `meta.firstTradeDate` formatted via the same timezone converter (or `null`).

2. **Intraday Prices (`FetchIntradayPricesAsync(ticker)`):**
   - `?interval=5m&range=5d&includePrePost=false`
   - Return non-null `{ Timestamp (Unix seconds), Price (×10,000) }`.

3. **Monthly Closing Prices (`FetchMonthlyPricesAsync(ticker, startDate, endDate)`):**
   - `?interval=1mo&period1={unixSec(startDate)}&period2={unixSec(endDate)}`
   - For each non-null close, extract UTC `YYYY-MM` and `Price (×10,000)`. Cached with `final = true`.

4. **Current Price (`FetchCurrentPriceAsync(ticker)`):**
   - `?interval=1d&period1={unixSec(today - 7 days)}&period2={unixSec(today)}`
   - Resolution priority: `meta.regularMarketPrice` → `meta.chartPreviousClose` → last non-null `indicators.quote[0].close`.
   - Cached for local current `YYYY-MM` with `final = false`.

### 5.2 Performance Cache Refresh Rules (`PERFORMANCE_CACHE_VERSION = 3`)
- On Portfolio "Fetch Current Prices": for every security with current `units > 0`, fetch missing past months (`earliestMissing + "-01"` to today) via `FetchMonthlyPricesAsync` (`final = true`) AND current month via `FetchCurrentPriceAsync` (`final = false`).
- On Security Performance "Refresh Prices": for every security with `units > 0`, compute `requiredStart = min(firstPortfolioYear-01-01, today - 5y) - 10d`. Fetch daily prices (`[startDate, endDate)`) and 5m/5d intraday prices in parallel. If `inceptionDate` is null, fall back to `range=max`. Replace daily prices in `[startDate, endDate)`, replace all intraday prices for that security, and upsert `SecurityPerformanceMetadata { securityId, inceptionDate, cacheVersion = 3 }`.
