using System.Text.Json;
using Tally.Core.Models;
using Tally.Core.Persistence;

namespace Tally.Core.Stores;

public sealed class SettingsStore
{
    private readonly SqliteWriteQueue _writeQueue;
    private readonly Dictionary<string, string> _settings = new(StringComparer.Ordinal);
    private readonly object _lock = new();

    public event Action? Changed;
    public event Action? DataMutated;

    public SettingsStore(SqliteWriteQueue writeQueue)
    {
        _writeQueue = writeQueue;
    }

    public string FontSize => Get("fontSize") is { Length: > 0 } v ? v : "md";

    public double FontScaleFactor => FontSize switch
    {
        "xs" => 0.8,
        "sm" => 0.9,
        "md" => 1.0,
        "lg" => 1.15,
        "xl" => 1.3,
        _ => 1.0
    };

    public string Currency => Get("currency") is { Length: > 0 } v ? v : "$";

    public bool PrivacyMode => string.Equals(Get("privacyMode"), "true", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> AllocationRules
    {
        get
        {
            var raw = Get("allocationRules");
            if (string.IsNullOrWhiteSpace(raw)) return [];
            try
            {
                return JsonSerializer.Deserialize<List<string>>(raw) ?? [];
            }
            catch
            {
                return [];
            }
        }
    }

    public string? LastSyncedAt => Get("lastSyncedAt");
    public string? LastBackupDate => Get("lastBackupDate");

    public int BackupCount
    {
        get
        {
            var raw = Get("backupCount");
            if (int.TryParse(raw, out var count))
            {
                return Math.Clamp(count, 1, 30);
            }
            return 7;
        }
    }

    public static string? EnvGoogleClientId =>
        FirstNonEmpty(
            Environment.GetEnvironmentVariable("TALLY_GOOGLE_CLIENT_ID"),
            Environment.GetEnvironmentVariable("VITE_GOOGLE_CLIENT_ID"));

    public static string? EnvGoogleClientSecret =>
        FirstNonEmpty(
            Environment.GetEnvironmentVariable("TALLY_GOOGLE_CLIENT_SECRET"),
            Environment.GetEnvironmentVariable("VITE_GOOGLE_CLIENT_SECRET"));

    public bool HasEnvGoogleCredentials =>
        !string.IsNullOrWhiteSpace(EnvGoogleClientId) && !string.IsNullOrWhiteSpace(EnvGoogleClientSecret);

    public string? GoogleClientId => EnvGoogleClientId ?? Get("google_client_id");
    public string? GoogleClientSecret => EnvGoogleClientSecret ?? Get("google_client_secret");
    public string? GoogleRefreshToken => Get("google_refresh_token");
    public string? GoogleAccessToken => Get("google_access_token");
    public string? GoogleTokenExpiresAt => Get("google_token_expires_at");

    public bool IsGoogleDriveConnected => !string.IsNullOrWhiteSpace(GoogleRefreshToken);

    public string? Get(string key)
    {
        lock (_lock)
        {
            return _settings.TryGetValue(key, out var val) ? val : null;
        }
    }

    public List<SettingEntry> GetAll(bool includeSensitive = true)
    {
        lock (_lock)
        {
            return _settings
                .Where(kv => includeSensitive || !StateSerializer.SensitiveSettingKeys.Contains(kv.Key))
                .Select(kv => new SettingEntry { Key = kv.Key, Value = kv.Value })
                .ToList();
        }
    }

    public void LoadFromState(IEnumerable<SettingEntry>? entries)
    {
        lock (_lock)
        {
            _settings.Clear();
            if (entries is not null)
            {
                foreach (var entry in entries)
                {
                    _settings[entry.Key] = entry.Value;
                }
            }
        }
        Changed?.Invoke();
    }

    public void Set(string key, string value, bool triggerSync = true)
    {
        lock (_lock)
        {
            _settings[key] = value;
        }

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO settings (key, value) VALUES ($k, $v)";
            cmd.Parameters.AddWithValue("$k", key);
            cmd.Parameters.AddWithValue("$v", value);
            await cmd.ExecuteNonQueryAsync();
        });

        Changed?.Invoke();

        if (triggerSync &&
            !StateSerializer.SensitiveSettingKeys.Contains(key) &&
            key is not ("lastSyncedAt" or "lastBackupDate"))
        {
            DataMutated?.Invoke();
        }
    }

    public void Delete(string key, bool triggerSync = true)
    {
        bool removed;
        lock (_lock)
        {
            removed = _settings.Remove(key);
        }

        if (!removed) return;

        _writeQueue.Enqueue(async conn =>
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM settings WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            await cmd.ExecuteNonQueryAsync();
        });

        Changed?.Invoke();

        if (triggerSync &&
            !StateSerializer.SensitiveSettingKeys.Contains(key) &&
            key is not ("lastSyncedAt" or "lastBackupDate"))
        {
            DataMutated?.Invoke();
        }
    }

    public void SetFontSize(string size) => Set("fontSize", size);
    public void SetCurrency(string symbol) => Set("currency", string.IsNullOrWhiteSpace(symbol) ? "$" : symbol);
    public void SetPrivacyMode(bool enabled) => Set("privacyMode", enabled ? "true" : "false");
    public void TogglePrivacyMode() => SetPrivacyMode(!PrivacyMode);
    public void SetAllocationRules(IEnumerable<string> rules) =>
        Set("allocationRules", JsonSerializer.Serialize(rules.ToList()));
    public void SetBackupCount(int count) => Set("backupCount", Math.Clamp(count, 1, 30).ToString());

    public void SetLastSyncedAt(string isoUtc) => Set("lastSyncedAt", isoUtc, triggerSync: false);
    public void SetLastBackupDate(string yyyyMmDd) => Set("lastBackupDate", yyyyMmDd, triggerSync: false);

    public void SetGoogleCredentials(string clientId, string clientSecret)
    {
        Set("google_client_id", clientId.Trim(), triggerSync: false);
        Set("google_client_secret", clientSecret.Trim(), triggerSync: false);
    }

    public void SetGoogleTokens(string accessToken, string? refreshToken, long expiresAtMs)
    {
        Set("google_access_token", accessToken, triggerSync: false);
        if (!string.IsNullOrWhiteSpace(refreshToken))
        {
            Set("google_refresh_token", refreshToken, triggerSync: false);
        }
        Set("google_token_expires_at", expiresAtMs.ToString(), triggerSync: false);
    }

    public void ClearGoogleTokens()
    {
        Delete("google_access_token", triggerSync: false);
        Delete("google_refresh_token", triggerSync: false);
        Delete("google_token_expires_at", triggerSync: false);
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
