using System.Globalization;
using System.Text.Json;
using DayAhead.Core.Market;
using DayAhead.Core.Models;

namespace DayAhead.Core.Persistence;

/// <summary>
/// Caches Baltic spot price forecasts per zone (LV, EE, LT) under %LocalApplicationData%\DayAhead\forecast-cache.json.
/// </summary>
public sealed class ForecastCacheStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _cacheFilePath;
    private readonly TimeZoneInfo _timeZone;

    public ForecastCacheStore(string? cacheFilePath = null, TimeZoneInfo? timeZone = null)
    {
        _timeZone = timeZone ?? LatviaTime.RigaTimeZone;

        if (!string.IsNullOrWhiteSpace(cacheFilePath))
        {
            _cacheFilePath = cacheFilePath;
        }
        else
        {
            var appData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DayAhead");
            _cacheFilePath = Path.Combine(appData, "forecast-cache.json");
        }
    }

    public PriceForecastSnapshot? Load(string zone)
    {
        try
        {
            if (!File.Exists(_cacheFilePath))
                return null;

            var key = BalticForecastClient.NormalizeZone(zone);
            var doc = ReadDocument();
            if (doc.Zones is null || !doc.Zones.TryGetValue(key, out var entry))
                return null;

            return ToSnapshot(entry);
        }
        catch
        {
            return null;
        }
    }

    public void Save(string zone, PriceForecastSnapshot snapshot)
    {
        try
        {
            var key = BalticForecastClient.NormalizeZone(zone);
            var doc = ReadDocument();
            doc.Zones ??= new Dictionary<string, CachedZoneForecast>(StringComparer.OrdinalIgnoreCase);
            doc.Zones[key] = ToCachedEntry(snapshot);

            var dir = Path.GetDirectoryName(_cacheFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(doc, JsonOptions);
            File.WriteAllText(_cacheFilePath, json);
        }
        catch
        {
            // Cache write failures should not crash the UI
        }
    }

    private ForecastCacheDocument ReadDocument()
    {
        if (!File.Exists(_cacheFilePath))
            return new ForecastCacheDocument();

        try
        {
            var json = File.ReadAllText(_cacheFilePath);
            return JsonSerializer.Deserialize<ForecastCacheDocument>(json, JsonOptions) ?? new ForecastCacheDocument();
        }
        catch
        {
            return new ForecastCacheDocument();
        }
    }

    private PriceForecastSnapshot ToSnapshot(CachedZoneForecast entry)
    {
        var hourly = entry.Hourly
            .OrderBy(h => h.TimestampMs)
            .GroupBy(h => h.TimestampMs)
            .Select(g =>
            {
                var h = g.First();
                var utc = DateTimeOffset.FromUnixTimeMilliseconds(h.TimestampMs);
                var local = LatviaTime.ToRigaLocal(utc, _timeZone);
                return new ForecastHourlyPoint(
                    StartUtc: utc,
                    LocalStart: local,
                    PredictedCkwh: h.PredictedCkwh,
                    PredictedUnscaledCkwh: h.PredictedUnscaledCkwh,
                    ActualCkwh: h.ActualCkwh,
                    SpikeRisk: h.SpikeRisk,
                    VolatileLikelihood: h.VolatileLikelihood,
                    BalticWindMw: h.BalticWindMw,
                    HydroLvMw: h.HydroLvMw);
            })
            .ToList();

        var daily = entry.Daily
            .Select(d => DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                ? new ForecastDailyAverage(date, d.AvgCkwh, d.MinCkwh, d.MaxCkwh)
                : null)
            .Where(d => d is not null)
            .Cast<ForecastDailyAverage>()
            .OrderBy(d => d.Date)
            .ToList();

        return new PriceForecastSnapshot(
            Zone: entry.Zone,
            GeneratedAtUtc: entry.GeneratedAtUtc,
            HourlyPoints: hourly,
            DailyAverages: daily,
            HoldoutMaeCkwh: entry.HoldoutMaeCkwh,
            LoadedFromCache: true,
            FetchedAtUtc: entry.FetchedAtUtc);
    }

    private static CachedZoneForecast ToCachedEntry(PriceForecastSnapshot snapshot)
    {
        return new CachedZoneForecast
        {
            Zone = snapshot.Zone,
            GeneratedAtUtc = snapshot.GeneratedAtUtc,
            FetchedAtUtc = snapshot.FetchedAtUtc,
            HoldoutMaeCkwh = snapshot.HoldoutMaeCkwh,
            Daily = snapshot.DailyAverages.Select(d => new CachedDailyEntry
            {
                Date = d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                AvgCkwh = d.AvgPredictedCkwh,
                MinCkwh = d.MinPredictedCkwh,
                MaxCkwh = d.MaxPredictedCkwh
            }).ToList(),
            Hourly = snapshot.HourlyPoints.Select(h => new CachedHourlyEntry
            {
                TimestampMs = h.StartUtc.ToUnixTimeMilliseconds(),
                PredictedCkwh = h.PredictedCkwh,
                PredictedUnscaledCkwh = h.PredictedUnscaledCkwh,
                ActualCkwh = h.ActualCkwh,
                SpikeRisk = h.SpikeRisk,
                VolatileLikelihood = h.VolatileLikelihood,
                BalticWindMw = h.BalticWindMw,
                HydroLvMw = h.HydroLvMw
            }).ToList()
        };
    }

    private sealed class ForecastCacheDocument
    {
        public Dictionary<string, CachedZoneForecast>? Zones { get; set; }
    }

    private sealed class CachedZoneForecast
    {
        public string Zone { get; set; } = "LV";
        public DateTimeOffset? GeneratedAtUtc { get; set; }
        public DateTimeOffset? FetchedAtUtc { get; set; }
        public double? HoldoutMaeCkwh { get; set; }
        public List<CachedDailyEntry> Daily { get; set; } = [];
        public List<CachedHourlyEntry> Hourly { get; set; } = [];
    }

    private sealed class CachedDailyEntry
    {
        public string Date { get; set; } = string.Empty;
        public double AvgCkwh { get; set; }
        public double MinCkwh { get; set; }
        public double MaxCkwh { get; set; }
    }

    private sealed class CachedHourlyEntry
    {
        public long TimestampMs { get; set; }
        public double PredictedCkwh { get; set; }
        public double PredictedUnscaledCkwh { get; set; }
        public double? ActualCkwh { get; set; }
        public bool SpikeRisk { get; set; }
        public double? VolatileLikelihood { get; set; }
        public double? BalticWindMw { get; set; }
        public double? HydroLvMw { get; set; }
    }
}
