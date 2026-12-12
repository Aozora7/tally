using Microsoft.Data.Sqlite;
using Tally.Core.Models;
using Tally.Core.Persistence;

namespace Tally.Core.Stores;

public sealed class FinanceStore
{
    private readonly SqliteWriteQueue _writeQueue;
    private readonly List<Category> _categories = [];
    private readonly List<Account> _accounts = [];
    private readonly List<TriageTransaction> _triageTransactions = [];
    private readonly List<Transaction> _transactions = [];
    private readonly List<Rule> _rules = [];

    public event Action? Changed;
    public event Action? TriageChanged;
    public event Action? DataMutated;

    public FinanceStore(SqliteWriteQueue writeQueue)
    {
        _writeQueue = writeQueue;
    }

    public IReadOnlyList<Category> Categories => _categories;
    public IReadOnlyList<Account> Accounts => _accounts;
    public IReadOnlyList<TriageTransaction> TriageTransactions => _triageTransactions;
    public IReadOnlyList<Transaction> Transactions => _transactions;
    public IReadOnlyList<Rule> Rules => _rules;

    public Account? DefaultAccount => _accounts.FirstOrDefault(a => a.IsDefault) ?? _accounts.FirstOrDefault();

    public void LoadFromState(ExportedState state)
    {
        _categories.Clear();
        _categories.AddRange(state.Categories.OrderBy(c => c.SortOrder).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase));

        _accounts.Clear();
        _accounts.AddRange(state.Accounts);

        _triageTransactions.Clear();
        _triageTransactions.AddRange(state.TriageTransactions);

        _transactions.Clear();
        _transactions.AddRange(state.Transactions);

        _rules.Clear();
        _rules.AddRange(state.Rules.OrderBy(r => r.SortOrder));

        Changed?.Invoke();
        TriageChanged?.Invoke();
    }

    #region Categories

    public Category AddCategory(string name, CategoryType type, bool excludeFromReports = false)
    {
        var sortOrder = _categories.Count > 0 ? _categories.Max(c => c.SortOrder) + 1 : 0;
        var cat = new Category
        {
            Id = Guid.NewGuid().ToString(),
            Name = name.Trim(),
            Type = type,
            SortOrder = sortOrder,
            ExcludeFromReports = excludeFromReports
        };

        _categories.Add(cat);
        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO categories (id, name, type, sort_order, exclude_from_reports) VALUES ($id, $name, $type, $sort, $excl)";
            cmd.Parameters.AddWithValue("$id", cat.Id);
            cmd.Parameters.AddWithValue("$name", cat.Name);
            cmd.Parameters.AddWithValue("$type", cat.Type.ToString());
            cmd.Parameters.AddWithValue("$sort", cat.SortOrder);
            cmd.Parameters.AddWithValue("$excl", cat.ExcludeFromReports ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
        return cat;
    }

    public void UpdateCategory(Category updated)
    {
        var idx = _categories.FindIndex(c => c.Id == updated.Id);
        if (idx < 0) return;

        var clean = updated with { Name = updated.Name.Trim() };
        _categories[idx] = clean;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE categories SET name = $name, type = $type, sort_order = $sort, exclude_from_reports = $excl WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", clean.Id);
            cmd.Parameters.AddWithValue("$name", clean.Name);
            cmd.Parameters.AddWithValue("$type", clean.Type.ToString());
            cmd.Parameters.AddWithValue("$sort", clean.SortOrder);
            cmd.Parameters.AddWithValue("$excl", clean.ExcludeFromReports ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    public void ReorderCategories(IReadOnlyList<string> orderedIds)
    {
        var map = _categories.ToDictionary(c => c.Id);
        var updated = new List<Category>(_categories.Count);
        int order = 0;
        foreach (var id in orderedIds)
        {
            if (map.Remove(id, out var cat))
            {
                updated.Add(cat with { SortOrder = order++ });
            }
        }
        foreach (var remaining in map.Values)
        {
            updated.Add(remaining with { SortOrder = order++ });
        }

        _categories.Clear();
        _categories.AddRange(updated);

        var snapshot = updated.ToList();
        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE categories SET sort_order = $sort WHERE id = $id";
            var pSort = cmd.Parameters.Add("$sort", SqliteType.Integer);
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            foreach (var c in snapshot)
            {
                pSort.Value = c.SortOrder;
                pId.Value = c.Id;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public int CountCategoryReferences(string categoryId)
    {
        return _transactions.Count(t => t.CategoryId == categoryId) +
               _rules.Count(r => r.ActionCategoryId == categoryId);
    }

    public void DeleteCategory(string id)
    {
        var removed = _categories.RemoveAll(c => c.Id == id);
        if (removed == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM categories WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    #endregion

    #region Accounts

    public Account AddAccount(string name, bool isDefault = false)
    {
        var effectiveDefault = isDefault || _accounts.Count == 0;
        var acc = new Account
        {
            Id = Guid.NewGuid().ToString(),
            Name = name.Trim(),
            IsDefault = effectiveDefault
        };

        if (effectiveDefault)
        {
            for (int i = 0; i < _accounts.Count; i++)
            {
                if (_accounts[i].IsDefault)
                {
                    _accounts[i] = _accounts[i] with { IsDefault = false };
                }
            }
        }

        _accounts.Add(acc);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            if (effectiveDefault)
            {
                await using var clearCmd = conn.CreateCommand();
                clearCmd.Transaction = tx;
                clearCmd.CommandText = "UPDATE accounts SET is_default = 0";
                await clearCmd.ExecuteNonQueryAsync();
            }

            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO accounts (id, name, is_default) VALUES ($id, $name, $def)";
            cmd.Parameters.AddWithValue("$id", acc.Id);
            cmd.Parameters.AddWithValue("$name", acc.Name);
            cmd.Parameters.AddWithValue("$def", acc.IsDefault ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        });

        NotifyAll();
        return acc;
    }

    public void UpdateAccount(Account updated)
    {
        var idx = _accounts.FindIndex(a => a.Id == updated.Id);
        if (idx < 0) return;

        var clean = updated with { Name = updated.Name.Trim() };

        if (clean.IsDefault)
        {
            for (int i = 0; i < _accounts.Count; i++)
            {
                if (i != idx && _accounts[i].IsDefault)
                {
                    _accounts[i] = _accounts[i] with { IsDefault = false };
                }
            }
        }

        _accounts[idx] = clean;

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            if (clean.IsDefault)
            {
                await using var clearCmd = conn.CreateCommand();
                clearCmd.Transaction = tx;
                clearCmd.CommandText = "UPDATE accounts SET is_default = 0 WHERE id != $id";
                clearCmd.Parameters.AddWithValue("$id", clean.Id);
                await clearCmd.ExecuteNonQueryAsync();
            }

            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE accounts SET name = $name, is_default = $def WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", clean.Id);
            cmd.Parameters.AddWithValue("$name", clean.Name);
            cmd.Parameters.AddWithValue("$def", clean.IsDefault ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public bool CanDeleteAccount(string accountId) =>
        !_transactions.Any(t => t.AccountId == accountId || t.TransferAccountId == accountId);

    public int CountAccountReferences(string accountId) =>
        _transactions.Count(t => t.AccountId == accountId || t.TransferAccountId == accountId);

    public void DeleteAccount(string id)
    {
        if (!CanDeleteAccount(id))
        {
            throw new InvalidOperationException("Cannot delete an account that is referenced by existing transactions.");
        }

        var removed = _accounts.RemoveAll(a => a.Id == id);
        if (removed == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM accounts WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    #endregion

    #region Triage Transactions

    public void AddTriageTransactions(IEnumerable<TriageTransaction> items)
    {
        var list = items.ToList();
        if (list.Count == 0) return;

        _triageTransactions.AddRange(list);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO triage_transactions (id, date, amount, description) VALUES ($id, $date, $amt, $desc)";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
            var pAmt = cmd.Parameters.Add("$amt", SqliteType.Integer);
            var pDesc = cmd.Parameters.Add("$desc", SqliteType.Text);
            foreach (var t in list)
            {
                pId.Value = t.Id;
                pDate.Value = t.Date;
                pAmt.Value = t.Amount;
                pDesc.Value = t.Description;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        TriageChanged?.Invoke();
        NotifyAll();
    }

    public void DeleteTriageTransactions(IEnumerable<string> ids)
    {
        var idSet = ids.ToHashSet(StringComparer.Ordinal);
        if (idSet.Count == 0) return;

        var removed = _triageTransactions.RemoveAll(t => idSet.Contains(t.Id));
        if (removed == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM triage_transactions WHERE id = $id";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            foreach (var id in idSet)
            {
                pId.Value = id;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        TriageChanged?.Invoke();
        NotifyAll();
    }

    public void ClearTriage()
    {
        if (_triageTransactions.Count == 0) return;
        _triageTransactions.Clear();

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM triage_transactions";
            await cmd.ExecuteNonQueryAsync();
        });

        TriageChanged?.Invoke();
        NotifyAll();
    }

    #endregion

    #region Transactions

    public void AddTransaction(Transaction txn) => AddTransactions([txn]);

    public void AddTransactions(IEnumerable<Transaction> txns)
    {
        var list = txns.Select(EnforceExclusivity).ToList();
        if (list.Count == 0) return;

        _transactions.AddRange(list);

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO transactions (id, date, amount, description, account_id, category_id, transfer_account_id, group_id) VALUES ($id, $date, $amt, $desc, $acc, $cat, $tr, $grp)";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
            var pAmt = cmd.Parameters.Add("$amt", SqliteType.Integer);
            var pDesc = cmd.Parameters.Add("$desc", SqliteType.Text);
            var pAcc = cmd.Parameters.Add("$acc", SqliteType.Text);
            var pCat = cmd.Parameters.Add("$cat", SqliteType.Text);
            var pTr = cmd.Parameters.Add("$tr", SqliteType.Text);
            var pGrp = cmd.Parameters.Add("$grp", SqliteType.Text);
            foreach (var t in list)
            {
                pId.Value = t.Id;
                pDate.Value = t.Date;
                pAmt.Value = t.Amount;
                pDesc.Value = t.Description;
                pAcc.Value = t.AccountId;
                pCat.Value = (object?)t.CategoryId ?? DBNull.Value;
                pTr.Value = (object?)t.TransferAccountId ?? DBNull.Value;
                pGrp.Value = (object?)t.GroupId ?? DBNull.Value;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void UpdateTransaction(Transaction updated) => UpdateTransactions([updated]);

    public void UpdateTransactions(IEnumerable<Transaction> updatedItems)
    {
        var list = updatedItems.Select(EnforceExclusivity).ToList();
        if (list.Count == 0) return;

        var applied = new List<Transaction>(list.Count);
        var byId = new Dictionary<string, int>(_transactions.Count, StringComparer.Ordinal);
        for (int i = 0; i < _transactions.Count; i++) byId[_transactions[i].Id] = i;

        foreach (var item in list)
        {
            if (byId.TryGetValue(item.Id, out var idx))
            {
                _transactions[idx] = item;
                applied.Add(item);
            }
        }

        if (applied.Count == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE transactions SET date = $date, amount = $amt, description = $desc, account_id = $acc, category_id = $cat, transfer_account_id = $tr, group_id = $grp WHERE id = $id";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            var pDate = cmd.Parameters.Add("$date", SqliteType.Text);
            var pAmt = cmd.Parameters.Add("$amt", SqliteType.Integer);
            var pDesc = cmd.Parameters.Add("$desc", SqliteType.Text);
            var pAcc = cmd.Parameters.Add("$acc", SqliteType.Text);
            var pCat = cmd.Parameters.Add("$cat", SqliteType.Text);
            var pTr = cmd.Parameters.Add("$tr", SqliteType.Text);
            var pGrp = cmd.Parameters.Add("$grp", SqliteType.Text);
            foreach (var t in applied)
            {
                pId.Value = t.Id;
                pDate.Value = t.Date;
                pAmt.Value = t.Amount;
                pDesc.Value = t.Description;
                pAcc.Value = t.AccountId;
                pCat.Value = (object?)t.CategoryId ?? DBNull.Value;
                pTr.Value = (object?)t.TransferAccountId ?? DBNull.Value;
                pGrp.Value = (object?)t.GroupId ?? DBNull.Value;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void DeleteTransaction(string id) => DeleteTransactions([id]);

    public void DeleteTransactions(IEnumerable<string> ids)
    {
        var idSet = ids.ToHashSet(StringComparer.Ordinal);
        if (idSet.Count == 0) return;

        var removed = _transactions.RemoveAll(t => idSet.Contains(t.Id));
        if (removed == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM transactions WHERE id = $id";
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            foreach (var id in idSet)
            {
                pId.Value = id;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void ClearTransactions()
    {
        if (_transactions.Count == 0) return;
        _transactions.Clear();

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM transactions";
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    private static Transaction EnforceExclusivity(Transaction t)
    {
        var catId = string.IsNullOrWhiteSpace(t.CategoryId) ? null : t.CategoryId;
        var trId = string.IsNullOrWhiteSpace(t.TransferAccountId) ? null : t.TransferAccountId;
        if (catId is not null && trId is not null)
        {
            throw new InvalidOperationException("Transaction cannot have both CategoryId and TransferAccountId set.");
        }
        return t with { CategoryId = catId, TransferAccountId = trId };
    }

    #endregion

    #region Rules

    public Rule AddRule(Rule rule)
    {
        var sortOrder = _rules.Count > 0 ? _rules.Max(r => r.SortOrder) + 1 : 0;
        var item = rule with
        {
            Id = string.IsNullOrWhiteSpace(rule.Id) ? Guid.NewGuid().ToString() : rule.Id,
            Name = rule.Name.Trim(),
            SortOrder = sortOrder
        };

        _rules.Add(item);

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO rules (id, name, sort_order, match_pattern, match_min_amount, match_max_amount, match_min_date, match_max_date, action_category_id, action_transfer_account_id, action_delete) VALUES ($id, $name, $sort, $pat, $minA, $maxA, $minD, $maxD, $aCat, $aTr, $aDel)";
            BindRuleParams(cmd, item);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
        return item;
    }

    public void UpdateRule(Rule updated)
    {
        var idx = _rules.FindIndex(r => r.Id == updated.Id);
        if (idx < 0) return;

        var clean = updated with { Name = updated.Name.Trim() };
        _rules[idx] = clean;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE rules SET name = $name, sort_order = $sort, match_pattern = $pat, match_min_amount = $minA, match_max_amount = $maxA, match_min_date = $minD, match_max_date = $maxD, action_category_id = $aCat, action_transfer_account_id = $aTr, action_delete = $aDel WHERE id = $id";
            BindRuleParams(cmd, clean);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    public void ReorderRules(IReadOnlyList<string> orderedIds)
    {
        var map = _rules.ToDictionary(r => r.Id);
        var updated = new List<Rule>(_rules.Count);
        int order = 0;
        foreach (var id in orderedIds)
        {
            if (map.Remove(id, out var rule))
            {
                updated.Add(rule with { SortOrder = order++ });
            }
        }
        foreach (var remaining in map.Values)
        {
            updated.Add(remaining with { SortOrder = order++ });
        }

        _rules.Clear();
        _rules.AddRange(updated);

        var snapshot = updated.ToList();
        _writeQueue.Enqueue(async conn =>
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE rules SET sort_order = $sort WHERE id = $id";
            var pSort = cmd.Parameters.Add("$sort", SqliteType.Integer);
            var pId = cmd.Parameters.Add("$id", SqliteType.Text);
            foreach (var r in snapshot)
            {
                pSort.Value = r.SortOrder;
                pId.Value = r.Id;
                await cmd.ExecuteNonQueryAsync();
            }
            await tx.CommitAsync();
        });

        NotifyAll();
    }

    public void DeleteRule(string id)
    {
        var removed = _rules.RemoveAll(r => r.Id == id);
        if (removed == 0) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM rules WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            await cmd.ExecuteNonQueryAsync();
        });

        NotifyAll();
    }

    private static void BindRuleParams(SqliteCommand cmd, Rule r)
    {
        cmd.Parameters.AddWithValue("$id", r.Id);
        cmd.Parameters.AddWithValue("$name", r.Name);
        cmd.Parameters.AddWithValue("$sort", r.SortOrder);
        cmd.Parameters.AddWithValue("$pat", (object?)r.MatchPattern ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$minA", (object?)r.MatchMinAmount ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$maxA", (object?)r.MatchMaxAmount ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$minD", (object?)r.MatchMinDate ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$maxD", (object?)r.MatchMaxDate ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aCat", (object?)r.ActionCategoryId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aTr", (object?)r.ActionTransferAccountId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$aDel", r.ActionDelete.HasValue ? (r.ActionDelete.Value ? 1 : 0) : DBNull.Value);
    }

    #endregion

    private void NotifyAll()
    {
        Changed?.Invoke();
        DataMutated?.Invoke();
    }
}
