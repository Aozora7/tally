using System.Text.Json;
using Tally.Core.Models;
using Tally.Core.Persistence;
using Tally.Core.Stores;

namespace Tally.Tests;

public sealed class PersistenceAndStoreTests : IDisposable
{
    private readonly string _tempDir;

    public PersistenceAndStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "tally-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup race
        }
    }

    private (TallyDataService Data, SqliteWriteQueue Queue, string DbPath) CreateHarness()
    {
        var dbPath = Path.Combine(_tempDir, $"{Guid.NewGuid():N}.db");
        var db = new TallyDatabase(dbPath);
        var queue = new SqliteWriteQueue(db);
        var settings = new SettingsStore(queue);
        var finance = new FinanceStore(queue);
        var securities = new SecuritiesStore(queue);
        var data = new TallyDataService(queue, settings, finance, securities);
        return (data, queue, dbPath);
    }

    [Fact]
    public void StateSerializer_SkipsLegacyUnknownProperties_AndHandlesV1OptionalArrays()
    {
        var v1Json = """
        {
          "version": 1,
          "exportedAt": "2026-01-01T00:00:00.000Z",
          "categories": [
            { "id": "c1", "name": "Salary", "type": "Income", "sortOrder": 0, "excludeFromReports": false, "frequency": "monthly" }
          ],
          "accounts": [
            { "id": "a1", "name": "Checking", "isDefault": true }
          ],
          "triageTransactions": [],
          "transactions": [
            { "id": "t1", "date": "2026-01-01", "amount": 50000, "description": "Paycheck", "accountId": "a1", "categoryId": "c1" }
          ],
          "rules": [],
          "settings": [
            { "key": "backupCount", "value": 7 },
            { "key": "privacyMode", "value": false }
          ]
        }
        """;

        var state = StateSerializer.Deserialize(v1Json);
        Assert.Equal(1, state.Version);
        Assert.Single(state.Categories);
        Assert.Equal(CategoryType.Income, state.Categories[0].Type);
        Assert.Null(state.Securities);
        Assert.Equal("7", state.Settings!.First(s => s.Key == "backupCount").Value);
        Assert.Equal("false", state.Settings!.First(s => s.Key == "privacyMode").Value);
    }

    [Fact]
    public void StateSerializer_OmitsNulls_StripsSensitiveSettings_AndUsesExactWireNames()
    {
        var state = new ExportedState
        {
            Version = 3,
            ExportedAt = "2026-05-01T12:00:00.000Z",
            Categories = [new Category { Id = "c1", Name = "Food", Type = CategoryType.Cyclical, SortOrder = 0 }],
            Accounts = [new Account { Id = "a1", Name = "Main", IsDefault = true }],
            Transactions = [new Transaction { Id = "t1", Date = "2026-05-01", Amount = -1250, Description = "Lunch", AccountId = "a1", CategoryId = "c1" }],
            Settings =
            [
                new SettingEntry { Key = "currency", Value = "$" },
                new SettingEntry { Key = "google_client_secret", Value = "super-secret" },
                new SettingEntry { Key = "google_refresh_token", Value = "refresh-tok" }
            ],
            SecurityPriceCache =
            [
                new SecurityPriceCacheEntry { Id = "s1_2026-05", SecurityId = "s1", YearMonth = "2026-05", Price = 1234500, Final = true }
            ]
        };

        var json = StateSerializer.Serialize(state, indented: false);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(3, root.GetProperty("version").GetInt32());
        Assert.Equal("Cyclical", root.GetProperty("categories")[0].GetProperty("type").GetString());

        var txn = root.GetProperty("transactions")[0];
        Assert.False(txn.TryGetProperty("transferAccountId", out _));
        Assert.False(txn.TryGetProperty("groupId", out _));

        var settings = root.GetProperty("settings").EnumerateArray().ToList();
        Assert.Single(settings);
        Assert.Equal("currency", settings[0].GetProperty("key").GetString());

        var cacheEntry = root.GetProperty("securityPriceCache")[0];
        Assert.True(cacheEntry.GetProperty("final").GetBoolean());
    }

    [Fact]
    public async Task StoreInvariants_DefaultAccount_DeleteGuard_Exclusivity_AndPriceCacheMerge()
    {
        var (data, queue, _) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        // Default account uniqueness
        var a1 = data.Finance.AddAccount("Checking", isDefault: true);
        var a2 = data.Finance.AddAccount("Savings", isDefault: true);
        Assert.False(data.Finance.Accounts.First(a => a.Id == a1.Id).IsDefault);
        Assert.True(data.Finance.Accounts.First(a => a.Id == a2.Id).IsDefault);

        // Category & Transaction
        var cat = data.Finance.AddCategory("Food", CategoryType.Cyclical);
        var txn = new Transaction
        {
            Id = Guid.NewGuid().ToString(),
            Date = "2026-03-10",
            Amount = -1500,
            Description = "Groceries",
            AccountId = a1.Id,
            CategoryId = cat.Id
        };
        data.Finance.AddTransaction(txn);

        // Delete account guard
        Assert.False(data.Finance.CanDeleteAccount(a1.Id));
        Assert.Throws<InvalidOperationException>(() => data.Finance.DeleteAccount(a1.Id));

        // Category/Transfer mutual exclusivity
        Assert.Throws<InvalidOperationException>(() => data.Finance.AddTransaction(txn with
        {
            Id = Guid.NewGuid().ToString(),
            CategoryId = cat.Id,
            TransferAccountId = a2.Id
        }));

        // Security ticker change clears performance caches
        var sec = data.Securities.AddSecurity("AAA.DE");
        data.Securities.ReplaceDailyPerformancePrices(sec.Id, null, null,
        [
            new SecurityPerformancePrice { SecurityId = sec.Id, Date = "2026-01-02", Price = 1000000 }
        ]);
        data.Securities.ReplaceIntradayPerformancePrices(sec.Id,
        [
            new SecurityPerformanceIntradayPrice { SecurityId = sec.Id, Timestamp = 1700000000, Price = 1005000 }
        ]);
        data.Securities.UpsertPerformanceMetadata(new SecurityPerformanceMetadata
        {
            SecurityId = sec.Id,
            InceptionDate = "2020-01-01",
            CacheVersion = 3
        });

        data.Securities.UpdateSecurity(sec with { Ticker = "BBB.DE" });
        Assert.Empty(data.Securities.SecurityPerformancePrices);
        Assert.Empty(data.Securities.SecurityPerformanceIntradayPrices);
        Assert.Null(data.Securities.GetPerformanceMetadata(sec.Id));

        // Monthly price cache merge: final=false MUST NOT overwrite final=true in memory OR SQLite
        data.Securities.SetSecurityPriceEntries(
        [
            new SecurityPriceCacheEntry { Id = $"{sec.Id}_2026-02", SecurityId = sec.Id, YearMonth = "2026-02", Price = 200000, Final = true }
        ]);
        data.Securities.SetSecurityPriceEntries(
        [
            new SecurityPriceCacheEntry { Id = $"{sec.Id}_2026-02", SecurityId = sec.Id, YearMonth = "2026-02", Price = 999999, Final = false }
        ]);
        Assert.Equal(200000, data.Securities.GetPriceCacheEntry(sec.Id, "2026-02")!.Price);
        Assert.True(data.Securities.GetPriceCacheEntry(sec.Id, "2026-02")!.Final);

        // Reload from SQLite to confirm persistence consistency
        await data.FlushAsync();
        await data.LoadAllAsync();
        Assert.Equal(200000, data.Securities.GetPriceCacheEntry(sec.Id, "2026-02")!.Price);
        Assert.True(data.Securities.GetPriceCacheEntry(sec.Id, "2026-02")!.Final);
        Assert.Empty(data.Securities.SecurityPerformancePrices);
    }

    [Fact]
    public async Task ImportFullState_PreservesSensitiveSettings_AndReloadsAllThreeStores()
    {
        var (data, queue, _) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        data.Settings.SetGoogleCredentials("my-client-id", "my-client-secret");
        data.Settings.SetGoogleTokens("access-123", "refresh-456", 9999999999999);
        await data.FlushAsync();

        var incoming = new ExportedState
        {
            Version = 3,
            ExportedAt = "2026-06-01T00:00:00.000Z",
            Categories = [new Category { Id = "c1", Name = "Income", Type = CategoryType.Income, SortOrder = 0 }],
            Accounts = [new Account { Id = "a1", Name = "Main", IsDefault = true }],
            Settings =
            [
                new SettingEntry { Key = "currency", Value = "€" },
                new SettingEntry { Key = "fontSize", Value = "lg" },
                new SettingEntry { Key = "google_client_secret", Value = "evil-overwrite" }
            ],
            Securities = [new Security { Id = "s1", Ticker = "TEST.AS" }]
        };

        await data.ImportFullStateAsync(incoming);

        Assert.Equal("€", data.Settings.Currency);
        Assert.Equal("lg", data.Settings.FontSize);
        Assert.Equal("my-client-id", data.Settings.GoogleClientId);
        Assert.Equal("my-client-secret", data.Settings.GoogleClientSecret);
        Assert.Equal("refresh-456", data.Settings.GoogleRefreshToken);
        Assert.Single(data.Finance.Categories);
        Assert.Single(data.Securities.Securities);
    }

    [Fact]
    public async Task OptionalLocalBackup_LosslessRoundTripThroughSqlite()
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var backupPath = Path.Combine(repoRoot, "data", "finance-backup-2026-12-12.json");
        if (!File.Exists(backupPath))
        {
            return; // Skip gracefully when local data fixture is absent
        }

        var originalJson = await File.ReadAllTextAsync(backupPath);
        var original = StateSerializer.Deserialize(originalJson);

        var (data, queue, _) = CreateHarness();
        await using var _ = queue;
        await data.LoadAllAsync();

        await data.ImportFullStateAsync(original);

        var exported = data.BuildExportedState(includeSensitiveSettings: false);
        var roundTrippedJson = StateSerializer.Serialize(exported, indented: false);
        var roundTripped = StateSerializer.Deserialize(roundTrippedJson);

        Assert.Equal(original.Categories.Count, roundTripped.Categories.Count);
        Assert.Equal(original.Accounts.Count, roundTripped.Accounts.Count);
        Assert.Equal(original.TriageTransactions.Count, roundTripped.TriageTransactions.Count);
        Assert.Equal(original.Transactions.Count, roundTripped.Transactions.Count);
        Assert.Equal(original.Rules.Count, roundTripped.Rules.Count);
        Assert.Equal(original.Securities?.Count ?? 0, roundTripped.Securities?.Count ?? 0);
        Assert.Equal(original.SecurityTransactions?.Count ?? 0, roundTripped.SecurityTransactions?.Count ?? 0);
        Assert.Equal(original.SecurityPriceCache?.Count ?? 0, roundTripped.SecurityPriceCache?.Count ?? 0);
        Assert.Equal(original.SecurityPerformancePrices?.Count ?? 0, roundTripped.SecurityPerformancePrices?.Count ?? 0);
        Assert.Equal(original.SecurityPerformanceMetadata?.Count ?? 0, roundTripped.SecurityPerformanceMetadata?.Count ?? 0);
        Assert.Equal(original.SecurityPerformanceIntradayPrices?.Count ?? 0, roundTripped.SecurityPerformanceIntradayPrices?.Count ?? 0);

        // Assert exact known fixture counts from implementation plan
        Assert.Equal(9, roundTripped.Categories.Count);
        Assert.Equal(4, roundTripped.Accounts.Count);
        Assert.Equal(2141, roundTripped.Transactions.Count);
        Assert.Equal(12, roundTripped.Rules.Count);
        Assert.Equal(11, roundTripped.Securities!.Count);
        Assert.Equal(278, roundTripped.SecurityTransactions!.Count);
        Assert.Equal(792, roundTripped.SecurityPriceCache!.Count);
        Assert.Equal(6550, roundTripped.SecurityPerformancePrices!.Count);
        Assert.Equal(1312, roundTripped.SecurityPerformanceIntradayPrices!.Count);

        // Verify sensitive keys never appear in exported settings
        Assert.DoesNotContain(roundTripped.Settings!, s => StateSerializer.SensitiveSettingKeys.Contains(s.Key));
    }
}
