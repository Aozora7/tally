using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.Measure;
using LiveChartsCore.SkiaSharpView;

namespace Tally.App.Controls;

public partial class CartesianChartCard : UserControl
{
    public static readonly StyledProperty<IEnumerable<ISeries>?> SeriesProperty =
        AvaloniaProperty.Register<CartesianChartCard, IEnumerable<ISeries>?>(nameof(Series));

    public static readonly StyledProperty<IEnumerable<Axis>?> XAxesProperty =
        AvaloniaProperty.Register<CartesianChartCard, IEnumerable<Axis>?>(nameof(XAxes));

    public static readonly StyledProperty<IEnumerable<Axis>?> YAxesProperty =
        AvaloniaProperty.Register<CartesianChartCard, IEnumerable<Axis>?>(nameof(YAxes));

    public static readonly StyledProperty<IEnumerable<RectangularSection>?> SectionsProperty =
        AvaloniaProperty.Register<CartesianChartCard, IEnumerable<RectangularSection>?>(nameof(Sections));

    public static readonly StyledProperty<double> ChartHeightProperty =
        AvaloniaProperty.Register<CartesianChartCard, double>(nameof(ChartHeight), 280);

    public static readonly StyledProperty<Func<int, ChartTooltipData?>?> TooltipProviderProperty =
        AvaloniaProperty.Register<CartesianChartCard, Func<int, ChartTooltipData?>?>(nameof(TooltipProvider));

    public IEnumerable<ISeries>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public IEnumerable<Axis>? XAxes
    {
        get => GetValue(XAxesProperty);
        set => SetValue(XAxesProperty, value);
    }

    public IEnumerable<Axis>? YAxes
    {
        get => GetValue(YAxesProperty);
        set => SetValue(YAxesProperty, value);
    }

    public IEnumerable<RectangularSection>? Sections
    {
        get => GetValue(SectionsProperty);
        set => SetValue(SectionsProperty, value);
    }

    public double ChartHeight
    {
        get => GetValue(ChartHeightProperty);
        set => SetValue(ChartHeightProperty, value);
    }

    public Func<int, ChartTooltipData?>? TooltipProvider
    {
        get => GetValue(TooltipProviderProperty);
        set => SetValue(TooltipProviderProperty, value);
    }

    private readonly ChartTooltipViewModel _tooltipVm = new();

    public CartesianChartCard()
    {
        InitializeComponent();
        TooltipBorder.DataContext = _tooltipVm;
        Chart.PointerMoved += OnChartPointerMoved;
        Chart.PointerExited += OnChartPointerExited;
    }

    private void OnChartPointerMoved(object? sender, PointerEventArgs e)
    {
        var provider = TooltipProvider;
        if (provider is null)
        {
            HideTooltip();
            return;
        }

        var pos = e.GetPosition(Chart);
        var points = Chart.GetPointsAt(new LvcPointD(pos.X, pos.Y), FindingStrategy.CompareOnlyX);

        int? hoveredIndex = null;
        foreach (var pt in points)
        {
            hoveredIndex = (int)Math.Round(pt.Coordinate.SecondaryValue);
            break;
        }

        if (!hoveredIndex.HasValue)
        {
            HideTooltip();
            return;
        }

        var data = provider(hoveredIndex.Value);
        if (data is null || data.Rows.Count == 0)
        {
            HideTooltip();
            return;
        }

        _tooltipVm.Update(data);
        TooltipBorder.IsVisible = true;

        // Position tooltip smoothly and clamp inside host bounds
        var hostPos = e.GetPosition(ChartHost);
        double hostW = ChartHost.Bounds.Width;
        double hostH = ChartHost.Bounds.Height;
        double tipW = TooltipBorder.Bounds.Width > 0 ? TooltipBorder.Bounds.Width : 200;
        double tipH = TooltipBorder.Bounds.Height > 0 ? TooltipBorder.Bounds.Height : 100;

        double x = hostPos.X + 16;
        if (x + tipW > hostW - 6)
        {
            x = hostPos.X - tipW - 16;
        }
        x = Math.Clamp(x, 4, Math.Max(4, hostW - tipW - 4));

        double y = hostPos.Y - 12;
        if (y + tipH > hostH - 4)
        {
            y = hostH - tipH - 4;
        }
        y = Math.Clamp(y, 4, Math.Max(4, hostH - tipH - 4));

        if (TooltipBorder.RenderTransform is TranslateTransform tt)
        {
            tt.X = x;
            tt.Y = y;
        }
    }

    private void OnChartPointerExited(object? sender, PointerEventArgs e)
    {
        HideTooltip();
    }

    private void HideTooltip()
    {
        _tooltipVm.Hide();
        TooltipBorder.IsVisible = false;
    }
}
