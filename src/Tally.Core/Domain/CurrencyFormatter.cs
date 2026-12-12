using System.Globalization;

namespace Tally.Core.Domain;

public static class CurrencyFormatter
{
    public static string FormatCents(long cents, string symbol = "$", bool noCents = false, bool privacyMode = false)
    {
        if (privacyMode)
        {
            return $"{symbol}{(noCents ? "XXXX" : "XXXX.XX")}";
        }

        var dollars = cents / 100m;
        return FormatDecimal(dollars, symbol, noCents);
    }

    public static string FormatDollars(double dollars, string symbol = "$", bool noCents = false, bool privacyMode = false)
    {
        if (privacyMode)
        {
            return $"{symbol}{(noCents ? "XXXX" : "XXXX.XX")}";
        }

        if (double.IsNaN(dollars) || double.IsInfinity(dollars))
        {
            return $"{symbol}0";
        }

        return FormatDecimal((decimal)dollars, symbol, noCents);
    }

    public static string FormatDecimal(decimal amount, string symbol = "$", bool noCents = false)
    {
        var rounded = noCents
            ? Math.Round(amount, 0, MidpointRounding.AwayFromZero)
            : Math.Round(amount, 2, MidpointRounding.AwayFromZero);

        var isNegative = rounded < 0;
        var abs = Math.Abs(rounded);
        var formatted = abs.ToString(noCents ? "N0" : "N2", CultureInfo.InvariantCulture);
        return isNegative ? $"-{symbol}{formatted}" : $"{symbol}{formatted}";
    }

    public static string FormatChartAxisTick(double dollars, string symbol = "$", bool privacyMode = false)
    {
        if (privacyMode)
        {
            return $"{symbol}XXXX";
        }

        var isNegative = dollars < 0;
        var abs = Math.Abs(dollars);
        string numStr;

        if (abs >= 1_000_000)
        {
            var m = abs / 1_000_000.0;
            numStr = m < 10
                ? m.ToString("0.#", CultureInfo.InvariantCulture) + "M"
                : Math.Round(m, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "M";
        }
        else if (abs >= 1_000)
        {
            var k = abs / 1_000.0;
            numStr = k < 10
                ? k.ToString("0.#", CultureInfo.InvariantCulture) + "k"
                : Math.Round(k, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "k";
        }
        else
        {
            numStr = Math.Round(abs, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
        }

        return isNegative ? $"-{symbol}{numStr}" : $"{symbol}{numStr}";
    }

    public static string FormatPercent(double fraction, bool signed = false, int decimals = 2)
    {
        var pct = fraction * 100.0;
        var fmt = decimals switch
        {
            0 => "0",
            1 => "0.0",
            _ => "0.00"
        };
        var sign = signed && pct > 0 ? "+" : string.Empty;
        return $"{sign}{pct.ToString(fmt, CultureInfo.InvariantCulture)}%";
    }
}
