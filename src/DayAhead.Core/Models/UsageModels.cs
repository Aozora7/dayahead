using System.Globalization;
using DayAhead.Core.Providers.Elektrum;

namespace DayAhead.Core.Models;

/// <summary>
/// A single electricity metering interval from sheet 2 ("Detalizēts cenas aprēķins").
/// Timestamps in Elektrum exports are period-ending (e.g. 00:15 represents 00:00–00:15).
/// </summary>
public sealed record UsageInterval(
    DateTime PeriodStart,
    DateTime PeriodEnd,
    int DurationMinutes,
    string ObjectEic,
    double ConsumptionKwh,
    double SpotPriceEurPerKwh,
    double CalculatedCostEur)
{
    public double DurationHours => DurationMinutes / 60.0;
    public int HourOfDay => PeriodStart.Hour;
    public DateOnly Date => DateOnly.FromDateTime(PeriodStart);
    public string MonthKey => PeriodStart.ToString("yyyy-MM", CultureInfo.InvariantCulture);
}

/// <summary>
/// Parsed electricity usage data for one monthly export file.
/// </summary>
public sealed record MonthlyUsageFile(
    string FilePath,
    string FileName,
    string MonthKey,
    string DisplayLabel,
    string ObjectEic,
    int IntervalMinutes,
    IReadOnlyList<UsageInterval> Intervals,
    double? ReportedTotalKwh,
    double? ReportedTotalCostEur,
    double? ReportedAveragePriceEurPerKwh,
    string ProviderId = ElektrumProvider.ProviderId)
{
    public double TotalKwh => Intervals.Sum(i => i.ConsumptionKwh);
    public double TotalSpotCostEur => Intervals.Sum(i => i.CalculatedCostEur);
    public double TotalHours => Intervals.Sum(i => i.DurationHours);
}

public sealed record SkippedFileInfo(string FileName, string Reason);

public sealed record UsageLoadResult(
    IReadOnlyList<MonthlyUsageFile> Months,
    IReadOnlyList<SkippedFileInfo> SkippedFiles);

public enum ProductPricingKind
{
    Spot,
    Fixed
}

/// <summary>
/// Effective-dated rate entry for an electricity product. All prices are excluding VAT (matching Elektrum invoices).
/// </summary>
public sealed record ProductRatePeriod
{
    public string EffectiveFrom { get; init; } = "2025-01";
    public double MinKwh { get; init; }
    public double FixedPriceEurPerKwh { get; init; }
    public double TradingFeeEurPerKwh { get; init; }
    public double MonthlyFeeEur { get; init; }
    public string Notes { get; init; } = string.Empty;
}

public sealed record ElectricityProduct
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; init; } = string.Empty;
    public ProductPricingKind PricingKind { get; init; } = ProductPricingKind.Fixed;
    public bool IsEnabledForComparison { get; init; } = true;
    public string ColorHex { get; init; } = "#1791E8";
    public List<ProductRatePeriod> RatePeriods { get; init; } = [];
}

/// <summary>
/// User-configurable connection, distribution (Sadales tīkls), VAT, and product rate definitions.
/// All rates are stored excluding VAT, matching the Elektrum invoice format.
/// </summary>
public sealed record BillingSettings
{
    public string ProviderId { get; init; } = ElektrumProvider.ProviderId;
    public string PrimaryProductId { get; init; } = "dinamiskais";
    public int Phases { get; init; } = 1;
    public int Amperage { get; init; } = 16;
    public string DistributionTariffPreset { get; init; } = "Pamata-1";
    public double DistributionDeliveryEurPerKwh { get; init; } = 0.03962;
    public double CapacityRatePerAmpEur { get; init; } = 0.34;
    public double VatRatePercent { get; init; } = 21.0;
    public List<ElectricityProduct> Products { get; init; } = [];

    public static BillingSettings CreateDefault() => ElektrumProvider.CreateDefaultSettings();

    public static (double DeliveryPerKwh, double CapacityPerAmp) GetSadalesTiklsPreset(string preset, int phases)
        => ElektrumProvider.GetSadalesTiklsPreset(preset, phases);
}

/// <summary>
/// Itemized electricity bill matching the Elektrum invoice structure (all components rounded to 2 decimals per month).
/// </summary>
public sealed record BillBreakdown(
    string ProductId,
    string ProductName,
    int MonthCount,
    double TotalKwh,
    double ElectricityCostEur,
    double DistributionDeliveryEur,
    double DistributionCapacityEur,
    double MonthlyFeeEur,
    double TradingFeeEur,
    double SubtotalExclVatEur,
    double VatAmountEur,
    double TotalInclVatEur,
    double VatRatePercent)
{
    public double DistributionTotalEur => Math.Round(DistributionDeliveryEur + DistributionCapacityEur, 2, MidpointRounding.AwayFromZero);
    public double ProductFeesTotalEur => Math.Round(MonthlyFeeEur + TradingFeeEur, 2, MidpointRounding.AwayFromZero);
    public double EffectiveEurPerKwhInclVat => TotalKwh > 0 ? TotalInclVatEur / TotalKwh : 0;
    public double EffectiveEurPerKwhExclVat => TotalKwh > 0 ? SubtotalExclVatEur / TotalKwh : 0;
}

public sealed record ProductComparisonRow(
    ElectricityProduct Product,
    BillBreakdown Bill,
    bool IsPrimary,
    double DifferenceVsPrimaryEur,
    double DifferenceVsPrimaryPct,
    IReadOnlyList<(string MonthKey, string DisplayLabel, BillBreakdown MonthlyBill)> MonthlyBills);

public sealed record ChartPreferences
{
    public string TimeOfDayMode { get; init; } = "avg";
    public string TrendMetric { get; init; } = "kwh";
    public SpotPriceDayRange SpotPriceDayRange { get; init; } = SpotPriceDayRange.Both;
    public SpotPriceDisplayMode SpotPriceDisplayMode { get; init; } = SpotPriceDisplayMode.Raw;
    public string ForecastZone { get; init; } = "lv";
    public ForecastHorizonRange ForecastHorizon { get; init; } = ForecastHorizonRange.SevenDays;
    public SpotPriceDisplayMode ForecastDisplayMode { get; init; } = SpotPriceDisplayMode.Raw;
}

public sealed record AppSettings
{
    public string? LastDirectoryPath { get; init; }
    public List<string>? LastLoadedFolders { get; init; }
    public List<string>? LastLoadedFiles { get; init; }
    public bool WasExplicitlyCleared { get; init; }
    public BillingSettings? Billing { get; init; }
    public ChartPreferences? ChartPreferences { get; init; }
}
