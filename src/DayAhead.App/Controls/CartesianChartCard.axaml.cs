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

namespace DayAhead.App.Controls;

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

    public static readonly StyledProperty<Func<double, ChartTooltipData?>?> ContinuousTooltipProviderProperty =
        AvaloniaProperty.Register<CartesianChartCard, Func<double, ChartTooltipData?>?>(nameof(ContinuousTooltipProvider));

    public static readonly StyledProperty<IEnumerable<ChartLegendItem>?> LegendItemsProperty =
        AvaloniaProperty.Register<CartesianChartCard, IEnumerable<ChartLegendItem>?>(nameof(LegendItems));

    public static readonly StyledProperty<ChartHoverStyle> HoverStyleProperty =
        AvaloniaProperty.Register<CartesianChartCard, ChartHoverStyle>(nameof(HoverStyle), ChartHoverStyle.BarHighlight);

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

    public Func<double, ChartTooltipData?>? ContinuousTooltipProvider
    {
        get => GetValue(ContinuousTooltipProviderProperty);
        set => SetValue(ContinuousTooltipProviderProperty, value);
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

    private static readonly IBrush CrosshairBrush = new SolidColorBrush(Color.Parse("#D0D2D6"));
    private readonly ChartTooltipViewModel _tooltipVm = new();
    private readonly ObservableCollection<RectangularSection> _combinedSections = [];
    private readonly RectangularSection _barHoverSection;
    private int? _lastHoveredIndex;

    static CartesianChartCard()
    {
        LegendItemsProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.HasLegend = card.LegendItems is not null && card.LegendItems.Any();
        });

        SectionsProperty.Changed.AddClassHandler<CartesianChartCard>((card, _) =>
        {
            card.RebuildCombinedSections();
        });
    }

    public CartesianChartCard()
    {
        InitializeComponent();

        _barHoverSection = new RectangularSection
        {
            IsVisible = false,
            ZIndex = -1,
            Fill = new SolidColorPaint(new SKColor(215, 215, 215, 32))
        };

        _combinedSections.Add(_barHoverSection);
        Chart.Sections = _combinedSections;

        TooltipBorder.DataContext = _tooltipVm;
        Chart.PointerMoved += OnChartPointerMoved;
        Chart.PointerExited += OnChartPointerExited;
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
        var continuousProvider = ContinuousTooltipProvider;
        var provider = TooltipProvider;
        if (continuousProvider is null && provider is null)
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

        var marginLoc = core.DrawMarginLocation;
        var marginSize = core.DrawMarginSize;
        if (pos.X < marginLoc.X || pos.X > marginLoc.X + marginSize.Width ||
            pos.Y < marginLoc.Y || pos.Y > marginLoc.Y + marginSize.Height)
        {
            HideTooltip();
            return;
        }

        var dataPt = Chart.ScalePixelsToData(new LvcPointD(pos.X, pos.Y));

        ChartTooltipData? data;
        double hoveredX;
        if (continuousProvider is not null)
        {
            data = continuousProvider(dataPt.X);
            hoveredX = data?.SnapX ?? dataPt.X;
        }
        else
        {
            int hoveredIndex = (int)Math.Round(dataPt.X);
            data = provider!(hoveredIndex);
            hoveredX = hoveredIndex;
        }

        if (data is null || data.Rows.Count == 0)
        {
            HideTooltip();
            return;
        }

        ApplyHoverVisuals(hoveredX, data, marginLoc, marginSize);
        ShowAndPositionTooltip(data, e.GetPosition(ChartHost));
    }

    private void ApplyHoverVisuals(double hoveredX, ChartTooltipData data, LvcPoint marginLoc, LvcSize marginSize)
    {
        if (HoverStyle == ChartHoverStyle.BarHighlight)
        {
            int hoveredIndex = (int)Math.Round(hoveredX);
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
            double xPx = Chart.ScaleDataToPixels(new LvcPointD(hoveredX, 0)).X;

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
                        var pt = Chart.ScaleDataToPixels(new LvcPointD(hoveredX, m.YValue));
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

            _lastHoveredIndex = null;
        }
    }

    private void ShowAndPositionTooltip(ChartTooltipData data, Point hostPos)
    {
        _tooltipVm.Update(data);
        TooltipBorder.IsVisible = true;

        double hostW = ChartHost.Bounds.Width;
        double hostH = ChartHost.Bounds.Height;
        double tipW = TooltipBorder.Bounds.Width > 0 ? TooltipBorder.Bounds.Width : 220;
        double tipH = TooltipBorder.Bounds.Height > 0 ? TooltipBorder.Bounds.Height : 120;

        double x = hostPos.X + 18;
        if (x + tipW > hostW - 6)
            x = hostPos.X - tipW - 18;
        x = Math.Clamp(x, 4, Math.Max(4, hostW - tipW - 4));

        double y = hostPos.Y - 12;
        if (y + tipH > hostH - 4)
            y = hostH - tipH - 4;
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
        HoverOverlayCanvas.Children.Clear();
        if (_barHoverSection.IsVisible)
            _barHoverSection.IsVisible = false;
        _lastHoveredIndex = null;
    }
}
