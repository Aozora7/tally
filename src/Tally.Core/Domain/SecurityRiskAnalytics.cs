using Tally.Core.Models;

namespace Tally.Core.Domain;

public sealed record SecurityRiskMetricRow(
    string Key,
    string Label,
    double? TotalReturn,
    double? AnnualizedVolatility,
    double? MaxDrawdown,
    double? ReturnToVolatility,
    int ObservationCount);

public sealed record CorrelationMatrixResult(
    IReadOnlyList<string> Labels,
    double?[,] Matrix);

public static class SecurityRiskAnalytics
{
    private const double TradingDaysPerYear = 252.0;

    public static SecurityRiskMetricRow ComputeFromNormalizedSeries(
        string key,
        string label,
        IReadOnlyList<PerformancePoint> points)
    {
        if (points.Count < 2)
        {
            return new SecurityRiskMetricRow(key, label, null, null, null, null, points.Count);
        }

        // Convert cumulative returns back into wealth index (1 + r)
        var indices = new List<double>(points.Count);
        foreach (var pt in points)
        {
            double idx = 1.0 + pt.ReturnFraction;
            if (idx > 0) indices.Add(idx);
        }

        if (indices.Count < 2)
        {
            return new SecurityRiskMetricRow(key, label, null, null, null, null, indices.Count);
        }

        double totalReturn = indices[^1] / indices[0] - 1.0;

        // Max drawdown over the period
        double peak = indices[0];
        double maxDd = 0.0;
        for (int i = 0; i < indices.Count; i++)
        {
            if (indices[i] > peak) peak = indices[i];
            if (peak > 0)
            {
                double dd = (indices[i] - peak) / peak;
                if (dd < maxDd) maxDd = dd;
            }
        }

        // Daily simple returns (skipping synthetic baseline duplicate if needed)
        var returns = new List<double>(indices.Count - 1);
        for (int i = 1; i < indices.Count; i++)
        {
            double r = indices[i] / indices[i - 1] - 1.0;
            if (!double.IsNaN(r) && !double.IsInfinity(r))
            {
                returns.Add(r);
            }
        }

        double? annVol = null;
        double? retToVol = null;
        if (returns.Count >= 5)
        {
            double mean = returns.Average();
            double sumSq = 0.0;
            foreach (var r in returns)
            {
                double d = r - mean;
                sumSq += d * d;
            }
            double variance = sumSq / (returns.Count - 1);
            double dailyStd = Math.Sqrt(Math.Max(0.0, variance));
            annVol = dailyStd * Math.Sqrt(TradingDaysPerYear);

            if (annVol > 1e-9)
            {
                // Annualized arithmetic return / annualized volatility (risk-free = 0)
                double annReturn = mean * TradingDaysPerYear;
                retToVol = annReturn / annVol.Value;
            }
        }

        return new SecurityRiskMetricRow(
            key,
            label,
            totalReturn,
            annVol,
            maxDd,
            retToVol,
            returns.Count);
    }

    public static CorrelationMatrixResult ComputeCorrelationMatrix(
        IReadOnlyList<(string Label, IReadOnlyList<PerformancePoint> Series)> seriesList)
    {
        int n = seriesList.Count;
        var labels = seriesList.Select(s => s.Label).ToList();
        var matrix = new double?[n, n];

        // Build per-series map of date -> daily simple return
        var returnMaps = new List<Dictionary<string, double>>(n);
        foreach (var (_, pts) in seriesList)
        {
            var map = new Dictionary<string, double>(StringComparer.Ordinal);
            for (int i = 1; i < pts.Count; i++)
            {
                double prevIdx = 1.0 + pts[i - 1].ReturnFraction;
                double currIdx = 1.0 + pts[i].ReturnFraction;
                if (prevIdx > 0 && currIdx > 0)
                {
                    map[pts[i].Label] = currIdx / prevIdx - 1.0;
                }
            }
            returnMaps.Add(map);
        }

        for (int i = 0; i < n; i++)
        {
            matrix[i, i] = 1.0;
            for (int j = i + 1; j < n; j++)
            {
                var corr = ComputePearson(returnMaps[i], returnMaps[j]);
                matrix[i, j] = corr;
                matrix[j, i] = corr;
            }
        }

        return new CorrelationMatrixResult(labels, matrix);
    }

    private static double? ComputePearson(
        Dictionary<string, double> a,
        Dictionary<string, double> b)
    {
        var xs = new List<double>();
        var ys = new List<double>();

        foreach (var (date, valA) in a)
        {
            if (b.TryGetValue(date, out var valB))
            {
                xs.Add(valA);
                ys.Add(valB);
            }
        }

        if (xs.Count < 10) return null;

        double meanX = xs.Average();
        double meanY = ys.Average();
        double cov = 0.0, varX = 0.0, varY = 0.0;

        for (int i = 0; i < xs.Count; i++)
        {
            double dx = xs[i] - meanX;
            double dy = ys[i] - meanY;
            cov += dx * dy;
            varX += dx * dx;
            varY += dy * dy;
        }

        double denom = Math.Sqrt(varX * varY);
        if (denom <= 1e-12) return null;

        return Math.Clamp(cov / denom, -1.0, 1.0);
    }
}
