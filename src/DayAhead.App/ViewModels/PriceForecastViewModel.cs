using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DayAhead.App.Controls;
using DayAhead.Core.Domain;
using DayAhead.Core.Market;
using DayAhead.Core.Models;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Drawing;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;

namespace DayAhead.App.ViewModels;

public sealed record ForecastDailyDisplayRow(
    string DayLabel,
    string SourceText,
    string AvgPriceText,
    string MinPriceText,
    string MaxPriceText,
    string VolatilityText,
    string SpikeRiskText);

public sealed record ForecastHourlyDisplayRow(
    string DayLabel,
    string TimeRange,
    string SourceText,
    string RawPriceText,
    string VatPriceText,
    string FeesPriceText,
    string DriversText,
    bool IsCurrentSlot,
    bool IsSpikeRisk);

internal static class ForecastSeriesPartitioner
{
    public static (List<ObservablePoint> ActualPoints, List<ObservablePoint> ForecastPoints) SplitByActual(
        IReadOnlyList<double> values,
        IReadOnlyList<bool> isActual)
    {
        var actual = new List<ObservablePoint>();
        var forecast = new List<ObservablePoint>();

        for (int i = 0; i < values.Count; i++)
        {
            if (i > 0 && isActual[i] != isActual[i - 1])
            {
                double midX = i - 0.5;
                double midY = Math.Round((values[i - 1] + values[i]) / 2.0, 5);

                if (isActual[i - 1])
                {
                    actual.Add(new ObservablePoint(midX, midY));
                    actual.Add(new ObservablePoint(midX, null));
                    forecast.Add(new ObservablePoint(midX, midY));
                }
                else
                {
                    forecast.Add(new ObservablePoint(midX, midY));
                    forecast.Add(new ObservablePoint(midX, null));
                    actual.Add(new ObservablePoint(midX, midY));
                }
            }

            if (isActual[i])
                actual.Add(new ObservablePoint(i, values[i]));
            else
                forecast.Add(new ObservablePoint(i, values[i]));
        }

        if (actual.Count > 0 && actual[^1].Y is null)
            actual.RemoveAt(actual.Count - 1);
        if (forecast.Count > 0 && forecast[^1].Y is null)
            forecast.RemoveAt(forecast.Count - 1);

        return (actual, forecast);
    }

    public static List<(double StartX, double EndX)> FindForecastSpans(IReadOnlyList<bool> isActual)
    {
        var spans = new List<(double StartX, double EndX)>();
        int i = 0;
        while (i < isActual.Count)
        {
            if (isActual[i])
            {
                i++;
                continue;
            }

            int startIdx = i;
            while (i < isActual.Count && !isActual[i])
                i++;
            int endIdx = i - 1;

            double startX = startIdx > 0 ? startIdx - 0.5 : 0.0;
            double endX = endIdx < isActual.Count - 1 ? endIdx + 0.5 : Math.Max(1, isActual.Count - 1);
            spans.Add((startX, endX));
        }

        return spans;
    }

    public static List<double> FindTransitionBoundaries(IReadOnlyList<bool> isActual)
    {
        var boundaries = new List<double>();
        for (int i = 1; i < isActual.Count; i++)
        {
            if (isActual[i] != isActual[i - 1])
                boundaries.Add(i - 0.5);
        }

        return boundaries;
    }
}

public sealed partial class PriceForecastViewModel : ObservableObject
{
    private readonly IPriceForecastService _forecastService;
    private readonly IBillCalculator _billCalculator;

    private PriceForecastSnapshot? _snapshot;
    private BillingSettings _billingSettings = BillingSettings.CreateDefault();
    private double _referenceMonthlyKwh = 150.0;
    private bool _hasLoadedOnce;
    private bool _suppressPreferenceCallback;

    public event Action? PreferencesChanged;

    private static readonly SolidColorBrush BrandBrush = ChartHelpers.ParseBrush("#1791E8");
    private static readonly SolidColorBrush TealBrush = ChartHelpers.ParseBrush("#12B886");
    private static readonly SolidColorBrush AmberBrush = ChartHelpers.ParseBrush("#DFA638");
    private static readonly SolidColorBrush VioletBrush = ChartHelpers.ParseBrush("#9775FA");
    private static readonly SolidColorBrush NowMarkerBrush = ChartHelpers.ParseBrush("#E9ECEF");
    private static readonly SolidColorBrush MutedBrush = ChartHelpers.ParseBrush("#909296");

    public PriceForecastViewModel(IPriceForecastService forecastService, IBillCalculator billCalculator)
    {
        _forecastService = forecastService;
        _billCalculator = billCalculator;
    }

    // Zone selection: LV / EE / LT
    [ObservableProperty] private string _selectedZone = "lv";
    public bool IsLvZone => string.Equals(SelectedZone, "lv", StringComparison.OrdinalIgnoreCase);
    public bool IsEeZone => string.Equals(SelectedZone, "ee", StringComparison.OrdinalIgnoreCase);
    public bool IsLtZone => string.Equals(SelectedZone, "lt", StringComparison.OrdinalIgnoreCase);

    partial void OnSelectedZoneChanged(string value)
    {
        OnPropertyChanged(nameof(IsLvZone));
        OnPropertyChanged(nameof(IsEeZone));
        OnPropertyChanged(nameof(IsLtZone));
        TitleText = $"Spot Price Forecast ({value.ToUpperInvariant()})";
        if (!_suppressPreferenceCallback)
        {
            PreferencesChanged?.Invoke();
            _ = LoadAsync(forceRefresh: false);
        }
    }

    // Horizon selection: 48h / 7 Days / All
    [ObservableProperty] private ForecastHorizonRange _selectedHorizon = ForecastHorizonRange.SevenDays;
    public bool IsHours48Range => SelectedHorizon == ForecastHorizonRange.Hours48;
    public bool IsSevenDaysRange => SelectedHorizon == ForecastHorizonRange.SevenDays;
    public bool IsAllRange => SelectedHorizon == ForecastHorizonRange.All;

    partial void OnSelectedHorizonChanged(ForecastHorizonRange value)
    {
        OnPropertyChanged(nameof(IsHours48Range));
        OnPropertyChanged(nameof(IsSevenDaysRange));
        OnPropertyChanged(nameof(IsAllRange));
        RebuildView();
        if (!_suppressPreferenceCallback)
            PreferencesChanged?.Invoke();
    }

    // Price mode selection: Raw / Incl. VAT / Incl. VAT + Fees
    [ObservableProperty] private SpotPriceDisplayMode _selectedPriceMode = SpotPriceDisplayMode.Raw;
    public bool IsRawMode => SelectedPriceMode == SpotPriceDisplayMode.Raw;
    public bool IsInclVatMode => SelectedPriceMode == SpotPriceDisplayMode.InclVat;
    public bool IsInclVatAndFeesMode => SelectedPriceMode == SpotPriceDisplayMode.InclVatAndFees;

    partial void OnSelectedPriceModeChanged(SpotPriceDisplayMode value)
    {
        OnPropertyChanged(nameof(IsRawMode));
        OnPropertyChanged(nameof(IsInclVatMode));
        OnPropertyChanged(nameof(IsInclVatAndFeesMode));
        RebuildView();
        if (!_suppressPreferenceCallback)
            PreferencesChanged?.Invoke();
    }

    public void ApplyPreferences(string zone, ForecastHorizonRange horizon, SpotPriceDisplayMode priceMode)
    {
        _suppressPreferenceCallback = true;
        try
        {
            SelectedZone = BalticForecastClient.NormalizeZone(zone);
            SelectedHorizon = horizon;
            SelectedPriceMode = priceMode;
        }
        finally
        {
            _suppressPreferenceCallback = false;
        }
    }

    // Loading & status
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _hasError;
    [ObservableProperty] private string _errorMessage = string.Empty;
    [ObservableProperty] private string _titleText = "Spot Price Forecast (LV)";
    [ObservableProperty] private string _subtitleText = "Baltic 7-day hourly spot price forecast via nordpool-predict-baltics";
    [ObservableProperty] private string _statusBadgeText = "Loading forecast…";
    [ObservableProperty] private bool _hasFreshData;
    [ObservableProperty] private string _lastUpdatedText = string.Empty;
    [ObservableProperty] private bool _hasChartData;
    [ObservableProperty] private bool _isEmptyState;

    // KPI Cards
    [ObservableProperty] private string _kpiNextHourPrice = "—";
    [ObservableProperty] private string _kpiNextHourLabel = "CURRENT / NEXT HOUR";
    [ObservableProperty] private string _kpiNextHourSlot = "Current 1-hour forecast";
    [ObservableProperty] private string _kpiAveragePrice = "—";
    [ObservableProperty] private string _kpiAverageSub = string.Empty;
    [ObservableProperty] private string _kpiLowestPrice = "—";
    [ObservableProperty] private string _kpiLowestSlot = string.Empty;
    [ObservableProperty] private string _kpiHighestPrice = "—";
    [ObservableProperty] private string _kpiHighestSlot = string.Empty;
    [ObservableProperty] private string _kpiCheapestWindowPrice = "—";
    [ObservableProperty] private string _kpiCheapestWindowSlot = string.Empty;

    // Chart
    [ObservableProperty] private IEnumerable<ISeries>? _priceSeries;
    [ObservableProperty] private IEnumerable<Axis>? _priceXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _priceYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _priceSections;
    [ObservableProperty] private IEnumerable<ChartLegendItem>? _priceLegend;
    [ObservableProperty] private Func<double, ChartTooltipData?>? _priceTooltipProvider;

    public ObservableCollection<ForecastDailyDisplayRow> DailyRows { get; } = [];
    public ObservableCollection<ForecastHourlyDisplayRow> HourlyRows { get; } = [];

    public void UpdateBillingContext(BillingSettings settings, double referenceMonthlyKwh = 150.0)
    {
        _billingSettings = settings;
        _referenceMonthlyKwh = referenceMonthlyKwh > 0 ? referenceMonthlyKwh : 150.0;
        if (_snapshot is not null)
        {
            RebuildView();
        }
    }

    public async Task EnsureLoadedAsync()
    {
        if (_hasLoadedOnce || IsLoading)
            return;

        await LoadAsync(forceRefresh: false);
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await LoadAsync(forceRefresh: true);
    }

    [RelayCommand]
    private void SetZone(string zone)
    {
        var normalized = BalticForecastClient.NormalizeZone(zone);
        if (!string.Equals(SelectedZone, normalized, StringComparison.OrdinalIgnoreCase))
        {
            SelectedZone = normalized;
        }
    }

    [RelayCommand]
    private void SetHorizon(string horizon)
    {
        SelectedHorizon = horizon switch
        {
            "48h" => ForecastHorizonRange.Hours48,
            "all" => ForecastHorizonRange.All,
            _ => ForecastHorizonRange.SevenDays
        };
    }

    [RelayCommand]
    private void SetPriceMode(string mode)
    {
        SelectedPriceMode = mode switch
        {
            "vat" => SpotPriceDisplayMode.InclVat,
            "fees" => SpotPriceDisplayMode.InclVatAndFees,
            _ => SpotPriceDisplayMode.Raw
        };
    }

    private async Task LoadAsync(bool forceRefresh)
    {
        IsLoading = true;
        HasError = false;
        ErrorMessage = string.Empty;
        StatusBadgeText = $"Fetching {SelectedZone.ToUpperInvariant()} forecast…";

        try
        {
            _snapshot = await _forecastService.GetForecastAsync(SelectedZone, forceRefresh);
            _hasLoadedOnce = true;

            if (!string.IsNullOrWhiteSpace(_snapshot.ErrorMessage))
            {
                ErrorMessage = _snapshot.ErrorMessage;
                HasError = true;
            }

            RebuildView();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to load forecast: {ex.Message}";
            HasError = true;
            StatusBadgeText = "Forecast unavailable";
            HasFreshData = false;
            IsEmptyState = _snapshot is null || !_snapshot.HasData;
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void RebuildView()
    {
        if (_snapshot is null)
            return;

        var nowUtc = DateTimeOffset.UtcNow;
        var today = LatviaTime.GetRigaDate(nowUtc);
        var tomorrow = today.AddDays(1);

        var allPoints = _snapshot.HourlyPoints;
        List<ForecastHourlyPoint> displayed = SelectDisplayedPoints(allPoints, nowUtc, today);

        HasFreshData = _snapshot.HasData && !HasError;
        if (_snapshot.GeneratedAtUtc is { } genUtc)
        {
            var localGen = LatviaTime.ToRigaLocal(genUtc);
            StatusBadgeText = $"Model run {localGen:dd MMM HH:mm}";
        }
        else if (_snapshot.HasData)
        {
            StatusBadgeText = "Forecast loaded";
        }
        else
        {
            StatusBadgeText = "No forecast data";
        }

        var updatedParts = new List<string>();
        if (_snapshot.HoldoutMaeCkwh is { } mae)
        {
            updatedParts.Add($"30d MAE ±{mae:0.0}c");
        }
        if (_snapshot.FetchedAtUtc is { } fetchedAt)
        {
            var localFetched = LatviaTime.ToRigaLocal(fetchedAt);
            updatedParts.Add(_snapshot.LoadedFromCache
                ? $"Cached · {localFetched:HH:mm}"
                : $"Updated · {localFetched:HH:mm}");
        }
        LastUpdatedText = string.Join(" · ", updatedParts);

        string monthKey = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var fees = SpotPriceCalculator.ResolveFeeContext(_billingSettings, _billCalculator, monthKey, _referenceMonthlyKwh);

        SubtitleText = BuildSubtitle(displayed, fees);
        HasChartData = displayed.Count > 0;
        IsEmptyState = !HasChartData && !HasError;

        RebuildKpis(displayed, allPoints, nowUtc, fees, today, tomorrow);
        RebuildChart(displayed, nowUtc, fees, today, tomorrow);
        RebuildDailyTable(displayed, fees, today, tomorrow);
        RebuildHourlyTable(displayed, nowUtc, fees, today, tomorrow);
    }

    private List<ForecastHourlyPoint> SelectDisplayedPoints(
        IReadOnlyList<ForecastHourlyPoint> allPoints,
        DateTimeOffset nowUtc,
        DateOnly today)
    {
        if (allPoints.Count == 0)
            return [];

        if (SelectedHorizon == ForecastHorizonRange.All)
            return [.. allPoints];

        if (SelectedHorizon == ForecastHorizonRange.Hours48)
        {
            var currentHourStartUtc = new DateTimeOffset(
                nowUtc.UtcDateTime.Year,
                nowUtc.UtcDateTime.Month,
                nowUtc.UtcDateTime.Day,
                nowUtc.UtcDateTime.Hour,
                0, 0, TimeSpan.Zero);
            var endUtc = currentHourStartUtc.AddHours(48);
            var window = allPoints
                .Where(p => p.StartUtc >= currentHourStartUtc && p.StartUtc < endUtc)
                .ToList();
            if (window.Count > 0)
                return window;

            return allPoints.Take(48).ToList();
        }

        // SevenDays: from today 00:00 Riga local onward (or all if dataset predates today)
        var upcoming = allPoints.Where(p => p.LocalDate >= today).ToList();
        return upcoming.Count > 0 ? upcoming : [.. allPoints];
    }

    private string BuildSubtitle(IReadOnlyList<ForecastHourlyPoint> displayed, SpotPriceFeeContext fees)
    {
        string datePart = displayed.Count > 0
            ? $"{displayed[0].LocalStart:ddd dd MMM} – {displayed[^1].LocalStart:ddd dd MMM}"
            : $"{SelectedZone.ToUpperInvariant()} forecast";

        bool hasAnyActual = displayed.Any(p => p.HasActual);
        bool hasAnyForecast = displayed.Any(p => !p.HasActual);
        string rawModeLabel = (hasAnyActual, hasAnyForecast) switch
        {
            (true, true) => "Raw actual & forecast (excl. VAT)",
            (true, false) => "Raw actual spot (excl. VAT)",
            _ => "Raw forecast (excl. VAT)"
        };

        string modePart = SelectedPriceMode switch
        {
            SpotPriceDisplayMode.Raw => rawModeLabel,
            SpotPriceDisplayMode.InclVat => $"Incl. {fees.VatRatePercent:0.##}% VAT",
            SpotPriceDisplayMode.InclVatAndFees =>
                $"Incl. {fees.VatRatePercent:0.##}% VAT + €{fees.DistributionDeliveryEurPerKwh:0.00000} delivery + €{fees.TradingFeeEurPerKwh:0.00000} trading",
            _ => string.Empty
        };

        return $"{datePart} · 1-hour intervals · {modePart}";
    }

    private void RebuildKpis(
        IReadOnlyList<ForecastHourlyPoint> displayed,
        IReadOnlyList<ForecastHourlyPoint> allPoints,
        DateTimeOffset nowUtc,
        SpotPriceFeeContext fees,
        DateOnly today,
        DateOnly tomorrow)
    {
        var currentOrNext = allPoints.FirstOrDefault(p => p.StartUtc <= nowUtc && nowUtc < p.StartUtc.AddHours(1))
            ?? allPoints.FirstOrDefault(p => p.StartUtc > nowUtc)
            ?? displayed.LastOrDefault();

        if (currentOrNext is not null)
        {
            bool isNow = currentOrNext.StartUtc <= nowUtc && nowUtc < currentOrNext.StartUtc.AddHours(1);
            KpiNextHourLabel = isNow
                ? (currentOrNext.HasActual ? "CURRENT HOUR (ACTUAL)" : "CURRENT HOUR (FORECAST)")
                : (currentOrNext.HasActual ? "NEXT HOUR (ACTUAL)" : "NEXT HOUR (FORECAST)");
            double val = SpotPriceCalculator.ComputePrice(currentOrNext.EffectiveEurPerKwh, SelectedPriceMode, fees);
            KpiNextHourPrice = FormatPrice(val);
            string dayPrefix = FormatDayPrefix(currentOrNext.LocalDate, today, tomorrow);
            string spikeSuffix = (!currentOrNext.HasActual && currentOrNext.SpikeRisk) ? " · Spike risk" : string.Empty;
            KpiNextHourSlot = $"{(isNow ? "Now" : dayPrefix.TrimEnd())} · {currentOrNext.LocalStart:HH:mm}–{currentOrNext.LocalEnd:HH:mm}{spikeSuffix}";
        }
        else
        {
            KpiNextHourLabel = "CURRENT HOUR FORECAST";
            KpiNextHourPrice = "—";
            KpiNextHourSlot = "Current 1-hour forecast";
        }

        if (displayed.Count == 0)
        {
            KpiAveragePrice = "—";
            KpiAverageSub = string.Empty;
            KpiLowestPrice = "—";
            KpiLowestSlot = string.Empty;
            KpiHighestPrice = "—";
            KpiHighestSlot = string.Empty;
            KpiCheapestWindowPrice = "—";
            KpiCheapestWindowSlot = string.Empty;
            return;
        }

        var computed = displayed
            .Select(p => (Point: p, Value: SpotPriceCalculator.ComputePrice(p.EffectiveEurPerKwh, SelectedPriceMode, fees)))
            .ToList();

        double avg = computed.Average(x => x.Value);
        var minItem = computed.MinBy(x => x.Value);
        var maxItem = computed.MaxBy(x => x.Value);
        int dayCount = displayed.Select(p => p.LocalDate).Distinct().Count();
        int spikeCount = displayed.Count(p => !p.HasActual && p.SpikeRisk);
        int actualCount = displayed.Count(p => p.HasActual);
        int forecastCount = displayed.Count - actualCount;

        KpiAveragePrice = FormatPrice(avg);
        if (spikeCount > 0)
            KpiAverageSub = $"{displayed.Count} h ({dayCount} d) · {spikeCount} spike-risk h";
        else if (actualCount > 0 && forecastCount > 0)
            KpiAverageSub = $"{actualCount} h actual · {forecastCount} h forecast";
        else
            KpiAverageSub = $"{displayed.Count} hours · {dayCount} {(dayCount == 1 ? "day" : "days")}";

        KpiLowestPrice = FormatPrice(minItem.Value);
        KpiLowestSlot = FormatSlotLabel(minItem.Point, today, tomorrow);

        KpiHighestPrice = FormatPrice(maxItem.Value);
        KpiHighestSlot = FormatSlotLabel(maxItem.Point, today, tomorrow);

        var cheapestWindow = SpotPriceCalculator.FindCheapestHourlyWindow(displayed, SelectedPriceMode, fees, hours: 3);
        if (cheapestWindow is not null)
        {
            KpiCheapestWindowPrice = FormatPrice(cheapestWindow.AveragePriceEurPerKwh);
            string dayPrefix = FormatDayPrefix(DateOnly.FromDateTime(cheapestWindow.Start), today, tomorrow);
            KpiCheapestWindowSlot = $"{dayPrefix}{cheapestWindow.Start:HH:mm}–{cheapestWindow.End:HH:mm}";
        }
        else
        {
            KpiCheapestWindowPrice = "—";
            KpiCheapestWindowSlot = string.Empty;
        }
    }

    private void RebuildChart(
        IReadOnlyList<ForecastHourlyPoint> displayed,
        DateTimeOffset nowUtc,
        SpotPriceFeeContext fees,
        DateOnly today,
        DateOnly tomorrow)
    {
        if (displayed.Count == 0)
        {
            PriceSeries = [];
            PriceXAxes = [];
            PriceYAxes = [];
            PriceSections = [];
            PriceLegend = [];
            PriceTooltipProvider = null;
            return;
        }

        bool[] isActual = displayed.Select(p => p.HasActual).ToArray();
        bool hasAnyActual = isActual.Any(a => a);
        bool hasAnyForecast = isActual.Any(a => !a);

        var yValues = displayed
            .Select(p => Math.Round(SpotPriceCalculator.ComputePrice(p.EffectiveEurPerKwh, SelectedPriceMode, fees), 5))
            .ToArray();

        var vatStroke = ChartHelpers.ParseSkColor("#DFA638");
        var vatActualFill = ChartHelpers.ParseSkColor("#4A3B1E");
        var vatForecastFill = ChartHelpers.ParseSkColor("#42351C");
        var actualStroke = ChartHelpers.ParseSkColor("#1791E8");
        var actualFill = ChartHelpers.ParseSkColor("#183F61");
        var forecastStroke = ChartHelpers.ParseSkColor("#9775FA");
        var forecastFill = ChartHelpers.ParseSkColor("#2D2348");
        var feesStroke = ChartHelpers.ParseSkColor("#12B886");
        var feesFill = ChartHelpers.ParseSkColor("#15473C");
        var forecastBgTint = new SKColor(151, 117, 250, 18);

        bool includeFeesBand = SelectedPriceMode == SpotPriceDisplayMode.InclVatAndFees;
        bool includeVatBand = SelectedPriceMode is SpotPriceDisplayMode.InclVat or SpotPriceDisplayMode.InclVatAndFees;
        double feeBase = includeFeesBand ? fees.VariableFeesExclVatEurPerKwh : 0.0;

        var preVatValues = new double[displayed.Count];
        var feesTopPts = new ObservablePoint[displayed.Count];

        for (int i = 0; i < displayed.Count; i++)
        {
            double raw = displayed[i].EffectiveEurPerKwh;
            double preVat = Math.Round(feeBase + raw, 5);
            double feesTop = includeFeesBand
                ? Math.Round(Math.Clamp(feeBase, 0.0, Math.Max(0.0, preVat)), 5)
                : 0.0;

            preVatValues[i] = preVat;
            feesTopPts[i] = new ObservablePoint(i, feesTop);
        }

        var seriesList = new List<ISeries>();
        var legendList = new List<ChartLegendItem>();

        if (includeVatBand)
        {
            var (actualVatPts, forecastVatPts) = ForecastSeriesPartitioner.SplitByActual(yValues, isActual);
            if (actualVatPts.Count > 0)
            {
                seriesList.Add(new LineSeries<ObservablePoint>
                {
                    Name = $"VAT ({fees.VatRatePercent:0.##}%)",
                    Values = actualVatPts,
                    ZIndex = 1,
                    Stroke = new SolidColorPaint(vatStroke) { StrokeThickness = 2.0f },
                    Fill = new SolidColorPaint(vatActualFill),
                    GeometrySize = 0,
                    GeometryFill = null,
                    GeometryStroke = null,
                    LineSmoothness = 0
                });
            }

            if (forecastVatPts.Count > 0)
            {
                seriesList.Add(new LineSeries<ObservablePoint>
                {
                    Name = $"VAT Forecast ({fees.VatRatePercent:0.##}%)",
                    Values = forecastVatPts,
                    ZIndex = 1,
                    Stroke = new SolidColorPaint(vatStroke)
                    {
                        StrokeThickness = 2.0f,
                        PathEffect = new DashEffect([6, 3])
                    },
                    Fill = new SolidColorPaint(vatForecastFill),
                    GeometrySize = 0,
                    GeometryFill = null,
                    GeometryStroke = null,
                    LineSmoothness = 0
                });
            }

            legendList.Add(new ChartLegendItem(AmberBrush, $"VAT ({fees.VatRatePercent:0.##}%)"));
        }

        var (actualPricePts, forecastPricePts) = ForecastSeriesPartitioner.SplitByActual(preVatValues, isActual);
        float energyStrokeWidth = includeVatBand ? 1.5f : 2.2f;

        if (actualPricePts.Count > 0)
        {
            seriesList.Add(new LineSeries<ObservablePoint>
            {
                Name = "Actual Spot",
                Values = actualPricePts,
                ZIndex = 2,
                Stroke = new SolidColorPaint(actualStroke) { StrokeThickness = energyStrokeWidth },
                Fill = new SolidColorPaint(actualFill),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                LineSmoothness = 0
            });
            legendList.Add(new ChartLegendItem(BrandBrush, "Actual Spot"));
        }

        if (forecastPricePts.Count > 0)
        {
            seriesList.Add(new LineSeries<ObservablePoint>
            {
                Name = "Forecast",
                Values = forecastPricePts,
                ZIndex = 2,
                Stroke = new SolidColorPaint(forecastStroke)
                {
                    StrokeThickness = energyStrokeWidth,
                    PathEffect = new DashEffect([6, 3])
                },
                Fill = new SolidColorPaint(forecastFill),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                LineSmoothness = 0
            });
            legendList.Add(new ChartLegendItem(VioletBrush, "Forecast"));
        }

        if (includeFeesBand)
        {
            seriesList.Add(new LineSeries<ObservablePoint>
            {
                Name = "Fees",
                Values = feesTopPts,
                ZIndex = 3,
                Stroke = new SolidColorPaint(feesStroke) { StrokeThickness = 1.5f },
                Fill = new SolidColorPaint(feesFill),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                LineSmoothness = 0
            });
            legendList.Add(new ChartLegendItem(TealBrush, "Fees (Delivery + Trading)"));
        }

        int nowIdx = -1;
        for (int i = 0; i < displayed.Count; i++)
        {
            if (displayed[i].StartUtc <= nowUtc && nowUtc < displayed[i].StartUtc.AddHours(1))
            {
                nowIdx = i;
                break;
            }
        }

        if (nowIdx >= 0)
        {
            legendList.Add(new ChartLegendItem(NowMarkerBrush, "Now"));
        }

        PriceSeries = seriesList;
        PriceLegend = legendList;

        int tickStep = displayed.Count <= 52 ? 4 : 12;
        int maxIdx = Math.Max(1, displayed.Count - 1);
        PriceXAxes =
        [
            new Axis
            {
                MinLimit = 0,
                MaxLimit = maxIdx,
                MinStep = tickStep,
                ForceStepToMin = true,
                TextSize = 11.5,
                LabelsPaint = ChartHelpers.MutedLabelPaint,
                SeparatorsPaint = null,
                TicksPaint = ChartHelpers.AxisSpinePaint,
                ShowSeparatorLines = false,
                Padding = new Padding(2, 6, 2, 0),
                Labeler = val =>
                {
                    int idx = (int)Math.Round(val);
                    if (idx < 0 || idx >= displayed.Count) return string.Empty;
                    var dt = displayed[idx].LocalStart;
                    if (dt.Hour == 0)
                        return dt.ToString("ddd dd", CultureInfo.InvariantCulture);
                    if (displayed.Count <= 52)
                        return dt.ToString("HH:mm", CultureInfo.InvariantCulture);
                    return string.Empty;
                }
            }
        ];

        double minVal = Math.Min(yValues.Min(), preVatValues.Min());
        double maxVal = Math.Max(yValues.Max(), preVatValues.Max());

        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(maxVal, ChartHelpers.FormatPriceTick, minVal);
        PriceYAxes = yAxes;

        var sections = ChartHelpers.BuildAxisSpineSections(0, minY);

        if (hasAnyActual && hasAnyForecast)
        {
            foreach (var (startX, endX) in ForecastSeriesPartitioner.FindForecastSpans(isActual))
            {
                sections.Add(new RectangularSection
                {
                    Xi = startX,
                    Xj = endX,
                    ZIndex = -2,
                    Fill = new SolidColorPaint(forecastBgTint)
                });
            }

            foreach (double boundaryX in ForecastSeriesPartitioner.FindTransitionBoundaries(isActual))
            {
                sections.Add(new RectangularSection
                {
                    Xi = boundaryX,
                    Xj = boundaryX,
                    ZIndex = 10,
                    Stroke = new SolidColorPaint(forecastStroke)
                    {
                        StrokeThickness = 1.6f,
                        PathEffect = new DashEffect([5, 3])
                    }
                });
            }
        }

        // Midnight day separators (skip boundaries that already have a transition divider)
        for (int i = 1; i < displayed.Count; i++)
        {
            if (displayed[i].LocalStart.Hour == 0 && isActual[i] == isActual[i - 1])
            {
                sections.Add(new RectangularSection
                {
                    Xi = i - 0.5,
                    Xj = i - 0.5,
                    ZIndex = 9,
                    Stroke = new SolidColorPaint(SKColor.Parse("#45484F"))
                    {
                        StrokeThickness = 1.1f,
                        PathEffect = new DashEffect([4, 4])
                    }
                });
            }
        }

        if (nowIdx >= 0)
        {
            sections.Add(new RectangularSection
            {
                Xi = nowIdx,
                Xj = nowIdx,
                ZIndex = 10,
                Stroke = new SolidColorPaint(ChartHelpers.ParseSkColor("#E9ECEF"))
                {
                    StrokeThickness = 1.6f,
                    PathEffect = new DashEffect([4, 3])
                }
            });
        }

        PriceSections = sections;

        PriceTooltipProvider = dataX =>
        {
            int idx = Math.Clamp((int)Math.Round(dataX), 0, displayed.Count - 1);
            var p = displayed[idx];
            bool isActualPoint = p.HasActual;

            double rawVal = p.EffectiveEurPerKwh;
            double totalVal = yValues[idx];
            double preVatVal = feeBase + rawVal;
            double vatPart = includeVatBand ? totalVal - preVatVal : 0.0;

            string dayLabel = FormatDayName(p.LocalDate, today, tomorrow);
            string headerSuffix = isActualPoint
                ? " · Actual"
                : (p.SpikeRisk ? " · Forecast · Spike risk" : " · Forecast");

            var rows = new List<ChartTooltipRow>();
            if (includeVatBand)
            {
                rows.Add(new ChartTooltipRow(NowMarkerBrush, "Total", FormatPrice(totalVal)));
                rows.Add(new ChartTooltipRow(AmberBrush, $"VAT ({fees.VatRatePercent:0.##}%)", FormatPrice(vatPart)));
            }

            rows.Add(new ChartTooltipRow(
                isActualPoint ? BrandBrush : VioletBrush,
                isActualPoint ? "Actual spot" : "Forecast",
                $"{FormatPrice(rawVal)}  ({p.EffectiveCkwh:N2} c/kWh)"));

            if (includeFeesBand)
            {
                rows.Add(new ChartTooltipRow(TealBrush, "Fees (excl. VAT)", FormatPrice(feeBase)));
            }
            else if (!includeVatBand)
            {
                double vatTotal = SpotPriceCalculator.ComputePrice(rawVal, SpotPriceDisplayMode.InclVat, fees);
                double feesTotal = SpotPriceCalculator.ComputePrice(rawVal, SpotPriceDisplayMode.InclVatAndFees, fees);
                rows.Add(new ChartTooltipRow(AmberBrush, $"Incl. {fees.VatRatePercent:0.##}% VAT", FormatPrice(vatTotal)));
                rows.Add(new ChartTooltipRow(TealBrush, "Incl. VAT + fees", FormatPrice(feesTotal)));
            }

            if (!isActualPoint && p.SpikeRisk && Math.Abs(p.PredictedCkwh - p.PredictedUnscaledCkwh) > 0.01)
            {
                double unscaledConverted = SpotPriceCalculator.ComputePrice(p.PredictedUnscaledEurPerKwh, SelectedPriceMode, fees);
                rows.Add(new ChartTooltipRow(MutedBrush, "Unscaled base", FormatPrice(unscaledConverted)));
            }

            var driverText = FormatDrivers(p);
            if (!string.IsNullOrEmpty(driverText))
            {
                rows.Add(new ChartTooltipRow(MutedBrush, "Drivers", driverText));
            }

            var markerBrush = includeVatBand ? AmberBrush : (isActualPoint ? BrandBrush : VioletBrush);
            var markers = new List<ChartHoverMarker> { new(totalVal, markerBrush) };

            return new ChartTooltipData(
                Header: $"{dayLabel} · {p.LocalStart:HH:mm} – {p.LocalEnd:HH:mm}{headerSuffix}",
                Rows: rows,
                LineMarkers: markers,
                SnapX: idx);
        };
    }

    private void RebuildDailyTable(
        IReadOnlyList<ForecastHourlyPoint> displayed,
        SpotPriceFeeContext fees,
        DateOnly today,
        DateOnly tomorrow)
    {
        DailyRows.Clear();

        foreach (var group in displayed.GroupBy(p => p.LocalDate).OrderBy(g => g.Key))
        {
            var pts = group.ToList();
            var values = pts.Select(p => SpotPriceCalculator.ComputePrice(p.EffectiveEurPerKwh, SelectedPriceMode, fees)).ToList();
            double avg = values.Average();
            double min = values.Min();
            double max = values.Max();

            int actualCount = pts.Count(p => p.HasActual);
            string sourceText = actualCount == pts.Count ? "Actual" : actualCount > 0 ? "Partial" : "Forecast";

            var forecastPts = pts.Where(p => !p.HasActual).ToList();
            bool hasVol = forecastPts.Any(p => p.VolatileLikelihood.HasValue);
            double maxVol = hasVol
                ? forecastPts.Where(p => p.VolatileLikelihood.HasValue).Max(p => p.VolatileLikelihood!.Value)
                : 0.0;
            int spikeHours = forecastPts.Count(p => p.SpikeRisk);
            string spikeRiskText = forecastPts.Count == 0
                ? "—"
                : (spikeHours > 0 ? $"{spikeHours} h" : "None");

            DailyRows.Add(new ForecastDailyDisplayRow(
                DayLabel: FormatDayName(group.Key, today, tomorrow),
                SourceText: sourceText,
                AvgPriceText: FormatPrice(avg),
                MinPriceText: FormatPrice(min),
                MaxPriceText: FormatPrice(max),
                VolatilityText: hasVol ? $"{maxVol * 100.0:0}%" : "—",
                SpikeRiskText: spikeRiskText));
        }
    }

    private void RebuildHourlyTable(
        IReadOnlyList<ForecastHourlyPoint> displayed,
        DateTimeOffset nowUtc,
        SpotPriceFeeContext fees,
        DateOnly today,
        DateOnly tomorrow)
    {
        HourlyRows.Clear();

        foreach (var p in displayed)
        {
            double rawVal = SpotPriceCalculator.ComputePrice(p.EffectiveEurPerKwh, SpotPriceDisplayMode.Raw, fees);
            double vatVal = SpotPriceCalculator.ComputePrice(p.EffectiveEurPerKwh, SpotPriceDisplayMode.InclVat, fees);
            double feesVal = SpotPriceCalculator.ComputePrice(p.EffectiveEurPerKwh, SpotPriceDisplayMode.InclVatAndFees, fees);
            bool isNow = p.StartUtc <= nowUtc && nowUtc < p.StartUtc.AddHours(1);
            bool effectiveSpikeRisk = !p.HasActual && p.SpikeRisk;

            string drivers = FormatDrivers(p);
            if (effectiveSpikeRisk)
            {
                drivers = string.IsNullOrEmpty(drivers) ? "Spike risk" : $"Spike risk · {drivers}";
            }

            string timeRange = isNow
                ? $"{p.LocalStart:HH:mm} – {p.LocalEnd:HH:mm}  ●"
                : $"{p.LocalStart:HH:mm} – {p.LocalEnd:HH:mm}";

            HourlyRows.Add(new ForecastHourlyDisplayRow(
                DayLabel: FormatDayName(p.LocalDate, today, tomorrow),
                TimeRange: timeRange,
                SourceText: p.HasActual ? "Actual" : "Forecast",
                RawPriceText: FormatPrice(rawVal),
                VatPriceText: FormatPrice(vatVal),
                FeesPriceText: FormatPrice(feesVal),
                DriversText: string.IsNullOrEmpty(drivers) ? "—" : drivers,
                IsCurrentSlot: isNow,
                IsSpikeRisk: effectiveSpikeRisk));
        }
    }

    private static string FormatDrivers(ForecastHourlyPoint p)
    {
        var parts = new List<string>(2);
        if (p.BalticWindMw is { } wind)
            parts.Add($"Wind {wind:N0} MW");
        if (p.HydroLvMw is { } hydro)
            parts.Add($"Hydro {hydro:N0} MW");
        return string.Join(" · ", parts);
    }

    private static string FormatDayName(DateOnly date, DateOnly today, DateOnly tomorrow)
    {
        if (date == today) return "Today";
        if (date == tomorrow) return "Tomorrow";
        return date.ToString("ddd dd MMM", CultureInfo.InvariantCulture);
    }

    private static string FormatDayPrefix(DateOnly date, DateOnly today, DateOnly tomorrow)
    {
        if (date == today) return "Today ";
        if (date == tomorrow) return "Tmrw ";
        return $"{date:dd MMM} ";
    }

    private static string FormatSlotLabel(ForecastHourlyPoint p, DateOnly today, DateOnly tomorrow)
        => $"{FormatDayPrefix(p.LocalDate, today, tomorrow)}{p.LocalStart:HH:mm}–{p.LocalEnd:HH:mm}";

    private static string FormatPrice(double eurPerKwh)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.0000}/kWh", eurPerKwh);
}
