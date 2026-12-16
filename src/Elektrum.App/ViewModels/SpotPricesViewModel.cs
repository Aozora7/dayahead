using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elektrum.App.Controls;
using Elektrum.Core.Domain;
using Elektrum.Core.Market;
using Elektrum.Core.Models;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Drawing;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using LiveChartsCore.SkiaSharpView.Painting.Effects;
using SkiaSharp;

namespace Elektrum.App.ViewModels;

public sealed record SpotIntervalDisplayRow(
    string DayLabel,
    string TimeRange,
    string RawPriceText,
    string VatPriceText,
    string FeesPriceText,
    string EurPerMwhText,
    bool IsCurrentSlot);

public sealed partial class SpotPricesViewModel : ObservableObject
{
    private readonly ISpotPriceService _spotPriceService;
    private readonly IBillCalculator _billCalculator;

    private SpotPricesSnapshot? _snapshot;
    private BillingSettings _billingSettings = BillingSettings.CreateDefault();
    private double _referenceMonthlyKwh = 150.0;
    private bool _hasLoadedOnce;
    private bool _suppressPreferenceCallback;

    public event Action? PreferencesChanged;

    private static readonly SolidColorBrush BrandBrush = ChartHelpers.ParseBrush("#1791E8");
    private static readonly SolidColorBrush TealBrush = ChartHelpers.ParseBrush("#12B886");
    private static readonly SolidColorBrush AmberBrush = ChartHelpers.ParseBrush("#DFA638");
    private static readonly SolidColorBrush NowMarkerBrush = ChartHelpers.ParseBrush("#E9ECEF");
    private static readonly SolidColorBrush MutedBrush = ChartHelpers.ParseBrush("#909296");

    public SpotPricesViewModel(ISpotPriceService spotPriceService, IBillCalculator billCalculator)
    {
        _spotPriceService = spotPriceService;
        _billCalculator = billCalculator;
    }

    // Range selection: Today / Tomorrow / Both
    [ObservableProperty] private SpotPriceDayRange _selectedDayRange = SpotPriceDayRange.Both;
    public bool IsTodayRange => SelectedDayRange == SpotPriceDayRange.Today;
    public bool IsTomorrowRange => SelectedDayRange == SpotPriceDayRange.Tomorrow;
    public bool IsBothRange => SelectedDayRange == SpotPriceDayRange.Both;

    partial void OnSelectedDayRangeChanged(SpotPriceDayRange value)
    {
        OnPropertyChanged(nameof(IsTodayRange));
        OnPropertyChanged(nameof(IsTomorrowRange));
        OnPropertyChanged(nameof(IsBothRange));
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

    public void ApplyPreferences(SpotPriceDayRange dayRange, SpotPriceDisplayMode priceMode)
    {
        _suppressPreferenceCallback = true;
        try
        {
            SelectedDayRange = dayRange;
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
    [ObservableProperty] private string _subtitleText = "Latvia (LV) · 15-minute Nord Pool spot prices via Elering";
    [ObservableProperty] private string _tomorrowBadgeText = "Checking tomorrow…";
    [ObservableProperty] private bool _hasTomorrowData;
    [ObservableProperty] private string _lastUpdatedText = string.Empty;
    [ObservableProperty] private bool _hasChartData;
    [ObservableProperty] private bool _isTomorrowEmptyState;

    // KPI Cards
    [ObservableProperty] private string _kpiCurrentPrice = "—";
    [ObservableProperty] private string _kpiCurrentSlot = "Current 15-min interval";
    [ObservableProperty] private string _kpiAveragePrice = "—";
    [ObservableProperty] private string _kpiAverageSub = string.Empty;
    [ObservableProperty] private string _kpiLowestPrice = "—";
    [ObservableProperty] private string _kpiLowestSlot = string.Empty;
    [ObservableProperty] private string _kpiHighestPrice = "—";
    [ObservableProperty] private string _kpiHighestSlot = string.Empty;
    [ObservableProperty] private string _kpiCheapestHourPrice = "—";
    [ObservableProperty] private string _kpiCheapestHourSlot = string.Empty;

    // Chart
    [ObservableProperty] private IEnumerable<ISeries>? _priceSeries;
    [ObservableProperty] private IEnumerable<Axis>? _priceXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _priceYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _priceSections;
    [ObservableProperty] private IEnumerable<ChartLegendItem>? _priceLegend;
    [ObservableProperty] private Func<double, ChartTooltipData?>? _priceTooltipProvider;

    public ObservableCollection<SpotIntervalDisplayRow> IntervalRows { get; } = [];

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
    private void SetDayRange(string range)
    {
        SelectedDayRange = range switch
        {
            "today" => SpotPriceDayRange.Today,
            "tomorrow" => SpotPriceDayRange.Tomorrow,
            _ => SpotPriceDayRange.Both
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

        try
        {
            _snapshot = await _spotPriceService.GetTodayAndTomorrowAsync(forceRefresh);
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
            ErrorMessage = $"Failed to load spot prices: {ex.Message}";
            HasError = true;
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
        var today = _snapshot.TodayDate;
        var tomorrow = _snapshot.TomorrowDate;

        HasTomorrowData = _snapshot.HasTomorrow;
        TomorrowBadgeText = _snapshot.HasTomorrow
            ? $"Tomorrow ({tomorrow:dd MMM}) available"
            : "Tomorrow not published yet (~14:00)";

        if (_snapshot.FetchedAtUtc is { } fetchedAt)
        {
            var localFetched = LatviaTime.ToRigaLocal(fetchedAt);
            LastUpdatedText = _snapshot.LoadedFromCache
                ? $"Cached · {localFetched:HH:mm}"
                : $"Updated · {localFetched:HH:mm}";
        }
        else
        {
            LastUpdatedText = string.Empty;
        }

        string monthKey = today.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var fees = SpotPriceCalculator.ResolveFeeContext(_billingSettings, _billCalculator, monthKey, _referenceMonthlyKwh);

        // Select displayed intervals based on day range
        // "Both" displays only today if tomorrow is not up yet.
        List<SpotPricePoint> displayed = SelectedDayRange switch
        {
            SpotPriceDayRange.Today => [.. _snapshot.TodayPrices],
            SpotPriceDayRange.Tomorrow => _snapshot.HasTomorrow ? [.. _snapshot.TomorrowPrices] : [],
            _ => _snapshot.HasTomorrow
                ? [.. _snapshot.TodayPrices, .. _snapshot.TomorrowPrices]
                : [.. _snapshot.TodayPrices]
        };

        bool showingBothDays = SelectedDayRange == SpotPriceDayRange.Both && _snapshot.HasToday && _snapshot.HasTomorrow;

        SubtitleText = BuildSubtitle(today, tomorrow, showingBothDays, fees);
        IsTomorrowEmptyState = SelectedDayRange == SpotPriceDayRange.Tomorrow && !_snapshot.HasTomorrow;
        HasChartData = displayed.Count > 0;

        RebuildKpis(displayed, _snapshot.TodayPrices, nowUtc, fees, today, tomorrow);
        RebuildChart(displayed, showingBothDays, _snapshot.TodayPrices.Count, nowUtc, fees, today, tomorrow);
        RebuildTable(displayed, nowUtc, fees, today);
    }

    private string BuildSubtitle(DateOnly today, DateOnly tomorrow, bool showingBothDays, SpotPriceFeeContext fees)
    {
        string datePart = SelectedDayRange switch
        {
            SpotPriceDayRange.Today => $"Today ({today:ddd dd MMM})",
            SpotPriceDayRange.Tomorrow => $"Tomorrow ({tomorrow:ddd dd MMM})",
            _ => showingBothDays
                ? $"{today:ddd dd MMM} – {tomorrow:ddd dd MMM}"
                : $"Today ({today:ddd dd MMM}) · tomorrow pending"
        };

        string modePart = SelectedPriceMode switch
        {
            SpotPriceDisplayMode.Raw => "Raw spot (excl. VAT)",
            SpotPriceDisplayMode.InclVat => $"Incl. {fees.VatRatePercent:0.##}% VAT",
            SpotPriceDisplayMode.InclVatAndFees =>
                $"Incl. {fees.VatRatePercent:0.##}% VAT + €{fees.DistributionDeliveryEurPerKwh:0.00000} delivery + €{fees.TradingFeeEurPerKwh:0.00000} trading",
            _ => string.Empty
        };

        return $"{datePart} · 15-min intervals · {modePart}";
    }

    private void RebuildKpis(
        IReadOnlyList<SpotPricePoint> displayed,
        IReadOnlyList<SpotPricePoint> todayPrices,
        DateTimeOffset nowUtc,
        SpotPriceFeeContext fees,
        DateOnly today,
        DateOnly tomorrow)
    {
        // Current 15-min interval (always looked up from TodayPrices)
        var currentPoint = todayPrices.FirstOrDefault(p => p.StartUtc <= nowUtc && nowUtc < p.StartUtc.AddMinutes(15));
        if (currentPoint is not null)
        {
            double currentVal = SpotPriceCalculator.ComputePrice(currentPoint.RawEurPerKwh, SelectedPriceMode, fees);
            KpiCurrentPrice = FormatPrice(currentVal);
            KpiCurrentSlot = $"Now · {currentPoint.LocalStart:HH:mm}–{currentPoint.LocalEnd:HH:mm}";
        }
        else
        {
            KpiCurrentPrice = "—";
            KpiCurrentSlot = "Current 15-min interval";
        }

        if (displayed.Count == 0)
        {
            KpiAveragePrice = "—";
            KpiAverageSub = string.Empty;
            KpiLowestPrice = "—";
            KpiLowestSlot = string.Empty;
            KpiHighestPrice = "—";
            KpiHighestSlot = string.Empty;
            KpiCheapestHourPrice = "—";
            KpiCheapestHourSlot = string.Empty;
            return;
        }

        var computed = displayed
            .Select(p => (Point: p, Value: SpotPriceCalculator.ComputePrice(p.RawEurPerKwh, SelectedPriceMode, fees)))
            .ToList();

        double avg = computed.Average(x => x.Value);
        var minItem = computed.MinBy(x => x.Value);
        var maxItem = computed.MaxBy(x => x.Value);

        KpiAveragePrice = FormatPrice(avg);
        KpiAverageSub = $"{displayed.Count} intervals ({displayed.Count / 4.0:0.#} h)";

        KpiLowestPrice = FormatPrice(minItem.Value);
        KpiLowestSlot = FormatSlotLabel(minItem.Point, today, tomorrow, showDayPrefix: SelectedDayRange == SpotPriceDayRange.Both && HasTomorrowData);

        KpiHighestPrice = FormatPrice(maxItem.Value);
        KpiHighestSlot = FormatSlotLabel(maxItem.Point, today, tomorrow, showDayPrefix: SelectedDayRange == SpotPriceDayRange.Both && HasTomorrowData);

        var cheapestHour = SpotPriceCalculator.FindCheapestWindow(displayed, SelectedPriceMode, fees, slotCount: 4);
        if (cheapestHour is not null)
        {
            KpiCheapestHourPrice = FormatPrice(cheapestHour.AveragePriceEurPerKwh);
            string dayPrefix = (SelectedDayRange == SpotPriceDayRange.Both && HasTomorrowData)
                ? (DateOnly.FromDateTime(cheapestHour.Start) == today ? "Today " : "Tmrw ")
                : string.Empty;
            KpiCheapestHourSlot = $"{dayPrefix}{cheapestHour.Start:HH:mm}–{cheapestHour.End:HH:mm}";
        }
        else
        {
            KpiCheapestHourPrice = "—";
            KpiCheapestHourSlot = string.Empty;
        }
    }

    private void RebuildChart(
        IReadOnlyList<SpotPricePoint> displayed,
        bool showingBothDays,
        int todayCount,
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

        var yValues = displayed
            .Select(p => Math.Round(SpotPriceCalculator.ComputePrice(p.RawEurPerKwh, SelectedPriceMode, fees), 5))
            .ToArray();

        var vatStroke = ChartHelpers.ParseSkColor("#DFA638");
        var vatFill = ChartHelpers.ParseSkColor("#4A3B1E");
        var priceStroke = ChartHelpers.ParseSkColor("#1791E8");
        var priceFill = ChartHelpers.ParseSkColor("#183F61");
        var feesStroke = ChartHelpers.ParseSkColor("#12B886");
        var feesFill = ChartHelpers.ParseSkColor("#15473C");

        bool includeFeesBand = SelectedPriceMode == SpotPriceDisplayMode.InclVatAndFees;
        bool includeVatBand = SelectedPriceMode is SpotPriceDisplayMode.InclVat or SpotPriceDisplayMode.InclVatAndFees;
        double feeBase = includeFeesBand ? fees.VariableFeesExclVatEurPerKwh : 0.0;

        var vatTopPts = new ObservablePoint[displayed.Count];
        var priceTopPts = new ObservablePoint[displayed.Count];
        var feesTopPts = new ObservablePoint[displayed.Count];

        for (int i = 0; i < displayed.Count; i++)
        {
            double raw = displayed[i].RawEurPerKwh;
            double total = yValues[i];
            double preVat = Math.Round(feeBase + raw, 5);
            double feesTop = includeFeesBand
                ? Math.Round(Math.Clamp(feeBase, 0.0, Math.Max(0.0, preVat)), 5)
                : 0.0;

            vatTopPts[i] = new ObservablePoint(i, total);
            priceTopPts[i] = new ObservablePoint(i, preVat);
            feesTopPts[i] = new ObservablePoint(i, feesTop);
        }

        // Stacked bands rendered via explicit cumulative heights + ZIndex so the total outer shape
        // stays exact (including for negative spot prices) and colors never muddy each other:
        // Top = VAT (ZIndex 1), Middle = Price (ZIndex 2), Bottom = Fees (ZIndex 3).
        var seriesList = new List<ISeries>();
        var legendList = new List<ChartLegendItem>();

        if (includeVatBand)
        {
            seriesList.Add(new LineSeries<ObservablePoint>
            {
                Name = $"VAT ({fees.VatRatePercent:0.##}%)",
                Values = vatTopPts,
                ZIndex = 1,
                Stroke = new SolidColorPaint(vatStroke) { StrokeThickness = 2.0f },
                Fill = new SolidColorPaint(vatFill),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                LineSmoothness = 0
            });
            legendList.Add(new ChartLegendItem(AmberBrush, $"VAT ({fees.VatRatePercent:0.##}%)"));
        }

        seriesList.Add(new LineSeries<ObservablePoint>
        {
            Name = "Spot Price",
            Values = priceTopPts,
            ZIndex = 2,
            Stroke = new SolidColorPaint(priceStroke) { StrokeThickness = includeVatBand ? 1.5f : 2.2f },
            Fill = new SolidColorPaint(priceFill),
            GeometrySize = 0,
            GeometryFill = null,
            GeometryStroke = null,
            LineSmoothness = 0
        });
        legendList.Add(new ChartLegendItem(BrandBrush, "Spot Price"));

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

        if (SelectedDayRange != SpotPriceDayRange.Tomorrow)
        {
            legendList.Add(new ChartLegendItem(NowMarkerBrush, "Now"));
        }

        PriceSeries = seriesList;
        PriceLegend = legendList;

        // X-Axis: 2-hour ticks for 1 day (8 x 15m), 4-hour ticks for 2 days (16 x 15m)
        int tickStep = showingBothDays ? 16 : 8;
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
                    if (showingBothDays && dt.Hour == 0 && dt.Minute == 0)
                        return dt.ToString("dd MMM", CultureInfo.InvariantCulture);
                    return dt.ToString("HH:mm", CultureInfo.InvariantCulture);
                }
            }
        ];

        double minVal = Math.Min(yValues.Min(), priceTopPts.Min(p => p.Y ?? 0));
        double maxVal = yValues.Max();
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(maxVal, ChartHelpers.FormatPriceTick, minVal);
        PriceYAxes = yAxes;

        var sections = ChartHelpers.BuildAxisSpineSections(0, minY);

        // Midnight separator between Today and Tomorrow
        if (showingBothDays && todayCount > 0 && todayCount < displayed.Count)
        {
            sections.Add(new RectangularSection
            {
                Xi = todayCount - 0.5,
                Xj = todayCount - 0.5,
                ZIndex = 10,
                Stroke = new SolidColorPaint(SKColor.Parse("#909296"))
                {
                    StrokeThickness = 1.3f,
                    PathEffect = new DashEffect([4, 4])
                }
            });
        }

        // "Now" vertical indicator when Today is visible
        int nowIdx = -1;
        for (int i = 0; i < displayed.Count; i++)
        {
            if (displayed[i].StartUtc <= nowUtc && nowUtc < displayed[i].StartUtc.AddMinutes(15))
            {
                nowIdx = i;
                break;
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

        // Interactive hover tooltip
        var topMarkerBrush = includeVatBand ? AmberBrush : BrandBrush;
        PriceTooltipProvider = dataX =>
        {
            int idx = Math.Clamp((int)Math.Round(dataX), 0, displayed.Count - 1);
            var p = displayed[idx];

            double rawVal = p.RawEurPerKwh;
            double totalVal = yValues[idx];
            double preVatVal = feeBase + rawVal;
            double vatPart = includeVatBand ? totalVal - preVatVal : 0.0;

            string dayLabel = p.LocalDate == today ? "Today" : p.LocalDate == tomorrow ? "Tomorrow" : p.LocalDate.ToString("dd MMM", CultureInfo.InvariantCulture);

            var rows = new List<ChartTooltipRow>();
            if (includeVatBand)
            {
                rows.Add(new ChartTooltipRow(NowMarkerBrush, "Total", FormatPrice(totalVal)));
                rows.Add(new ChartTooltipRow(AmberBrush, $"VAT ({fees.VatRatePercent:0.##}%)", FormatPrice(vatPart)));
            }

            rows.Add(new ChartTooltipRow(BrandBrush, "Spot price", $"{FormatPrice(rawVal)}  ({p.PriceEurPerMwh:N2} €/MWh)"));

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

            return new ChartTooltipData(
                Header: $"{dayLabel} · {p.LocalStart:HH:mm} – {p.LocalEnd:HH:mm}",
                Rows: rows,
                LineMarkers: [new ChartHoverMarker(totalVal, topMarkerBrush)],
                SnapX: idx);
        };
    }

    private void RebuildTable(
        IReadOnlyList<SpotPricePoint> displayed,
        DateTimeOffset nowUtc,
        SpotPriceFeeContext fees,
        DateOnly today)
    {
        IntervalRows.Clear();

        foreach (var p in displayed)
        {
            double rawVal = SpotPriceCalculator.ComputePrice(p.RawEurPerKwh, SpotPriceDisplayMode.Raw, fees);
            double vatVal = SpotPriceCalculator.ComputePrice(p.RawEurPerKwh, SpotPriceDisplayMode.InclVat, fees);
            double feesVal = SpotPriceCalculator.ComputePrice(p.RawEurPerKwh, SpotPriceDisplayMode.InclVatAndFees, fees);
            bool isNow = p.StartUtc <= nowUtc && nowUtc < p.StartUtc.AddMinutes(15);

            string dayLabel = p.LocalDate == today ? "Today" : "Tomorrow";
            string timeRange = isNow
                ? $"{p.LocalStart:HH:mm} – {p.LocalEnd:HH:mm}  ●"
                : $"{p.LocalStart:HH:mm} – {p.LocalEnd:HH:mm}";

            IntervalRows.Add(new SpotIntervalDisplayRow(
                DayLabel: dayLabel,
                TimeRange: timeRange,
                RawPriceText: FormatPrice(rawVal),
                VatPriceText: FormatPrice(vatVal),
                FeesPriceText: FormatPrice(feesVal),
                EurPerMwhText: $"{p.PriceEurPerMwh:N2} €/MWh",
                IsCurrentSlot: isNow));
        }
    }

    private static string FormatSlotLabel(SpotPricePoint p, DateOnly today, DateOnly tomorrow, bool showDayPrefix)
    {
        string prefix = string.Empty;
        if (showDayPrefix)
        {
            prefix = p.LocalDate == today ? "Today " : p.LocalDate == tomorrow ? "Tmrw " : $"{p.LocalDate:dd MMM} ";
        }
        return $"{prefix}{p.LocalStart:HH:mm}–{p.LocalEnd:HH:mm}";
    }

    private static string FormatPrice(double eurPerKwh)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.0000}/kWh", eurPerKwh);
}
