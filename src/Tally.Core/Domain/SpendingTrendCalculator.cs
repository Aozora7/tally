namespace Tally.Core.Domain;

public sealed record YearlySpendingPoint(int Year, double AmountDollars);

public sealed record SpendingTrendResult(
    bool HasTrend,
    string? InsufficientDataReason,
    double SlopePerYear,
    double Intercept,
    double AnnualizedGrowthFraction,
    int CurrentYear,
    int NextYear,
    double CurrentYearEstimateDollars,
    double NextYearEstimateDollars,
    int FirstActiveYear,
    int LastDataYear,
    double CurrentYearElapsedFraction)
{
    public double EvaluateYear(double year) => Math.Max(0.0, Intercept + SlopePerYear * year);

    public double EvaluateMonth(int year, int month) =>
        Math.Max(0.0, (Intercept + SlopePerYear * (year + (month - 6.5) / 12.0)) / 12.0);
}

public static class SpendingTrendCalculator
{
    public static double ComputeYearCoverage(
        int year,
        DateOnly? firstDataDate,
        DateOnly? lastDataDate,
        int currentYear)
    {
        double daysInYear = DateTime.IsLeapYear(year) ? 366.0 : 365.0;

        int startDay = 1;
        if (firstDataDate is { } first && first.Year == year && !(first.Month == 1 && first.Day <= 7))
        {
            startDay = first.DayOfYear;
        }

        int endDay = (int)daysInYear;
        if (lastDataDate is { } last && last.Year == year && (year == currentYear || !(last.Month == 12 && last.Day >= 25)))
        {
            endDay = last.DayOfYear;
        }

        int coveredDays = Math.Max(1, endDay - startDay + 1);
        return Math.Clamp(coveredDays / daysInYear, 1.0 / daysInYear, 1.0);
    }

    public static SpendingTrendResult Compute(
        IReadOnlyList<YearlySpendingPoint> yearlyPoints,
        bool hasCurrentYearInDataset,
        DateOnly? asOfDate = null,
        DateOnly? firstDataDate = null,
        DateOnly? lastDataDate = null)
    {
        var today = asOfDate ?? DateOnly.FromDateTime(DateTime.Now);
        int currentYear = today.Year;
        int nextYear = currentYear + 1;

        DateOnly? effectiveLastDate = lastDataDate is { } l
            ? (l <= today ? l : today)
            : (hasCurrentYearInDataset ? today : null);

        double currentDaysInYear = DateTime.IsLeapYear(currentYear) ? 366.0 : 365.0;
        double fCurr = hasCurrentYearInDataset
            ? ComputeYearCoverage(currentYear, firstDataDate, effectiveLastDate, currentYear)
            : Math.Clamp(today.DayOfYear / currentDaysInYear, 1.0 / currentDaysInYear, 1.0);

        // Filter to <= currentYear, group/deduplicate by Year, and sort ascending
        var merged = yearlyPoints
            .Where(p => p.Year <= currentYear)
            .GroupBy(p => p.Year)
            .Select(g => new YearlySpendingPoint(g.Key, g.Sum(x => x.AmountDollars)))
            .OrderBy(p => p.Year)
            .ToList();

        // Trim leading years where AmountDollars <= 0 so new categories don't get an artificial ramp
        int firstPositiveIdx = merged.FindIndex(p => p.AmountDollars > 0);
        if (firstPositiveIdx > 0)
        {
            merged.RemoveRange(0, firstPositiveIdx);
        }
        else if (firstPositiveIdx < 0)
        {
            merged.Clear();
        }

        var completed = merged.Where(p => p.Year < currentYear).ToList();
        var currentPoint = merged.FirstOrDefault(p => p.Year == currentYear);

        // Need either >= 2 completed years, or 1 completed year + current year in dataset
        if (completed.Count == 0 || (completed.Count == 1 && !hasCurrentYearInDataset))
        {
            return new SpendingTrendResult(
                HasTrend: false,
                InsufficientDataReason: "Need at least 2 years of data",
                SlopePerYear: 0.0,
                Intercept: 0.0,
                AnnualizedGrowthFraction: 0.0,
                CurrentYear: currentYear,
                NextYear: nextYear,
                CurrentYearEstimateDollars: 0.0,
                NextYearEstimateDollars: 0.0,
                FirstActiveYear: merged.Count > 0 ? merged[0].Year : currentYear,
                LastDataYear: merged.Count > 0 ? merged[^1].Year : currentYear,
                CurrentYearElapsedFraction: fCurr);
        }

        // Unified list of active years with their proportional date coverage
        var activeYears = new List<(int Year, double Amount, double Coverage)>(completed.Count + (hasCurrentYearInDataset ? 1 : 0));
        foreach (var p in completed)
        {
            double cov = ComputeYearCoverage(p.Year, firstDataDate, effectiveLastDate, currentYear);
            activeYears.Add((p.Year, Math.Max(0.0, p.AmountDollars), cov));
        }

        double currentYtd = 0.0;
        if (hasCurrentYearInDataset)
        {
            currentYtd = Math.Max(0.0, currentPoint?.AmountDollars ?? 0.0);
            activeYears.Add((currentYear, currentYtd, fCurr));
        }

        // Compute prior function for any partial year from full years (or pooled rate if none)
        var fullYears = activeYears.Where(a => a.Coverage >= 0.9999).ToList();
        Func<int, double> getPriorForYear;
        if (fullYears.Count >= 2)
        {
            var (olsSlope, olsIntercept) = FitOls(
                fullYears.Select(a => ((double)a.Year, a.Amount)).ToList());
            getPriorForYear = year => Math.Max(0.0, olsIntercept + olsSlope * year);
        }
        else if (fullYears.Count == 1)
        {
            double singleVal = fullYears[0].Amount;
            getPriorForYear = _ => singleVal;
        }
        else
        {
            double totalAmt = activeYears.Sum(a => a.Amount);
            double totalCov = activeYears.Sum(a => a.Coverage);
            double pooled = totalCov > 1e-9 ? totalAmt / totalCov : 0.0;
            getPriorForYear = _ => pooled;
        }

        // Build weighted regression points with confidence shrinkage for partial years
        var regPoints = new List<(double X, double Y, double W)>(activeYears.Count);
        foreach (var a in activeYears)
        {
            if (a.Coverage >= 0.9999)
            {
                regPoints.Add((a.Year, a.Amount, 1.0));
            }
            else
            {
                double prior = getPriorForYear(a.Year);
                double yReg = Math.Max(0.0, prior + a.Coverage * (a.Amount - a.Coverage * prior));
                regPoints.Add((a.Year, yReg, a.Coverage));
            }
        }

        // Fit Weighted Least Squares (WLS)
        double sumW = 0.0;
        double sumWX = 0.0;
        double sumWY = 0.0;
        foreach (var (x, y, w) in regPoints)
        {
            sumW += w;
            sumWX += w * x;
            sumWY += w * y;
        }

        double meanX = sumWX / sumW;
        double meanY = sumWY / sumW;

        double sxx = 0.0;
        double sxy = 0.0;
        foreach (var (x, y, w) in regPoints)
        {
            double dx = x - meanX;
            sxx += w * dx * dx;
            sxy += w * dx * (y - meanY);
        }

        double slope = sxx > 1e-12 ? sxy / sxx : 0.0;
        double intercept = meanY - slope * meanX;

        // Estimates
        double trendCurrent = Math.Max(0.0, intercept + slope * currentYear);
        double currentYearEst = hasCurrentYearInDataset
            ? Math.Max(0.0, currentYtd + (1.0 - fCurr) * trendCurrent)
            : trendCurrent;
        double nextYearEst = Math.Max(0.0, intercept + slope * nextYear);

        // Annualized growth fraction
        int firstYear = completed[0].Year;
        int lastYear = hasCurrentYearInDataset ? currentYear : completed[^1].Year;
        int span = lastYear - firstYear;
        double yStart = intercept + slope * firstYear;
        double yEnd = intercept + slope * lastYear;

        double annualizedGrowth;
        if (meanY <= 1e-6 || span <= 0)
        {
            annualizedGrowth = 0.0;
        }
        else if (yStart > 0 && yEnd > 0 && yStart >= 0.1 * meanY && yEnd >= 0.1 * meanY)
        {
            annualizedGrowth = Math.Pow(yEnd / yStart, 1.0 / span) - 1.0;
        }
        else
        {
            annualizedGrowth = yEnd <= 0
                ? Math.Max(-1.0, slope / meanY)
                : slope / meanY;
        }

        return new SpendingTrendResult(
            HasTrend: true,
            InsufficientDataReason: null,
            SlopePerYear: slope,
            Intercept: intercept,
            AnnualizedGrowthFraction: annualizedGrowth,
            CurrentYear: currentYear,
            NextYear: nextYear,
            CurrentYearEstimateDollars: currentYearEst,
            NextYearEstimateDollars: nextYearEst,
            FirstActiveYear: firstYear,
            LastDataYear: lastYear,
            CurrentYearElapsedFraction: fCurr);
    }

    private static (double Slope, double Intercept) FitOls(IReadOnlyList<(double X, double Y)> points)
    {
        double meanX = points.Average(p => p.X);
        double meanY = points.Average(p => p.Y);

        double sxx = 0.0;
        double sxy = 0.0;
        foreach (var (x, y) in points)
        {
            double dx = x - meanX;
            sxx += dx * dx;
            sxy += dx * (y - meanY);
        }

        double slope = sxx > 1e-12 ? sxy / sxx : 0.0;
        double intercept = meanY - slope * meanX;
        return (slope, intercept);
    }
}
