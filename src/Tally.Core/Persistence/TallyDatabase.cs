using Microsoft.Data.Sqlite;
using Tally.Core.Models;

namespace Tally.Core.Persistence;

public sealed class TallyDatabase
{
    public string DatabasePath { get; }
    private readonly string _connectionString;

    public TallyDatabase(DataDirectoryProvider directoryProvider)
        : this(directoryProvider.GetDatabasePath())
    {
    }

    public TallyDatabase(string databasePath)
    {
        DatabasePath = databasePath;
        var dir = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
    }

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            PRAGMA foreign_keys=OFF;
            """;
        cmd.ExecuteNonQuery();
        return conn;
    }

    public async Task InitializeAsync(SqliteConnection conn, CancellationToken ct = default)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            PRAGMA foreign_keys=OFF;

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

            PRAGMA user_version=3;
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<ExportedState> ReadAllAsync(SqliteConnection conn, bool includeSensitiveSettings = true, CancellationToken ct = default)
    {
        var categories = new List<Category>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name, type, sort_order, exclude_from_reports FROM categories ORDER BY sort_order, name";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                categories.Add(new Category
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    Type = Enum.TryParse<CategoryType>(r.GetString(2), true, out var ctType) ? ctType : CategoryType.Irregular,
                    SortOrder = r.GetInt32(3),
                    ExcludeFromReports = r.GetInt32(4) != 0
                });
            }
        }

        var accounts = new List<Account>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name, is_default FROM accounts";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                accounts.Add(new Account
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    IsDefault = r.GetInt32(2) != 0
                });
            }
        }

        var triage = new List<TriageTransaction>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, date, amount, description FROM triage_transactions";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                triage.Add(new TriageTransaction
                {
                    Id = r.GetString(0),
                    Date = r.GetString(1),
                    Amount = r.GetInt64(2),
                    Description = r.GetString(3)
                });
            }
        }

        var transactions = new List<Transaction>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, date, amount, description, account_id, category_id, transfer_account_id, group_id FROM transactions";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                transactions.Add(new Transaction
                {
                    Id = r.GetString(0),
                    Date = r.GetString(1),
                    Amount = r.GetInt64(2),
                    Description = r.GetString(3),
                    AccountId = r.GetString(4),
                    CategoryId = r.IsDBNull(5) ? null : r.GetString(5),
                    TransferAccountId = r.IsDBNull(6) ? null : r.GetString(6),
                    GroupId = r.IsDBNull(7) ? null : r.GetString(7)
                });
            }
        }

        var rules = new List<Rule>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, name, sort_order, match_pattern, match_min_amount, match_max_amount, match_min_date, match_max_date, action_category_id, action_transfer_account_id, action_delete FROM rules ORDER BY sort_order";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                rules.Add(new Rule
                {
                    Id = r.GetString(0),
                    Name = r.GetString(1),
                    SortOrder = r.GetInt32(2),
                    MatchPattern = r.IsDBNull(3) ? null : r.GetString(3),
                    MatchMinAmount = r.IsDBNull(4) ? null : r.GetInt64(4),
                    MatchMaxAmount = r.IsDBNull(5) ? null : r.GetInt64(5),
                    MatchMinDate = r.IsDBNull(6) ? null : r.GetString(6),
                    MatchMaxDate = r.IsDBNull(7) ? null : r.GetString(7),
                    ActionCategoryId = r.IsDBNull(8) ? null : r.GetString(8),
                    ActionTransferAccountId = r.IsDBNull(9) ? null : r.GetString(9),
                    ActionDelete = r.IsDBNull(10) ? null : r.GetInt32(10) != 0
                });
            }
        }

        var settings = new List<SettingEntry>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT key, value FROM settings";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var key = r.GetString(0);
                if (!includeSensitiveSettings && StateSerializer.SensitiveSettingKeys.Contains(key))
                {
                    continue;
                }

                settings.Add(new SettingEntry
                {
                    Key = key,
                    Value = r.GetString(1)
                });
            }
        }

        var securities = new List<Security>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, ticker, isin, label FROM securities";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                securities.Add(new Security
                {
                    Id = r.GetString(0),
                    Ticker = r.GetString(1),
                    Isin = r.IsDBNull(2) ? null : r.GetString(2),
                    Label = r.IsDBNull(3) ? null : r.GetString(3)
                });
            }
        }

        var securityTransactions = new List<SecurityTransaction>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, date, type, security_id, units, price_per_unit, fees FROM security_transactions";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                securityTransactions.Add(new SecurityTransaction
                {
                    Id = r.GetString(0),
                    Date = r.GetString(1),
                    Type = Enum.TryParse<SecurityTransactionType>(r.GetString(2), true, out var st) ? st : SecurityTransactionType.Buy,
                    SecurityId = r.GetString(3),
                    Units = r.GetInt64(4),
                    PricePerUnit = r.GetInt64(5),
                    Fees = r.GetInt64(6)
                });
            }
        }

        var priceCache = new List<SecurityPriceCacheEntry>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, security_id, year_month, price, is_final FROM security_price_cache";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                priceCache.Add(new SecurityPriceCacheEntry
                {
                    Id = r.GetString(0),
                    SecurityId = r.GetString(1),
                    YearMonth = r.GetString(2),
                    Price = r.GetInt64(3),
                    Final = r.GetInt32(4) != 0
                });
            }
        }

        var perfPrices = new List<SecurityPerformancePrice>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT security_id, date, price FROM security_performance_prices";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                perfPrices.Add(new SecurityPerformancePrice
                {
                    SecurityId = r.GetString(0),
                    Date = r.GetString(1),
                    Price = r.GetInt64(2)
                });
            }
        }

        var perfMetadata = new List<SecurityPerformanceMetadata>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT security_id, inception_date, cache_version FROM security_performance_metadata";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                perfMetadata.Add(new SecurityPerformanceMetadata
                {
                    SecurityId = r.GetString(0),
                    InceptionDate = r.GetString(1),
                    CacheVersion = r.IsDBNull(2) ? null : r.GetInt32(2)
                });
            }
        }

        var intradayPrices = new List<SecurityPerformanceIntradayPrice>();
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT security_id, timestamp, price FROM security_performance_intraday_prices";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                intradayPrices.Add(new SecurityPerformanceIntradayPrice
                {
                    SecurityId = r.GetString(0),
                    Timestamp = r.GetInt64(1),
                    Price = r.GetInt64(2)
                });
            }
        }

        return new ExportedState
        {
            Version = 3,
            ExportedAt = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
            Categories = categories,
            Accounts = accounts,
            TriageTransactions = triage,
            Transactions = transactions,
            Rules = rules,
            Settings = settings,
            Securities = securities,
            SecurityTransactions = securityTransactions,
            SecurityPriceCache = priceCache,
            SecurityPerformancePrices = perfPrices,
            SecurityPerformanceMetadata = perfMetadata,
            SecurityPerformanceIntradayPrices = intradayPrices
        };
    }

    public static async Task ReplaceAllDataAsync(SqliteConnection conn, ExportedState state, bool preserveSensitiveSettings = true, CancellationToken ct = default)
    {
        StateSerializer.Validate(state);

        var preservedSensitive = new List<SettingEntry>();
        if (preserveSensitiveSettings)
        {
            await using var readSensitiveCmd = conn.CreateCommand();
            readSensitiveCmd.CommandText = "SELECT key, value FROM settings";
            await using var reader = await readSensitiveCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var key = reader.GetString(0);
                if (StateSerializer.SensitiveSettingKeys.Contains(key))
                {
                    preservedSensitive.Add(new SettingEntry { Key = key, Value = reader.GetString(1) });
                }
            }
        }

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        try
        {
            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM categories;
                    DELETE FROM accounts;
                    DELETE FROM triage_transactions;
                    DELETE FROM transactions;
                    DELETE FROM rules;
                    DELETE FROM settings;
                    DELETE FROM securities;
                    DELETE FROM security_transactions;
                    DELETE FROM security_price_cache;
                    DELETE FROM security_performance_prices;
                    DELETE FROM security_performance_metadata;
                    DELETE FROM security_performance_intraday_prices;
                    """;
                await del.ExecuteNonQueryAsync(ct);
            }

            if (state.Categories.Count > 0)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO categories (id, name, type, sort_order, exclude_from_reports) VALUES ($id, $name, $type, $sort, $excl)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pName = cmd.Parameters.Add("$name", SqliteType.Text);
                var pType = cmd.Parameters.Add("$type", SqliteType.Text);
                var pSort = cmd.Parameters.Add("$sort", SqliteType.Integer);
                var pExcl = cmd.Parameters.Add("$excl", SqliteType.Integer);
                foreach (var c in state.Categories)
                {
                    pId.Value = c.Id;
                    pName.Value = c.Name;
                    pType.Value = c.Type.ToString();
                    pSort.Value = c.SortOrder;
                    pExcl.Value = c.ExcludeFromReports ? 1 : 0;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.Accounts.Count > 0)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO accounts (id, name, is_default) VALUES ($id, $name, $def)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pName = cmd.Parameters.Add("$name", SqliteType.Text);
                var pDef = cmd.Parameters.Add("$def", SqliteType.Integer);
                foreach (var a in state.Accounts)
                {
                    pId.Value = a.Id;
                    pName.Value = a.Name;
                    pDef.Value = a.IsDefault ? 1 : 0;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.TriageTransactions.Count > 0)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO triage_transactions (id, date, amount, description) VALUES ($id, $date, $amt, $desc)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
                var pAmt = cmd.Parameters.Add("$amt", SqliteType.Integer);
                var pDesc = cmd.Parameters.Add("$desc", SqliteType.Text);
                foreach (var t in state.TriageTransactions)
                {
                    pId.Value = t.Id;
                    pDate.Value = t.Date;
                    pAmt.Value = t.Amount;
                    pDesc.Value = t.Description;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.Transactions.Count > 0)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO transactions (id, date, amount, description, account_id, category_id, transfer_account_id, group_id) VALUES ($id, $date, $amt, $desc, $acc, $cat, $tr, $grp)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
                var pAmt = cmd.Parameters.Add("$amt", SqliteType.Integer);
                var pDesc = cmd.Parameters.Add("$desc", SqliteType.Text);
                var pAcc = cmd.Parameters.Add("$acc", SqliteType.Text);
                var pCat = cmd.Parameters.Add("$cat", SqliteType.Text);
                var pTr = cmd.Parameters.Add("$tr", SqliteType.Text);
                var pGrp = cmd.Parameters.Add("$grp", SqliteType.Text);
                foreach (var t in state.Transactions)
                {
                    pId.Value = t.Id;
                    pDate.Value = t.Date;
                    pAmt.Value = t.Amount;
                    pDesc.Value = t.Description;
                    pAcc.Value = t.AccountId;
                    pCat.Value = (object?)t.CategoryId ?? DBNull.Value;
                    pTr.Value = (object?)t.TransferAccountId ?? DBNull.Value;
                    pGrp.Value = (object?)t.GroupId ?? DBNull.Value;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.Rules.Count > 0)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO rules (id, name, sort_order, match_pattern, match_min_amount, match_max_amount, match_min_date, match_max_date, action_category_id, action_transfer_account_id, action_delete) VALUES ($id, $name, $sort, $pat, $minA, $maxA, $minD, $maxD, $aCat, $aTr, $aDel)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pName = cmd.Parameters.Add("$name", SqliteType.Text);
                var pSort = cmd.Parameters.Add("$sort", SqliteType.Integer);
                var pPat = cmd.Parameters.Add("$pat", SqliteType.Text);
                var pMinA = cmd.Parameters.Add("$minA", SqliteType.Integer);
                var pMaxA = cmd.Parameters.Add("$maxA", SqliteType.Integer);
                var pMinD = cmd.Parameters.Add("$minD", SqliteType.Text);
                var pMaxD = cmd.Parameters.Add("$maxD", SqliteType.Text);
                var pACat = cmd.Parameters.Add("$aCat", SqliteType.Text);
                var pATr = cmd.Parameters.Add("$aTr", SqliteType.Text);
                var pADel = cmd.Parameters.Add("$aDel", SqliteType.Integer);
                foreach (var r in state.Rules)
                {
                    pId.Value = r.Id;
                    pName.Value = r.Name;
                    pSort.Value = r.SortOrder;
                    pPat.Value = (object?)r.MatchPattern ?? DBNull.Value;
                    pMinA.Value = (object?)r.MatchMinAmount ?? DBNull.Value;
                    pMaxA.Value = (object?)r.MatchMaxAmount ?? DBNull.Value;
                    pMinD.Value = (object?)r.MatchMinDate ?? DBNull.Value;
                    pMaxD.Value = (object?)r.MatchMaxDate ?? DBNull.Value;
                    pACat.Value = (object?)r.ActionCategoryId ?? DBNull.Value;
                    pATr.Value = (object?)r.ActionTransferAccountId ?? DBNull.Value;
                    pADel.Value = r.ActionDelete.HasValue ? (r.ActionDelete.Value ? 1 : 0) : DBNull.Value;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            {
                var mergedSettings = new Dictionary<string, string>(StringComparer.Ordinal);
                if (state.Settings is not null)
                {
                    foreach (var s in state.Settings)
                    {
                        if (!StateSerializer.SensitiveSettingKeys.Contains(s.Key))
                        {
                            mergedSettings[s.Key] = s.Value;
                        }
                    }
                }
                foreach (var s in preservedSensitive)
                {
                    mergedSettings[s.Key] = s.Value;
                }

                if (mergedSettings.Count > 0)
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT OR REPLACE INTO settings (key, value) VALUES ($k, $v)";
                    var pK = cmd.Parameters.Add("$k", SqliteType.Text);
                    var pV = cmd.Parameters.Add("$v", SqliteType.Text);
                    foreach (var kv in mergedSettings)
                    {
                        pK.Value = kv.Key;
                        pV.Value = kv.Value;
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                }
            }

            if (state.Securities is { Count: > 0 })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO securities (id, ticker, isin, label) VALUES ($id, $ticker, $isin, $label)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pTicker = cmd.Parameters.Add("$ticker", SqliteType.Text);
                var pIsin = cmd.Parameters.Add("$isin", SqliteType.Text);
                var pLabel = cmd.Parameters.Add("$label", SqliteType.Text);
                foreach (var s in state.Securities)
                {
                    pId.Value = s.Id;
                    pTicker.Value = s.Ticker;
                    pIsin.Value = (object?)s.Isin ?? DBNull.Value;
                    pLabel.Value = (object?)s.Label ?? DBNull.Value;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.SecurityTransactions is { Count: > 0 })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO security_transactions (id, date, type, security_id, units, price_per_unit, fees) VALUES ($id, $date, $type, $sec, $u, $p, $f)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
                var pType = cmd.Parameters.Add("$type", SqliteType.Text);
                var pSec = cmd.Parameters.Add("$sec", SqliteType.Text);
                var pU = cmd.Parameters.Add("$u", SqliteType.Integer);
                var pP = cmd.Parameters.Add("$p", SqliteType.Integer);
                var pF = cmd.Parameters.Add("$f", SqliteType.Integer);
                foreach (var st in state.SecurityTransactions)
                {
                    pId.Value = st.Id;
                    pDate.Value = st.Date;
                    pType.Value = st.Type.ToString();
                    pSec.Value = st.SecurityId;
                    pU.Value = st.Units;
                    pP.Value = st.PricePerUnit;
                    pF.Value = st.Fees;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.SecurityPriceCache is { Count: > 0 })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO security_price_cache (id, security_id, year_month, price, is_final) VALUES ($id, $sec, $ym, $p, $fin)";
                var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                var pSec = cmd.Parameters.Add("$sec", SqliteType.Text);
                var pYm = cmd.Parameters.Add("$ym", SqliteType.Text);
                var pP = cmd.Parameters.Add("$p", SqliteType.Integer);
                var pFin = cmd.Parameters.Add("$fin", SqliteType.Integer);
                foreach (var pc in state.SecurityPriceCache)
                {
                    pId.Value = pc.Id;
                    pSec.Value = pc.SecurityId;
                    pYm.Value = pc.YearMonth;
                    pP.Value = pc.Price;
                    pFin.Value = pc.Final ? 1 : 0;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.SecurityPerformancePrices is { Count: > 0 })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO security_performance_prices (security_id, date, price) VALUES ($sec, $d, $p)";
                var pSec = cmd.Parameters.Add("$sec", SqliteType.Text);
                var pD = cmd.Parameters.Add("$d", SqliteType.Text);
                var pP = cmd.Parameters.Add("$p", SqliteType.Integer);
                foreach (var pp in state.SecurityPerformancePrices)
                {
                    pSec.Value = pp.SecurityId;
                    pD.Value = pp.Date;
                    pP.Value = pp.Price;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.SecurityPerformanceMetadata is { Count: > 0 })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO security_performance_metadata (security_id, inception_date, cache_version) VALUES ($sec, $inc, $ver)";
                var pSec = cmd.Parameters.Add("$sec", SqliteType.Text);
                var pInc = cmd.Parameters.Add("$inc", SqliteType.Text);
                var pVer = cmd.Parameters.Add("$ver", SqliteType.Integer);
                foreach (var pm in state.SecurityPerformanceMetadata)
                {
                    pSec.Value = pm.SecurityId;
                    pInc.Value = pm.InceptionDate;
                    pVer.Value = (object?)pm.CacheVersion ?? DBNull.Value;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            if (state.SecurityPerformanceIntradayPrices is { Count: > 0 })
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT OR REPLACE INTO security_performance_intraday_prices (security_id, timestamp, price) VALUES ($sec, $ts, $p)";
                var pSec = cmd.Parameters.Add("$sec", SqliteType.Text);
                var pTs = cmd.Parameters.Add("$ts", SqliteType.Integer);
                var pP = cmd.Parameters.Add("$p", SqliteType.Integer);
                foreach (var ip in state.SecurityPerformanceIntradayPrices)
                {
                    pSec.Value = ip.SecurityId;
                    pTs.Value = ip.Timestamp;
                    pP.Value = ip.Price;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
            }

            await tx.CommitAsync(ct);
        }
        catch
        {
            await tx.RollbackAsync(ct);
            throw;
        }
    }
}
