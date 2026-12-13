using Elektrum.Core.Domain;
using Elektrum.Core.Models;
using Elektrum.Core.Parsing;
using Elektrum.Core.Persistence;

namespace Elektrum.Tests;

public sealed class ElektrumCoreTests
{
    [Fact]
    public void ExcelParser_Parses15MinuteIntervals_AndSummaryRows()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "elektrum_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "2026-01.xlsx");
            SyntheticXlsxBuilder.WriteElektrumWorkbook(
                path,
                rows:
                [
                    ("01.12.2025 00:15", 0.10, -0.010, -0.001),
                    ("01.12.2025 00:30", 0.15, 0.040, 0.006),
                    ("01.12.2025 00:45", 0.20, 0.120, 0.024),
                    ("01.12.2025 01:00", 0.05, 0.260, 0.013),
                    ("01.01.2026 00:00", 0.25, 0.100, 0.025)
                ],
                reportedTotalKwh: 0.75,
                reportedTotalCost: 0.067,
                reportedAvgPrice: 0.08933);

            var result = ElektrumExcelParser.ParseFile(path);

            Assert.True(result.Success, result.ErrorReason);
            Assert.NotNull(result.Data);
            Assert.Equal("2025-12", result.Data!.MonthKey);
            Assert.Equal("Dec 2025", result.Data.DisplayLabel);
            Assert.Equal(15, result.Data.IntervalMinutes);
            Assert.Equal(5, result.Data.Intervals.Count);

            // PeriodStart for 01.01.2026 00:00 should be 31.12.2025 23:45 (still Dec 2025, hour 23)
            var last = result.Data.Intervals[^1];
            Assert.Equal(new DateTime(2025, 12, 31, 23, 45, 0), last.PeriodStart);
            Assert.Equal(23, last.HourOfDay);
            Assert.Equal("2025-12", last.MonthKey);

            Assert.Equal(0.75, result.Data.ReportedTotalKwh!.Value, 4);
            Assert.Equal(0.067, result.Data.ReportedTotalCostEur!.Value, 4);
            Assert.Equal(0.08933, result.Data.ReportedAveragePriceEurPerKwh!.Value, 5);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void DirectoryLoader_SkipsLockFilesAndInvalidWorkbooks_AndSortsChronologically()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "elektrum_dir_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            // Valid Feb 2026
            SyntheticXlsxBuilder.WriteElektrumWorkbook(
                Path.Combine(tempDir, "b.xlsx"),
                [("01.02.2026 00:15", 0.10, 0.10, 0.01), ("01.02.2026 00:30", 0.10, 0.10, 0.01)]);

            // Valid Jan 2026
            SyntheticXlsxBuilder.WriteElektrumWorkbook(
                Path.Combine(tempDir, "a.xlsx"),
                [("01.01.2026 00:15", 0.20, 0.10, 0.02), ("01.01.2026 00:30", 0.20, 0.10, 0.02)]);

            // Invalid workbook (no 2nd sheet)
            SyntheticXlsxBuilder.WriteElektrumWorkbook(
                Path.Combine(tempDir, "other.xlsx"),
                [],
                includeSecondSheet: false);

            // Temp Excel lock file (should be ignored silently)
            File.WriteAllText(Path.Combine(tempDir, "~$a.xlsx"), "lock");

            var loaded = ElektrumDirectoryLoader.LoadDirectory(tempDir);

            Assert.Equal(2, loaded.Months.Count);
            Assert.Equal("2026-01", loaded.Months[0].MonthKey);
            Assert.Equal("2026-02", loaded.Months[1].MonthKey);
            Assert.Single(loaded.SkippedFiles);
            Assert.Equal("other.xlsx", loaded.SkippedFiles[0].FileName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void UsageAnalytics_ComputesBucketsAndTimeOfDay_Accurately()
    {
        var intervals = new List<UsageInterval>
        {
            // Hour 00:00 (4 x 15-min = 0.40 kWh -> bucket 0.4-0.5)
            MakeInterval(2026, 1, 1, 0, 0, 0.10, -0.005),
            MakeInterval(2026, 1, 1, 0, 15, 0.10, 0.03),
            MakeInterval(2026, 1, 1, 0, 30, 0.10, 0.08),
            MakeInterval(2026, 1, 1, 0, 45, 0.10, 0.45),

            // Hour 18:00 (4 x 15-min = 1.60 kWh -> bucket 1.5+)
            MakeInterval(2026, 1, 1, 18, 0, 0.40, 0.12),
            MakeInterval(2026, 1, 1, 18, 15, 0.40, 0.12),
            MakeInterval(2026, 1, 1, 18, 30, 0.40, 0.18),
            MakeInterval(2026, 1, 1, 18, 45, 0.40, 0.22),
        };

        // Cost buckets
        var costBuckets = UsageAnalytics.ComputeCostBuckets(intervals);
        Assert.Equal(0.10, costBuckets.First(b => b.Label == "≤ €0.00").TotalKwh, 4);
        Assert.Equal(0.10, costBuckets.First(b => b.Label == "€0.00–0.05").TotalKwh, 4);
        Assert.Equal(0.10, costBuckets.First(b => b.Label == "€0.05–0.10").TotalKwh, 4);
        Assert.Equal(0.80, costBuckets.First(b => b.Label == "€0.10–0.15").TotalKwh, 4);
        Assert.Equal(0.10, costBuckets.First(b => b.Label == "€0.40+").TotalKwh, 4);
        Assert.Equal(100.0, costBuckets.Sum(b => b.ShareOfKwhPct), 3);

        // Time of day
        var tod = UsageAnalytics.ComputeTimeOfDayUsage(intervals);
        Assert.Equal(24, tod.Count);
        Assert.Equal(0.40, tod[0].TotalKwh, 4);
        Assert.Equal(1.60, tod[18].TotalKwh, 4);
        Assert.Equal(0.0, tod[12].TotalKwh, 4);

        // Consumption buckets (clock hours)
        var loadBuckets = UsageAnalytics.ComputeConsumptionBuckets(intervals);
        Assert.Equal(2, loadBuckets.Sum(b => b.Hours));
        Assert.Equal(1, loadBuckets.First(b => b.Label == "0.4–0.5").Hours);
        Assert.Equal(1, loadBuckets.First(b => b.Label == "1.5+").Hours);
    }

    [Fact]
    public void BillCalculator_SupportsExclVatAndFutureVatPricingProfile()
    {
        var intervals = new List<UsageInterval>
        {
            MakeInterval(2026, 1, 1, 0, 0, 10.0, 0.10) // €1.00 spot
        };
        var calc = new BillCalculator();

        var spotOnly = calc.Calculate(intervals, monthCount: 1, PricingProfile.SpotExclVat);
        Assert.Equal(1.00, spotOnly.TotalEur, 4);
        Assert.Equal(0.00, spotOnly.VatAmountEur, 4);
        Assert.False(spotOnly.IncludesVat);

        var withVat = calc.Calculate(intervals, monthCount: 1, new PricingProfile(
            Name: "Full",
            TradingFeeEurPerKwh: 0.01,
            DistributionVariableEurPerKwh: 0.04,
            DistributionFixedEurPerMonth: 2.00,
            VatRate: 0.21,
            IncludeVat: true));
        // Subtotal = 1.00 + 0.10 + 0.40 + 2.00 = 3.50; VAT = 0.735; Total = 4.235
        Assert.Equal(3.50, withVat.SubtotalExclVatEur, 4);
        Assert.Equal(0.735, withVat.VatAmountEur, 4);
        Assert.Equal(4.235, withVat.TotalEur, 4);
        Assert.True(withVat.IncludesVat);
    }

    [Fact]
    public void SettingsStore_RoundTripsDirectoryPath()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"elektrum_settings_{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempFile);
            Assert.Null(store.Load().LastDirectoryPath);

            store.Save(new AppSettings { LastDirectoryPath = @"C:\Example\Data" });
            Assert.Equal(@"C:\Example\Data", store.Load().LastDirectoryPath);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void LocalDataFixture_ParsesCleanlyWhenPresent()
    {
        // Optional local integration test: skips gracefully when ./data is absent (e.g. in CI)
        var dataDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "data"));
        if (!Directory.Exists(dataDir))
            return;

        var loaded = ElektrumDirectoryLoader.LoadDirectory(dataDir);
        Assert.NotEmpty(loaded.Months);
        Assert.Empty(loaded.SkippedFiles);

        foreach (var month in loaded.Months)
        {
            Assert.True(month.Intervals.Count >= 2600);
            if (month.ReportedTotalKwh.HasValue)
            {
                Assert.InRange(Math.Abs(month.TotalKwh - month.ReportedTotalKwh.Value), 0, 0.05);
            }
            if (month.ReportedTotalCostEur.HasValue)
            {
                Assert.InRange(Math.Abs(month.TotalSpotCostEur - month.ReportedTotalCostEur.Value), 0, 0.05);
            }
        }
    }

    private static UsageInterval MakeInterval(int y, int m, int d, int h, int min, double kwh, double price)
    {
        var start = new DateTime(y, m, d, h, min, 0);
        return new UsageInterval(start, start.AddMinutes(15), 15, "TEST", kwh, price, kwh * price);
    }
}
