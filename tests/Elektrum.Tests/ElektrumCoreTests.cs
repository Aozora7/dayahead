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

        // Continuous distributions preserve 100% of kWh and clock hours
        var priceDist = UsageAnalytics.ComputePriceDistribution(intervals, stepEur: 0.01);
        Assert.Equal(2.00, priceDist.Sum(p => p.TotalKwh), 4);
        Assert.Equal(100.0, priceDist.Sum(p => p.SharePct), 3);

        var loadDist = UsageAnalytics.ComputeConsumptionDistribution(intervals, stepKwh: 0.05);
        Assert.Equal(2, loadDist.Sum(p => p.Hours));
        Assert.Equal(100.0, loadDist.Sum(p => p.SharePct), 3);
    }

    [Fact]
    public void BillCalculator_MatchesElektrumInvoiceLineByLine()
    {
        var settings = BillingSettings.CreateDefault();
        var dinamiskais = settings.Products.First(p => p.Id == "dinamiskais");
        var month = new MonthlyUsageFile(
            FilePath: "test.xlsx",
            FileName: "test.xlsx",
            MonthKey: "2026-11",
            DisplayLabel: "Nov 2026",
            ObjectEic: "TEST",
            IntervalMinutes: 15,
            Intervals:
            [
                new UsageInterval(
                    new DateTime(2026, 11, 1, 0, 0, 0),
                    new DateTime(2026, 11, 1, 0, 15, 0),
                    15, "TEST", 210.00, 0.21807419, 45.79558)
            ],
            ReportedTotalKwh: 210.00,
            ReportedTotalCostEur: 45.79558,
            ReportedAveragePriceEurPerKwh: 0.21807);

        var calc = new BillCalculator();
        var bill = calc.CalculateMonth(month, dinamiskais, settings);

        Assert.Equal(45.80, bill.ElectricityCostEur, 2);
        Assert.Equal(8.32, bill.DistributionDeliveryEur, 2);
        Assert.Equal(5.44, bill.DistributionCapacityEur, 2);
        Assert.Equal(1.24, bill.MonthlyFeeEur, 2);
        Assert.Equal(2.60, bill.TradingFeeEur, 2);
        Assert.Equal(63.40, bill.SubtotalExclVatEur, 2);
        Assert.Equal(13.31, bill.VatAmountEur, 2);
        Assert.Equal(76.71, bill.TotalInclVatEur, 2);
    }

    [Fact]
    public void BillCalculator_DinamiskaisConsumptionTiers_SelectCorrectMonthlyAndTradingFees()
    {
        var settings = BillingSettings.CreateDefault();
        var dinamiskais = settings.Products.First(p => p.Id == "dinamiskais");
        var calc = new BillCalculator();

        // 0–49.99 kWh: €2.07/mo excl. VAT, €0 trading fee
        var low = calc.CalculateMonth(MakeSyntheticMonth("2026-05", 30.0, 3.0), dinamiskais, settings);
        Assert.Equal(2.07, low.MonthlyFeeEur, 2);
        Assert.Equal(0.00, low.TradingFeeEur, 2);

        // 50–149.99 kWh: €1.65/mo excl. VAT, €0.01238/kWh trading fee
        var medLow = calc.CalculateMonth(MakeSyntheticMonth("2026-05", 100.0, 10.0), dinamiskais, settings);
        Assert.Equal(1.65, medLow.MonthlyFeeEur, 2);
        Assert.Equal(1.24, medLow.TradingFeeEur, 2);

        // 150–399.99 kWh: €1.24/mo excl. VAT, €0.01238/kWh trading fee
        var med = calc.CalculateMonth(MakeSyntheticMonth("2026-05", 200.0, 20.0), dinamiskais, settings);
        Assert.Equal(1.24, med.MonthlyFeeEur, 2);
        Assert.Equal(2.48, med.TradingFeeEur, 2);

        // 400+ kWh: €0.83/mo excl. VAT, €0.01238/kWh trading fee
        var high = calc.CalculateMonth(MakeSyntheticMonth("2026-05", 500.0, 50.0), dinamiskais, settings);
        Assert.Equal(0.83, high.MonthlyFeeEur, 2);
        Assert.Equal(6.19, high.TradingFeeEur, 2);
    }

    [Fact]
    public void BillCalculator_AppliesEffectiveDatedProductRateChanges()
    {
        var settings = BillingSettings.CreateDefault();
        var fixedProduct = new ElectricityProduct
        {
            Id = "fixed-test",
            Name = "Fixed Test",
            PricingKind = ProductPricingKind.Fixed,
            RatePeriods =
            [
                new ProductRatePeriod { EffectiveFrom = "2025-01", FixedPriceEurPerKwh = 0.10, MonthlyFeeEur = 1.00 },
                new ProductRatePeriod { EffectiveFrom = "2026-07", FixedPriceEurPerKwh = 0.20, MonthlyFeeEur = 2.00 }
            ]
        };

        var june = MakeSyntheticMonth("2026-06", 100.0, 10.0);
        var july = MakeSyntheticMonth("2026-07", 100.0, 10.0);

        var calc = new BillCalculator();
        var juneBill = calc.CalculateMonth(june, fixedProduct, settings);
        var julyBill = calc.CalculateMonth(july, fixedProduct, settings);

        Assert.Equal(10.00, juneBill.ElectricityCostEur, 2);
        Assert.Equal(1.00, juneBill.MonthlyFeeEur, 2);

        Assert.Equal(20.00, julyBill.ElectricityCostEur, 2);
        Assert.Equal(2.00, julyBill.MonthlyFeeEur, 2);

        var combined = calc.CalculatePeriod([june, july], fixedProduct, settings);
        Assert.Equal(juneBill.TotalInclVatEur + julyBill.TotalInclVatEur, combined.TotalInclVatEur, 2);
    }

    [Fact]
    public void BillCalculator_CompareProducts_ReturnsDifferencesVsPrimary()
    {
        var settings = BillingSettings.CreateDefault();
        var month = MakeSyntheticMonth("2026-11", 200.0, 40.0); // spot 0.20/kWh -> fixed Izdevīgais should be cheaper

        var calc = new BillCalculator();
        var comparisons = calc.CompareProducts([month], settings);

        Assert.True(comparisons.Count >= 2);
        Assert.True(comparisons[0].IsPrimary);
        Assert.Equal(0.0, comparisons[0].DifferenceVsPrimaryEur, 2);

        var izdevigais = comparisons.First(c => c.Product.Id == "izdevigais");
        Assert.True(izdevigais.DifferenceVsPrimaryEur < 0);
    }

    [Fact]
    public void SettingsStore_RoundTripsDirectoryAndBillingSettings()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"elektrum_settings_{Guid.NewGuid():N}.json");
        try
        {
            var store = new SettingsStore(tempFile);
            var initial = store.Load();
            Assert.Null(initial.LastDirectoryPath);
            Assert.NotNull(initial.Billing);
            Assert.NotEmpty(initial.Billing!.Products);

            var customBilling = initial.Billing with { Amperage = 25, Phases = 3 };
            store.Save(new AppSettings { LastDirectoryPath = @"C:\Example\Data", Billing = customBilling });

            var reloaded = store.Load();
            Assert.Equal(@"C:\Example\Data", reloaded.LastDirectoryPath);
            Assert.Equal(25, reloaded.Billing!.Amperage);
            Assert.Equal(3, reloaded.Billing.Phases);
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

    private static MonthlyUsageFile MakeSyntheticMonth(string monthKey, double kwh, double spotCostEur)
    {
        var dt = DateTime.ParseExact(monthKey + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return new MonthlyUsageFile(
            FilePath: $"{monthKey}.xlsx",
            FileName: $"{monthKey}.xlsx",
            MonthKey: monthKey,
            DisplayLabel: ElektrumExcelParser.FormatMonthLabel(monthKey),
            ObjectEic: "TEST",
            IntervalMinutes: 15,
            Intervals: [new UsageInterval(dt, dt.AddMinutes(15), 15, "TEST", kwh, spotCostEur / kwh, spotCostEur)],
            ReportedTotalKwh: kwh,
            ReportedTotalCostEur: spotCostEur,
            ReportedAveragePriceEurPerKwh: spotCostEur / kwh);
    }
}
