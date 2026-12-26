using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Media;
using LiveChartsCore;
using LiveChartsCore.Drawing;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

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

    public static readonly StyledProperty<ChartHoverStyle> HoverStyleProperty =
        AvaloniaProperty.Register<CartesianChartCard, ChartHoverStyle>(nameof(HoverStyle), ChartHoverStyle.BarHighlight);

    public static readonly StyledProperty<Action<ChartPlotClickInfo>?> PlotClickHandlerProperty =
        AvaloniaProperty.Register<CartesianChartCard, Action<ChartPlotClickInfo>?>(nameof(PlotClickHandler));

    public static readonly StyledProperty<Action<ChartPlotClickInfo>?> PlotDoubleClickHandlerProperty =
        AvaloniaProperty.Register<CartesianChartCard, Action<ChartPlotClickInfo>?>(nameof(PlotDoubleClickHandler));

    public static readonly StyledProperty<bool> IsLoadingProperty =
        AvaloniaProperty.Register<CartesianChartCard, bool>(nameof(IsLoading));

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

    public ChartHoverStyle HoverStyle
    {
        get => GetValue(HoverStyleProperty);
        set => SetValue(HoverStyleProperty, value);
    }

    public Action<ChartPlotClickInfo>? PlotClickHandler
    {
        get => GetValue(PlotClickHandlerProperty);
        set => SetValue(PlotClickHandlerProperty, value);
    }

    public Action<ChartPlotClickInfo>? PlotDoubleClickHandler
    {
        get => GetValue(PlotDoubleClickHandlerProperty);
        set => SetValue(PlotDoubleClickHandlerProperty, value);
    }

    public bool IsLoading
    {
        get => GetValue(IsLoadingProperty);
        set => SetValue(IsLoadingProperty, value);
    }

    private static readonly IBrush CrosshairBrush = new SolidColorBrush(Color.Parse("#D0D2D6"));
    private readonly ChartTooltipViewModel _tooltipVm = new();
    private readonly ObservableCollection<RectangularSection> _combinedSections = [];
    private readonly RectangularSection _barHoverSection;
    private int? _lastHoveredIndex;

    private const int DenseSeriesAnimationThreshold = 250;
    private static readonly TimeSpan SmoothAnimationSpeed = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan InstantAnimationSpeed = TimeSpan.FromMilliseconds(1);

    static CartesianChartCard()
    {
        SeriesProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.UpdateAnimationSpeedForDensity();
        });

        LegendItemsProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.HasLegend = card.LegendItems is not null && card.LegendItems.Any();
        });

        SectionsProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.RebuildCombinedSections();
        });

        PlotClickHandlerProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.Chart.Cursor = card.PlotClickHandler is not null
                ? new Cursor(StandardCursorType.Hand)
                : null;
        });
    }

    public CartesianChartCard()
    {
        InitializeComponent();

        _barHoverSection = new RectangularSection
        {
            IsVisible = false,
            ZIndex = -1,
            Fill = new SolidColorPaint(new SKColor(215, 215, 215, 225))
        };

        _combinedSections.Add(_barHoverSection);
        Chart.Sections = _combinedSections;

        TooltipBorder.DataContext = _tooltipVm;
        Chart.PointerMoved += OnChartPointerMoved;
        Chart.PointerExited += OnChartPointerExited;
        Chart.PointerPressed += OnChartPointerPressed;
    }

    private void UpdateAnimationSpeedForDensity()
    {
        int totalPoints = 0;
        if (Series is not null)
        {
            foreach (var s in Series)
            {
                if (s.Values is System.Collections.ICollection col)
                {
                    totalPoints += col.Count;
                }
                if (totalPoints > DenseSeriesAnimationThreshold) break;
            }
        }

        // Use 1ms (single instant frame) on dense series (e.g. 2,000-day daily or 500-bar hourly charts)
        // so they render crisply without multi-frame stuttering or LiveCharts2's TimeSpan.Zero invalidation quirk.
        Chart.AnimationsSpeed = totalPoints > DenseSeriesAnimationThreshold
            ? InstantAnimationSpeed
            : SmoothAnimationSpeed;
    }

    private void RebuildCombinedSections()
    {
        _combinedSections.Clear();
        if (Sections is not null)
        {
            foreach (var s in Sections)
                _combinedSections.Add(s);
        }
        _barHoverSection.IsVisible = false;
        _combinedSections.Add(_barHoverSection);
        _lastHoveredIndex = null;
    }

    private void OnChartPointerMoved(object? sender, PointerEventArgs e)
    {
        UpdateHoverAndTooltip(e.GetPosition(Chart), e.GetPosition(ChartHost));
    }

    private void UpdateHoverAndTooltip(Point chartPos, Point hostPos)
    {
        var provider = TooltipProvider;
        if (provider is null)
        {
            HideTooltip();
            return;
        }

        var core = Chart.CoreChart;
        if (core is null)
        {
            HideTooltip();
            return;
        }

        var marginLoc = core.DrawMarginLocation;
        var marginSize = core.DrawMarginSize;
        if (chartPos.X < marginLoc.X || chartPos.X > marginLoc.X + marginSize.Width ||
            chartPos.Y < marginLoc.Y || chartPos.Y > marginLoc.Y + marginSize.Height)
        {
            HideTooltip();
            return;
        }

        var dataPt = Chart.ScalePixelsToData(new LvcPointD(chartPos.X, chartPos.Y));
        int hoveredIndex = (int)Math.Round(dataPt.X);

        var data = provider(hoveredIndex);
        if (data is null || data.Rows.Count == 0)
        {
            HideTooltip();
            return;
        }

        ApplyHoverVisuals(hoveredIndex, data, marginLoc, marginSize);
        ShowAndPositionTooltip(data, hostPos);
    }

    public void ShowHoverAtIndex(int hoveredIndex)
    {
        var provider = TooltipProvider;
        var core = Chart.CoreChart;
        if (provider is null || core is null) return;

        var data = provider(hoveredIndex);
        if (data is null || data.Rows.Count == 0) return;

        var marginLoc = core.DrawMarginLocation;
        var marginSize = core.DrawMarginSize;
        ApplyHoverVisuals(hoveredIndex, data, marginLoc, marginSize);

        var px = Chart.ScaleDataToPixels(new LvcPointD(hoveredIndex, 0)).X;
        var py = marginLoc.Y + marginSize.Height * 0.45;
        ShowAndPositionTooltip(data, new Point(px, py));
    }

    private void ApplyHoverVisuals(int hoveredIndex, ChartTooltipData data, LvcPoint marginLoc, LvcSize marginSize)
    {
        if (HoverStyle == ChartHoverStyle.BarHighlight)
        {
            HoverOverlayCanvas.Children.Clear();
            if (_lastHoveredIndex != hoveredIndex || !_barHoverSection.IsVisible)
            {
                _barHoverSection.Xi = hoveredIndex - 0.5;
                _barHoverSection.Xj = hoveredIndex + 0.5;
                _barHoverSection.IsVisible = true;
                _lastHoveredIndex = hoveredIndex;
            }
        }
        else if (HoverStyle == ChartHoverStyle.LineCrosshair)
        {
            if (_barHoverSection.IsVisible)
                _barHoverSection.IsVisible = false;

            HoverOverlayCanvas.Children.Clear();
            double xPx = Chart.ScaleDataToPixels(new LvcPointD(hoveredIndex, 0)).X;

            if (xPx >= marginLoc.X - 1 && xPx <= marginLoc.X + marginSize.Width + 1)
            {
                var line = new Line
                {
                    StartPoint = new Point(xPx, marginLoc.Y),
                    EndPoint = new Point(xPx, marginLoc.Y + marginSize.Height),
                    Stroke = CrosshairBrush,
                    StrokeThickness = 1
                };
                HoverOverlayCanvas.Children.Add(line);

                if (data.LineMarkers is not null)
                {
                    foreach (var m in data.LineMarkers)
                    {
                        var pt = Chart.ScaleDataToPixels(new LvcPointD(hoveredIndex, m.YValue));
                        if (pt.Y < marginLoc.Y - 6 || pt.Y > marginLoc.Y + marginSize.Height + 6) continue;

                        const double size = 10;
                        var dot = new Ellipse
                        {
                            Width = size,
                            Height = size,
                            Fill = m.ColorBrush,
                            Stroke = Brushes.White,
                            StrokeThickness = 2
                        };
                        Canvas.SetLeft(dot, pt.X - size / 2.0);
                        Canvas.SetTop(dot, pt.Y - size / 2.0);
                        HoverOverlayCanvas.Children.Add(dot);
                    }
                }
            }

            _lastHoveredIndex = hoveredIndex;
        }
    }

    private void ShowAndPositionTooltip(ChartTooltipData data, Point hostPos)
    {
        _tooltipVm.Update(data);
        TooltipBorder.IsVisible = true;

        double hostW = ChartHost.Bounds.Width;
        double hostH = ChartHost.Bounds.Height;
        double tipW = TooltipBorder.Bounds.Width > 0 ? TooltipBorder.Bounds.Width : 210;
        double tipH = TooltipBorder.Bounds.Height > 0 ? TooltipBorder.Bounds.Height : 110;

        double x = hostPos.X + 18;
        if (x + tipW > hostW - 6)
        {
            x = hostPos.X - tipW - 18;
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

    private void OnChartPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var clickHandler = PlotClickHandler;
        var doubleClickHandler = PlotDoubleClickHandler;
        if (clickHandler is null && doubleClickHandler is null) return;
        if (!e.GetCurrentPoint(Chart).Properties.IsLeftButtonPressed) return;

        var core = Chart.CoreChart;
        if (core is null) return;

        var pos = e.GetPosition(Chart);
        var marginLoc = core.DrawMarginLocation;
        var marginSize = core.DrawMarginSize;
        if (pos.X < marginLoc.X || pos.X > marginLoc.X + marginSize.Width ||
            pos.Y < marginLoc.Y || pos.Y > marginLoc.Y + marginSize.Height)
        {
            return;
        }

        var dataPt = Chart.ScalePixelsToData(new LvcPointD(pos.X, pos.Y));
        int index = (int)Math.Round(dataPt.X);

        string? clickedSeriesName = null;
        var barSeries = Series?.OfType<StackedColumnSeries<double>>().ToList();
        if (barSeries is { Count: > 0 })
        {
            int dataCount = GetSeriesValueCount(barSeries[0]);
            if (index >= 0 && index < dataCount)
            {
                double barCenterX = Chart.ScaleDataToPixels(new LvcPointD(index, 0)).X;
                double slotWidthPx = dataCount >= 2
                    ? Math.Abs(Chart.ScaleDataToPixels(new LvcPointD(1, 0)).X - Chart.ScaleDataToPixels(new LvcPointD(0, 0)).X)
                    : marginSize.Width;
                var first = barSeries[0];
                double drawnBarW = Math.Min(first.MaxBarWidth, Math.Max(2.0, slotWidthPx - 2.0 * first.Padding));
                double hitHalfW = Math.Min(slotWidthPx / 2.0, Math.Max(drawnBarW / 2.0, 4.0));

                if (Math.Abs(pos.X - barCenterX) <= hitHalfW && dataPt.Y >= 0)
                {
                    double cumY = 0;
                    foreach (var s in barSeries)
                    {
                        double v = GetSeriesValueAt(s, index);
                        if (v > 0)
                        {
                            if (dataPt.Y >= cumY && dataPt.Y <= cumY + v)
                            {
                                clickedSeriesName = s.Name;
                                break;
                            }
                            cumY += v;
                        }
                    }
                }
            }
        }

        var info = new ChartPlotClickInfo(index, clickedSeriesName);
        if (e.ClickCount >= 2 && doubleClickHandler is not null)
        {
            doubleClickHandler(info);
            return;
        }

        if (clickHandler is not null)
        {
            clickHandler(info);
            UpdateHoverAndTooltip(pos, e.GetPosition(ChartHost));
        }
    }

    private static int GetSeriesValueCount(StackedColumnSeries<double> series) => series.Values?.Count ?? 0;

    private static double GetSeriesValueAt(StackedColumnSeries<double> series, int index) => series.Values switch
    {
        IReadOnlyList<double> rol => index >= 0 && index < rol.Count ? rol[index] : 0.0,
        IList<double> list => index >= 0 && index < list.Count ? list[index] : 0.0,
        _ => series.Values?.ElementAtOrDefault(index) ?? 0.0
    };

    private void HideTooltip()
    {
        _tooltipVm.Hide();
        TooltipBorder.IsVisible = false;
        HoverOverlayCanvas.Children.Clear();
        if (_barHoverSection.IsVisible)
            _barHoverSection.IsVisible = false;
        _lastHoveredIndex = null;
    }
}
