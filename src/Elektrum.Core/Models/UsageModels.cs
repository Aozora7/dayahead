using System.Globalization;

namespace Elektrum.Core.Models;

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
/// Parsed electricity usage data for one monthly Excel file.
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
    double? ReportedAveragePriceEurPerKwh)
{
    public double TotalKwh => Intervals.Sum(i => i.ConsumptionKwh);
    public double TotalSpotCostEur => Intervals.Sum(i => i.CalculatedCostEur);
    public double TotalHours => Intervals.Sum(i => i.DurationHours);
}

public sealed record SkippedFileInfo(string FileName, string Reason);

public sealed record DirectoryLoadResult(
    string DirectoryPath,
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
    public string PrimaryProductId { get; init; } = "dinamiskais";
    public int Phases { get; init; } = 1;
    public int Amperage { get; init; } = 16;
    public string DistributionTariffPreset { get; init; } = "Pamata-1";
    public double DistributionDeliveryEurPerKwh { get; init; } = 0.03962;
    public double CapacityRatePerAmpEur { get; init; } = 0.34;
    public double VatRatePercent { get; init; } = 21.0;
    public List<ElectricityProduct> Products { get; init; } = [];

    public static BillingSettings CreateDefault() => new()
    {
        PrimaryProductId = "dinamiskais",
        Phases = 1,
        Amperage = 16,
        DistributionTariffPreset = "Pamata-1",
        DistributionDeliveryEurPerKwh = 0.03962,
        CapacityRatePerAmpEur = 0.34,
        VatRatePercent = 21.0,
        Products =
        [
            new ElectricityProduct
            {
                Id = "dinamiskais",
                Name = "Elektrum Dinamiskais",
                PricingKind = ProductPricingKind.Spot,
                IsEnabledForComparison = true,
                ColorHex = "#1791E8",
                RatePeriods =
                [
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 0,
                        TradingFeeEurPerKwh = 0.00000,
                        MonthlyFeeEur = 2.07,
                        Notes = "0–49.99 kWh: €2.50/mo incl. VAT, €0 trading fee"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 50,
                        TradingFeeEurPerKwh = 0.01238,
                        MonthlyFeeEur = 1.65,
                        Notes = "50–149.99 kWh: €2.00/mo + €0.01498/kWh incl. VAT"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 150,
                        TradingFeeEurPerKwh = 0.01238,
                        MonthlyFeeEur = 1.24,
                        Notes = "150–399.99 kWh: €1.50/mo + €0.01498/kWh incl. VAT"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 400,
                        TradingFeeEurPerKwh = 0.01238,
                        MonthlyFeeEur = 0.83,
                        Notes = "400+ kWh: €1.00/mo + €0.01498/kWh incl. VAT"
                    }
                ]
            },
            new ElectricityProduct
            {
                Id = "izdevigais",
                Name = "Elektrum Izdevīgais",
                PricingKind = ProductPricingKind.Fixed,
                IsEnabledForComparison = true,
                ColorHex = "#12B886",
                RatePeriods =
                [
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        FixedPriceEurPerKwh = 0.11710,
                        MonthlyFeeEur = 0.83,
                        Notes = "Default estimate (~€0.1417/kWh, €1.00/mo incl. VAT) — edit to match offer"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2026-07",
                        FixedPriceEurPerKwh = 0.12210,
                        MonthlyFeeEur = 0.83,
                        Notes = "Default H2 2026 estimate (~€0.1477/kWh incl. VAT) — edit as needed"
                    }
                ]
            },
            new ElectricityProduct
            {
                Id = "stabilais",
                Name = "Elektrum Stabilais",
                PricingKind = ProductPricingKind.Fixed,
                IsEnabledForComparison = true,
                ColorHex = "#DFA638",
                RatePeriods =
                [
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        FixedPriceEurPerKwh = 0.12500,
                        MonthlyFeeEur = 1.65,
                        Notes = "Default estimate (~€0.1513/kWh, €2.00/mo incl. VAT) — edit to match offer"
                    }
                ]
            }
        ]
    };

    public static (double DeliveryPerKwh, double CapacityPerAmp) GetSadalesTiklsPreset(string preset, int phases)
    {
        bool isThreePhase = phases >= 3;
        return preset switch
        {
            "Speciālais-1" => (0.07925, isThreePhase ? 0.37 : 0.16),
            _ => (0.03962, isThreePhase ? 0.82 : 0.34)
        };
    }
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
}

public sealed record AppSettings
{
    public string? LastDirectoryPath { get; init; }
    public BillingSettings? Billing { get; init; }
    public ChartPreferences? ChartPreferences { get; init; }
}
