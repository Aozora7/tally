using System.Globalization;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record ParsedTradeRow(
    int RowNumber,
    string Date,
    SecurityTransactionType Type,
    string Ticker,
    long Units,
    long PricePerUnit,
    long Fees);

public sealed record TradeCsvError(int RowNumber, string Message);

public sealed record SecuritiesCsvParseResult(
    IReadOnlyList<ParsedTradeRow> ValidRows,
    IReadOnlyList<TradeCsvError> Errors,
    IReadOnlyList<string> NewTickers);

public static class SecuritiesCsvParser
{
    public static SecuritiesCsvParseResult Parse(string content, IEnumerable<Security> existingSecurities)
    {
        var delimiter = BankCsvParser.DetectDelimiter(content);
        var rawRows = BankCsvParser.ReadRawRows(content, delimiter);
        var valid = new List<ParsedTradeRow>();
        var errors = new List<TradeCsvError>();

        if (rawRows.Count < 2)
        {
            errors.Add(new TradeCsvError(0, "File must contain a header row and at least one trade row."));
            return new SecuritiesCsvParseResult(valid, errors, []);
        }

        var headers = rawRows[0].Select(h => h.Trim()).ToArray();
        int FindCol(string name)
        {
            var exact = Array.FindIndex(headers, h => string.Equals(h, name, StringComparison.Ordinal));
            if (exact >= 0) return exact;
            return Array.FindIndex(headers, h => string.Equals(h, name, StringComparison.OrdinalIgnoreCase));
        }

        int dateCol = FindCol("Date");
        int typeCol = FindCol("Type");
        int stockCol = FindCol("Stock");
        int unitsCol = FindCol("Units");
        int priceCol = FindCol("Price");
        int feesCol = FindCol("Fees");

        if (dateCol < 0 || typeCol < 0 || stockCol < 0 || unitsCol < 0 || priceCol < 0)
        {
            errors.Add(new TradeCsvError(1, "Missing required headers. Expected: Date, Type, Stock, Units, Price (optional: Fees)."));
            return new SecuritiesCsvParseResult(valid, errors, []);
        }

        var knownTickers = existingSecurities
            .Select(s => s.Ticker)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newTickers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 1; i < rawRows.Count; i++)
        {
            var row = rawRows[i];
            int rowNum = i + 1;

            string Get(int col) => col >= 0 && col < row.Length ? row[col].Trim() : string.Empty;

            var date = BankCsvParser.ParseDate(Get(dateCol));
            if (date is null)
            {
                errors.Add(new TradeCsvError(rowNum, $"Invalid date '{Get(dateCol)}'."));
                continue;
            }

            var typeRaw = Get(typeCol);
            SecurityTransactionType tradeType;
            if (string.Equals(typeRaw, "buy", StringComparison.OrdinalIgnoreCase))
                tradeType = SecurityTransactionType.Buy;
            else if (string.Equals(typeRaw, "sell", StringComparison.OrdinalIgnoreCase))
                tradeType = SecurityTransactionType.Sell;
            else
            {
                errors.Add(new TradeCsvError(rowNum, $"Invalid trade type '{typeRaw}'. Expected Buy or Sell."));
                continue;
            }

            var ticker = Get(stockCol);
            if (string.IsNullOrWhiteSpace(ticker))
            {
                errors.Add(new TradeCsvError(rowNum, "Missing Stock ticker."));
                continue;
            }

            if (!TryParseDecimalFlexible(Get(unitsCol), out var unitsDec) || unitsDec <= 0)
            {
                errors.Add(new TradeCsvError(rowNum, $"Invalid Units '{Get(unitsCol)}'."));
                continue;
            }

            if (!TryParseDecimalFlexible(Get(priceCol), out var priceDec) || priceDec < 0)
            {
                errors.Add(new TradeCsvError(rowNum, $"Invalid Price '{Get(priceCol)}'."));
                continue;
            }

            decimal feesDec = 0m;
            var feesStr = Get(feesCol);
            if (!string.IsNullOrWhiteSpace(feesStr))
            {
                if (!TryParseDecimalFlexible(feesStr, out feesDec) || feesDec < 0)
                {
                    errors.Add(new TradeCsvError(rowNum, $"Invalid Fees '{feesStr}'."));
                    continue;
                }
            }

            if (!knownTickers.Contains(ticker))
            {
                newTickers.Add(ticker);
            }

            valid.Add(new ParsedTradeRow(
                rowNum,
                date,
                tradeType,
                ticker,
                SecuritiesMath.ToScaledUnits(unitsDec),
                SecuritiesMath.ToScaledPrice(priceDec),
                SecuritiesMath.ToScaledPrice(feesDec)));
        }

        return new SecuritiesCsvParseResult(valid, errors, newTickers.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static bool TryParseDecimalFlexible(string raw, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var cleaned = raw.Replace("€", "")
            .Replace("$", "")
            .Replace("£", "")
            .Replace("¥", "")
            .Replace(" ", "")
            .Trim();

        int lastDot = cleaned.LastIndexOf('.');
        int lastComma = cleaned.LastIndexOf(',');

        if (lastDot >= 0 && lastComma >= 0)
        {
            cleaned = lastDot > lastComma
                ? cleaned.Replace(",", "")
                : cleaned.Replace(".", "").Replace(',', '.');
        }
        else if (lastComma >= 0)
        {
            cleaned = cleaned.Replace(',', '.');
        }

        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }
}
