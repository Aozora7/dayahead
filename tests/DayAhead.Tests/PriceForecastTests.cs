using DayAhead.Core.Market;
using DayAhead.Core.Models;
using DayAhead.Core.Persistence;
using DayAhead.Core.Providers.Elektrum;

namespace DayAhead.Tests;

public sealed class PriceForecastTests
{
    private static readonly TimeZoneInfo UtcTz = TimeZoneInfo.Utc;

    [Fact]
    public void BalticForecastClient_ParsesForecastJson_ConvertsCkwhToEur_HandlesNullActualsAndNegativePrices()
    {
        const string json = """
        {
          "zone": "LV",
          "timezone": "Europe/Riga",
          "unit": "c/kWh",
          "vat_included": false,
          "resolution": "1h",
          "generated_at": "2026-12-18T13:13:17Z",
          "model_metrics": {
            "holdout_30d_mae_ckwh": 4.4165
          },
          "daily_averages": [
            {
              "date": "2026-12-18",
              "timestamp_ms": 1797544800000,
              "avg_predicted_ckwh": 12.50,
              "min_predicted_ckwh": -1.20,
              "max_predicted_ckwh": 21.70
            }
          ],
          "hourly": [
            {
              "timestamp_ms": 1797555600000,
              "predicted_ckwh": 18.4857,
              "predicted_unscaled_ckwh": 14.8303,
              "actual_ckwh": null,
              "spike_risk": true,
              "volatile_likelihood": 0.25,
              "baltic_wind_mw": 94.96,
              "hydro_lv_mw": 445.47
            },
            {
              "timestamp_ms": 1797552000000,
              "predicted_ckwh": -1.20,
              "predicted_unscaled_ckwh": -1.20,
              "actual_ckwh": 8.12,
              "spike_risk": false,
              "volatile_likelihood": 0.05,
              "baltic_wind_mw": 1500.0,
              "hydro_lv_mw": 380.0
            },
            {
              "timestamp_ms": 1797552000000,
              "predicted_ckwh": -1.20,
              "predicted_unscaled_ckwh": -1.20,
              "actual_ckwh": 8.12,
              "spike_risk": false
            }
          ]
        }
        """;

        var snapshot = BalticForecastClient.ParseForecastJson(json, "LV", UtcTz);

        Assert.Equal("LV", snapshot.Zone);
        Assert.Equal(4.4165, snapshot.HoldoutMaeCkwh!.Value, 4);
        Assert.Single(snapshot.DailyAverages);
        Assert.Equal(0.125, snapshot.DailyAverages[0].AvgEurPerKwh, 5);
        Assert.Equal(-0.012, snapshot.DailyAverages[0].MinEurPerKwh, 5);

        // Deduplicated and sorted ascending by timestamp_ms
        Assert.Equal(2, snapshot.HourlyPoints.Count);
        Assert.Equal(-0.012, snapshot.HourlyPoints[0].PredictedEurPerKwh, 5);
        Assert.Equal(0.0812, snapshot.HourlyPoints[0].ActualEurPerKwh!.Value, 5);
        Assert.False(snapshot.HourlyPoints[0].SpikeRisk);

        Assert.Equal(0.184857, snapshot.HourlyPoints[1].PredictedEurPerKwh, 6);
        Assert.Equal(0.148303, snapshot.HourlyPoints[1].PredictedUnscaledEurPerKwh, 6);
        Assert.Null(snapshot.HourlyPoints[1].ActualEurPerKwh);
        Assert.True(snapshot.HourlyPoints[1].SpikeRisk);
        Assert.Equal(94.96, snapshot.HourlyPoints[1].BalticWindMw!.Value, 2);
        Assert.Equal(TimeSpan.FromHours(1), snapshot.HourlyPoints[1].LocalEnd - snapshot.HourlyPoints[1].LocalStart);
    }

    [Fact]
    public void ForecastCacheStore_PersistsMultipleZonesIndependently()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dayahead_fcache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var cachePath = Path.Combine(tempDir, "forecast-cache.json");

        try
        {
            var store = new ForecastCacheStore(cachePath, UtcTz);
            var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);

            var lvSnapshot = MakeSnapshot("LV", now, [10.0, 12.0]);
            var eeSnapshot = MakeSnapshot("EE", now, [7.0, 8.0]);

            store.Save("lv", lvSnapshot);
            store.Save("ee", eeSnapshot);

            var loadedLv = store.Load("LV");
            var loadedEe = store.Load("EE");
            var loadedLt = store.Load("LT");

            Assert.NotNull(loadedLv);
            Assert.NotNull(loadedEe);
            Assert.Null(loadedLt);

            Assert.True(loadedLv!.LoadedFromCache);
            Assert.Equal("LV", loadedLv.Zone);
            Assert.Equal(0.10, loadedLv.HourlyPoints[0].PredictedEurPerKwh, 5);

            Assert.Equal("EE", loadedEe!.Zone);
            Assert.Equal(0.07, loadedEe.HourlyPoints[0].PredictedEurPerKwh, 5);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task PriceForecastService_UsesFreshCache_RefreshesWhenExpiredOrForced_AndFallsBackToCacheOnError()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dayahead_fsvc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var cachePath = Path.Combine(tempDir, "forecast-cache.json");

        try
        {
            var currentNow = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
            var store = new ForecastCacheStore(cachePath, UtcTz);
            var fakeClient = new FakeForecastClient
            {
                SnapshotToReturn = MakeSnapshot("LV", currentNow, [11.0, 13.0])
            };
            var service = new PriceForecastService(
                fakeClient,
                store,
                utcNowProvider: () => currentNow,
                cacheTtl: TimeSpan.FromMinutes(60));

            // 1. Initial fetch -> hits client
            var first = await service.GetForecastAsync("lv");
            Assert.Equal(1, fakeClient.CallCount);
            Assert.False(first.LoadedFromCache);
            Assert.Equal(2, first.HourlyPoints.Count);

            // 2. Within TTL (30 min later) -> returns cached without network call
            currentNow = currentNow.AddMinutes(30);
            var second = await service.GetForecastAsync("lv");
            Assert.Equal(1, fakeClient.CallCount);
            Assert.True(second.LoadedFromCache);

            // 3. Expired TTL (45 min more = 75 min total) -> fetches fresh
            currentNow = currentNow.AddMinutes(45);
            fakeClient.SnapshotToReturn = MakeSnapshot("LV", currentNow, [15.0, 16.0]);
            var third = await service.GetForecastAsync("lv");
            Assert.Equal(2, fakeClient.CallCount);
            Assert.False(third.LoadedFromCache);
            Assert.Equal(0.15, third.HourlyPoints[0].PredictedEurPerKwh, 5);

            // 4. Force refresh fails -> falls back to cached snapshot with error message
            fakeClient.ShouldThrow = true;
            var fourth = await service.GetForecastAsync("lv", forceRefresh: true);
            Assert.Equal(3, fakeClient.CallCount);
            Assert.True(fourth.LoadedFromCache);
            Assert.NotNull(fourth.ErrorMessage);
            Assert.Equal(0.15, fourth.HourlyPoints[0].PredictedEurPerKwh, 5);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void SpotPriceCalculator_FindCheapestHourlyWindow_FindsOptimal3HourWindow()
    {
        var settings = BillingSettings.CreateDefault();
        var calc = new ElektrumBillCalculator();
        var fees = SpotPriceCalculator.ResolveFeeContext(settings, calc, "2026-12", referenceMonthlyKwh: 200);

        var start = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        double[] ckwh = [15.0, 14.0, 4.0, 3.0, 5.0, 12.0, 18.0];
        var pts = ckwh.Select((p, idx) =>
        {
            var utc = start.AddHours(idx);
            return new ForecastHourlyPoint(utc, utc.UtcDateTime, p, p, null, false, null, null, null);
        }).ToList();

        var cheapest = SpotPriceCalculator.FindCheapestHourlyWindow(pts, SpotPriceDisplayMode.Raw, fees, hours: 3);
        Assert.NotNull(cheapest);
        Assert.Equal(new DateTime(2026, 12, 18, 2, 0, 0), cheapest!.Start);
        Assert.Equal(new DateTime(2026, 12, 18, 5, 0, 0), cheapest.End);
        Assert.Equal(0.04, cheapest.AveragePriceEurPerKwh, 6);
    }

    [Fact]
    public void SettingsStore_PersistsForecastPreferences_AndHandlesLegacySettings()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dayahead_fprefs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "settings.json");

        try
        {
            var store = new SettingsStore(settingsPath);
            store.Save(new AppSettings
            {
                Billing = BillingSettings.CreateDefault(),
                ChartPreferences = new ChartPreferences
                {
                    ForecastZone = "ee",
                    ForecastHorizon = ForecastHorizonRange.Hours48,
                    ForecastDisplayMode = SpotPriceDisplayMode.InclVatAndFees
                }
            });

            var loaded = store.Load();
            Assert.NotNull(loaded.ChartPreferences);
            Assert.Equal("ee", loaded.ChartPreferences!.ForecastZone);
            Assert.Equal(ForecastHorizonRange.Hours48, loaded.ChartPreferences.ForecastHorizon);
            Assert.Equal(SpotPriceDisplayMode.InclVatAndFees, loaded.ChartPreferences.ForecastDisplayMode);

            // Legacy settings without forecast fields still deserialize cleanly with defaults
            File.WriteAllText(settingsPath, """{"chartPreferences":{"timeOfDayMode":"avg","trendMetric":"kwh"}}""");
            var legacy = store.Load();
            Assert.NotNull(legacy.ChartPreferences);
            Assert.Equal("lv", legacy.ChartPreferences!.ForecastZone);
            Assert.Equal(ForecastHorizonRange.SevenDays, legacy.ChartPreferences.ForecastHorizon);
            Assert.Equal(SpotPriceDisplayMode.Raw, legacy.ChartPreferences.ForecastDisplayMode);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static PriceForecastSnapshot MakeSnapshot(string zone, DateTimeOffset startUtc, double[] ckwhValues)
    {
        var hourly = ckwhValues.Select((val, i) =>
        {
            var utc = startUtc.AddHours(i);
            return new ForecastHourlyPoint(utc, utc.UtcDateTime, val, val, null, false, 0.1, 300, 200);
        }).ToList();

        return new PriceForecastSnapshot(
            Zone: zone,
            GeneratedAtUtc: startUtc,
            HourlyPoints: hourly,
            DailyAverages: [new ForecastDailyAverage(DateOnly.FromDateTime(startUtc.UtcDateTime), ckwhValues.Average(), ckwhValues.Min(), ckwhValues.Max())],
            HoldoutMaeCkwh: 4.2,
            LoadedFromCache: false,
            FetchedAtUtc: startUtc);
    }

    private sealed class FakeForecastClient : IBalticForecastClient
    {
        public int CallCount { get; private set; }
        public PriceForecastSnapshot? SnapshotToReturn { get; set; }
        public bool ShouldThrow { get; set; }

        public Task<PriceForecastSnapshot> FetchForecastAsync(string zone, CancellationToken cancellationToken = default)
        {
            CallCount++;
            if (ShouldThrow)
                throw new HttpRequestException("Simulated network error");

            return Task.FromResult(SnapshotToReturn!);
        }
    }
}
