using System.Globalization;
using Avalonia.Media;
using LiveChartsCore.Drawing;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;

namespace DayAhead.App.Controls;

public static class ChartHelpers
{
    private static readonly SKTypeface UiTypeface =
        SKTypeface.FromFamilyName("Inter") ?? SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;

    public static SKColor ParseSkColor(string hex) => SKColor.Parse(hex);
    public static SolidColorBrush ParseBrush(string hex) => new(Color.Parse(hex));

    public static SolidColorPaint MutedLabelPaint => new(SKColor.Parse("#868990"))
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

    public static List<RectangularSection> BuildAxisSpineSections(double minX, double minY) =>
    [
        new RectangularSection { Xi = minX, Xj = minX, ZIndex = 0, Stroke = AxisSpinePaint },
        new RectangularSection { Yi = minY, Yj = minY, ZIndex = 0, Stroke = AxisSpinePaint }
    ];

    public static Axis[] BuildCategoryXAxis(
        IReadOnlyList<string> labels,
        bool isLineChart = false,
        double rotation = 0,
        double textSize = 12)
    {
        int count = labels.Count;
        double minLimit = isLineChart ? 0 : -0.5;
        double maxLimit = isLineChart ? Math.Max(1, count - 1) : Math.Max(0.5, count - 0.5);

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
                TextSize = textSize,
                LabelsPaint = MutedLabelPaint,
                SeparatorsPaint = null,
                TicksPaint = null,
                ShowSeparatorLines = false,
                Padding = new Padding(2, 6, 2, 0)
            }
        ];
    }

    public static Axis[] BuildContinuousXAxis(
        double minX,
        double maxX,
        Func<double, string> formatter,
        double targetTicks = 6.0)
    {
        double safeMax = maxX > minX ? maxX : minX + 1;
        double step = ComputeNiceStep(safeMax - minX, targetTicks);

        return
        [
            new Axis
            {
                MinLimit = minX,
                MaxLimit = safeMax,
                MinStep = step,
                ForceStepToMin = true,
                TextSize = 11.5,
                LabelsPaint = MutedLabelPaint,
                SeparatorsPaint = null,
                TicksPaint = AxisSpinePaint,
                ShowSeparatorLines = false,
                Padding = new Padding(2, 6, 2, 0),
                Labeler = value => value >= minX - 1e-6 && value <= safeMax + 1e-6
                    ? formatter(value)
                    : string.Empty
            }
        ];
    }

    public static (Axis[] Axes, double MinY) BuildNumericYAxis(
        double maxDataValue,
        Func<double, string> formatter,
        double minDataValue = 0)
    {
        double safeMax = Math.Max(0.01, maxDataValue);
        double minY = Math.Min(0, minDataValue);
        double step = ComputeNiceStep(safeMax - minY, targetTicks: 4.0);
        double maxY = Math.Ceiling(safeMax / step) * step;
        if (maxY <= minY) maxY = minY + step;

        var axis = new Axis
        {
            MinLimit = minY,
            MaxLimit = maxY,
            MinStep = step,
            ForceStepToMin = true,
            TextSize = 12,
            LabelsPaint = MutedLabelPaint,
            SeparatorsPaint = DashedGridPaint,
            ZeroPaint = AxisSpinePaint,
            TicksPaint = AxisSpinePaint,
            Padding = new Padding(0, 0, 6, 0),
            Labeler = value => value <= maxY + 1e-6 ? formatter(value) : string.Empty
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

    public static string FormatKwhTick(double val)
        => val >= 1000
            ? $"{val / 1000.0:0.#}k"
            : val >= 10 ? $"{val:0}" : $"{val:0.##}";

    public static string FormatHoursTick(double val)
        => val >= 1000 ? $"{val / 1000.0:0.#}k h" : $"{val:0} h";

    public static string FormatEurTick(double val)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.##}", val);

    public static string FormatPriceTick(double val)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.00}", val);
}
