using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public enum BankCsvField
{
    Ignore,
    Date,
    Amount,
    Description
}

public sealed record BankCsvColumnInfo(
    int Index,
    string Header,
    BankCsvField SuggestedField,
    IReadOnlyList<string> SampleValues);

public sealed record BankCsvParseResult(
    string Delimiter,
    int HeaderRowIndex,
    IReadOnlyList<string> Headers,
    IReadOnlyList<string[]> DataRows,
    IReadOnlyList<BankCsvColumnInfo> Columns);

public sealed record BankCsvMappedRow(
    int RowNumber,
    string? Date,
    long? AmountCents,
    string Description,
    bool IsValid,
    bool IsDuplicate,
    string? Error);

public sealed record BankCsvPreviewResult(
    IReadOnlyList<BankCsvMappedRow> ValidNewRows,
    IReadOnlyList<BankCsvMappedRow> DuplicateRows,
    IReadOnlyList<BankCsvMappedRow> InvalidRows);

public static partial class BankCsvParser
{
    private static readonly char[] CandidateDelimiters = [',', '\t', ';', '|'];

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"^\d{2}\.\d{2}\.\d{4}$")]
    private static partial Regex EuDateRegex();

    [GeneratedRegex(@"^\d{1,2}/\d{1,2}/\d{4}$")]
    private static partial Regex UsDateRegex();

    [GeneratedRegex(@"^\d{4}/\d{1,2}/\d{1,2}$")]
    private static partial Regex SlashIsoDateRegex();

    [GeneratedRegex(@"^[€$£¥]?\s*-?\d{1,3}(?:[.,]\d{3})*(?:[.,]\d{2})?\s*[€$£¥]?\s*$")]
    private static partial Regex AmountRegex();

    public static string DetectDelimiter(string content)
    {
        var lines = content.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim('\r'))
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Take(10)
            .ToList();

        if (lines.Count == 0) return ",";

        char bestDelim = ',';
        double bestScore = -1;

        foreach (var delim in CandidateDelimiters)
        {
            var counts = lines.Select(l => CountOutsideQuotes(l, delim)).ToList();
            var maxCount = counts.Max();
            if (maxCount == 0) continue;

            // Prefer delimiter with high column count and consistent counts across rows
            var nonZero = counts.Where(c => c > 0).ToList();
            var avg = nonZero.Average();
            var consistency = nonZero.Count / (double)lines.Count;
            var score = avg * (0.5 + 0.5 * consistency);

            if (score > bestScore)
            {
                bestScore = score;
                bestDelim = delim;
            }
        }

        return bestDelim.ToString();
    }

    private static int CountOutsideQuotes(string line, char delimiter)
    {
        bool inQuotes = false;
        int count = 0;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"')
            {
                inQuotes = !inQuotes;
            }
            else if (!inQuotes && ch == delimiter)
            {
                count++;
            }
        }
        return count;
    }

    public static BankCsvParseResult ParseRaw(string content, string? overrideDelimiter = null)
    {
        var delimiter = overrideDelimiter ?? DetectDelimiter(content);
        var rawRows = ReadRawRows(content, delimiter);

        if (rawRows.Count == 0)
        {
            return new BankCsvParseResult(delimiter, 0, [], [], []);
        }

        // Header row detection: earliest row in first min(rows, 10) with maximum non-empty trimmed cells
        int inspectCount = Math.Min(rawRows.Count, 10);
        int headerIndex = 0;
        int maxNonEmpty = -1;
        for (int i = 0; i < inspectCount; i++)
        {
            int nonEmpty = rawRows[i].Count(c => !string.IsNullOrWhiteSpace(c));
            if (nonEmpty > maxNonEmpty)
            {
                maxNonEmpty = nonEmpty;
                headerIndex = i;
            }
        }

        var headers = rawRows[headerIndex]
            .Select((h, idx) => string.IsNullOrWhiteSpace(h) ? $"Column {idx + 1}" : h.Trim())
            .ToArray();

        var dataRows = new List<string[]>();
        for (int i = headerIndex + 1; i < rawRows.Count; i++)
        {
            var row = rawRows[i];
            if (row.Length >= headers.Length - 1 && row.Any(c => !string.IsNullOrWhiteSpace(c)))
            {
                dataRows.Add(row);
            }
        }

        var columns = new List<BankCsvColumnInfo>(headers.Length);
        for (int col = 0; col < headers.Length; col++)
        {
            var samples = new List<string>();
            foreach (var row in dataRows)
            {
                if (col < row.Length && !string.IsNullOrWhiteSpace(row[col]))
                {
                    samples.Add(row[col].Trim());
                    if (samples.Count >= 10) break;
                }
            }

            var suggested = ClassifyColumn(samples);
            columns.Add(new BankCsvColumnInfo(col, headers[col], suggested, samples.Take(3).ToList()));
        }

        return new BankCsvParseResult(delimiter, headerIndex, headers, dataRows, columns);
    }

    public static List<string[]> ReadRawRows(string content, string delimiter)
    {
        var rows = new List<string[]>();
        if (string.IsNullOrEmpty(content)) return rows;

        char delimChar = delimiter.Length > 0 ? delimiter[0] : ',';
        var currentRow = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        int i = 0;
        // Strip UTF-8 BOM if present
        if (content.Length > 0 && content[0] == '\uFEFF') i = 1;

        while (i < content.Length)
        {
            char c = content[i];

            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;
                    }
                }
                else
                {
                    field.Append(c);
                    i++;
                }
            }
            else
            {
                if (c == '"' && field.Length == 0)
                {
                    inQuotes = true;
                    i++;
                }
                else if (c == delimChar)
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                    i++;
                }
                else if (c == '\r' || c == '\n')
                {
                    currentRow.Add(field.ToString());
                    field.Clear();
                    if (currentRow.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                    {
                        rows.Add(currentRow.ToArray());
                    }
                    currentRow.Clear();

                    if (c == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i += 2;
                    else i++;
                }
                else
                {
                    field.Append(c);
                    i++;
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString());
            if (currentRow.Any(cell => !string.IsNullOrWhiteSpace(cell)))
            {
                rows.Add(currentRow.ToArray());
            }
        }

        return rows;
    }

    private static BankCsvField ClassifyColumn(IReadOnlyList<string> samples)
    {
        if (samples.Count == 0) return BankCsvField.Description;

        int dateHits = samples.Count(IsDateCandidate);
        int amountHits = samples.Count(IsAmountCandidate);

        double dateScore = dateHits / (double)samples.Count;
        double amountScore = amountHits / (double)samples.Count;

        if (dateScore > 0.7 && dateScore >= amountScore) return BankCsvField.Date;
        if (amountScore > 0.7) return BankCsvField.Amount;
        return BankCsvField.Description;
    }

    private static bool IsDateCandidate(string value) =>
        IsoDateRegex().IsMatch(value) ||
        EuDateRegex().IsMatch(value) ||
        UsDateRegex().IsMatch(value) ||
        SlashIsoDateRegex().IsMatch(value);

    private static bool IsAmountCandidate(string value) =>
        AmountRegex().IsMatch(value);

    public static string? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();

        // 1. DD.MM.YYYY
        if (EuDateRegex().IsMatch(s))
        {
            var parts = s.Split('.');
            if (TryBuildIso(parts[2], parts[1], parts[0], out var iso)) return iso;
            return null;
        }

        // 2. M/D/YYYY (US order)
        if (UsDateRegex().IsMatch(s))
        {
            var parts = s.Split('/');
            if (TryBuildIso(parts[2], parts[0], parts[1], out var iso)) return iso;
            return null;
        }

        // 3. YYYY-MM-DD
        if (IsoDateRegex().IsMatch(s))
        {
            var parts = s.Split('-');
            if (TryBuildIso(parts[0], parts[1], parts[2], out var iso)) return iso;
            return null;
        }

        // 4. YYYY/M/D
        if (SlashIsoDateRegex().IsMatch(s))
        {
            var parts = s.Split('/');
            if (TryBuildIso(parts[0], parts[1], parts[2], out var iso)) return iso;
            return null;
        }

        return null;
    }

    private static bool TryBuildIso(string yearStr, string monthStr, string dayStr, out string iso)
    {
        iso = string.Empty;
        if (!int.TryParse(yearStr, out var y) ||
            !int.TryParse(monthStr, out var m) ||
            !int.TryParse(dayStr, out var d))
        {
            return false;
        }

        if (y < 1900 || y > 2200 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
        {
            return false;
        }

        iso = $"{y:D4}-{m:D2}-{d:D2}";
        return true;
    }

    public static long? ParseAmountCents(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        // Strip whitespace and currency symbols
        var cleaned = raw.Replace("€", "")
            .Replace("$", "")
            .Replace("£", "")
            .Replace("¥", "")
            .Replace(" ", "")
            .Replace("\u00A0", "")
            .Trim();

        if (cleaned.Length == 0) return null;

        bool negative = false;
        if (cleaned.StartsWith('-'))
        {
            negative = true;
            cleaned = cleaned[1..];
        }
        else if (cleaned.StartsWith('+'))
        {
            cleaned = cleaned[1..];
        }

        if (cleaned.Length == 0) return null;

        int lastDot = cleaned.LastIndexOf('.');
        int lastComma = cleaned.LastIndexOf(',');

        string normalized;
        if (lastDot >= 0 && lastComma >= 0)
        {
            // Both appear: rightmost is decimal separator, strip the other
            if (lastDot > lastComma)
            {
                normalized = cleaned.Replace(",", "");
            }
            else
            {
                normalized = cleaned.Replace(".", "").Replace(',', '.');
            }
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            char sep = lastDot >= 0 ? '.' : ',';
            int lastIdx = Math.Max(lastDot, lastComma);
            int count = cleaned.Count(c => c == sep);
            int digitsAfter = cleaned.Length - lastIdx - 1;

            if (count == 1 && digitsAfter is 1 or 2)
            {
                // Decimal separator
                normalized = sep == ',' ? cleaned.Replace(',', '.') : cleaned;
            }
            else if (digitsAfter == 3 && (count > 1 || IsThousandsGrouped(cleaned, sep)))
            {
                // Thousands separator (e.g., 1,234 or 1.234.567)
                normalized = cleaned.Replace(sep.ToString(), "");
            }
            else
            {
                // General decimal (e.g., 10.1234 or single sep with >2 digits not matching thousands)
                normalized = sep == ',' ? cleaned.Replace(',', '.') : cleaned;
            }
        }
        else
        {
            normalized = cleaned;
        }

        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var val))
        {
            return null;
        }

        if (negative) val = -val;
        return (long)Math.Round(val * 100m, MidpointRounding.AwayFromZero);
    }

    private static bool IsThousandsGrouped(string s, char sep)
    {
        var parts = s.Split(sep);
        if (parts.Length < 2) return false;
        if (parts[0].Length is < 1 or > 3 || !parts[0].All(char.IsDigit)) return false;
        for (int i = 1; i < parts.Length; i++)
        {
            if (parts[i].Length != 3 || !parts[i].All(char.IsDigit)) return false;
        }
        return true;
    }

    public static string BuildDedupKey(string date, long amountCents, string description) =>
        $"{date}|{amountCents}|{description.Trim().ToLowerInvariant()}";

    public static BankCsvPreviewResult MapAndPreview(
        IReadOnlyList<string[]> dataRows,
        IReadOnlyList<BankCsvField> columnMapping,
        IEnumerable<TriageTransaction> existingTriage,
        IEnumerable<Transaction> existingTransactions)
    {
        int dateCol = -1;
        int amountCol = -1;
        var descCols = new List<int>();

        for (int i = 0; i < columnMapping.Count; i++)
        {
            switch (columnMapping[i])
            {
                case BankCsvField.Date when dateCol < 0:
                    dateCol = i;
                    break;
                case BankCsvField.Amount when amountCol < 0:
                    amountCol = i;
                    break;
                case BankCsvField.Description:
                    descCols.Add(i);
                    break;
                case BankCsvField.Ignore:
                default:
                    // Explicitly ignored (fixes v1 bug)
                    break;
            }
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in existingTriage)
            seenKeys.Add(BuildDedupKey(t.Date, t.Amount, t.Description));
        foreach (var t in existingTransactions)
            seenKeys.Add(BuildDedupKey(t.Date, t.Amount, t.Description));

        var validNew = new List<BankCsvMappedRow>();
        var duplicates = new List<BankCsvMappedRow>();
        var invalid = new List<BankCsvMappedRow>();

        for (int i = 0; i < dataRows.Count; i++)
        {
            var row = dataRows[i];
            var rawDate = dateCol >= 0 && dateCol < row.Length ? row[dateCol] : null;
            var rawAmount = amountCol >= 0 && amountCol < row.Length ? row[amountCol] : null;

            var descParts = new List<string>();
            foreach (var col in descCols)
            {
                if (col < row.Length && !string.IsNullOrWhiteSpace(row[col]))
                {
                    descParts.Add(row[col].Trim());
                }
            }
            var description = string.Join(" | ", descParts);

            var parsedDate = ParseDate(rawDate);
            var parsedAmount = ParseAmountCents(rawAmount);

            if (parsedDate is null || parsedAmount is null)
            {
                var err = parsedDate is null && parsedAmount is null
                    ? "Invalid date and amount"
                    : parsedDate is null
                        ? $"Invalid date: '{rawDate}'"
                        : $"Invalid amount: '{rawAmount}'";

                invalid.Add(new BankCsvMappedRow(i + 1, parsedDate, parsedAmount, description, false, false, err));
                continue;
            }

            var key = BuildDedupKey(parsedDate, parsedAmount.Value, description);
            if (!seenKeys.Add(key))
            {
                duplicates.Add(new BankCsvMappedRow(i + 1, parsedDate, parsedAmount, description, true, true, "Duplicate"));
                continue;
            }

            validNew.Add(new BankCsvMappedRow(i + 1, parsedDate, parsedAmount, description, true, false, null));
        }

        return new BankCsvPreviewResult(validNew, duplicates, invalid);
    }
}
