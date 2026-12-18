using DayAhead.Core.Domain;
using DayAhead.Core.Market;
using DayAhead.Core.Models;
using DayAhead.Core.Persistence;
using DayAhead.Core.Providers.Elektrum;

namespace DayAhead.Tests;

public sealed class SpotPriceTests
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;

    [Fact]
    public void EleringClient_Parses15MinIntervals_NegativePrices_AndDeduplicates()
    {
        const string json = """
        {
          "success": true,
          "data": {
            "lv": [
              { "timestamp": 1765929600, "price": 125.50 },
              { "timestamp": 1765930500, "price": -12.40 },
              { "timestamp": 1765930500, "price": -12.40 },
              { "timestamp": 1765931400, "price": 0.00 }
            ]
          }
        }
        """;

        var points = EleringSpotPriceClient.ParseResponseJson(json, UtcTz);

        Assert.Equal(3, points.Count);
        Assert.Equal(0.1255, points[0].RawEurPerKwh, 6);
        Assert.Equal(-0.0124, points[1].RawEurPerKwh, 6);
        Assert.Equal(0.0, points[2].RawEurPerKwh, 6);
        Assert.Equal(TimeSpan.FromMinutes(15), points[1].StartUtc - points[0].StartUtc);
        Assert.Equal(points[0].LocalStart.AddMinutes(15), points[0].LocalEnd);
    }

    [Fact]
    public void SpotPriceCacheStore_KeepsTodayAndTomorrow_AndDiscardsOlderDates()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "elektrum_spot_cache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var cachePath = Path.Combine(tempDir, "spot-prices-cache.json");

        try
        {
            var store = new SpotPriceCacheStore(cachePath, UtcTz);

            var yesterday = new DateOnly(2026, 12, 16);
            var today = new DateOnly(2026, 12, 17);
            var tomorrow = new DateOnly(2026, 12, 18);

            // Save yesterday + today first
            var fetchedAt = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            var yesterdayPts = GenerateDayPoints(yesterday, 96, baseEurPerMwh: 50);
            var todayPts = GenerateDayPoints(today, 96, baseEurPerMwh: 80);
            store.Save(yesterday, today, yesterdayPts, todayPts, fetchedAt);

            // Now advance one day: load (today, tomorrow) -> yesterday must be pruned from memory & disk
            var loaded = store.Load(today, tomorrow);

            Assert.Equal(96, loaded.TodayPrices.Count);
            Assert.Empty(loaded.TomorrowPrices);

            var rawJson = File.ReadAllText(cachePath);
            Assert.DoesNotContain("\"2026-12-16\":", rawJson);
            Assert.Contains("\"2026-12-17\":", rawJson);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task SpotPriceService_UsesCacheWhenComplete_FetchesMissingTomorrow_AndFallsBackOnError()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "elektrum_spot_svc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var cachePath = Path.Combine(tempDir, "spot-prices-cache.json");

        try
        {
            var today = new DateOnly(2026, 12, 17);
            var tomorrow = new DateOnly(2026, 12, 18);
            var fixedNow = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

            var store = new SpotPriceCacheStore(cachePath, UtcTz);
            var todayPts = GenerateDayPoints(today, 96, baseEurPerMwh: 90);
            var tomorrowPts = GenerateDayPoints(tomorrow, 96, baseEurPerMwh: 110);

            // 1. Initial fetch: today full (96) + 4-interval CET->EET midnight spillover for tomorrow (00:00–00:45)
            var tomorrowSpillover = GenerateDayPoints(tomorrow, 4, baseEurPerMwh: 95);
            var fakeClient = new FakeSpotPriceClient { PointsToReturn = [.. todayPts, .. tomorrowSpillover] };
            var service = new SpotPriceService(fakeClient, store, UtcTz, () => fixedNow);

            var first = await service.GetTodayAndTomorrowAsync();
            Assert.Equal(1, fakeClient.CallCount);
            Assert.False(first.LoadedFromCache);
            Assert.Equal(96, first.TodayPrices.Count);
            Assert.False(first.HasTomorrow);
            Assert.Empty(first.TomorrowPrices);

            // 2. Tomorrow becomes available: service should fetch only tomorrow range and merge with cached today
            fakeClient.PointsToReturn = tomorrowPts;
            var second = await service.GetTodayAndTomorrowAsync();
            Assert.Equal(2, fakeClient.CallCount);
            Assert.Equal(96, second.TodayPrices.Count);
            Assert.Equal(96, second.TomorrowPrices.Count);
            Assert.Equal(new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero), fakeClient.LastStartUtc);

            // 3. Both today & tomorrow now cached: zero network calls
            var third = await service.GetTodayAndTomorrowAsync();
            Assert.Equal(2, fakeClient.CallCount);
            Assert.True(third.LoadedFromCache);
            Assert.Equal(96, third.TodayPrices.Count);
            Assert.Equal(96, third.TomorrowPrices.Count);

            // 4. Force refresh fails -> falls back to cached data with error message
            fakeClient.ShouldThrow = true;
            var fourth = await service.GetTodayAndTomorrowAsync(forceRefresh: true);
            Assert.Equal(3, fakeClient.CallCount);
            Assert.NotNull(fourth.ErrorMessage);
            Assert.Equal(96, fourth.TodayPrices.Count);
            Assert.Equal(96, fourth.TomorrowPrices.Count);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SpotPriceCalculator_ComputesRawVatAndFees_AndFindsCheapestHour()
    {
        var settings = BillingSettings.CreateDefault();
        var calc = new ElektrumBillCalculator();
        var fees = SpotPriceCalculator.ResolveFeeContext(settings, calc, "2026-12", referenceMonthlyKwh: 200);

        Assert.Equal(21.0, fees.VatRatePercent, 4);
        Assert.Equal(0.03962, fees.DistributionDeliveryEurPerKwh, 5);
        Assert.Equal(0.01238, fees.TradingFeeEurPerKwh, 5);

        // Positive spot price
        double raw = 0.10;
        Assert.Equal(0.10, SpotPriceCalculator.ComputePrice(raw, SpotPriceDisplayMode.Raw, fees), 6);
        Assert.Equal(0.121, SpotPriceCalculator.ComputePrice(raw, SpotPriceDisplayMode.InclVat, fees), 6);
        Assert.Equal((0.10 + 0.03962 + 0.01238) * 1.21, SpotPriceCalculator.ComputePrice(raw, SpotPriceDisplayMode.InclVatAndFees, fees), 6);

        // Negative spot price is not clamped
        double negRaw = -0.02;
        Assert.Equal(-0.02, SpotPriceCalculator.ComputePrice(negRaw, SpotPriceDisplayMode.Raw, fees), 6);
        Assert.Equal(-0.0242, SpotPriceCalculator.ComputePrice(negRaw, SpotPriceDisplayMode.InclVat, fees), 6);
        Assert.Equal((-0.02 + 0.03962 + 0.01238) * 1.21, SpotPriceCalculator.ComputePrice(negRaw, SpotPriceDisplayMode.InclVatAndFees, fees), 6);

        // Cheapest 1-hour (4 x 15-min) window
        var pts = new List<SpotPricePoint>();
        var start = new DateTimeOffset(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
        double[] pricesMwh = [100, 100, 20, 10, 10, 20, 100, 100];
        for (int i = 0; i < pricesMwh.Length; i++)
        {
            var utc = start.AddMinutes(i * 15);
            pts.Add(new SpotPricePoint(utc, utc.UtcDateTime, pricesMwh[i]));
        }

        var cheapest = SpotPriceCalculator.FindCheapestWindow(pts, SpotPriceDisplayMode.Raw, fees, slotCount: 4);
        Assert.NotNull(cheapest);
        Assert.Equal(new DateTime(2026, 12, 17, 0, 30, 0), cheapest!.Start);
        Assert.Equal(new DateTime(2026, 12, 17, 1, 30, 0), cheapest.End);
        Assert.Equal(0.015, cheapest.AveragePriceEurPerKwh, 6);
    }

    [Fact]
    public void SettingsStore_PersistsChartPreferences_AndHandlesLegacySettings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "elektrum_prefs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            var store = new SettingsStore(settingsPath);
            store.Save(new AppSettings
            {
                LastDirectoryPath = @"C:\example",
                Billing = BillingSettings.CreateDefault(),
                ChartPreferences = new ChartPreferences
                {
                    TimeOfDayMode = "total",
                    TrendMetric = "price",
                    SpotPriceDayRange = SpotPriceDayRange.Today,
                    SpotPriceDisplayMode = SpotPriceDisplayMode.InclVatAndFees
                }
            });

            var loaded = store.Load();
            Assert.NotNull(loaded.ChartPreferences);
            Assert.Equal("total", loaded.ChartPreferences!.TimeOfDayMode);
            Assert.Equal("price", loaded.ChartPreferences.TrendMetric);
            Assert.Equal(SpotPriceDayRange.Today, loaded.ChartPreferences.SpotPriceDayRange);
            Assert.Equal(SpotPriceDisplayMode.InclVatAndFees, loaded.ChartPreferences.SpotPriceDisplayMode);

            // Legacy settings file without chartPreferences still loads cleanly
            File.WriteAllText(settingsPath, """{"lastDirectoryPath":"C:\\legacy"}""");
            var legacy = store.Load();
            Assert.Equal(@"C:\legacy", legacy.LastDirectoryPath);
            Assert.Null(legacy.ChartPreferences);
            Assert.NotNull(legacy.Billing);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static List<SpotPricePoint> GenerateDayPoints(DateOnly date, int count, double baseEurPerMwh)
    {
        var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var list = new List<SpotPricePoint>(count);
        for (int i = 0; i < count; i++)
        {
            var utc = start.AddMinutes(i * 15);
            list.Add(new SpotPricePoint(utc, utc.UtcDateTime, baseEurPerMwh + (i % 10)));
        }
        return list;
    }

    private sealed class FakeSpotPriceClient : ISpotPriceClient
    {
        public int CallCount { get; private set; }
        public DateTimeOffset LastStartUtc { get; private set; }
        public IReadOnlyList<SpotPricePoint> PointsToReturn { get; set; } = [];
        public bool ShouldThrow { get; set; }

        public Task<IReadOnlyList<SpotPricePoint>> FetchLatviaPricesAsync(
            DateTimeOffset startUtc,
            DateTimeOffset endUtc,
            CancellationToken cancellationToken = default)
        {
            CallCount++;
            LastStartUtc = startUtc;
            if (ShouldThrow)
                throw new HttpRequestException("Simulated network error");

            return Task.FromResult(PointsToReturn);
        }
    }
}
