using System.Globalization;
using System.Text.Json;
using Elektrum.Core.Models;

namespace Elektrum.Core.Persistence;

public sealed record CachedSpotPriceDays(
    IReadOnlyList<SpotPricePoint> TodayPrices,
    IReadOnlyList<SpotPricePoint> TomorrowPrices,
    DateTimeOffset? FetchedAtUtc);

/// <summary>
/// Persists 15-minute spot prices for today and tomorrow only, automatically discarding any older dates.
/// </summary>
public sealed class SpotPriceCacheStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _cacheFilePath;
    private readonly TimeZoneInfo _timeZone;

    public SpotPriceCacheStore(string? cacheFilePath = null, TimeZoneInfo? timeZone = null)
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
                "Elektrum");
            _cacheFilePath = Path.Combine(appData, "spot-prices-cache.json");
        }
    }

    public CachedSpotPriceDays Load(DateOnly today, DateOnly tomorrow)
    {
        try
        {
            if (!File.Exists(_cacheFilePath))
                return new CachedSpotPriceDays([], [], null);

            var json = File.ReadAllText(_cacheFilePath);
            var doc = JsonSerializer.Deserialize<SpotPriceCacheDocument>(json, JsonOptions);
            if (doc?.Days is null || doc.Days.Count == 0)
                return new CachedSpotPriceDays([], [], doc?.FetchedAtUtc);

            string todayKey = FormatDateKey(today);
            string tomorrowKey = FormatDateKey(tomorrow);

            var todayPrices = doc.Days.TryGetValue(todayKey, out var rawToday)
                ? ToPoints(rawToday)
                : [];
            var tomorrowPrices = doc.Days.TryGetValue(tomorrowKey, out var rawTomorrow)
                ? ToPoints(rawTomorrow)
                : [];

            // Discard any stale/older dates from disk immediately
            bool hasStaleKeys = doc.Days.Keys.Any(k =>
                !string.Equals(k, todayKey, StringComparison.Ordinal) &&
                !string.Equals(k, tomorrowKey, StringComparison.Ordinal));

            if (hasStaleKeys)
            {
                Save(today, tomorrow, todayPrices, tomorrowPrices, doc.FetchedAtUtc ?? DateTimeOffset.UtcNow);
            }

            return new CachedSpotPriceDays(todayPrices, tomorrowPrices, doc.FetchedAtUtc);
        }
        catch
        {
            return new CachedSpotPriceDays([], [], null);
        }
    }

    public void Save(
        DateOnly today,
        DateOnly tomorrow,
        IReadOnlyList<SpotPricePoint> todayPrices,
        IReadOnlyList<SpotPricePoint> tomorrowPrices,
        DateTimeOffset fetchedAtUtc)
    {
        try
        {
            var days = new Dictionary<string, List<CachedPriceEntry>>(StringComparer.Ordinal);
            if (todayPrices.Count > 0)
            {
                days[FormatDateKey(today)] = ToEntries(todayPrices);
            }
            if (tomorrowPrices.Count > 0)
            {
                days[FormatDateKey(tomorrow)] = ToEntries(tomorrowPrices);
            }

            var dir = Path.GetDirectoryName(_cacheFilePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var doc = new SpotPriceCacheDocument
            {
                FetchedAtUtc = fetchedAtUtc,
                Days = days
            };

            var json = JsonSerializer.Serialize(doc, JsonOptions);
            File.WriteAllText(_cacheFilePath, json);
        }
        catch
        {
            // Cache write failures should not crash the UI
        }
    }

    private List<SpotPricePoint> ToPoints(List<CachedPriceEntry> entries)
    {
        return entries
            .OrderBy(e => e.Timestamp)
            .GroupBy(e => e.Timestamp)
            .Select(g =>
            {
                var entry = g.First();
                var utc = DateTimeOffset.FromUnixTimeSeconds(entry.Timestamp);
                var local = LatviaTime.ToRigaLocal(utc, _timeZone);
                return new SpotPricePoint(utc, local, entry.Price);
            })
            .ToList();
    }

    private static List<CachedPriceEntry> ToEntries(IReadOnlyList<SpotPricePoint> points)
    {
        return points
            .OrderBy(p => p.StartUtc)
            .Select(p => new CachedPriceEntry
            {
                Timestamp = p.StartUtc.ToUnixTimeSeconds(),
                Price = p.PriceEurPerMwh
            })
            .ToList();
    }

    private static string FormatDateKey(DateOnly date)
        => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed class SpotPriceCacheDocument
    {
        public DateTimeOffset? FetchedAtUtc { get; set; }
        public Dictionary<string, List<CachedPriceEntry>> Days { get; set; } = new(StringComparer.Ordinal);
    }

    private sealed class CachedPriceEntry
    {
        public long Timestamp { get; set; }
        public double Price { get; set; }
    }
}
