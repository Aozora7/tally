using System.Globalization;
using Tally.Core.Models;

namespace Tally.Core.Domain;

public static class SecuritiesMath
{
    public const long UnitsMultiplier = 10_000L;
    public const long PriceMultiplier = 10_000L;

    public static long ToScaledUnits(decimal units) =>
        (long)Math.Round(units * UnitsMultiplier, MidpointRounding.AwayFromZero);

    public static long ToScaledPrice(decimal price) =>
        (long)Math.Round(price * PriceMultiplier, MidpointRounding.AwayFromZero);

    public static decimal FromScaledUnits(long units) => units / (decimal)UnitsMultiplier;
    public static decimal FromScaledPrice(long price) => price / (decimal)PriceMultiplier;

    public static string UnitsToDisplay(long units, bool privacyMode = false)
    {
        if (privacyMode) return "XXXX";
        return (units / (decimal)UnitsMultiplier).ToString("0.####", CultureInfo.InvariantCulture);
    }

    public static string PriceToDisplay(long price, string symbol = "$")
    {
        var isNeg = price < 0;
        var abs = Math.Abs(price);
        var whole = abs / PriceMultiplier;
        var frac = abs % PriceMultiplier;
        return $"{(isNeg ? "-" : "")}{symbol}{whole.ToString("N0", CultureInfo.InvariantCulture)}.{frac:D4}";
    }

    public static long TxnCostCents(SecurityTransaction t)
    {
        var valueDollars = (t.Units / 10_000m) * (t.PricePerUnit / 10_000m) + (t.Fees / 10_000m);
        return (long)Math.Round(valueDollars * 100m, MidpointRounding.AwayFromZero);
    }

    public static long TxnProceedsCents(SecurityTransaction t)
    {
        var valueDollars = (t.Units / 10_000m) * (t.PricePerUnit / 10_000m) - (t.Fees / 10_000m);
        return (long)Math.Round(valueDollars * 100m, MidpointRounding.AwayFromZero);
    }

    public static long TxnTotalCents(SecurityTransaction t) =>
        t.Type == SecurityTransactionType.Buy ? TxnCostCents(t) : TxnProceedsCents(t);

    public static long HoldingValueCents(long units, long price)
    {
        var valueDollars = (units / 10_000m) * (price / 10_000m);
        return (long)Math.Round(valueDollars * 100m, MidpointRounding.AwayFromZero);
    }

    public static Dictionary<string, long> ComputeCurrentUnitsBySecurity(IEnumerable<SecurityTransaction> trades)
    {
        var units = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var t in trades)
        {
            var delta = t.Type == SecurityTransactionType.Buy ? t.Units : -t.Units;
            units[t.SecurityId] = units.TryGetValue(t.SecurityId, out var cur) ? cur + delta : delta;
        }
        return units;
    }
}
