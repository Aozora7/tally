using System.Text.Json;
using System.Text.Json.Serialization;
using Tally.Core.Models;

namespace Tally.Core.Persistence;

public static class StateSerializer
{
    public static readonly HashSet<string> SensitiveSettingKeys = new(StringComparer.Ordinal)
    {
        "google_client_id",
        "google_client_secret",
        "google_refresh_token",
        "google_access_token",
        "google_token_expires_at",
    };

    private static readonly JsonSerializerOptions PrettyOptions = CreateOptions(indented: true);
    private static readonly JsonSerializerOptions CompactOptions = CreateOptions(indented: false);

    private static JsonSerializerOptions CreateOptions(bool indented) => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true,
        WriteIndented = indented,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    public static string Serialize(ExportedState state, bool indented = true)
    {
        var sanitized = state with
        {
            Version = 3,
            Settings = state.Settings?
                .Where(s => !SensitiveSettingKeys.Contains(s.Key))
                .ToList()
        };

        return JsonSerializer.Serialize(sanitized, indented ? PrettyOptions : CompactOptions);
    }

    public static ExportedState Deserialize(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidDataException("Backup JSON is empty.");
        }

        var state = JsonSerializer.Deserialize<ExportedState>(json, CompactOptions)
            ?? throw new InvalidDataException("Failed to deserialize backup JSON.");

        Validate(state);
        return state;
    }

    public static void Validate(ExportedState state)
    {
        if (state.Version < 1)
        {
            throw new InvalidDataException($"Unsupported backup version: {state.Version}.");
        }

        if (string.IsNullOrWhiteSpace(state.ExportedAt))
        {
            throw new InvalidDataException("Backup JSON is missing required 'exportedAt' timestamp.");
        }

        if (state.Categories is null ||
            state.Accounts is null ||
            state.TriageTransactions is null ||
            state.Transactions is null ||
            state.Rules is null)
        {
            throw new InvalidDataException("Backup JSON is missing one or more required collections.");
        }
    }

    public static bool IsEmptyState(ExportedState state)
    {
        return state.Categories.Count == 0
            && state.Accounts.Count == 0
            && state.Transactions.Count == 0
            && state.TriageTransactions.Count == 0
            && state.Rules.Count == 0
            && (state.Securities is null || state.Securities.Count == 0)
            && (state.SecurityTransactions is null || state.SecurityTransactions.Count == 0);
    }
}
