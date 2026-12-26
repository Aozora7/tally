using System.Globalization;

namespace Tally.Core.Domain;

public sealed record YearGroup(string Year, int StartIndex, int EndIndex, int GroupIndex);

public static class ChartTickCalculator
{
    private static readonly string[] MonthNames =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    public static List<YearGroup> ComputeYearGroups(IReadOnlyList<string> yearMonths)
    {
        var groups = new List<YearGroup>();
        if (yearMonths.Count == 0) return groups;

        string currentYear = yearMonths[0].Length >= 4 ? yearMonths[0][..4] : yearMonths[0];
        int start = 0;

        for (int i = 1; i < yearMonths.Count; i++)
        {
            string y = yearMonths[i].Length >= 4 ? yearMonths[i][..4] : yearMonths[i];
            if (y != currentYear)
            {
                groups.Add(new YearGroup(currentYear, start, i - 1, groups.Count));
                currentYear = y;
                start = i;
            }
        }

        groups.Add(new YearGroup(currentYear, start, yearMonths.Count - 1, groups.Count));
        return groups;
    }

    public static string[] ComputeMonthTickLabels(IReadOnlyList<string> yearMonths)
    {
        int n = yearMonths.Count;
        var labels = new string[n];
        if (n == 0) return labels;

        int step = n switch
        {
            <= 24 => 1,
            <= 48 => 2,
            <= 120 => 3,
            <= 180 => 6,
            _ => 12
        };

        for (int i = 0; i < n; i++)
        {
            var ym = yearMonths[i];
            if (ym.Length >= 7 && int.TryParse(ym.AsSpan(5, 2), out var month) && month is >= 1 and <= 12)
            {
                labels[i] = (month - 1) % step == 0 ? MonthNames[month - 1] : string.Empty;
            }
            else
            {
                labels[i] = string.Empty;
            }
        }

        return labels;
    }

    public static string[] ComputeDailyDateTickLabels(IReadOnlyList<string> dates)
    {
        int n = dates.Count;
        var labels = new string[n];
        Array.Fill(labels, string.Empty);
        if (n == 0) return labels;

        // Count distinct YYYY-MM months to pick a clean step identical to monthly charts
        var distinctMonths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in dates)
        {
            if (d.Length >= 7) distinctMonths.Add(d[..7]);
        }

        int monthCount = distinctMonths.Count;
        // Match ComputeMonthTickLabels step thresholds identically so Daily/Weekly show the same months as Monthly
        int step = monthCount switch
        {
            <= 24 => 1,
            <= 48 => 2,
            <= 120 => 3,
            <= 180 => 6,
            _ => 12
        };

        // Only suppress labels that would physically collide (< ~2% of axis width apart, e.g. sparse early trade dates)
        int minIndexGap = Math.Max(1, n / 48);
        int lastPlacedIdx = -minIndexGap;
        string? lastSeenYm = null;
        for (int i = 0; i < n; i++)
        {
            var d = dates[i];
            if (d.Length < 7) continue;
            var ym = d[..7];
            if (ym == lastSeenYm) continue;
            lastSeenYm = ym;

            if (i - lastPlacedIdx < minIndexGap) continue;

            if (int.TryParse(ym.AsSpan(5, 2), out var month) && month is >= 1 and <= 12)
            {
                if ((month - 1) % step == 0)
                {
                    labels[i] = MonthNames[month - 1];
                    lastPlacedIdx = i;
                }
            }
        }

        return labels;
    }

    public static string[] ComputeYearTickLabels(IReadOnlyList<string> yearMonths, IReadOnlyList<YearGroup>? groups = null)
    {
        int n = yearMonths.Count;
        var labels = new string[n];
        Array.Fill(labels, string.Empty);
        if (n == 0) return labels;

        var gList = groups ?? ComputeYearGroups(yearMonths);
        foreach (var g in gList)
        {
            int mid = (g.StartIndex + g.EndIndex) / 2;
            if (mid >= 0 && mid < n)
            {
                labels[mid] = g.Year;
            }
        }

        return labels;
    }

    public static string[] ComputeSecurityPerformanceTickLabels(IReadOnlyList<string> rawLabels, string period)
    {
        int n = rawLabels.Count;
        var result = new string[n];
        Array.Fill(result, string.Empty);
        if (n == 0) return result;

        int targetTicks = Math.Min(8, n);
        var indices = new HashSet<int>();
        if (targetTicks == 1)
        {
            indices.Add(0);
        }
        else
        {
            for (int t = 0; t < targetTicks; t++)
            {
                int idx = (int)Math.Round(t * (n - 1) / (double)(targetTicks - 1));
                indices.Add(idx);
            }
        }

        foreach (var idx in indices)
        {
            result[idx] = FormatSecurityPerformanceTick(rawLabels[idx], period);
        }

        return result;
    }

    public static string FormatSecurityPerformanceTick(string rawLabel, string period)
    {
        if (DateTimeOffset.TryParse(rawLabel, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            var utc = dto.UtcDateTime;
            return period switch
            {
                "1D" => utc.ToString("HH:mm", CultureInfo.InvariantCulture),
                "5D" => utc.ToString("MM-dd HH:00", CultureInfo.InvariantCulture),
                "1M" or "3M" => utc.ToString("MMM dd", CultureInfo.InvariantCulture),
                "3Y" or "5Y" => utc.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                _ => utc.ToString("MM/yy", CultureInfo.InvariantCulture)
            };
        }

        return rawLabel;
    }
}
