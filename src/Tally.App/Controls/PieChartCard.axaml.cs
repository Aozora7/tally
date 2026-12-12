using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Measure;

namespace Tally.App.Controls;

public partial class PieChartCard : UserControl
{
    public static readonly StyledProperty<IEnumerable<ISeries>?> SeriesProperty =
        AvaloniaProperty.Register<PieChartCard, IEnumerable<ISeries>?>(nameof(Series));

    public static readonly StyledProperty<IEnumerable<ChartLegendItem>?> LegendItemsProperty =
        AvaloniaProperty.Register<PieChartCard, IEnumerable<ChartLegendItem>?>(nameof(LegendItems));

    public static readonly StyledProperty<double> ChartHeightProperty =
        AvaloniaProperty.Register<PieChartCard, double>(nameof(ChartHeight), 210);

    public static readonly StyledProperty<Func<string, ChartTooltipData?>?> SliceTooltipProviderProperty =
        AvaloniaProperty.Register<PieChartCard, Func<string, ChartTooltipData?>?>(nameof(SliceTooltipProvider));

    public IEnumerable<ISeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public IEnumerable<ChartLegendItem>? LegendItems
    {
        get => GetValue(LegendItemsProperty);
        set => SetValue(LegendItemsProperty, value);
    }

    public double ChartHeight
    {
        get => GetValue(ChartHeightProperty);
        set => SetValue(ChartHeightProperty, value);
    }

    public Func<string, ChartTooltipData?>? SliceTooltipProvider
    {
        get => GetValue(SliceTooltipProviderProperty);
        set => SetValue(SliceTooltipProviderProperty, value);
    }

    private readonly ChartTooltipViewModel _tooltipVm = new();

    public PieChartCard()
    {
        InitializeComponent();
        TooltipBorder.DataContext = _tooltipVm;
        Chart.PointerMoved += OnChartPointerMoved;
        Chart.PointerExited += OnChartPointerExited;
    }

    private void OnChartPointerMoved(object? sender, PointerEventArgs e)
    {
        var provider = SliceTooltipProvider;
        if (provider is null)
        {
            HideTooltip();
            return;
        }

        var pos = e.GetPosition(Chart);
        var points = Chart.GetPointsAt(new LvcPointD(pos.X, pos.Y), FindingStrategy.ExactMatch);

        string? seriesName = null;
        foreach (var pt in points)
        {
            seriesName = pt.Context.Series.Name;
            break;
        }

        if (string.IsNullOrEmpty(seriesName))
        {
            HideTooltip();
            return;
        }

        var data = provider(seriesName);
        if (data is null)
        {
            HideTooltip();
            return;
        }

        _tooltipVm.Update(data);
        TooltipBorder.IsVisible = true;

        var hostPos = e.GetPosition(ChartHost);
        double hostW = ChartHost.Bounds.Width;
        double hostH = ChartHost.Bounds.Height;
        double tipW = TooltipBorder.Bounds.Width > 0 ? TooltipBorder.Bounds.Width : 170;
        double tipH = TooltipBorder.Bounds.Height > 0 ? TooltipBorder.Bounds.Height : 60;

        double x = hostPos.X + 14;
        if (x + tipW > hostW - 4) x = hostPos.X - tipW - 14;
        x = Math.Clamp(x, 4, Math.Max(4, hostW - tipW - 4));

        double y = Math.Clamp(hostPos.Y - 10, 4, Math.Max(4, hostH - tipH - 4));

        if (TooltipBorder.RenderTransform is TranslateTransform tt)
        {
            tt.X = x;
            tt.Y = y;
        }
    }

    private void OnChartPointerExited(object? sender, PointerEventArgs e) => HideTooltip();

    private void HideTooltip()
    {
        _tooltipVm.Hide();
        TooltipBorder.IsVisible = false;
    }
}
