using DayAhead.App.ViewModels;
using DayAhead.Core.Market;
using DayAhead.Core.Models;
using DayAhead.Core.Persistence;
using DayAhead.Core.Providers.Elektrum;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;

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

    [Fact]
    public void ForecastHourlyPoint_EffectivePrice_PrefersActualOverPredicted()
    {
        var utc = new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

        var actualPoint = new ForecastHourlyPoint(utc, utc.UtcDateTime, PredictedCkwh: 22.0, PredictedUnscaledCkwh: 18.0, ActualCkwh: 11.5, SpikeRisk: true, VolatileLikelihood: 0.4, BalticWindMw: 200, HydroLvMw: 300);
        Assert.True(actualPoint.HasActual);
        Assert.Equal(11.5, actualPoint.EffectiveCkwh, 5);
        Assert.Equal(0.115, actualPoint.EffectiveEurPerKwh, 6);

        var forecastPoint = new ForecastHourlyPoint(utc, utc.UtcDateTime, PredictedCkwh: 22.0, PredictedUnscaledCkwh: 18.0, ActualCkwh: null, SpikeRisk: true, VolatileLikelihood: 0.4, BalticWindMw: 200, HydroLvMw: 300);
        Assert.False(forecastPoint.HasActual);
        Assert.Equal(22.0, forecastPoint.EffectiveCkwh, 5);
        Assert.Equal(0.22, forecastPoint.EffectiveEurPerKwh, 6);
    }

    [Fact]
    public void SpotPriceCalculator_FindCheapestHourlyWindow_UsesActualWherePublished()
    {
        var settings = BillingSettings.CreateDefault();
        var calc = new ElektrumBillCalculator();
        var fees = SpotPriceCalculator.ResolveFeeContext(settings, calc, "2026-12", referenceMonthlyKwh: 200);

        var start = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero);
        // Predicted prices say hours 3-5 are cheapest (4, 4, 4),
        // but published actual prices make hours 0-2 cheapest (2, 2, 2) even though predicted was 20, 20, 20.
        var pts = new List<ForecastHourlyPoint>
        {
            new(start.AddHours(0), start.AddHours(0).UtcDateTime, 20.0, 20.0, ActualCkwh: 2.0, false, null, null, null),
            new(start.AddHours(1), start.AddHours(1).UtcDateTime, 20.0, 20.0, ActualCkwh: 2.0, false, null, null, null),
            new(start.AddHours(2), start.AddHours(2).UtcDateTime, 20.0, 20.0, ActualCkwh: 2.0, false, null, null, null),
            new(start.AddHours(3), start.AddHours(3).UtcDateTime, 4.0, 4.0, ActualCkwh: null, false, null, null, null),
            new(start.AddHours(4), start.AddHours(4).UtcDateTime, 4.0, 4.0, ActualCkwh: null, false, null, null, null),
            new(start.AddHours(5), start.AddHours(5).UtcDateTime, 4.0, 4.0, ActualCkwh: null, false, null, null, null),
        };

        var cheapest = SpotPriceCalculator.FindCheapestHourlyWindow(pts, SpotPriceDisplayMode.Raw, fees, hours: 3);
        Assert.NotNull(cheapest);
        Assert.Equal(new DateTime(2026, 12, 19, 0, 0, 0), cheapest!.Start);
        Assert.Equal(new DateTime(2026, 12, 19, 3, 0, 0), cheapest.End);
        Assert.Equal(0.02, cheapest.AveragePriceEurPerKwh, 6);
    }

    [Fact]
    public void ForecastSeriesPartitioner_SplitsContiguousAndNonContiguousSeriesAccurately()
    {
        // Actual prefix + Forecast suffix
        double[] values = [10, 20, 30, 40];
        bool[] isActual = [true, true, false, false];
        var (actual, forecast) = ForecastSeriesPartitioner.SplitByActual(values, isActual);
        Assert.Equal(3, actual.Count);
        Assert.Equal((0.0, 10.0), (actual[0].X, actual[0].Y));
        Assert.Equal((1.0, 20.0), (actual[1].X, actual[1].Y));
        Assert.Equal((1.5, 25.0), (actual[2].X, actual[2].Y));
        Assert.Equal(3, forecast.Count);
        Assert.Equal((1.5, 25.0), (forecast[0].X, forecast[0].Y));
        Assert.Equal((2.0, 30.0), (forecast[1].X, forecast[1].Y));
        Assert.Equal((3.0, 40.0), (forecast[2].X, forecast[2].Y));
        Assert.Equal([(1.5, 3.0)], ForecastSeriesPartitioner.FindForecastSpans(isActual));
        Assert.Equal([1.5], ForecastSeriesPartitioner.FindTransitionBoundaries(isActual));

        // All actual
        bool[] allActual = [true, true, true];
        var (actAll, fcAll) = ForecastSeriesPartitioner.SplitByActual([1, 2, 3], allActual);
        Assert.Equal(3, actAll.Count);
        Assert.Empty(fcAll);
        Assert.Empty(ForecastSeriesPartitioner.FindForecastSpans(allActual));
        Assert.Empty(ForecastSeriesPartitioner.FindTransitionBoundaries(allActual));

        // All forecast
        bool[] allForecast = [false, false, false];
        var (actNone, fcNone) = ForecastSeriesPartitioner.SplitByActual([1, 2, 3], allForecast);
        Assert.Empty(actNone);
        Assert.Equal(3, fcNone.Count);
        Assert.Equal([(0.0, 2.0)], ForecastSeriesPartitioner.FindForecastSpans(allForecast));
        Assert.Empty(ForecastSeriesPartitioner.FindTransitionBoundaries(allForecast));

        // Single actual point + forecast (produces 2 points in actual for proper area rendering)
        bool[] singleActual = [true, false, false];
        var (actOne, fcTwo) = ForecastSeriesPartitioner.SplitByActual([10, 20, 30], singleActual);
        Assert.Equal(2, actOne.Count);
        Assert.Equal((0.0, 10.0), (actOne[0].X, actOne[0].Y));
        Assert.Equal((0.5, 15.0), (actOne[1].X, actOne[1].Y));
        Assert.Equal(3, fcTwo.Count);
        Assert.Equal((0.5, 15.0), (fcTwo[0].X, fcTwo[0].Y));

        // Non-contiguous actuals with a middle forecast gap -> null break inserted in actual series
        bool[] gapped = [true, false, true];
        var (actGap, fcGap) = ForecastSeriesPartitioner.SplitByActual([10, 20, 30], gapped);
        Assert.Equal(5, actGap.Count);
        Assert.Equal((0.0, 10.0), (actGap[0].X, actGap[0].Y));
        Assert.Equal((0.5, 15.0), (actGap[1].X, actGap[1].Y));
        Assert.Equal(0.5, actGap[2].X);
        Assert.Null(actGap[2].Y);
        Assert.Equal((1.5, 25.0), (actGap[3].X, actGap[3].Y));
        Assert.Equal((2.0, 30.0), (actGap[4].X, actGap[4].Y));

        Assert.Equal(3, fcGap.Count);
        Assert.Equal((0.5, 15.0), (fcGap[0].X, fcGap[0].Y));
        Assert.Equal((1.0, 20.0), (fcGap[1].X, fcGap[1].Y));
        Assert.Equal((1.5, 25.0), (fcGap[2].X, fcGap[2].Y));
        Assert.Equal([(0.5, 1.5)], ForecastSeriesPartitioner.FindForecastSpans(gapped));
        Assert.Equal([0.5, 1.5], ForecastSeriesPartitioner.FindTransitionBoundaries(gapped));
    }

    [Fact]
    public async Task PriceForecastViewModel_HidesInSamplePredictions_AndSeparatesActualAndForecastSeries()
    {
        var day1 = new DateTime(2026, 12, 19, 22, 0, 0, DateTimeKind.Utc);
        // 4 hourly points spanning midnight (index 2 is 00:00), actual for first 2, forecast for last 2.
        var hourly = new List<ForecastHourlyPoint>
        {
            new(day1.AddHours(0), new DateTime(2026, 12, 19, 22, 0, 0), PredictedCkwh: 50.0, PredictedUnscaledCkwh: 40.0, ActualCkwh: 10.0, SpikeRisk: true, VolatileLikelihood: 0.9, BalticWindMw: 100, HydroLvMw: 200),
            new(day1.AddHours(1), new DateTime(2026, 12, 19, 23, 0, 0), PredictedCkwh: 60.0, PredictedUnscaledCkwh: 45.0, ActualCkwh: 12.0, SpikeRisk: true, VolatileLikelihood: 0.8, BalticWindMw: 120, HydroLvMw: 210),
            new(day1.AddHours(2), new DateTime(2026, 12, 20, 0, 0, 0), PredictedCkwh: 20.0, PredictedUnscaledCkwh: 16.0, ActualCkwh: null, SpikeRisk: true, VolatileLikelihood: 0.5, BalticWindMw: 150, HydroLvMw: 220),
            new(day1.AddHours(3), new DateTime(2026, 12, 20, 1, 0, 0), PredictedCkwh: 18.0, PredictedUnscaledCkwh: 18.0, ActualCkwh: null, SpikeRisk: false, VolatileLikelihood: 0.2, BalticWindMw: 180, HydroLvMw: 230),
        };

        var snapshot = new PriceForecastSnapshot(
            Zone: "LV",
            GeneratedAtUtc: day1,
            HourlyPoints: hourly,
            DailyAverages: [],
            HoldoutMaeCkwh: 3.5,
            LoadedFromCache: false,
            FetchedAtUtc: day1);

        var vm = new PriceForecastViewModel(new StubForecastService(snapshot), new ElektrumBillCalculator());
        vm.ApplyPreferences("lv", ForecastHorizonRange.All, SpotPriceDisplayMode.InclVat);
        await vm.EnsureLoadedAsync();

        // Separate VAT + energy series for Actual and Forecast
        var series = vm.PriceSeries!.Cast<LineSeries<ObservablePoint>>().ToList();
        Assert.Equal(4, series.Count);
        var actualEnergy = series.Single(s => s.Name == "Actual Spot");
        var forecastEnergy = series.Single(s => s.Name == "Forecast");
        Assert.Contains(series, s => s.Name!.StartsWith("VAT (", StringComparison.Ordinal));
        Assert.Contains(series, s => s.Name!.StartsWith("VAT Forecast (", StringComparison.Ordinal));

        var actualEnergyPts = actualEnergy.Values!.Cast<ObservablePoint>().ToList();
        Assert.Equal(3, actualEnergyPts.Count);
        Assert.Equal(0.10, actualEnergyPts[0].Y!.Value, 5);
        Assert.Equal(0.12, actualEnergyPts[1].Y!.Value, 5);
        Assert.Equal((1.5, 0.16), (actualEnergyPts[2].X!.Value, actualEnergyPts[2].Y!.Value));

        var forecastEnergyPts = forecastEnergy.Values!.Cast<ObservablePoint>().ToList();
        Assert.Equal(3, forecastEnergyPts.Count);
        Assert.Equal((1.5, 0.16), (forecastEnergyPts[0].X!.Value, forecastEnergyPts[0].Y!.Value));
        Assert.Equal(0.20, forecastEnergyPts[1].Y!.Value, 5);
        Assert.Equal(0.18, forecastEnergyPts[2].Y!.Value, 5);

        // Background tint + transition divider at x = 1.5, no duplicate midnight separator at x = 1.5
        var sections = vm.PriceSections!.ToList();
        Assert.Contains(sections, s => s.ZIndex == -2 && s.Xi == 1.5 && s.Xj == 3.0);
        Assert.Equal(1, sections.Count(s => s.Xi == 1.5 && s.Xj == 1.5));

        // Tooltip hides in-sample predictions and unscaled base on actual hours
        var actualTip = vm.PriceTooltipProvider!(0);
        Assert.NotNull(actualTip);
        Assert.EndsWith(" · Actual", actualTip!.Header);
        Assert.Contains(actualTip.Rows, r => r.Label == "Actual spot");
        Assert.DoesNotContain(actualTip.Rows, r => r.Label == "Forecast");
        Assert.DoesNotContain(actualTip.Rows, r => r.Label == "Unscaled base");

        var forecastTip = vm.PriceTooltipProvider!(2);
        Assert.NotNull(forecastTip);
        Assert.EndsWith(" · Forecast · Spike risk", forecastTip!.Header);
        Assert.Contains(forecastTip.Rows, r => r.Label == "Forecast");
        Assert.Contains(forecastTip.Rows, r => r.Label == "Unscaled base");
        Assert.DoesNotContain(forecastTip.Rows, r => r.Label == "Actual spot");

        // Daily rows use actual prices & suppress volatility/spike risk on fully actual days
        Assert.Equal(2, vm.DailyRows.Count);
        Assert.Equal("Actual", vm.DailyRows[0].SourceText);
        Assert.Equal("—", vm.DailyRows[0].VolatilityText);
        Assert.Equal("—", vm.DailyRows[0].SpikeRiskText);
        Assert.Equal("Forecast", vm.DailyRows[1].SourceText);
        Assert.Equal("50%", vm.DailyRows[1].VolatilityText);
        Assert.Equal("1 h", vm.DailyRows[1].SpikeRiskText);

        // Hourly rows show effective prices, source labels, and suppress spike risk on actual hours
        Assert.Equal(4, vm.HourlyRows.Count);
        Assert.Equal("Actual", vm.HourlyRows[0].SourceText);
        Assert.Equal("€0.1000/kWh", vm.HourlyRows[0].RawPriceText);
        Assert.False(vm.HourlyRows[0].IsSpikeRisk);
        Assert.DoesNotContain("Spike risk", vm.HourlyRows[0].DriversText);

        Assert.Equal("Forecast", vm.HourlyRows[2].SourceText);
        Assert.Equal("€0.2000/kWh", vm.HourlyRows[2].RawPriceText);
        Assert.True(vm.HourlyRows[2].IsSpikeRisk);
        Assert.Contains("Spike risk", vm.HourlyRows[2].DriversText);
    }

    private sealed class StubForecastService(PriceForecastSnapshot snapshot) : IPriceForecastService
    {
        public Task<PriceForecastSnapshot> GetForecastAsync(
            string zone,
            bool forceRefresh = false,
            CancellationToken cancellationToken = default)
            => Task.FromResult(snapshot);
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
