using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Elektrum.App.Controls;
using Elektrum.Core.Domain;
using Elektrum.Core.Models;
using Elektrum.Core.Parsing;
using Elektrum.Core.Persistence;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace Elektrum.App.ViewModels;

public sealed record PeriodOption(string Key, string Label, MonthlyUsageFile? MonthFile)
{
    public bool IsAllCombined => MonthFile is null;
    public override string ToString() => Label;
}

public sealed record MonthlyTableDisplayRow(
    string MonthKey,
    string DisplayLabel,
    string FileName,
    string HoursText,
    string KwhText,
    string CostText,
    string WeightedAvgPriceText,
    string MarketAvgPriceText,
    string PeakLoadText);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SettingsStore _settingsStore;
    private readonly IBillCalculator _billCalculator;

    private IReadOnlyList<MonthlyUsageFile> _loadedMonths = [];
    private bool _suppressSelectionCallback;

    private static readonly SolidColorBrush BrandBrush = ChartHelpers.ParseBrush("#1791E8");
    private static readonly SolidColorBrush TealBrush = ChartHelpers.ParseBrush("#12B886");
    private static readonly SolidColorBrush VioletBrush = ChartHelpers.ParseBrush("#7950F2");
    private static readonly SolidColorBrush AmberBrush = ChartHelpers.ParseBrush("#DFA638");
    private static readonly SolidColorBrush MutedBrush = ChartHelpers.ParseBrush("#909296");

    public MainWindowViewModel(SettingsStore settingsStore, IBillCalculator billCalculator)
    {
        _settingsStore = settingsStore;
        _billCalculator = billCalculator;
    }

    [ObservableProperty] private string _currentDirectory = string.Empty;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = "Open a folder containing Elektrum .xlsx exports to begin.";
    [ObservableProperty] private string? _warningBanner;
    [ObservableProperty] private bool _hasWarningBanner;

    public ObservableCollection<PeriodOption> PeriodOptions { get; } = [];
    [ObservableProperty] private PeriodOption? _selectedPeriod;

    public ObservableCollection<MonthlyTableDisplayRow> MonthlyRows { get; } = [];
    [ObservableProperty] private MonthlyTableDisplayRow? _selectedMonthlyRow;

    // KPI Cards
    [ObservableProperty] private string _kpiTotalKwh = "—";
    [ObservableProperty] private string _kpiAvgDailyKwh = string.Empty;
    [ObservableProperty] private string _kpiTotalCost = "—";
    [ObservableProperty] private string _kpiAvgDailyCost = string.Empty;
    [ObservableProperty] private string _kpiWeightedPrice = "—";
    [ObservableProperty] private string _kpiMarketPrice = string.Empty;
    [ObservableProperty] private string _kpiPriceRange = "—";
    [ObservableProperty] private string _kpiPriceRangeSub = string.Empty;
    [ObservableProperty] private string _kpiPeakLoad = "—";
    [ObservableProperty] private string _kpiHoursAnalyzed = string.Empty;

    // Chart mode toggles
    [ObservableProperty] private bool _isTimeOfDayAvgMode = true;
    [ObservableProperty] private bool _isTimeOfDayTotalMode;

    [ObservableProperty] private string _trendMetric = "kwh";
    [ObservableProperty] private bool _isTrendKwh = true;
    [ObservableProperty] private bool _isTrendCost;
    [ObservableProperty] private bool _isTrendPrice;
    [ObservableProperty] private string _trendChartTitle = "Monthly Overview";
    [ObservableProperty] private string _trendChartSubtitle = "Consumption across loaded months";

    // Chart 1: kWh by Cost Bucket
    [ObservableProperty] private IEnumerable<ISeries>? _costBucketSeries;
    [ObservableProperty] private IEnumerable<Axis>? _costBucketXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _costBucketYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _costBucketSections;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _costBucketTooltipProvider;

    // Chart 2: Usage by Time of Day
    [ObservableProperty] private IEnumerable<ISeries>? _timeOfDaySeries;
    [ObservableProperty] private IEnumerable<Axis>? _timeOfDayXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _timeOfDayYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _timeOfDaySections;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _timeOfDayTooltipProvider;

    // Chart 3: Hours by Consumption Bucket
    [ObservableProperty] private IEnumerable<ISeries>? _consumptionBucketSeries;
    [ObservableProperty] private IEnumerable<Axis>? _consumptionBucketXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _consumptionBucketYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _consumptionBucketSections;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _consumptionBucketTooltipProvider;

    // Chart 4: Monthly / Daily Trend
    [ObservableProperty] private IEnumerable<ISeries>? _trendSeries;
    [ObservableProperty] private IEnumerable<Axis>? _trendXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _trendYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _trendSections;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _trendTooltipProvider;

    public bool CanSelectPrevious => SelectedPeriod is not null && PeriodOptions.IndexOf(SelectedPeriod) > 0;
    public bool CanSelectNext => SelectedPeriod is not null && PeriodOptions.IndexOf(SelectedPeriod) < PeriodOptions.Count - 1;

    public async Task InitializeAsync()
    {
        var settings = _settingsStore.Load();
        string? initialDir = settings.LastDirectoryPath;

        if (string.IsNullOrWhiteSpace(initialDir) || !Directory.Exists(initialDir))
        {
            initialDir = TryFindDefaultDataDirectory();
        }

        if (!string.IsNullOrWhiteSpace(initialDir) && Directory.Exists(initialDir))
        {
            await LoadDirectoryAsync(initialDir, persist: !string.IsNullOrWhiteSpace(settings.LastDirectoryPath));
        }
    }

    private static string? TryFindDefaultDataDirectory()
    {
        var candidates = new[]
        {
            Path.Combine(Directory.GetCurrentDirectory(), "data"),
            Path.Combine(AppContext.BaseDirectory, "data"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data"))
        };

        return candidates.FirstOrDefault(Directory.Exists);
    }

    public async Task LoadDirectoryAsync(string directoryPath, bool persist = true)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return;

        IsLoading = true;
        StatusMessage = $"Loading Excel files from {directoryPath}...";

        try
        {
            var result = await Task.Run(() => ElektrumDirectoryLoader.LoadDirectory(directoryPath));

            CurrentDirectory = result.DirectoryPath;
            if (persist && Directory.Exists(directoryPath))
            {
                _settingsStore.Save(new AppSettings { LastDirectoryPath = directoryPath });
            }

            _loadedMonths = result.Months;

            if (result.SkippedFiles.Count > 0)
            {
                var skippedNames = string.Join(", ", result.SkippedFiles.Take(4).Select(s => s.FileName));
                var extra = result.SkippedFiles.Count > 4 ? $" (+{result.SkippedFiles.Count - 4} more)" : string.Empty;
                WarningBanner = $"Skipped {result.SkippedFiles.Count} non-matching file(s): {skippedNames}{extra}";
                HasWarningBanner = true;
            }
            else
            {
                WarningBanner = null;
                HasWarningBanner = false;
            }

            _suppressSelectionCallback = true;
            try
            {
                PeriodOptions.Clear();
                MonthlyRows.Clear();

                if (_loadedMonths.Count == 0)
                {
                    HasData = false;
                    SelectedPeriod = null;
                    StatusMessage = "No matching Elektrum .xlsx files found in the selected directory.";
                    return;
                }

                PeriodOptions.Add(new PeriodOption(
                    "ALL",
                    $"All Combined ({_loadedMonths.Count} {(_loadedMonths.Count == 1 ? "month" : "months")})",
                    null));

                foreach (var m in _loadedMonths)
                {
                    PeriodOptions.Add(new PeriodOption(m.MonthKey, $"{m.DisplayLabel}  ({m.FileName})", m));
                }

                foreach (var row in UsageAnalytics.BuildMonthlyTable(_loadedMonths))
                {
                    MonthlyRows.Add(new MonthlyTableDisplayRow(
                        MonthKey: row.MonthKey,
                        DisplayLabel: row.DisplayLabel,
                        FileName: row.FileName,
                        HoursText: $"{row.TotalHours:0.#} h",
                        KwhText: $"{row.TotalKwh:N2} kWh",
                        CostText: FormatEur(row.TotalSpotCostEur),
                        WeightedAvgPriceText: FormatPrice(row.WeightedAvgPriceEurPerKwh),
                        MarketAvgPriceText: FormatPrice(row.SimpleAvgPriceEurPerKwh),
                        PeakLoadText: $"{row.PeakHourlyKwh:N2} kWh/h"));
                }

                SelectedPeriod = PeriodOptions[0];
                HasData = true;
                StatusMessage = $"Loaded {_loadedMonths.Count} month(s) from {CurrentDirectory}";
            }
            finally
            {
                _suppressSelectionCallback = false;
            }

            RebuildDashboard();
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnSelectedPeriodChanged(PeriodOption? value)
    {
        OnPropertyChanged(nameof(CanSelectPrevious));
        OnPropertyChanged(nameof(CanSelectNext));

        if (_suppressSelectionCallback || value is null)
            return;

        RebuildDashboard();
    }

    partial void OnSelectedMonthlyRowChanged(MonthlyTableDisplayRow? value)
    {
        if (value is null)
            return;

        var matching = PeriodOptions.FirstOrDefault(p => p.Key == value.MonthKey);
        if (matching is not null && !ReferenceEquals(matching, SelectedPeriod))
        {
            SelectedPeriod = matching;
        }
    }

    [RelayCommand]
    private async Task ReloadAsync()
    {
        if (!string.IsNullOrWhiteSpace(CurrentDirectory))
            await LoadDirectoryAsync(CurrentDirectory, persist: false);
    }

    [RelayCommand]
    private void SelectPreviousPeriod()
    {
        if (SelectedPeriod is null) return;
        int idx = PeriodOptions.IndexOf(SelectedPeriod);
        if (idx > 0) SelectedPeriod = PeriodOptions[idx - 1];
    }

    [RelayCommand]
    private void SelectNextPeriod()
    {
        if (SelectedPeriod is null) return;
        int idx = PeriodOptions.IndexOf(SelectedPeriod);
        if (idx >= 0 && idx < PeriodOptions.Count - 1) SelectedPeriod = PeriodOptions[idx + 1];
    }

    [RelayCommand]
    private void SelectAllCombined()
    {
        if (PeriodOptions.Count > 0)
        {
            SelectedPeriod = PeriodOptions[0];
            SelectedMonthlyRow = null;
        }
    }

    [RelayCommand]
    private void SetTimeOfDayMode(string mode)
    {
        IsTimeOfDayAvgMode = mode == "avg";
        IsTimeOfDayTotalMode = mode == "total";
        RebuildTimeOfDayChart(GetActiveIntervals());
    }

    [RelayCommand]
    private void SetTrendMetric(string metric)
    {
        TrendMetric = metric;
        IsTrendKwh = metric == "kwh";
        IsTrendCost = metric == "cost";
        IsTrendPrice = metric == "price";
        RebuildTrendChart();
    }

    private IReadOnlyList<UsageInterval> GetActiveIntervals()
    {
        if (SelectedPeriod is null || _loadedMonths.Count == 0)
            return [];

        if (SelectedPeriod.MonthFile is not null)
            return SelectedPeriod.MonthFile.Intervals;

        return _loadedMonths.SelectMany(m => m.Intervals).ToList();
    }

    private void RebuildDashboard()
    {
        if (!HasData || SelectedPeriod is null)
            return;

        var intervals = GetActiveIntervals();
        int monthCount = SelectedPeriod.IsAllCombined ? _loadedMonths.Count : 1;

        var summary = UsageAnalytics.ComputeSummary(intervals, monthCount, _billCalculator, PricingProfile.SpotExclVat);
        UpdateKpis(summary);

        RebuildCostBucketChart(intervals);
        RebuildTimeOfDayChart(intervals);
        RebuildConsumptionBucketChart(intervals);
        RebuildTrendChart();
    }

    private void UpdateKpis(UsageSummary s)
    {
        KpiTotalKwh = $"{s.TotalKwh:N1} kWh";
        KpiAvgDailyKwh = $"Avg {s.AverageDailyKwh:N2} kWh / day · {s.AverageHourlyKwh:N3} kWh / h";

        KpiTotalCost = FormatEur(s.TotalSpotCostEur);
        double avgDailyCost = s.DayCount > 0 ? s.TotalSpotCostEur / s.DayCount : 0;
        KpiAvgDailyCost = $"Excl. VAT · Avg {FormatEur(avgDailyCost)} / day";

        KpiWeightedPrice = FormatPrice(s.WeightedAvgPriceEurPerKwh);
        KpiMarketPrice = $"Market avg {FormatPrice(s.SimpleAvgPriceEurPerKwh)}";

        KpiPriceRange = $"{FormatPriceShort(s.MinPriceEurPerKwh)} – {FormatPriceShort(s.MaxPriceEurPerKwh)}";
        KpiPriceRangeSub = "Min – Max spot €/kWh";

        KpiPeakLoad = $"{s.PeakHourlyKwh:N2} kWh/h";
        KpiHoursAnalyzed = $"{s.TotalHours:N0} hours · {s.DayCount} days";
    }

    private void RebuildCostBucketChart(IReadOnlyList<UsageInterval> intervals)
    {
        var points = UsageAnalytics.ComputeCostBuckets(intervals);
        var labels = points.Select(p => p.Label).ToList();
        var values = points.Select(p => Math.Round(p.TotalKwh, 3)).ToArray();

        CostBucketSeries =
        [
            new ColumnSeries<double>
            {
                Name = "kWh Consumed",
                Values = values,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#1791E8")),
                Rx = 3,
                Ry = 3,
                MaxBarWidth = 42
            }
        ];

        CostBucketXAxes = ChartHelpers.BuildCategoryXAxis(labels, isLineChart: false, rotation: -25, textSize: 11.5);
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(values.Length > 0 ? values.Max() : 1, ChartHelpers.FormatKwhTick);
        CostBucketYAxes = yAxes;
        CostBucketSections = ChartHelpers.BuildAxisSpineSections(-0.5, minY);

        CostBucketTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= points.Count) return null;
            var p = points[idx];
            return new ChartTooltipData(
                Header: $"Price Bucket: {p.Label} / kWh",
                Rows:
                [
                    new ChartTooltipRow(BrandBrush, "Consumption", $"{p.TotalKwh:N2} kWh"),
                    new ChartTooltipRow(TealBrush, "Share of kWh", $"{p.ShareOfKwhPct:N1}%"),
                    new ChartTooltipRow(AmberBrush, "Spot Cost (excl. VAT)", FormatEur(p.TotalCostEur)),
                    new ChartTooltipRow(MutedBrush, "Duration", $"{p.Hours:N1} h")
                ]);
        };
    }

    private void RebuildTimeOfDayChart(IReadOnlyList<UsageInterval> intervals)
    {
        var points = UsageAnalytics.ComputeTimeOfDayUsage(intervals);
        var labels = points.Select(p => $"{p.Hour:00}").ToList();
        var values = IsTimeOfDayAvgMode
            ? points.Select(p => Math.Round(p.AverageKwhPerDay, 4)).ToArray()
            : points.Select(p => Math.Round(p.TotalKwh, 3)).ToArray();

        TimeOfDaySeries =
        [
            new ColumnSeries<double>
            {
                Name = IsTimeOfDayAvgMode ? "Avg kWh / day" : "Total kWh",
                Values = values,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#12B886")),
                Rx = 3,
                Ry = 3,
                MaxBarWidth = 26
            }
        ];

        TimeOfDayXAxes = ChartHelpers.BuildCategoryXAxis(labels, isLineChart: false, rotation: 0, textSize: 11);
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(values.Length > 0 ? values.Max() : 1, ChartHelpers.FormatKwhTick);
        TimeOfDayYAxes = yAxes;
        TimeOfDaySections = ChartHelpers.BuildAxisSpineSections(-0.5, minY);

        TimeOfDayTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= points.Count) return null;
            var p = points[idx];
            string nextHour = $"{(p.Hour + 1) % 24:00}:00";
            return new ChartTooltipData(
                Header: $"Hour {p.Label} – {nextHour}",
                Rows:
                [
                    new ChartTooltipRow(TealBrush, "Avg per day", $"{p.AverageKwhPerDay:N3} kWh"),
                    new ChartTooltipRow(BrandBrush, "Total consumption", $"{p.TotalKwh:N2} kWh ({p.ShareOfKwhPct:N1}%)"),
                    new ChartTooltipRow(AmberBrush, "Spot Cost (excl. VAT)", FormatEur(p.TotalCostEur)),
                    new ChartTooltipRow(MutedBrush, "Weighted avg price", FormatPrice(p.WeightedAvgPriceEurPerKwh))
                ]);
        };
    }

    private void RebuildConsumptionBucketChart(IReadOnlyList<UsageInterval> intervals)
    {
        var points = UsageAnalytics.ComputeConsumptionBuckets(intervals);
        var labels = points.Select(p => p.Label).ToList();
        var values = points.Select(p => (double)p.Hours).ToArray();

        ConsumptionBucketSeries =
        [
            new ColumnSeries<double>
            {
                Name = "Hours",
                Values = values,
                Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#7950F2")),
                Rx = 3,
                Ry = 3,
                MaxBarWidth = 42
            }
        ];

        ConsumptionBucketXAxes = ChartHelpers.BuildCategoryXAxis(labels, isLineChart: false, rotation: -20, textSize: 11.5);
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(values.Length > 0 ? values.Max() : 1, ChartHelpers.FormatHoursTick);
        ConsumptionBucketYAxes = yAxes;
        ConsumptionBucketSections = ChartHelpers.BuildAxisSpineSections(-0.5, minY);

        ConsumptionBucketTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= points.Count) return null;
            var p = points[idx];
            return new ChartTooltipData(
                Header: $"Load Band: {p.Label} kWh/h",
                Rows:
                [
                    new ChartTooltipRow(VioletBrush, "Hours", $"{p.Hours:N0} h ({p.ShareOfHoursPct:N1}%)"),
                    new ChartTooltipRow(BrandBrush, "Total consumption", $"{p.TotalKwh:N2} kWh"),
                    new ChartTooltipRow(AmberBrush, "Spot Cost (excl. VAT)", FormatEur(p.TotalCostEur))
                ]);
        };
    }

    private void RebuildTrendChart()
    {
        if (SelectedPeriod is null || _loadedMonths.Count == 0)
            return;

        bool isAll = SelectedPeriod.IsAllCombined;
        var points = isAll
            ? UsageAnalytics.ComputeMonthlyTrend(_loadedMonths)
            : UsageAnalytics.ComputeDailyTrend(SelectedPeriod.MonthFile!.Intervals);

        TrendChartTitle = isAll ? "Monthly Overview" : $"Daily Breakdown — {SelectedPeriod.MonthFile!.DisplayLabel}";
        TrendChartSubtitle = TrendMetric switch
        {
            "cost" => isAll ? "Monthly electricity spot cost (excl. VAT)" : "Daily electricity spot cost (excl. VAT)",
            "price" => isAll ? "Weighted average electricity price per month (€/kWh)" : "Weighted average electricity price per day (€/kWh)",
            _ => isAll ? "Monthly electricity consumption (kWh)" : "Daily electricity consumption (kWh)"
        };

        var labels = points.Select(p => isAll ? p.Label : p.Key[^2..]).ToList();
        double[] values;
        SKColor barColor;
        Func<double, string> yTickFormatter;

        switch (TrendMetric)
        {
            case "cost":
                values = points.Select(p => Math.Round(p.TotalCostEur, 2)).ToArray();
                barColor = ChartHelpers.ParseSkColor("#DFA638");
                yTickFormatter = ChartHelpers.FormatEurTick;
                break;
            case "price":
                values = points.Select(p => Math.Round(p.WeightedAvgPriceEurPerKwh, 4)).ToArray();
                barColor = ChartHelpers.ParseSkColor("#15AABF");
                yTickFormatter = ChartHelpers.FormatPriceTick;
                break;
            default:
                values = points.Select(p => Math.Round(p.TotalKwh, 2)).ToArray();
                barColor = ChartHelpers.ParseSkColor("#1791E8");
                yTickFormatter = ChartHelpers.FormatKwhTick;
                break;
        }

        TrendSeries =
        [
            new ColumnSeries<double>
            {
                Name = TrendChartTitle,
                Values = values,
                Fill = new SolidColorPaint(barColor),
                Rx = 3,
                Ry = 3,
                MaxBarWidth = isAll ? 40 : 22
            }
        ];

        TrendXAxes = ChartHelpers.BuildCategoryXAxis(labels, isLineChart: false, rotation: isAll ? -25 : 0, textSize: 11);
        double maxVal = values.Length > 0 ? values.Max() : 1;
        double minVal = values.Length > 0 ? Math.Min(0, values.Min()) : 0;
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(maxVal, yTickFormatter, minVal);
        TrendYAxes = yAxes;
        TrendSections = ChartHelpers.BuildAxisSpineSections(-0.5, minY);

        TrendTooltipProvider = idx =>
        {
            if (idx < 0 || idx >= points.Count) return null;
            var p = points[idx];
            return new ChartTooltipData(
                Header: p.Label,
                Rows:
                [
                    new ChartTooltipRow(BrandBrush, "Consumption", $"{p.TotalKwh:N2} kWh"),
                    new ChartTooltipRow(AmberBrush, "Spot Cost (excl. VAT)", FormatEur(p.TotalCostEur)),
                    new ChartTooltipRow(TealBrush, "Weighted avg price", FormatPrice(p.WeightedAvgPriceEurPerKwh)),
                    new ChartTooltipRow(MutedBrush, "Market avg price", FormatPrice(p.SimpleAvgPriceEurPerKwh))
                ]);
        };
    }

    private static string FormatEur(double eur)
        => string.Format(CultureInfo.InvariantCulture, "€{0:N2}", eur);

    private static string FormatPrice(double eurPerKwh)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.0000}/kWh", eurPerKwh);

    private static string FormatPriceShort(double eurPerKwh)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.000}", eurPerKwh);
}
