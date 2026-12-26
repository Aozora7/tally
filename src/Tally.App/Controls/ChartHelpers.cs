using Avalonia.Media;
using LiveChartsCore.Drawing;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;
using Tally.Core.Domain;

namespace Tally.App.Controls;

public static class ChartHelpers
{
    public static readonly string[] DashboardCategoryPalette =
    [
        "#7950F2", "#4C6EF5", "#15AABF", "#12B886", "#82C91E",
        "#FD7E14", "#BE4BDB", "#E64980", "#228BE6", "#FAB005"
    ];

    public static readonly string[] SecurityPerformancePalette =
    [
        "#1791E8", "#2D8E50", "#DFA638", "#D45050", "#9775FA",
        "#22B8CF", "#F06595", "#74B816", "#FD7E14", "#5C7CFA"
    ];

    private static readonly SKTypeface UiTypeface =
        SKTypeface.FromFamilyName("Inter") ?? SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;

    public static SKColor ParseSkColor(string hex) => SKColor.Parse(hex);
    public static SolidColorBrush ParseBrush(string hex) => new(Color.Parse(hex));

    // Slightly faded gray axis text matching Tally v1 screenshots
    public static SolidColorPaint MutedLabelPaint => new(SKColor.Parse("#74767B"))
    {
        SKTypeface = UiTypeface
    };

    public static SolidColorPaint YearLabelPaint => new(SKColor.Parse("#7A7C82"))
    {
        SKTypeface = UiTypeface
    };

    public static SolidColorPaint DashedGridPaint => new(new SKColor(193, 194, 197, 30))
    {
        StrokeThickness = 1,
        PathEffect = new DashEffect([3, 3])
    };

    public static SolidColorPaint AxisSpinePaint => new(SKColor.Parse("#555860"))
    {
        StrokeThickness = 1
    };

    public static SolidColorPaint ZeroLinePaint => new(new SKColor(193, 194, 197, 50))
    {
        StrokeThickness = 1
    };

    public static List<RectangularSection> BuildYearBandSections(
        IReadOnlyList<YearGroup> groups,
        double minX,
        double maxX,
        double minY)
    {
        var sections = new List<RectangularSection>();
        foreach (var g in groups)
        {
            if (g.GroupIndex % 2 == 1)
            {
                double xi = Math.Max(minX, g.StartIndex - 0.5);
                double xj = Math.Min(maxX, g.EndIndex + 0.5);
                sections.Add(new RectangularSection
                {
                    Xi = xi,
                    Xj = xj,
                    ZIndex = -2,
                    Fill = new SolidColorPaint(new SKColor(128, 128, 128, 16))
                });
            }
        }

        // Crisp Recharts-style left Y-axis and bottom X-axis spines
        sections.Add(new RectangularSection
        {
            Xi = minX,
            Xj = minX,
            ZIndex = 0,
            Stroke = AxisSpinePaint
        });
        sections.Add(new RectangularSection
        {
            Yi = minY,
            Yj = minY,
            ZIndex = 0,
            Stroke = AxisSpinePaint
        });

        return sections;
    }

    public static List<RectangularSection> BuildAxisSpineSections(double minX, double minY) =>
    [
        new RectangularSection { Xi = minX, Xj = minX, ZIndex = 0, Stroke = AxisSpinePaint },
        new RectangularSection { Yi = minY, Yj = minY, ZIndex = 0, Stroke = AxisSpinePaint }
    ];

    public static Axis[] BuildMonthlyDualXAxes(IReadOnlyList<string> yearMonths, bool isLineChart)
    {
        int count = yearMonths.Count;
        double minLimit = isLineChart ? 0 : -0.5;
        double maxLimit = isLineChart ? Math.Max(1, count - 1) : Math.Max(0.5, count - 0.5);

        var groups = ChartTickCalculator.ComputeYearGroups(yearMonths);
        var monthLabels = ChartTickCalculator.ComputeMonthTickLabels(yearMonths);
        var yearLabels = ChartTickCalculator.ComputeYearTickLabels(yearMonths, groups);

        var bottomAxis = new Axis
        {
            Labels = monthLabels,
            LabelsRotation = -45,
            MinLimit = minLimit,
            MaxLimit = maxLimit,
            MinStep = 1,
            ForceStepToMin = true,
            TextSize = 12.5,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = null,
            TicksPaint = null,
            ShowSeparatorLines = false,
            Padding = new Padding(2, 6, 2, 0)
        };

        var topAxis = new Axis
        {
            Position = AxisPosition.End,
            Labels = yearLabels,
            MinLimit = minLimit,
            MaxLimit = maxLimit,
            MinStep = 1,
            ForceStepToMin = true,
            TextSize = 13,
            LabelsPaint = YearLabelPaint,
            SeparatorsPaint = null,
            TicksPaint = null,
            ShowSeparatorLines = false,
            Padding = new Padding(2, 0, 2, 4)
        };

        return [bottomAxis, topAxis];
    }

    private static (double[] Separators, Dictionary<int, string> LabelMap) ExtractSparseTicks(string[] labels)
    {
        var map = new Dictionary<int, string>();
        for (int i = 0; i < labels.Length; i++)
        {
            if (!string.IsNullOrEmpty(labels[i]))
            {
                map[i] = labels[i];
            }
        }
        var seps = map.Keys.OrderBy(k => k).Select(k => (double)k).ToArray();
        return (seps, map);
    }

    public static Axis[] BuildDailyDualXAxes(IReadOnlyList<string> dates, bool isLineChart)
    {
        int count = dates.Count;
        double minLimit = isLineChart ? 0 : -0.5;
        double maxLimit = isLineChart ? Math.Max(1, count - 1) : Math.Max(0.5, count - 0.5);

        var groups = ChartTickCalculator.ComputeYearGroups(dates);
        var monthLabels = ChartTickCalculator.ComputeDailyDateTickLabels(dates);
        var yearLabels = ChartTickCalculator.ComputeYearTickLabels(dates, groups);

        // Use CustomSeparators containing ONLY non-empty tick indices so LiveCharts2 renders ~15-25 labels
        // instead of allocating/measuring 4,000+ empty tick objects on 2,000-day series.
        var (monthSeps, monthMap) = ExtractSparseTicks(monthLabels);
        var (yearSeps, yearMap) = ExtractSparseTicks(yearLabels);

        var bottomAxis = new Axis
        {
            CustomSeparators = monthSeps,
            Labeler = v => monthMap.TryGetValue((int)Math.Round(v), out var lbl) ? lbl : string.Empty,
            LabelsRotation = -45,
            MinLimit = minLimit,
            MaxLimit = maxLimit,
            MinStep = 1,
            TextSize = 12,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = null,
            TicksPaint = null,
            ShowSeparatorLines = false,
            Padding = new Padding(2, 6, 2, 0)
        };

        var topAxis = new Axis
        {
            Position = AxisPosition.End,
            CustomSeparators = yearSeps,
            Labeler = v => yearMap.TryGetValue((int)Math.Round(v), out var lbl) ? lbl : string.Empty,
            MinLimit = minLimit,
            MaxLimit = maxLimit,
            MinStep = 1,
            TextSize = 13,
            LabelsPaint = YearLabelPaint,
            SeparatorsPaint = null,
            TicksPaint = null,
            ShowSeparatorLines = false,
            Padding = new Padding(2, 0, 2, 4)
        };

        return [bottomAxis, topAxis];
    }

    public static (Axis[] Axes, double MinY) BuildDrawdownYAxis(double minDrawdownPct)
    {
        double clampedMin = Math.Min(-2.0, minDrawdownPct);
        var (minY, _, step) = ComputeNiceBounds(clampedMin, 0.0, 3);
        // Add small headroom above 0% (~6% of range) so the 0% stroke is never clipped at the top plot edge,
        // while suppressing any positive tick labels above 0%.
        double headroom = Math.Max(0.2, Math.Abs(minY) * 0.06);
        var axis = new Axis
        {
            MinLimit = minY,
            MaxLimit = headroom,
            MinStep = step,
            ForceStepToMin = true,
            TextSize = 12.5,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = DashedGridPaint,
            ZeroPaint = ZeroLinePaint,
            TicksPaint = AxisSpinePaint,
            Padding = new Padding(0, 0, 6, 0),
            Labeler = value => value <= 1e-6 ? $"{value:0.#}%" : string.Empty
        };
        return ([axis], minY);
    }

    public static Axis[] BuildCategoryXAxis(
        IReadOnlyList<string> labels,
        bool isLineChart = false,
        double rotation = 0)
    {
        int count = labels.Count;
        double minLimit = isLineChart ? 0 : -0.5;
        double maxLimit = isLineChart ? Math.Max(1, count - 1) : Math.Max(0.5, count - 0.5);

        // For dense line charts (e.g. hourly 1M/3M or daily 1Y/5Y), use sparse CustomSeparators
        // so LiveCharts2 doesn't allocate hundreds/thousands of empty tick labels.
        if (isLineChart && count > 40)
        {
            var arr = labels as string[] ?? labels.ToArray();
            var (seps, map) = ExtractSparseTicks(arr);
            return
            [
                new Axis
                {
                    CustomSeparators = seps,
                    Labeler = v => map.TryGetValue((int)Math.Round(v), out var lbl) ? lbl : string.Empty,
                    LabelsRotation = rotation,
                    MinLimit = minLimit,
                    MaxLimit = maxLimit,
                    MinStep = 1,
                    TextSize = 13,
                    LabelsPaint = MutedLabelPaint,
                    SeparatorsPaint = null,
                    TicksPaint = null,
                    ShowSeparatorLines = false,
                    Padding = new Padding(2, 6, 2, 0)
                }
            ];
        }

        return
        [
            new Axis
            {
                Labels = labels.ToArray(),
                LabelsRotation = rotation,
                MinLimit = minLimit,
                MaxLimit = maxLimit,
                MinStep = 1,
                ForceStepToMin = true,
                TextSize = 13,
                LabelsPaint = MutedLabelPaint,
                SeparatorsPaint = null,
                TicksPaint = null,
                ShowSeparatorLines = false,
                Padding = new Padding(2, 6, 2, 0)
            }
        ];
    }

    public static (Axis[] Axes, double MinY) BuildCurrencyYAxis(
        string currency,
        bool privacyMode,
        double maxDataValue,
        double minDataValue = 0)
    {
        double safeMax = Math.Max(1, maxDataValue);
        double minY = Math.Min(0, minDataValue);
        double step = ComputeNiceStep(safeMax - minY, targetTicks: 3.8);
        // Scale Y-axis tightly to highest value with small headroom so unreached top ticks are never drawn
        double maxY = safeMax * 1.02;

        var axis = new Axis
        {
            MinLimit = minY,
            MaxLimit = maxY,
            MinStep = step,
            ForceStepToMin = true,
            TextSize = 13,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = DashedGridPaint,
            ZeroPaint = AxisSpinePaint,
            TicksPaint = AxisSpinePaint,
            Padding = new Padding(0, 0, 6, 0),
            Labeler = value => value <= maxY + 1e-6
                ? CurrencyFormatter.FormatChartAxisTick(value, currency, privacyMode)
                : string.Empty
        };
        return ([axis], minY);
    }

    public static double ComputeNiceStep(double range, double targetTicks)
    {
        double safeRange = Math.Max(1e-6, range);
        double roughStep = safeRange / Math.Max(2.0, targetTicks);
        double mag = Math.Pow(10, Math.Floor(Math.Log10(roughStep)));
        double norm = roughStep / mag;

        double niceNorm = norm switch
        {
            <= 1.0 => 1.0,
            <= 2.0 => 2.0,
            <= 2.5 => 2.5,
            <= 5.0 => 5.0,
            _ => 10.0
        };

        return niceNorm * mag;
    }

    public static (Axis[] Axes, double MinY) BuildPercentYAxis(double minDataPct, double maxDataPct)
    {
        if (Math.Abs(maxDataPct - minDataPct) < 0.01)
        {
            minDataPct = -2;
            maxDataPct = 2;
        }
        var (minY, maxY, step) = ComputeNiceBounds(minDataPct, maxDataPct, 4);
        var axis = new Axis
        {
            MinLimit = minY,
            MaxLimit = maxY,
            MinStep = step,
            ForceStepToMin = true,
            TextSize = 13,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = DashedGridPaint,
            ZeroPaint = ZeroLinePaint,
            TicksPaint = AxisSpinePaint,
            Padding = new Padding(0, 0, 6, 0),
            Labeler = value => $"{value:0}%"
        };
        return ([axis], minY);
    }

    public static (double Min, double Max, double Step) ComputeNiceBounds(double rawMin, double rawMax, int targetTicks)
    {
        double range = Math.Max(1e-6, rawMax - rawMin);
        double roughStep = range / Math.Max(2, targetTicks);
        double mag = Math.Pow(10, Math.Floor(Math.Log10(roughStep)));
        double norm = roughStep / mag;

        double niceNorm = norm switch
        {
            <= 1.0 => 1.0,
            <= 2.0 => 2.0,
            <= 2.5 => 2.5,
            <= 4.0 => 4.0,
            <= 5.0 => 5.0,
            _ => 10.0
        };

        double step = niceNorm * mag;
        double min = Math.Floor(rawMin / step) * step;
        double max = Math.Ceiling(rawMax / step) * step;
        if (Math.Abs(max - min) < step) max = min + step;

        return (min, max, step);
    }
}
