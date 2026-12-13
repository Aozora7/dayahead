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

/// <summary>
/// Extensible pricing configuration for future bill total calculations (VAT, trading margin, distribution).
/// Currently defaults to raw spot electricity cost excluding VAT.
/// </summary>
public sealed record PricingProfile(
    string Name = "Spot Only (excl. VAT)",
    double TradingFeeEurPerKwh = 0.0,
    double DistributionVariableEurPerKwh = 0.0,
    double DistributionFixedEurPerMonth = 0.0,
    double VatRate = 0.0,
    bool IncludeVat = false)
{
    public static PricingProfile SpotExclVat { get; } = new();
}

public sealed record BillBreakdown(
    double SpotElectricityCostEur,
    double TradingFeeEur,
    double DistributionVariableEur,
    double DistributionFixedEur,
    double SubtotalExclVatEur,
    double VatAmountEur,
    double TotalEur,
    bool IncludesVat);

public sealed record AppSettings
{
    public string? LastDirectoryPath { get; init; }
}
