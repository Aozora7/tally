using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tally.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CategoryType
{
    Income,
    Fixed,
    Cyclical,
    Irregular
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SecurityTransactionType
{
    Buy,
    Sell
}

public sealed record Category
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required CategoryType Type { get; init; }
    public int SortOrder { get; init; }
    public bool ExcludeFromReports { get; init; }
}

public sealed record Account
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public bool IsDefault { get; init; }
}

public sealed record TriageTransaction
{
    public required string Id { get; init; }
    public required string Date { get; init; }
    public required long Amount { get; init; }
    public required string Description { get; init; }
}

public sealed record Transaction
{
    public required string Id { get; init; }
    public required string Date { get; init; }
    public required long Amount { get; init; }
    public required string Description { get; init; }
    public required string AccountId { get; init; }
    public string? CategoryId { get; init; }
    public string? TransferAccountId { get; init; }
    public string? GroupId { get; init; }
}

public sealed record Rule
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public int SortOrder { get; init; }
    public string? MatchPattern { get; init; }
    public long? MatchMinAmount { get; init; }
    public long? MatchMaxAmount { get; init; }
    public string? MatchMinDate { get; init; }
    public string? MatchMaxDate { get; init; }
    public string? ActionCategoryId { get; init; }
    public string? ActionTransferAccountId { get; init; }
    public bool? ActionDelete { get; init; }
}

public sealed record SettingEntry
{
    public required string Key { get; init; }

    [JsonConverter(typeof(FlexibleStringConverter))]
    public required string Value { get; init; }
}

public sealed record Security
{
    public required string Id { get; init; }
    public required string Ticker { get; init; }
    public string? Isin { get; init; }
    public string? Label { get; init; }
}

public sealed record SecurityTransaction
{
    public required string Id { get; init; }
    public required string Date { get; init; }
    public required SecurityTransactionType Type { get; init; }
    public required string SecurityId { get; init; }
    public required long Units { get; init; }
    public required long PricePerUnit { get; init; }
    public long Fees { get; init; }
}

public sealed record SecurityPriceCacheEntry
{
    public required string Id { get; init; }
    public required string SecurityId { get; init; }
    public required string YearMonth { get; init; }
    public required long Price { get; init; }

    [JsonPropertyName("final")]
    public bool Final { get; init; }
}

public sealed record SecurityPerformancePrice
{
    public required string SecurityId { get; init; }
    public required string Date { get; init; }
    public required long Price { get; init; }
}

public sealed record SecurityPerformanceMetadata
{
    public required string SecurityId { get; init; }
    public required string InceptionDate { get; init; }
    public int? CacheVersion { get; init; }
}

public sealed record SecurityPerformanceIntradayPrice
{
    public required string SecurityId { get; init; }
    public required long Timestamp { get; init; }
    public required long Price { get; init; }
}

public sealed class FlexibleStringConverter : JsonConverter<string>
{
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType switch
        {
            JsonTokenType.String => reader.GetString() ?? string.Empty,
            JsonTokenType.Number => reader.TryGetInt64(out var l)
                ? l.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : reader.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture),
            JsonTokenType.True => "true",
            JsonTokenType.False => "false",
            JsonTokenType.Null => string.Empty,
            _ => JsonDocument.ParseValue(ref reader).RootElement.GetRawText()
        };
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value);
    }
}
