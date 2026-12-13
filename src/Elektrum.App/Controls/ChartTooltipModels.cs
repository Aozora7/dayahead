using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Elektrum.App.Controls;

public enum ChartHoverStyle
{
    None,
    BarHighlight,
    LineCrosshair
}

public sealed record ChartHoverMarker(double YValue, IBrush ColorBrush);

public sealed record ChartTooltipRow(
    IBrush ColorBrush,
    string Label,
    string FormattedValue,
    IBrush? ValueBrush = null)
{
    public IBrush EffectiveValueBrush => ValueBrush ?? DefaultTextBrush;
    private static readonly IBrush DefaultTextBrush = new SolidColorBrush(Color.Parse("#C1C2C5"));
}

public sealed record ChartTooltipData(
    string Header,
    IReadOnlyList<ChartTooltipRow> Rows,
    string? TotalLabel = null,
    string? TotalValue = null,
    IReadOnlyList<ChartHoverMarker>? LineMarkers = null,
    double? SnapX = null);

public sealed record ChartLegendItem(
    IBrush ColorBrush,
    string Label);

public sealed partial class ChartTooltipViewModel : ObservableObject
{
    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private string _header = string.Empty;
    [ObservableProperty] private bool _hasTotal;
    [ObservableProperty] private string _totalLabel = "Total";
    [ObservableProperty] private string _totalValue = string.Empty;

    public ObservableCollection<ChartTooltipRow> Rows { get; } = [];

    public void Update(ChartTooltipData? data)
    {
        if (data is null || data.Rows.Count == 0)
        {
            IsVisible = false;
            return;
        }

        Header = data.Header;
        Rows.Clear();
        foreach (var r in data.Rows) Rows.Add(r);
        HasTotal = !string.IsNullOrEmpty(data.TotalValue);
        TotalLabel = data.TotalLabel ?? "Total";
        TotalValue = data.TotalValue ?? string.Empty;
        IsVisible = true;
    }

    public void Hide() => IsVisible = false;
}
