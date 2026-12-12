using Avalonia.Media;
using LiveChartsCore;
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

    public static SKColor ParseSkColor(string hex) => SKColor.Parse(hex);
    public static SolidColorBrush ParseBrush(string hex) => new(Color.Parse(hex));

    public static SolidColorPaint MutedLabelPaint => new(SKColor.Parse("#909296"));
    public static SolidColorPaint YearLabelPaint => new(SKColor.Parse("#A6A7AB"));

    public static SolidColorPaint DashedGridPaint => new(new SKColor(193, 194, 197, 35))
    {
        StrokeThickness = 1,
        PathEffect = new DashEffect([3, 3])
    };

    public static SolidColorPaint AxisLinePaint => new(new SKColor(193, 194, 197, 45))
    {
        StrokeThickness = 1
    };

    public static List<RectangularSection> BuildYearBandSections(IReadOnlyList<YearGroup> groups)
    {
        var sections = new List<RectangularSection>();
        foreach (var g in groups)
        {
            if (g.GroupIndex % 2 == 1)
            {
                sections.Add(new RectangularSection
                {
                    Xi = g.StartIndex - 0.5,
                    Xj = g.EndIndex + 0.5,
                    Fill = new SolidColorPaint(new SKColor(128, 128, 128, 20))
                });
            }
        }
        return sections;
    }

    public static Axis[] BuildMonthlyDualXAxes(IReadOnlyList<string> yearMonths)
    {
        var groups = ChartTickCalculator.ComputeYearGroups(yearMonths);
        var monthLabels = ChartTickCalculator.ComputeMonthTickLabels(yearMonths);
        var yearLabels = ChartTickCalculator.ComputeYearTickLabels(yearMonths, groups);

        var bottomAxis = new Axis
        {
            Labels = monthLabels,
            LabelsRotation = -45,
            MinStep = 1,
            ForceStepToMin = true,
            TextSize = 11,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = null,
            TicksPaint = null,
            ShowSeparatorLines = false
        };

        var topAxis = new Axis
        {
            Position = AxisPosition.End,
            Labels = yearLabels,
            MinStep = 1,
            ForceStepToMin = true,
            TextSize = 12,
            LabelsPaint = YearLabelPaint,
            SeparatorsPaint = null,
            TicksPaint = null,
            ShowSeparatorLines = false
        };

        return [bottomAxis, topAxis];
    }

    public static Axis[] BuildCategoryXAxis(IReadOnlyList<string> labels, double rotation = 0)
    {
        return
        [
            new Axis
            {
                Labels = labels.ToArray(),
                LabelsRotation = rotation,
                MinStep = 1,
                ForceStepToMin = true,
                TextSize = 11,
                LabelsPaint = MutedLabelPaint,
                SeparatorsPaint = null,
                TicksPaint = null,
                ShowSeparatorLines = false
            }
        ];
    }

    public static Axis[] BuildCurrencyYAxis(string currency, bool privacyMode, double? minLimit = 0)
    {
        return
        [
            new Axis
            {
                MinLimit = minLimit,
                TextSize = 11,
                LabelsPaint = MutedLabelPaint,
                SeparatorsPaint = DashedGridPaint,
                ZeroPaint = AxisLinePaint,
                Labeler = value => CurrencyFormatter.FormatChartAxisTick(value, currency, privacyMode)
            }
        ];
    }

    public static Axis[] BuildPercentYAxis()
    {
        return
        [
            new Axis
            {
                TextSize = 11,
                LabelsPaint = MutedLabelPaint,
                SeparatorsPaint = DashedGridPaint,
                ZeroPaint = AxisLinePaint,
                Labeler = value => $"{value:0}%"
            }
        ];
    }
}
