using Microsoft.Data.Sqlite;
using Tally.Core.Models;
using Tally.Core.Persistence;

namespace Tally.Core.Stores;

public sealed class SecuritiesStore
{
    private readonly SqliteWriteQueue _writeQueue;
    private readonly List<Security> _securities = [];
    private readonly List<SecurityTransaction> _transactions = [];
    private readonly Dictionary<string, SecurityPriceCacheEntry> _priceCache = new(StringComparer.Ordinal);
    private readonly List<SecurityPerformancePrice> _performancePrices = [];
    private readonly Dictionary<string, SecurityPerformanceMetadata> _performanceMetadata = new(StringComparer.Ordinal);
    private readonly List<SecurityPerformanceIntradayPrice> _intradayPrices = [];

    public event Action? Changed;
    public event Action? DataMutated;

    public SecuritiesStore(SqliteWriteQueue writeQueue)
    {
        _writeQueue = writeQueue;
    }

    public IReadOnlyList<Security> Securities => _securities;
    public IReadOnlyList<SecurityTransaction> SecurityTransactions => _transactions;
    public IReadOnlyCollection<SecurityPriceCacheEntry> SecurityPriceCache => _priceCache.Values;
    public IReadOnlyList<SecurityPerformancePrice> SecurityPerformancePrices => _performancePrices;
    public IReadOnlyCollection<SecurityPerformanceMetadata> SecurityPerformanceMetadata => _performanceMetadata.Values;
    public IReadOnlyList<SecurityPerformanceIntradayPrice> SecurityPerformanceIntradayPrices => _intradayPrices;

    public SecurityPriceCacheEntry? GetPriceCacheEntry(string securityId, string yearMonth) =>
        _priceCache.TryGetValue($"{securityId}_{yearMonth}", out var entry) ? entry : null;

    public SecurityPerformanceMetadata? GetPerformanceMetadata(string securityId) =>
        _performanceMetadata.TryGetValue(securityId, out var meta) ? meta : null;

    public void LoadFromState(ExportedState state)
    {
        _securities.Clear();
        if (state.Securities is not null) _securities.AddRange(state.Securities);

        _transactions.Clear();
        if (state.SecurityTransactions is not null) _transactions.AddRange(state.SecurityTransactions);

        _priceCache.Clear();
        if (state.SecurityPriceCache is not null)
        {
            foreach (var entry in state.SecurityPriceCache)
            {
                _priceCache[entry.Id] = entry;
            }
        }

        _performancePrices.Clear();
        if (state.SecurityPerformancePrices is not null) _performancePrices.AddRange(state.SecurityPerformancePrices);

        _performanceMetadata.Clear();
        if (state.SecurityPerformanceMetadata is not null)
        {
            foreach (var meta in state.SecurityPerformanceMetadata)
            {
                _performanceMetadata[meta.SecurityId] = meta;
            }
        }

        _intradayPrices.Clear();
        if (state.SecurityPerformanceIntradayPrices is not null) _intradayPrices.AddRange(state.SecurityPerformanceIntradayPrices);

        Changed?.Invoke();
    }

    #region Securities

    public Security AddSecurity(string ticker, string? isin = null, string? label = null)
    {
        var sec = new Security
        {
            Id = Guid.NewGuid().ToString(),
            Ticker = ticker.Trim(),
            Isin = string.IsNullOrWhiteSpace(isin) ? null : isin.Trim(),
            Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim()
        };

        _securities.Add(sec);

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO securities (id, ticker, isin, label) VALUES ($id, $ticker, $isin, $label)";
            cmd.Parameters.AddWithValue("$id", sec.Id);
            cmd.Parameters.AddWithValue("$ticker", sec.Ticker);
            cmd.Parameters.AddWithValue("$isin", (object?)sec.Isin ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$label", (object?)sec.Label ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
        return sec;
    }

    public void UpdateSecurity(Security updated)
    {
        var idx = _securities.FindIndex(s => s.Id == updated.Id);
        if (idx < 0) return;

        var existing = _securities[idx];
        var clean = updated with
        {
            Ticker = updated.Ticker.Trim(),
            Isin = string.IsNullOrWhiteSpace(updated.Isin) ? null : updated.Isin.Trim(),
            Label = string.IsNullOrWhiteSpace(updated.Label) ? null : updated.Label.Trim()
        };

        bool tickerChanged = !string.Equals(existing.Ticker, clean.Ticker, StringComparison.Ordinal);
        _securities[idx] = clean;

        if (tickerChanged)
        {
            _performancePrices.RemoveAll(p => p.SecurityId == clean.Id);
            _performanceMetadata.Remove(clean.Id);
            _intradayPrices.RemoveAll(p => p.SecurityId == clean.Id);
        }

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE securities SET ticker = $ticker, isin = $isin, label = $label WHERE id = $id";
                cmd.Parameters.AddWithValue("$id", clean.Id);
                cmd.Parameters.AddWithValue("$ticker", clean.Ticker);
                cmd.Parameters.AddWithValue("$isin", (object?)clean.Isin ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$label", (object?)clean.Label ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync();
            }

            if (tickerChanged)
            {
                await DeletePerformanceCachesDbAsync(conn, tx, clean.Id);
            }

            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public int CountTradesForSecurity(string securityId) =>
        _transactions.Count(t => t.SecurityId == securityId);

    public void DeleteSecurity(string id)
    {
        var removed = _securities.RemoveAll(s => s.Id == id);
        if (removed == 0) return;

        var cacheKeys = _priceCache.Values.Where(c => c.SecurityId == id).Select(c => c.Id).ToList();
        foreach (var k in cacheKeys) _priceCache.Remove(k);
        _performancePrices.RemoveAll(p => p.SecurityId == id);
        _performanceMetadata.Remove(id);
        _intradayPrices.RemoveAll(p => p.SecurityId == id);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    DELETE FROM securities WHERE id = $id;
                    DELETE FROM security_price_cache WHERE security_id = $id;
                    """;
                cmd.Parameters.AddWithValue("$id", id);
                await cmd.ExecuteNonQueryAsync();
            }
            await DeletePerformanceCachesDbAsync(conn, tx, id);
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    private static async Task DeletePerformanceCachesDbAsync(SqliteConnection conn, SqliteTransaction tx, string securityId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            DELETE FROM security_performance_prices WHERE security_id = $id;
            DELETE FROM security_performance_metadata WHERE security_id = $id;
            DELETE FROM security_performance_intraday_prices WHERE security_id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", securityId);
        await cmd.ExecuteNonQueryAsync();
    }

    #endregion

    #region Security Transactions

    public void AddTrade(SecurityTransaction trade) => AddTrades([trade]);

    public void AddTrades(IEnumerable<SecurityTransaction> trades)
    {
        var list = trades.ToList();
        if (list.Count == 0) return;

        _transactions.AddRange(list);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO security_transactions (id, date, type, security_id, units, price_per_unit, fees) VALUES ($id, $date, $type, $sec, $u, $p, $f)";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
            var pType = cmd.Parameters.Add("$type", SqliteType.Text);
            var pSec = cmd.Parameters.Add("$sec", SqliteType.Text);
            var pU = cmd.Parameters.Add("$u", SqliteType.Integer);
            var pP = cmd.Parameters.Add("$p", SqliteType.Integer);
            var pF = cmd.Parameters.Add("$f", SqliteType.Integer);
            foreach (var t in list)
            {
                pId.Value = t.Id;
                pDate.Value = t.Date;
                pType.Value = t.Type.ToString();
                pSec.Value = t.SecurityId;
                pU.Value = t.Units;
                pP.Value = t.PricePerUnit;
                pF.Value = t.Fees;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void UpdateTrade(SecurityTransaction updated)
    {
        var idx = _transactions.FindIndex(t => t.Id == updated.Id);
        if (idx < 0) return;

        _transactions[idx] = updated;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE security_transactions SET date = $date, type = $type, security_id = $sec, units = $u, price_per_unit = $p, fees = $f WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", updated.Id);
            cmd.Parameters.AddWithValue("$date", updated.Date);
            cmd.Parameters.AddWithValue("$type", updated.Type.ToString());
            cmd.Parameters.AddWithValue("$sec", updated.SecurityId);
            cmd.Parameters.AddWithValue("$u", updated.Units);
            cmd.Parameters.AddWithValue("$p", updated.PricePerUnit);
            cmd.Parameters.AddWithValue("$f", updated.Fees);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    public void DeleteTrade(string id)
    {
        var removed = _transactions.RemoveAll(t => t.Id == id);
        if (removed == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM security_transactions WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    #endregion

    #region Price Caches

    public void SetSecurityPriceEntries(IEnumerable<SecurityPriceCacheEntry> entries)
    {
        var toWrite = new List<SecurityPriceCacheEntry>();
        foreach (var raw in entries)
        {
            var entry = raw with { Id = $"{raw.SecurityId}_{raw.YearMonth}" };
            if (entry.Final)
            {
                _priceCache[entry.Id] = entry;
                toWrite.Add(entry);
            }
            else
            {
                if (!_priceCache.TryGetValue(entry.Id, out var existing) || !existing.Final)
                {
                    _priceCache[entry.Id] = entry;
                    toWrite.Add(entry);
                }
            }
        }

        if (toWrite.Count == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmdFinal = conn.CreateCommand();
            cmdFinal.Transaction = tx;
            cmdFinal.CommandText = "INSERT OR REPLACE INTO security_price_cache (id, security_id, year_month, price, is_final) VALUES ($id, $sec, $ym, $p, 1)";
            var pfId = cmdFinal.Parameters.Add("$id", SqliteType.Text);
            var pfSec = cmdFinal.Parameters.Add("$sec", SqliteType.Text);
            var pfYm = cmdFinal.Parameters.Add("$ym", SqliteType.Text);
            var pfP = cmdFinal.Parameters.Add("$p", SqliteType.Integer);

            await using var cmdProv = conn.CreateCommand();
            cmdProv.Transaction = tx;
            cmdProv.CommandText = """
                INSERT INTO security_price_cache (id, security_id, year_month, price, is_final)
                VALUES ($id, $sec, $ym, $p, 0)
                ON CONFLICT(id) DO UPDATE SET price = excluded.price, is_final = 0
                WHERE security_price_cache.is_final = 0
                """;
            var ppId = cmdProv.Parameters.Add("$id", SqliteType.Text);
            var ppSec = cmdProv.Parameters.Add("$sec", SqliteType.Text);
            var ppYm = cmdProv.Parameters.Add("$ym", SqliteType.Text);
            var ppP = cmdProv.Parameters.Add("$p", SqliteType.Integer);

            foreach (var e in toWrite)
            {
                if (e.Final)
                {
                    pfId.Value = e.Id;
                    pfSec.Value = e.SecurityId;
                    pfYm.Value = e.YearMonth;
                    pfP.Value = e.Price;
                    await cmdFinal.ExecuteNonQueryAsync();
                }
                else
                {
                    ppId.Value = e.Id;
                    ppSec.Value = e.SecurityId;
                    ppYm.Value = e.YearMonth;
                    ppP.Value = e.Price;
                    await cmdProv.ExecuteNonQueryAsync();
                }
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void DeletePriceCacheEntry(string id)
    {
        if (!_priceCache.Remove(id)) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM security_price_cache WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    public void ReplaceDailyPerformancePrices(string securityId, string? startDateInclusive, string? endDateExclusive, IEnumerable<SecurityPerformancePrice> prices)
    {
        var list = prices.ToList();
        if (startDateInclusive is not null && endDateExclusive is not null)
        {
            _performancePrices.RemoveAll(p =>
                p.SecurityId == securityId &&
                string.CompareOrdinal(p.Date, startDateInclusive) >= 0 &&
                string.CompareOrdinal(p.Date, endDateExclusive) < 0);
        }
        else
        {
            _performancePrices.RemoveAll(p => p.SecurityId == securityId);
        }
        _performancePrices.AddRange(list);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                if (startDateInclusive is not null && endDateExclusive is not null)
                {
                    del.CommandText = "DELETE FROM security_performance_prices WHERE security_id = $sec AND date >= $s AND date < $e";
                    del.Parameters.AddWithValue("$sec", securityId);
                    del.Parameters.AddWithValue("$s", startDateInclusive);
                    del.Parameters.AddWithValue("$e", endDateExclusive);
                }
                else
                {
                    del.CommandText = "DELETE FROM security_performance_prices WHERE security_id = $sec";
                    del.Parameters.AddWithValue("$sec", securityId);
                }
                await del.ExecuteNonQueryAsync();
            }

            if (list.Count > 0)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR REPLACE INTO security_performance_prices (security_id, date, price) VALUES ($sec, $d, $p)";
                var pSec = ins.Parameters.Add("$sec", SqliteType.Text);
                var pD = ins.Parameters.Add("$d", SqliteType.Text);
                var pP = ins.Parameters.Add("$p", SqliteType.Integer);
                foreach (var item in list)
                {
                    pSec.Value = item.SecurityId;
                    pD.Value = item.Date;
                    pP.Value = item.Price;
                    await ins.ExecuteNonQueryAsync();
                }
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void ReplaceIntradayPerformancePrices(string securityId, IEnumerable<SecurityPerformanceIntradayPrice> prices)
    {
        var list = prices.ToList();
        _intradayPrices.RemoveAll(p => p.SecurityId == securityId);
        _intradayPrices.AddRange(list);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM security_performance_intraday_prices WHERE security_id = $sec";
                del.Parameters.AddWithValue("$sec", securityId);
                await del.ExecuteNonQueryAsync();
            }

            if (list.Count > 0)
            {
                await using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT OR REPLACE INTO security_performance_intraday_prices (security_id, timestamp, price) VALUES ($sec, $ts, $p)";
                var pSec = ins.Parameters.Add("$sec", SqliteType.Text);
                var pTs = ins.Parameters.Add("$ts", SqliteType.Integer);
                var pP = ins.Parameters.Add("$p", SqliteType.Integer);
                foreach (var item in list)
                {
                    pSec.Value = item.SecurityId;
                    pTs.Value = item.Timestamp;
                    pP.Value = item.Price;
                    await ins.ExecuteNonQueryAsync();
                }
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void UpsertPerformanceMetadata(SecurityPerformanceMetadata meta)
    {
        _performanceMetadata[meta.SecurityId] = meta;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO security_performance_metadata (security_id, inception_date, cache_version) VALUES ($sec, $inc, $ver)";
            cmd.Parameters.AddWithValue("$sec", meta.SecurityId);
            cmd.Parameters.AddWithValue("$inc", meta.InceptionDate);
            cmd.Parameters.AddWithValue("$ver", (object?)meta.CacheVersion ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    #endregion

    private void NotifyAll()
    {
        Changed?.Invoke();
        DataMutated?.Invoke();
    }
}
