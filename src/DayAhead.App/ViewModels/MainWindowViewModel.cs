using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DayAhead.App.Controls;
using DayAhead.Core.Domain;
using DayAhead.Core.Models;
using DayAhead.Core.Parsing;
using DayAhead.Core.Persistence;
using DayAhead.Core.Providers;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;

namespace DayAhead.App.ViewModels;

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
    string EstBillText,
    string WeightedAvgPriceText,
    string MarketAvgPriceText,
    string PeakLoadText);

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly SettingsStore _settingsStore;
    private readonly ProviderRegistry _providerRegistry;
    private readonly UsageFileLoader _usageFileLoader;

    private readonly List<string> _loadedFolders = [];
    private readonly List<string> _loadedFiles = [];
    private IReadOnlyList<MonthlyUsageFile> _loadedMonths = [];
    private BillingSettings _billingSettings = BillingSettings.CreateDefault();
    private bool _wasExplicitlyCleared;
    private bool _suppressSelectionCallback;
    private bool _suppressPresetCallback;

    private IElectricityProvider ActiveProvider => _providerRegistry.GetProvider(_billingSettings.ProviderId);
    private IBillCalculator ActiveBillCalculator => ActiveProvider.BillCalculator;

    public IReadOnlyList<string> SupportedFilePatterns =>
        _providerRegistry.AllSupportedExtensions.Select(ext => $"*{ext}").ToList();

    public string LastBrowsedDirectory { get; private set; } = string.Empty;

    private static readonly SolidColorBrush BrandBrush = ChartHelpers.ParseBrush("#1791E8");
    private static readonly SolidColorBrush TealBrush = ChartHelpers.ParseBrush("#12B886");
    private static readonly SolidColorBrush VioletBrush = ChartHelpers.ParseBrush("#7950F2");
    private static readonly SolidColorBrush AmberBrush = ChartHelpers.ParseBrush("#DFA638");
    private static readonly SolidColorBrush MutedBrush = ChartHelpers.ParseBrush("#909296");
    private static readonly SolidColorBrush SavingGreenBrush = ChartHelpers.ParseBrush("#20C997");
    private static readonly SolidColorBrush CostRedBrush = ChartHelpers.ParseBrush("#E06666");

    private static readonly string[] ProductColorPalette =
    [
        "#1791E8", "#12B886", "#DFA638", "#9775FA", "#F06595", "#22B8CF", "#FD7E14"
    ];

    public SpotPricesViewModel SpotPrices { get; }
    public PriceForecastViewModel PriceForecast { get; }

    public MainWindowViewModel(
        SettingsStore settingsStore,
        ProviderRegistry providerRegistry,
        UsageFileLoader usageFileLoader,
        SpotPricesViewModel spotPrices,
        PriceForecastViewModel priceForecast)
    {
        _settingsStore = settingsStore;
        _providerRegistry = providerRegistry;
        _usageFileLoader = usageFileLoader;
        SpotPrices = spotPrices;
        PriceForecast = priceForecast;
        SpotPrices.PreferencesChanged += () => SaveAppSettings();
        PriceForecast.PreferencesChanged += () => SaveAppSettings();
    }

    // Navigation Tabs: 0 = Usage & Charts, 1 = Bills & Comparison, 2 = Spot Prices, 3 = Price Forecast, 4 = Rates & Products
    [ObservableProperty] private int _activeTabIndex;
    public bool IsUsageTab => ActiveTabIndex == 0;
    public bool IsBillsTab => ActiveTabIndex == 1;
    public bool IsSpotPricesTab => ActiveTabIndex == 2;
    public bool IsForecastTab => ActiveTabIndex == 3;
    public bool IsRatesTab => ActiveTabIndex == 4;

    partial void OnActiveTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsUsageTab));
        OnPropertyChanged(nameof(IsBillsTab));
        OnPropertyChanged(nameof(IsSpotPricesTab));
        OnPropertyChanged(nameof(IsForecastTab));
        OnPropertyChanged(nameof(IsRatesTab));

        if (value == 2)
        {
            _ = SpotPrices.EnsureLoadedAsync();
        }
        else if (value == 3)
        {
            _ = PriceForecast.EnsureLoadedAsync();
        }
    }

    [ObservableProperty] private string _currentDirectory = string.Empty;
    [ObservableProperty] private string _sourceSummary = string.Empty;
    [ObservableProperty] private string _sourceTooltip = string.Empty;
    [ObservableProperty] private bool _isDragOver;
    [ObservableProperty] private bool _hasData;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = "Drop usage .xlsx files or folders anywhere on this window, or use Open Folder / Add Files.";
    [ObservableProperty] private string? _warningBanner;
    [ObservableProperty] private bool _hasWarningBanner;
    [ObservableProperty] private string _ratesStatusMessage = string.Empty;

    public ObservableCollection<PeriodOption> PeriodOptions { get; } = [];
    [ObservableProperty] private PeriodOption? _selectedPeriod;

    public ObservableCollection<MonthlyTableDisplayRow> MonthlyRows { get; } = [];
    [ObservableProperty] private MonthlyTableDisplayRow? _selectedMonthlyRow;

    // KPI Cards
    [ObservableProperty] private string _kpiTotalKwh = "—";
    [ObservableProperty] private string _kpiAvgDailyKwh = string.Empty;
    [ObservableProperty] private string _kpiTotalBill = "—";
    [ObservableProperty] private string _kpiTotalBillSub = string.Empty;
    [ObservableProperty] private string _kpiTotalSpotCost = "—";
    [ObservableProperty] private string _kpiAvgDailySpotCost = string.Empty;
    [ObservableProperty] private string _kpiWeightedPrice = "—";
    [ObservableProperty] private string _kpiMarketPrice = string.Empty;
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

    // Chart 1: kWh by Spot Price (continuous X)
    [ObservableProperty] private IEnumerable<ISeries>? _costBucketSeries;
    [ObservableProperty] private IEnumerable<Axis>? _costBucketXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _costBucketYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _costBucketSections;
    [ObservableProperty] private Func<double, ChartTooltipData?>? _costBucketTooltipProvider;

    // Chart 2: Usage by Time of Day
    [ObservableProperty] private IEnumerable<ISeries>? _timeOfDaySeries;
    [ObservableProperty] private IEnumerable<Axis>? _timeOfDayXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _timeOfDayYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _timeOfDaySections;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _timeOfDayTooltipProvider;

    // Chart 3: Hours by Hourly Consumption (continuous X)
    [ObservableProperty] private IEnumerable<ISeries>? _consumptionBucketSeries;
    [ObservableProperty] private IEnumerable<Axis>? _consumptionBucketXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _consumptionBucketYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _consumptionBucketSections;
    [ObservableProperty] private Func<double, ChartTooltipData?>? _consumptionBucketTooltipProvider;

    // Chart 4: Monthly / Daily Trend
    [ObservableProperty] private IEnumerable<ISeries>? _trendSeries;
    [ObservableProperty] private IEnumerable<Axis>? _trendXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _trendYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _trendSections;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _trendTooltipProvider;

    // Bills & Comparison Tab
    [ObservableProperty] private string _primaryBillTitle = "Estimated Bill";
    [ObservableProperty] private string _primaryBillTotalText = "—";
    [ObservableProperty] private string _primaryBillSubtotalText = "—";
    [ObservableProperty] private string _primaryBillVatText = "—";
    [ObservableProperty] private string _primaryBillEffectiveRateText = "—";
    [ObservableProperty] private string _bestAlternativeSummary = string.Empty;

    public ObservableCollection<InvoiceLineDisplayRow> InvoiceLines { get; } = [];
    public ObservableCollection<ProductComparisonDisplayRow> ProductComparisonRows { get; } = [];

    [ObservableProperty] private IEnumerable<ISeries>? _billComparisonSeries;
    [ObservableProperty] private IEnumerable<Axis>? _billComparisonXAxes;
    [ObservableProperty] private IEnumerable<Axis>? _billComparisonYAxes;
    [ObservableProperty] private IEnumerable<RectangularSection>? _billComparisonSections;
    [ObservableProperty] private IEnumerable<ChartLegendItem>? _billComparisonLegend;
    [ObservableProperty] private Func<int, ChartTooltipData?>? _billComparisonTooltipProvider;

    // Rates & Products Editor Tab
    public IReadOnlyList<string> PhaseOptions { get; } = ["1-Phase (1F)", "3-Phase (3F)"];
    public IReadOnlyList<string> DistributionPresetOptions => ActiveProvider.DistributionPresetOptions;
    public IReadOnlyList<string> PricingKindOptions { get; } = ["Spot (Nord Pool)", "Fixed (€/kWh)"];

    [ObservableProperty] private int _editPhaseIndex; // 0 = 1F, 1 = 3F
    [ObservableProperty] private string _editAmperageText = "16";
    [ObservableProperty] private string _editDistributionPreset = "Pamata-1";
    [ObservableProperty] private string _editDeliveryRateText = "0.03962";
    [ObservableProperty] private string _editCapacityRateText = "0.34";
    [ObservableProperty] private string _editVatRateText = "21";
    [ObservableProperty] private string _editCapacityPreviewText = "16 A × €0.34 = €5.44 / mo excl. VAT";

    public ObservableCollection<EditableProductViewModel> EditableProducts { get; } = [];
    [ObservableProperty] private EditableProductViewModel? _selectedEditableProduct;
    [ObservableProperty] private EditableProductViewModel? _selectedPrimaryProduct;

    public bool CanSelectPrevious => SelectedPeriod is not null && PeriodOptions.IndexOf(SelectedPeriod) > 0;
    public bool CanSelectNext => SelectedPeriod is not null && PeriodOptions.IndexOf(SelectedPeriod) < PeriodOptions.Count - 1;
    public bool CanDeleteSelectedProduct => SelectedEditableProduct is not null && EditableProducts.Count > 1;

    public async Task InitializeAsync()
    {
        var settings = _settingsStore.Load();
        _billingSettings = settings.Billing ?? ActiveProvider.CreateDefaultBillingSettings();
        _wasExplicitlyCleared = settings.WasExplicitlyCleared;
        LoadBillingSettingsIntoEditor(_billingSettings);

        var prefs = settings.ChartPreferences ?? new ChartPreferences();
        ApplyChartPreferences(prefs);
        UpdateSpotPricesBillingContext();

        if (!settings.WasExplicitlyCleared)
        {
            var initialFolders = (settings.LastLoadedFolders ?? [])
                .Where(Directory.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var initialFiles = (settings.LastLoadedFiles ?? [])
                .Where(File.Exists)
                .Select(Path.GetFullPath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            bool hadExplicitSavedSources = initialFolders.Count > 0 || initialFiles.Count > 0;
            bool persistOnLoad = hadExplicitSavedSources || !string.IsNullOrWhiteSpace(settings.LastDirectoryPath);

            if (!hadExplicitSavedSources)
            {
                string? fallbackDir = settings.LastDirectoryPath;
                if (string.IsNullOrWhiteSpace(fallbackDir) || !Directory.Exists(fallbackDir))
                {
                    fallbackDir = TryFindDefaultDataDirectory();
                }

                if (!string.IsNullOrWhiteSpace(fallbackDir) && Directory.Exists(fallbackDir))
                {
                    initialFolders.Add(Path.GetFullPath(fallbackDir));
                }
            }

            if (initialFolders.Count > 0 || initialFiles.Count > 0)
            {
                _loadedFolders.Clear();
                _loadedFolders.AddRange(initialFolders);
                _loadedFiles.Clear();
                _loadedFiles.AddRange(initialFiles);
                UpdateLastBrowsedDirectory();
                await LoadSourcesAsync(_loadedFolders.ToList(), _loadedFiles.ToList(), persist: persistOnLoad);
            }
        }

        _ = SpotPrices.EnsureLoadedAsync();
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

    public async Task OpenFolderAsync(string directoryPath, bool persist = true)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
            return;

        var fullDir = Path.GetFullPath(directoryPath);
        _loadedFolders.Clear();
        _loadedFolders.Add(fullDir);
        _loadedFiles.Clear();
        UpdateLastBrowsedDirectory();

        await LoadSourcesAsync(_loadedFolders.ToList(), _loadedFiles.ToList(), persist);
    }

    public async Task AddPathsAsync(IEnumerable<string> paths, bool persist = true)
    {
        var newFolders = new List<string>();
        var newFiles = new List<string>();

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            var fullPath = Path.GetFullPath(rawPath);
            if (Directory.Exists(fullPath))
            {
                if (!_loadedFolders.Contains(fullPath, StringComparer.OrdinalIgnoreCase) &&
                    !newFolders.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                {
                    newFolders.Add(fullPath);
                }
            }
            else if (File.Exists(fullPath))
            {
                if (!_loadedFiles.Contains(fullPath, StringComparer.OrdinalIgnoreCase) &&
                    !newFiles.Contains(fullPath, StringComparer.OrdinalIgnoreCase))
                {
                    newFiles.Add(fullPath);
                }
            }
        }

        if (newFolders.Count == 0 && newFiles.Count == 0)
        {
            if (!HasData)
            {
                WarningBanner = "No new files or folders were found in the selection.";
                HasWarningBanner = true;
            }
            return;
        }

        _loadedFolders.AddRange(newFolders);
        _loadedFiles.AddRange(newFiles);
        UpdateLastBrowsedDirectory();

        await LoadSourcesAsync(_loadedFolders.ToList(), _loadedFiles.ToList(), persist);
    }

    private void UpdateLastBrowsedDirectory()
    {
        if (_loadedFolders.Count > 0)
        {
            LastBrowsedDirectory = _loadedFolders[^1];
        }
        else if (_loadedFiles.Count > 0)
        {
            LastBrowsedDirectory = Path.GetDirectoryName(_loadedFiles[^1]) ?? string.Empty;
        }
    }

    private async Task LoadSourcesAsync(IReadOnlyList<string> folders, IReadOnlyList<string> files, bool persist)
    {
        if (folders.Count == 0 && files.Count == 0)
            return;

        IsLoading = true;
        StatusMessage = "Loading electricity usage files...";

        try
        {
            var combinedPaths = folders.Concat(files).ToList();
            var result = await Task.Run(() => _usageFileLoader.LoadPaths(combinedPaths));

            // Ensure deduplicated months by normalized file path
            _loadedMonths = result.Months
                .GroupBy(m => Path.GetFullPath(m.FilePath), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            CurrentDirectory = folders.Count == 1 && files.Count == 0
                ? folders[0]
                : (folders.FirstOrDefault() ?? Path.GetDirectoryName(files.FirstOrDefault() ?? string.Empty) ?? string.Empty);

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

            var previousPeriodKey = SelectedPeriod?.Key;

            _suppressSelectionCallback = true;
            try
            {
                PeriodOptions.Clear();

                if (_loadedMonths.Count == 0)
                {
                    MonthlyRows.Clear();
                    InvoiceLines.Clear();
                    ProductComparisonRows.Clear();
                    HasData = false;
                    SelectedPeriod = null;
                    SourceSummary = string.Empty;
                    SourceTooltip = string.Empty;
                    StatusMessage = "No matching usage files found. Drop valid .xlsx exports or try Open Folder / Add Files.";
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

                SelectedPeriod = PeriodOptions.FirstOrDefault(p => string.Equals(p.Key, previousPeriodKey, StringComparison.Ordinal))
                    ?? PeriodOptions[0];
                HasData = true;
                UpdateSourceSummary(folders, files);
                StatusMessage = $"Loaded {_loadedMonths.Count} month(s)";
            }
            finally
            {
                _suppressSelectionCallback = false;
            }

            if (persist)
            {
                SaveAppSettings(wasExplicitlyCleared: false);
            }

            RebuildMonthlyTable();
            RebuildDashboard();
            UpdateSpotPricesBillingContext();
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void UpdateSourceSummary(IReadOnlyList<string> folders, IReadOnlyList<string> files)
    {
        string monthWord = _loadedMonths.Count == 1 ? "month" : "months";
        if (folders.Count == 1 && files.Count == 0)
        {
            var folderName = Path.GetFileName(folders[0].TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(folderName))
                folderName = folders[0];
            SourceSummary = $"{folderName} · {_loadedMonths.Count} {monthWord}";
            SourceTooltip = folders[0];
        }
        else if (folders.Count == 0 && files.Count > 0)
        {
            string fileWord = _loadedMonths.Count == 1 ? "file" : "files";
            SourceSummary = $"{_loadedMonths.Count} {fileWord} loaded";
            SourceTooltip = string.Join(Environment.NewLine, files);
        }
        else
        {
            int sourceCount = folders.Count + files.Count;
            SourceSummary = $"{_loadedMonths.Count} {monthWord} · {sourceCount} sources";
            SourceTooltip = string.Join(Environment.NewLine, folders.Concat(files));
        }
    }

    private void SaveAppSettings(bool? wasExplicitlyCleared = null)
    {
        if (wasExplicitlyCleared.HasValue)
            _wasExplicitlyCleared = wasExplicitlyCleared.Value;

        _settingsStore.Save(new AppSettings
        {
            LastDirectoryPath = _loadedFolders.FirstOrDefault(),
            LastLoadedFolders = _loadedFolders.ToList(),
            LastLoadedFiles = _loadedFiles.ToList(),
            WasExplicitlyCleared = _wasExplicitlyCleared,
            Billing = _billingSettings,
            ChartPreferences = new ChartPreferences
            {
                TimeOfDayMode = IsTimeOfDayTotalMode ? "total" : "avg",
                TrendMetric = TrendMetric,
                SpotPriceDayRange = SpotPrices.SelectedDayRange,
                SpotPriceDisplayMode = SpotPrices.SelectedPriceMode,
                ForecastZone = PriceForecast.SelectedZone,
                ForecastHorizon = PriceForecast.SelectedHorizon,
                ForecastDisplayMode = PriceForecast.SelectedPriceMode
            }
        });
    }

    private void ApplyChartPreferences(ChartPreferences prefs)
    {
        bool isTotal = string.Equals(prefs.TimeOfDayMode, "total", StringComparison.OrdinalIgnoreCase);
        IsTimeOfDayAvgMode = !isTotal;
        IsTimeOfDayTotalMode = isTotal;

        string metric = prefs.TrendMetric is "cost" or "price" ? prefs.TrendMetric : "kwh";
        TrendMetric = metric;
        IsTrendKwh = metric == "kwh";
        IsTrendCost = metric == "cost";
        IsTrendPrice = metric == "price";

        SpotPrices.ApplyPreferences(prefs.SpotPriceDayRange, prefs.SpotPriceDisplayMode);
        PriceForecast.ApplyPreferences(prefs.ForecastZone, prefs.ForecastHorizon, prefs.ForecastDisplayMode);
    }

    private void LoadBillingSettingsIntoEditor(BillingSettings settings)
    {
        _suppressPresetCallback = true;
        try
        {
            EditPhaseIndex = settings.Phases >= 3 ? 1 : 0;
            EditAmperageText = settings.Amperage.ToString(CultureInfo.InvariantCulture);
            EditDistributionPreset = DistributionPresetOptions.Contains(settings.DistributionTariffPreset)
                ? settings.DistributionTariffPreset
                : "Custom";
            EditDeliveryRateText = settings.DistributionDeliveryEurPerKwh.ToString("0.00000", CultureInfo.InvariantCulture);
            EditCapacityRateText = settings.CapacityRatePerAmpEur.ToString("0.00", CultureInfo.InvariantCulture);
            EditVatRateText = settings.VatRatePercent.ToString("0.##", CultureInfo.InvariantCulture);

            EditableProducts.Clear();
            foreach (var prod in settings.Products)
            {
                EditableProducts.Add(EditableProductViewModel.FromModel(prod));
            }

            SelectedPrimaryProduct = EditableProducts.FirstOrDefault(p => p.Id == settings.PrimaryProductId)
                ?? EditableProducts.FirstOrDefault();
            SelectedEditableProduct = SelectedPrimaryProduct;
            UpdateCapacityPreview();
        }
        finally
        {
            _suppressPresetCallback = false;
        }
    }

    partial void OnEditPhaseIndexChanged(int value)
    {
        if (!_suppressPresetCallback && EditDistributionPreset != "Custom")
        {
            ApplyDistributionPreset(EditDistributionPreset, value == 1 ? 3 : 1);
        }
        UpdateCapacityPreview();
    }

    partial void OnEditDistributionPresetChanged(string value)
    {
        if (!_suppressPresetCallback && value != "Custom")
        {
            ApplyDistributionPreset(value, EditPhaseIndex == 1 ? 3 : 1);
        }
        UpdateCapacityPreview();
    }

    partial void OnEditAmperageTextChanged(string value) => UpdateCapacityPreview();
    partial void OnEditCapacityRateTextChanged(string value) => UpdateCapacityPreview();

    partial void OnSelectedEditableProductChanged(EditableProductViewModel? value)
    {
        OnPropertyChanged(nameof(CanDeleteSelectedProduct));
    }

    private void ApplyDistributionPreset(string preset, int phases)
    {
        var (delivery, capacity) = ActiveProvider.GetDistributionPreset(preset, phases);
        EditDeliveryRateText = delivery.ToString("0.00000", CultureInfo.InvariantCulture);
        EditCapacityRateText = capacity.ToString("0.00", CultureInfo.InvariantCulture);
    }

    private void UpdateCapacityPreview()
    {
        int amps = Math.Max(16, (int)Math.Round(ParseDouble(EditAmperageText, 16)));
        double rate = ParseDouble(EditCapacityRateText, 0.34);
        double monthly = Math.Round(amps * rate, 2, MidpointRounding.AwayFromZero);
        EditCapacityPreviewText = $"{amps} A × €{rate:0.00} = €{monthly:N2} / mo excl. VAT (min 16 A)";
    }

    [RelayCommand]
    private void SelectTab(string tabIndex)
    {
        if (int.TryParse(tabIndex, out int idx))
            ActiveTabIndex = idx;
    }

    [RelayCommand]
    private void AddProduct()
    {
        string color = ProductColorPalette[EditableProducts.Count % ProductColorPalette.Length];
        var prod = new EditableProductViewModel
        {
            Id = "custom-" + Guid.NewGuid().ToString("N")[..6],
            Name = $"Custom Plan {EditableProducts.Count + 1}",
            PricingKindIndex = 1,
            IsEnabledForComparison = true,
            ColorHex = color
        };
        prod.RatePeriods.Add(new EditableRatePeriodViewModel
        {
            EffectiveFrom = "2025-01",
            FixedPriceText = "0.12000",
            MonthlyFeeText = "1.00",
            Notes = "Custom rate (excl. VAT)"
        });
        EditableProducts.Add(prod);
        SelectedEditableProduct = prod;
        OnPropertyChanged(nameof(CanDeleteSelectedProduct));
    }

    [RelayCommand]
    private void DeleteSelectedProduct()
    {
        if (SelectedEditableProduct is null || EditableProducts.Count <= 1)
            return;

        var toRemove = SelectedEditableProduct;
        int idx = EditableProducts.IndexOf(toRemove);
        EditableProducts.Remove(toRemove);

        SelectedEditableProduct = EditableProducts[Math.Clamp(idx, 0, EditableProducts.Count - 1)];
        if (ReferenceEquals(SelectedPrimaryProduct, toRemove))
        {
            SelectedPrimaryProduct = EditableProducts[0];
        }
        OnPropertyChanged(nameof(CanDeleteSelectedProduct));
    }

    [RelayCommand]
    private void AddRatePeriod()
    {
        if (SelectedEditableProduct is null) return;

        var last = SelectedEditableProduct.RatePeriods.LastOrDefault();
        string nextMonth = "2026-01";
        if (last is not null && DateTime.TryParseExact(last.EffectiveFrom + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            nextMonth = dt.AddMonths(6).ToString("yyyy-MM", CultureInfo.InvariantCulture);
        }

        SelectedEditableProduct.RatePeriods.Add(new EditableRatePeriodViewModel
        {
            EffectiveFrom = nextMonth,
            MinKwhText = last?.MinKwhText ?? "0",
            FixedPriceText = last?.FixedPriceText ?? "0.12000",
            TradingFeeText = last?.TradingFeeText ?? "0.00000",
            MonthlyFeeText = last?.MonthlyFeeText ?? "0.00",
            Notes = "Rate change or tier"
        });
    }

    [RelayCommand]
    private void RemoveRatePeriod(EditableRatePeriodViewModel? period)
    {
        if (SelectedEditableProduct is null || period is null || SelectedEditableProduct.RatePeriods.Count <= 1)
            return;

        SelectedEditableProduct.RatePeriods.Remove(period);
    }

    [RelayCommand]
    private void ApplyAndSaveRates()
    {
        var products = EditableProducts.Select(p => p.ToModel()).ToList();
        if (products.Count == 0)
            products = ActiveProvider.CreateDefaultBillingSettings().Products;

        string primaryId = SelectedPrimaryProduct?.Id ?? products[0].Id;
        if (products.All(p => p.Id != primaryId))
            primaryId = products[0].Id;

        _billingSettings = new BillingSettings
        {
            ProviderId = ActiveProvider.Id,
            PrimaryProductId = primaryId,
            Phases = EditPhaseIndex == 1 ? 3 : 1,
            Amperage = Math.Max(1, (int)Math.Round(ParseDouble(EditAmperageText, 16))),
            DistributionTariffPreset = EditDistributionPreset,
            DistributionDeliveryEurPerKwh = Math.Max(0, ParseDouble(EditDeliveryRateText, 0.03962)),
            CapacityRatePerAmpEur = Math.Max(0, ParseDouble(EditCapacityRateText, 0.34)),
            VatRatePercent = Math.Max(0, ParseDouble(EditVatRateText, 21.0)),
            Products = products
        };

        SaveAppSettings();
        RebuildMonthlyTable();
        RebuildDashboard();
        UpdateSpotPricesBillingContext();
        RatesStatusMessage = $"Saved rates and recalculated bills at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private void ResetDefaultRates()
    {
        _billingSettings = ActiveProvider.CreateDefaultBillingSettings();
        LoadBillingSettingsIntoEditor(_billingSettings);
        SaveAppSettings();
        RebuildMonthlyTable();
        RebuildDashboard();
        UpdateSpotPricesBillingContext();
        RatesStatusMessage = "Reset all connection and product rates to defaults.";
    }

    private void UpdateSpotPricesBillingContext()
    {
        double referenceKwh = _loadedMonths.Count > 0 ? _loadedMonths[^1].TotalKwh : 150.0;
        SpotPrices.UpdateBillingContext(_billingSettings, referenceKwh);
        PriceForecast.UpdateBillingContext(_billingSettings, referenceKwh);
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
        if (_loadedFolders.Count > 0 || _loadedFiles.Count > 0)
        {
            await LoadSourcesAsync(_loadedFolders.ToList(), _loadedFiles.ToList(), persist: false);
        }
    }

    [RelayCommand]
    private void ClearData()
    {
        _loadedFolders.Clear();
        _loadedFiles.Clear();
        _loadedMonths = [];

        _suppressSelectionCallback = true;
        try
        {
            PeriodOptions.Clear();
            SelectedPeriod = null;
            SelectedMonthlyRow = null;
        }
        finally
        {
            _suppressSelectionCallback = false;
        }

        MonthlyRows.Clear();
        InvoiceLines.Clear();
        ProductComparisonRows.Clear();

        HasData = false;
        HasWarningBanner = false;
        WarningBanner = null;
        CurrentDirectory = string.Empty;
        SourceSummary = string.Empty;
        SourceTooltip = string.Empty;
        StatusMessage = "Drop usage .xlsx files or folders anywhere on this window, or use Open Folder / Add Files.";

        KpiTotalKwh = "—";
        KpiAvgDailyKwh = string.Empty;
        KpiTotalBill = "—";
        KpiTotalBillSub = string.Empty;
        KpiTotalSpotCost = "—";
        KpiAvgDailySpotCost = string.Empty;
        KpiWeightedPrice = "—";
        KpiMarketPrice = string.Empty;
        KpiPeakLoad = "—";
        KpiHoursAnalyzed = string.Empty;

        CostBucketSeries = null;
        CostBucketXAxes = null;
        CostBucketYAxes = null;
        CostBucketSections = null;
        CostBucketTooltipProvider = null;

        TimeOfDaySeries = null;
        TimeOfDayXAxes = null;
        TimeOfDayYAxes = null;
        TimeOfDaySections = null;
        TimeOfDayTooltipProvider = null;

        ConsumptionBucketSeries = null;
        ConsumptionBucketXAxes = null;
        ConsumptionBucketYAxes = null;
        ConsumptionBucketSections = null;
        ConsumptionBucketTooltipProvider = null;

        TrendSeries = null;
        TrendXAxes = null;
        TrendYAxes = null;
        TrendSections = null;
        TrendTooltipProvider = null;

        BillComparisonSeries = null;
        BillComparisonXAxes = null;
        BillComparisonYAxes = null;
        BillComparisonSections = null;
        BillComparisonLegend = null;
        BillComparisonTooltipProvider = null;

        PrimaryBillTitle = "Estimated Bill";
        PrimaryBillTotalText = "—";
        PrimaryBillSubtotalText = "—";
        PrimaryBillVatText = "—";
        PrimaryBillEffectiveRateText = "—";
        BestAlternativeSummary = string.Empty;

        UpdateSpotPricesBillingContext();
        SaveAppSettings(wasExplicitlyCleared: true);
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
        SaveAppSettings();
        RebuildTimeOfDayChart(GetActiveIntervals());
    }

    [RelayCommand]
    private void SetTrendMetric(string metric)
    {
        TrendMetric = metric;
        IsTrendKwh = metric == "kwh";
        IsTrendCost = metric == "cost";
        IsTrendPrice = metric == "price";
        SaveAppSettings();
        RebuildTrendChart();
    }

    private IReadOnlyList<MonthlyUsageFile> GetActiveMonths()
    {
        if (SelectedPeriod is null || _loadedMonths.Count == 0)
            return [];

        return SelectedPeriod.MonthFile is not null
            ? [SelectedPeriod.MonthFile]
            : _loadedMonths;
    }

    private IReadOnlyList<UsageInterval> GetActiveIntervals()
    {
        var months = GetActiveMonths();
        if (months.Count == 0) return [];
        if (months.Count == 1) return months[0].Intervals;
        return months.SelectMany(m => m.Intervals).ToList();
    }

    private ElectricityProduct GetPrimaryProduct()
        => _billingSettings.Products.FirstOrDefault(p => p.Id == _billingSettings.PrimaryProductId)
           ?? _billingSettings.Products.FirstOrDefault()
           ?? BillingSettings.CreateDefault().Products[0];

    private void RebuildMonthlyTable()
    {
        MonthlyRows.Clear();
        if (_loadedMonths.Count == 0) return;

        var primary = GetPrimaryProduct();
        var table = UsageAnalytics.BuildMonthlyTable(_loadedMonths);
        for (int i = 0; i < table.Count; i++)
        {
            var row = table[i];
            var bill = ActiveBillCalculator.CalculateMonth(_loadedMonths[i], primary, _billingSettings);
            MonthlyRows.Add(new MonthlyTableDisplayRow(
                MonthKey: row.MonthKey,
                DisplayLabel: row.DisplayLabel,
                FileName: row.FileName,
                HoursText: $"{row.TotalHours:0.#} h",
                KwhText: $"{row.TotalKwh:N2} kWh",
                CostText: FormatEur(row.TotalSpotCostEur),
                EstBillText: FormatEur(bill.TotalInclVatEur),
                WeightedAvgPriceText: FormatPrice(row.WeightedAvgPriceEurPerKwh),
                MarketAvgPriceText: FormatPrice(row.SimpleAvgPriceEurPerKwh),
                PeakLoadText: $"{row.PeakHourlyKwh:N2} kW"));
        }
    }

    private void RebuildDashboard()
    {
        if (!HasData || SelectedPeriod is null)
            return;

        var activeMonths = GetActiveMonths();
        var intervals = GetActiveIntervals();
        var primary = GetPrimaryProduct();

        var summary = UsageAnalytics.ComputeSummary(intervals);
        var primaryBill = ActiveBillCalculator.CalculatePeriod(activeMonths, primary, _billingSettings);
        UpdateKpis(summary, primaryBill);

        RebuildCostBucketChart(intervals);
        RebuildTimeOfDayChart(intervals);
        RebuildConsumptionBucketChart(intervals);
        RebuildTrendChart();
        RebuildBillsAndComparison(activeMonths);
    }

    private void UpdateKpis(UsageSummary s, BillBreakdown primaryBill)
    {
        KpiTotalKwh = $"{s.TotalKwh:N1} kWh";
        KpiAvgDailyKwh = $"Avg {s.AverageDailyKwh:N2} kWh / day · {s.AverageHourlyKwh:N3} kW avg";

        KpiTotalBill = FormatEur(primaryBill.TotalInclVatEur);
        KpiTotalBillSub = $"{primaryBill.ProductName} · {FormatPriceShort(primaryBill.EffectiveEurPerKwhInclVat)}/kWh incl. VAT";

        KpiTotalSpotCost = FormatEur(s.TotalSpotCostEur);
        double avgDailyCost = s.DayCount > 0 ? s.TotalSpotCostEur / s.DayCount : 0;
        KpiAvgDailySpotCost = $"Excl. VAT · Avg {FormatEur(avgDailyCost)} / day";

        KpiWeightedPrice = FormatPrice(s.WeightedAvgPriceEurPerKwh);
        KpiMarketPrice = $"Market avg {FormatPrice(s.SimpleAvgPriceEurPerKwh)}";

        KpiPeakLoad = $"{s.PeakHourlyKwh:N2} kW";
        KpiHoursAnalyzed = $"{s.TotalHours:N0} hours · {s.DayCount} days";
    }

    private void RebuildBillsAndComparison(IReadOnlyList<MonthlyUsageFile> activeMonths)
    {
        InvoiceLines.Clear();
        ProductComparisonRows.Clear();

        if (activeMonths.Count == 0)
            return;

        var comparisons = ActiveBillCalculator.CompareProducts(activeMonths, _billingSettings);
        if (comparisons.Count == 0)
            return;

        var primaryRow = comparisons.First(c => c.IsPrimary);
        var pb = primaryRow.Bill;
        var primaryProduct = primaryRow.Product;

        PrimaryBillTitle = $"{primaryProduct.Name} — {(activeMonths.Count == 1 ? activeMonths[0].DisplayLabel : $"{activeMonths.Count} Months Combined")}";
        PrimaryBillTotalText = FormatEur(pb.TotalInclVatEur);
        PrimaryBillSubtotalText = FormatEur(pb.SubtotalExclVatEur);
        PrimaryBillVatText = FormatEur(pb.VatAmountEur);
        PrimaryBillEffectiveRateText = $"{FormatPrice(pb.EffectiveEurPerKwhInclVat)} (all-in incl. VAT)";

        // Build invoice-style itemized lines matching Elektrum bill
        double avgElecRate = pb.TotalKwh > 0 ? pb.ElectricityCostEur / pb.TotalKwh : 0;
        int billedAmps = Math.Max(16, _billingSettings.Amperage);
        string phaseLabel = _billingSettings.Phases >= 3 ? "3F" : "1F";

        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Electricity",
            primaryProduct.Name,
            $"{pb.TotalKwh:N2} kWh",
            FormatPrice(avgElecRate),
            FormatEur(pb.ElectricityCostEur)));

        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Distribution",
            $"Delivery ({_billingSettings.DistributionTariffPreset} {phaseLabel})",
            $"{pb.TotalKwh:N2} kWh",
            FormatPrice(_billingSettings.DistributionDeliveryEurPerKwh),
            FormatEur(pb.DistributionDeliveryEur)));

        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Distribution",
            $"Capacity maintenance ({billedAmps} A × {pb.MonthCount} mo)",
            $"{billedAmps * pb.MonthCount} A·mo",
            $"€{_billingSettings.CapacityRatePerAmpEur:0.00}/A",
            FormatEur(pb.DistributionCapacityEur)));

        var lastMonth = activeMonths[^1];
        var sampleRate = ActiveBillCalculator.ResolveRatePeriod(primaryProduct, lastMonth.MonthKey, lastMonth.TotalKwh);
        string monthlyFeeRateText = activeMonths.Count == 1
            ? $"€{sampleRate.MonthlyFeeEur:0.00}/mo"
            : $"€{(pb.MonthCount > 0 ? pb.MonthlyFeeEur / pb.MonthCount : 0):0.00}/mo avg";
        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Product Fees",
            "Monthly fee (Mēneša maksa)",
            $"{pb.MonthCount} mo",
            monthlyFeeRateText,
            FormatEur(pb.MonthlyFeeEur)));

        if (pb.TradingFeeEur > 0 || primaryProduct.PricingKind == ProductPricingKind.Spot)
        {
            double avgTradingRate = pb.TotalKwh > 0 ? pb.TradingFeeEur / pb.TotalKwh : sampleRate.TradingFeeEurPerKwh;
            InvoiceLines.Add(new InvoiceLineDisplayRow(
                "Product Fees",
                "Trading service fee (Tirdzniecības pakalpojums)",
                $"{pb.TotalKwh:N2} kWh",
                FormatPrice(activeMonths.Count == 1 ? sampleRate.TradingFeeEurPerKwh : avgTradingRate),
                FormatEur(pb.TradingFeeEur)));
        }

        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Summary",
            "Taxable subtotal (excl. VAT)",
            string.Empty,
            string.Empty,
            FormatEur(pb.SubtotalExclVatEur),
            IsSubtotal: true));

        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Tax",
            $"VAT ({pb.VatRatePercent:0.##}%)",
            string.Empty,
            string.Empty,
            FormatEur(pb.VatAmountEur)));

        InvoiceLines.Add(new InvoiceLineDisplayRow(
            "Total",
            "Estimated Bill Total (incl. VAT)",
            string.Empty,
            FormatPrice(pb.EffectiveEurPerKwhInclVat),
            FormatEur(pb.TotalInclVatEur),
            IsSubtotal: true));

        // Product Comparison table
        foreach (var c in comparisons)
        {
            string diffText;
            IBrush diffBrush;
            if (c.IsPrimary)
            {
                diffText = "Current Plan";
                diffBrush = BrandBrush;
            }
            else if (Math.Abs(c.DifferenceVsPrimaryEur) < 0.005)
            {
                diffText = "€0.00 (0.0%)";
                diffBrush = MutedBrush;
            }
            else if (c.DifferenceVsPrimaryEur < 0)
            {
                diffText = $"-{FormatEur(Math.Abs(c.DifferenceVsPrimaryEur))} ({c.DifferenceVsPrimaryPct:0.0}%)";
                diffBrush = SavingGreenBrush;
            }
            else
            {
                diffText = $"+{FormatEur(c.DifferenceVsPrimaryEur)} (+{c.DifferenceVsPrimaryPct:0.0}%)";
                diffBrush = CostRedBrush;
            }

            ProductComparisonRows.Add(new ProductComparisonDisplayRow(
                ProductName: c.Product.Name,
                PricingType: c.Product.PricingKind == ProductPricingKind.Spot ? "Spot" : "Fixed",
                IsPrimary: c.IsPrimary,
                ColorBrush: ChartHelpers.ParseBrush(c.Product.ColorHex),
                ElectricityText: FormatEur(c.Bill.ElectricityCostEur),
                DistributionText: FormatEur(c.Bill.DistributionTotalEur),
                FeesText: FormatEur(c.Bill.ProductFeesTotalEur),
                SubtotalText: FormatEur(c.Bill.SubtotalExclVatEur),
                VatText: FormatEur(c.Bill.VatAmountEur),
                TotalInclVatText: FormatEur(c.Bill.TotalInclVatEur),
                EffectiveRateText: FormatPrice(c.Bill.EffectiveEurPerKwhInclVat),
                DifferenceText: diffText,
                DifferenceBrush: diffBrush));
        }

        // Headline comparison summary
        var cheapest = comparisons.OrderBy(c => c.Bill.TotalInclVatEur).First();
        if (cheapest.IsPrimary)
        {
            var nextBest = comparisons.Where(c => !c.IsPrimary).OrderBy(c => c.Bill.TotalInclVatEur).FirstOrDefault();
            BestAlternativeSummary = nextBest is not null
                ? $"{primaryProduct.Name} is the cheapest plan — saving {FormatEur(nextBest.DifferenceVsPrimaryEur)} vs {nextBest.Product.Name}."
                : $"{primaryProduct.Name} total: {FormatEur(pb.TotalInclVatEur)} incl. VAT.";
        }
        else
        {
            BestAlternativeSummary = $"{cheapest.Product.Name} would have been {FormatEur(Math.Abs(cheapest.DifferenceVsPrimaryEur))} ({Math.Abs(cheapest.DifferenceVsPrimaryPct):0.1}%) cheaper than {primaryProduct.Name}.";
        }

        // Build Bill Comparison Chart (monthly grouped bars across all loaded months when All Combined, or product bars for single month)
        BuildBillComparisonChart(comparisons, activeMonths);
    }

    private void BuildBillComparisonChart(
        List<ProductComparisonRow> comparisons,
        IReadOnlyList<MonthlyUsageFile> activeMonths)
    {
        if (activeMonths.Count == 1)
        {
            var labels = comparisons.Select(c => c.Product.Name).ToList();
            var values = comparisons.Select(c => c.Bill.TotalInclVatEur).ToArray();
            BillComparisonSeries =
            [
                new ColumnSeries<double>
                {
                    Name = "Total Bill (incl. VAT)",
                    Values = values,
                    Fill = new SolidColorPaint(ChartHelpers.ParseSkColor("#1791E8")),
                    Rx = 4,
                    Ry = 4,
                    MaxBarWidth = 54
                }
            ];
            BillComparisonLegend = [];
            BillComparisonXAxes = ChartHelpers.BuildCategoryXAxis(labels, isLineChart: false, rotation: 0, textSize: 12);
            var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(values.Length > 0 ? values.Max() : 10, ChartHelpers.FormatEurTick);
            BillComparisonYAxes = yAxes;
            BillComparisonSections = ChartHelpers.BuildAxisSpineSections(-0.5, minY);

            BillComparisonTooltipProvider = idx =>
            {
                if (idx < 0 || idx >= comparisons.Count) return null;
                var c = comparisons[idx];
                return new ChartTooltipData(
                    Header: $"{c.Product.Name} ({activeMonths[0].DisplayLabel})",
                    Rows:
                    [
                        new ChartTooltipRow(ChartHelpers.ParseBrush(c.Product.ColorHex), "Total (incl. VAT)", FormatEur(c.Bill.TotalInclVatEur)),
                        new ChartTooltipRow(BrandBrush, "Electricity (excl. VAT)", FormatEur(c.Bill.ElectricityCostEur)),
                        new ChartTooltipRow(MutedBrush, "Distribution + Fees", FormatEur(c.Bill.DistributionTotalEur + c.Bill.ProductFeesTotalEur)),
                        new ChartTooltipRow(AmberBrush, $"VAT ({c.Bill.VatRatePercent:0.##}%)", FormatEur(c.Bill.VatAmountEur))
                    ]);
            };
        }
        else
        {
            var monthLabels = activeMonths.Select(m => m.DisplayLabel).ToList();
            var seriesList = new List<ISeries>();
            var legendList = new List<ChartLegendItem>();
            double maxVal = 10;

            foreach (var c in comparisons)
            {
                var vals = c.MonthlyBills.Select(mb => mb.MonthlyBill.TotalInclVatEur).ToArray();
                if (vals.Length > 0) maxVal = Math.Max(maxVal, vals.Max());

                seriesList.Add(new ColumnSeries<double>
                {
                    Name = c.Product.Name,
                    Values = vals,
                    Fill = new SolidColorPaint(ChartHelpers.ParseSkColor(c.Product.ColorHex)),
                    Rx = 2,
                    Ry = 2,
                    MaxBarWidth = 24
                });

                legendList.Add(new ChartLegendItem(ChartHelpers.ParseBrush(c.Product.ColorHex), c.Product.Name));
            }

            BillComparisonSeries = seriesList;
            BillComparisonLegend = legendList;
            BillComparisonXAxes = ChartHelpers.BuildCategoryXAxis(monthLabels, isLineChart: false, rotation: -25, textSize: 11.5);
            var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(maxVal, ChartHelpers.FormatEurTick);
            BillComparisonYAxes = yAxes;
            BillComparisonSections = ChartHelpers.BuildAxisSpineSections(-0.5, minY);

            BillComparisonTooltipProvider = idx =>
            {
                if (idx < 0 || idx >= activeMonths.Count) return null;
                var rows = comparisons.Select(c =>
                {
                    var mb = c.MonthlyBills[idx].MonthlyBill;
                    return new ChartTooltipRow(
                        ChartHelpers.ParseBrush(c.Product.ColorHex),
                        c.Product.Name,
                        FormatEur(mb.TotalInclVatEur));
                }).ToList();

                return new ChartTooltipData(
                    Header: $"{activeMonths[idx].DisplayLabel} — {activeMonths[idx].TotalKwh:N1} kWh",
                    Rows: rows);
            };
        }
    }

    private void RebuildCostBucketChart(IReadOnlyList<UsageInterval> intervals)
    {
        var points = UsageAnalytics.ComputePriceDistribution(intervals, stepEur: 0.01);
        var values = points.Select(p => new ObservablePoint(p.X, Math.Round(p.Value, 3))).ToArray();
        var lineColor = ChartHelpers.ParseSkColor("#1791E8");

        CostBucketSeries =
        [
            new LineSeries<ObservablePoint>
            {
                Name = "kWh Consumed",
                Values = values,
                Stroke = new SolidColorPaint(lineColor) { StrokeThickness = 2.2f },
                Fill = new LinearGradientPaint(
                    [lineColor.WithAlpha(105), lineColor.WithAlpha(10)],
                    new SKPoint(0.5f, 0f),
                    new SKPoint(0.5f, 1f)),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                LineSmoothness = 0.25
            }
        ];

        double minX = points.Count > 0 ? points[0].BinStart : 0;
        double maxX = points.Count > 0 ? points[^1].BinEnd : 0.5;
        CostBucketXAxes = ChartHelpers.BuildContinuousXAxis(minX, maxX, ChartHelpers.FormatPriceTick, targetTicks: 6);
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(points.Count > 0 ? points.Max(p => p.Value) : 1, ChartHelpers.FormatKwhTick);
        CostBucketYAxes = yAxes;
        CostBucketSections = ChartHelpers.BuildAxisSpineSections(minX, minY);

        CostBucketTooltipProvider = dataX =>
        {
            var p = FindNearestPoint(points, dataX);
            if (p is null) return null;
            return new ChartTooltipData(
                Header: $"Spot Price: €{p.BinStart:0.00} – €{p.BinEnd:0.00} / kWh",
                Rows:
                [
                    new ChartTooltipRow(BrandBrush, "Consumption", $"{p.TotalKwh:N2} kWh"),
                    new ChartTooltipRow(TealBrush, "Share of kWh", $"{p.SharePct:N1}%"),
                    new ChartTooltipRow(AmberBrush, "Spot Cost (excl. VAT)", FormatEur(p.TotalCostEur)),
                    new ChartTooltipRow(MutedBrush, "Duration", $"{p.Hours:N1} h")
                ],
                LineMarkers: [new ChartHoverMarker(Math.Round(p.Value, 3), BrandBrush)],
                SnapX: p.X);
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
        var points = UsageAnalytics.ComputeConsumptionDistribution(intervals, stepKwh: 0.05);
        var values = points.Select(p => new ObservablePoint(p.X, p.Value)).ToArray();
        var lineColor = ChartHelpers.ParseSkColor("#7950F2");

        ConsumptionBucketSeries =
        [
            new LineSeries<ObservablePoint>
            {
                Name = "Hours",
                Values = values,
                Stroke = new SolidColorPaint(lineColor) { StrokeThickness = 2.2f },
                Fill = new LinearGradientPaint(
                    [lineColor.WithAlpha(105), lineColor.WithAlpha(10)],
                    new SKPoint(0.5f, 0f),
                    new SKPoint(0.5f, 1f)),
                GeometrySize = 0,
                GeometryFill = null,
                GeometryStroke = null,
                LineSmoothness = 0.25
            }
        ];

        double minX = points.Count > 0 ? points[0].BinStart : 0;
        double maxX = points.Count > 0 ? points[^1].BinEnd : 1.0;
        ConsumptionBucketXAxes = ChartHelpers.BuildContinuousXAxis(
            minX,
            maxX,
            v => string.Format(CultureInfo.InvariantCulture, "{0:0.##} kW", v),
            targetTicks: 6);
        var (yAxes, minY) = ChartHelpers.BuildNumericYAxis(points.Count > 0 ? points.Max(p => p.Value) : 1, ChartHelpers.FormatHoursTick);
        ConsumptionBucketYAxes = yAxes;
        ConsumptionBucketSections = ChartHelpers.BuildAxisSpineSections(minX, minY);

        ConsumptionBucketTooltipProvider = dataX =>
        {
            var p = FindNearestPoint(points, dataX);
            if (p is null) return null;
            return new ChartTooltipData(
                Header: $"Load: {p.BinStart:0.00} – {p.BinEnd:0.00} kW",
                Rows:
                [
                    new ChartTooltipRow(VioletBrush, "Hours", $"{p.Hours:N0} h ({p.SharePct:N1}%)"),
                    new ChartTooltipRow(BrandBrush, "Total consumption", $"{p.TotalKwh:N2} kWh"),
                    new ChartTooltipRow(AmberBrush, "Spot Cost (excl. VAT)", FormatEur(p.TotalCostEur))
                ],
                LineMarkers: [new ChartHoverMarker(p.Value, VioletBrush)],
                SnapX: p.X);
        };
    }

    private static ContinuousDistributionPoint? FindNearestPoint(
        IReadOnlyList<ContinuousDistributionPoint> points,
        double targetX)
    {
        if (points.Count == 0) return null;
        ContinuousDistributionPoint best = points[0];
        double bestDist = Math.Abs(best.X - targetX);
        for (int i = 1; i < points.Count; i++)
        {
            double dist = Math.Abs(points[i].X - targetX);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = points[i];
            }
        }
        return best;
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

    private static double ParseDouble(string? text, double fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        var norm = text.Trim().Replace(',', '.');
        return double.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : fallback;
    }

    private static string FormatEur(double eur)
        => string.Format(CultureInfo.InvariantCulture, "€{0:N2}", eur);

    private static string FormatPrice(double eurPerKwh)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.0000}/kWh", eurPerKwh);

    private static string FormatPriceShort(double eurPerKwh)
        => string.Format(CultureInfo.InvariantCulture, "€{0:0.000}", eurPerKwh);
}
