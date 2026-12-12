using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using LiveChartsCore;
using LiveChartsCore.Drawing;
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
        AvaloniaProperty.Register<CartesianChartCard, double>(nameof(ChartHeight), double.NaN);

    public static readonly StyledProperty<Func<int, ChartTooltipData?>?> TooltipProviderProperty =
        AvaloniaProperty.Register<CartesianChartCard, Func<int, ChartTooltipData?>?>(nameof(TooltipProvider));

    public static readonly StyledProperty<IEnumerable<ChartLegendItem>?> LegendItemsProperty =
        AvaloniaProperty.Register<CartesianChartCard, IEnumerable<ChartLegendItem>?>(nameof(LegendItems));

    public static readonly DirectProperty<CartesianChartCard, bool> HasLegendProperty =
        AvaloniaProperty.RegisterDirect<CartesianChartCard, bool>(nameof(HasLegend), o => o.HasLegend);

    private bool _hasLegend;
    public bool HasLegend
    {
        get => _hasLegend;
        private set => SetAndRaise(HasLegendProperty, ref _hasLegend, value);
    }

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

    public IEnumerable<ChartLegendItem>? LegendItems
    {
        get => GetValue(LegendItemsProperty);
        set => SetValue(LegendItemsProperty, value);
    }

    private readonly ChartTooltipViewModel _tooltipVm = new();

    static CartesianChartCard()
    {
        LegendItemsProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.HasLegend = card.LegendItems is not null && card.LegendItems.Any();
        });
    }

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
        var core = Chart.CoreChart;
        if (core is null)
        {
            HideTooltip();
            return;
        }

        // Only show tooltip when pointer is inside the plot draw margin
        var marginLoc = core.DrawMarginLocation;
        var marginSize = core.DrawMarginSize;
        if (pos.X < marginLoc.X || pos.X > marginLoc.X + marginSize.Width ||
            pos.Y < marginLoc.Y || pos.Y > marginLoc.Y + marginSize.Height)
        {
            HideTooltip();
            return;
        }

        var dataPt = Chart.ScalePixelsToData(new LvcPointD(pos.X, pos.Y));
        int hoveredIndex = (int)Math.Round(dataPt.X);

        var data = provider(hoveredIndex);
        if (data is null || data.Rows.Count == 0)
        {
            HideTooltip();
            return;
        }

        _tooltipVm.Update(data);
        TooltipBorder.IsVisible = true;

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
