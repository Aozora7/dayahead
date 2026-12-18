using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DayAhead.Core.Models;

namespace DayAhead.Core.Market;

public interface IBalticForecastClient
{
    Task<PriceForecastSnapshot> FetchForecastAsync(string zone, CancellationToken cancellationToken = default);
}

/// <summary>
/// Fetches 7-day hourly Baltic spot price predictions (LV, EE, LT) from the public
/// Aozora7/nordpool-predict-baltics predictions branch.
/// </summary>
public sealed class BalticForecastClient : IBalticForecastClient
{
    private const string BaseUrl = "https://raw.githubusercontent.com/Aozora7/nordpool-predict-baltics/predictions";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly TimeZoneInfo _timeZone;

    public BalticForecastClient(HttpClient? httpClient = null, TimeZoneInfo? timeZone = null)
    {
        _httpClient = httpClient ?? CreateDefaultHttpClient();
        _timeZone = timeZone ?? LatviaTime.RigaTimeZone;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DayAhead/1.0");
        return client;
    }

    public static string NormalizeZone(string? zone)
    {
        if (string.IsNullOrWhiteSpace(zone))
            return "lv";

        return zone.Trim().ToLowerInvariant() switch
        {
            "ee" => "ee",
            "lt" => "lt",
            _ => "lv"
        };
    }

    public async Task<PriceForecastSnapshot> FetchForecastAsync(string zone, CancellationToken cancellationToken = default)
    {
        string normalizedZone = NormalizeZone(zone);
        string url = $"{BaseUrl}/{normalizedZone}/forecast.json";

        using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await ParseForecastStreamAsync(
            stream,
            fallbackZone: normalizedZone.ToUpperInvariant(),
            timeZone: _timeZone,
            fetchedAtUtc: DateTimeOffset.UtcNow,
            loadedFromCache: false,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public static async Task<PriceForecastSnapshot> ParseForecastStreamAsync(
        Stream jsonStream,
        string fallbackZone = "LV",
        TimeZoneInfo? timeZone = null,
        DateTimeOffset? fetchedAtUtc = null,
        bool loadedFromCache = false,
        CancellationToken cancellationToken = default)
    {
        var payload = await JsonSerializer.DeserializeAsync<ForecastDocument>(jsonStream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        return MapSnapshot(payload, fallbackZone, timeZone ?? LatviaTime.RigaTimeZone, fetchedAtUtc, loadedFromCache);
    }

    public static PriceForecastSnapshot ParseForecastJson(
        string json,
        string fallbackZone = "LV",
        TimeZoneInfo? timeZone = null,
        DateTimeOffset? fetchedAtUtc = null,
        bool loadedFromCache = false)
    {
        var payload = JsonSerializer.Deserialize<ForecastDocument>(json, JsonOptions);
        return MapSnapshot(payload, fallbackZone, timeZone ?? LatviaTime.RigaTimeZone, fetchedAtUtc, loadedFromCache);
    }

    private static PriceForecastSnapshot MapSnapshot(
        ForecastDocument? payload,
        string fallbackZone,
        TimeZoneInfo timeZone,
        DateTimeOffset? fetchedAtUtc,
        bool loadedFromCache)
    {
        string zone = string.IsNullOrWhiteSpace(payload?.Zone)
            ? fallbackZone.ToUpperInvariant()
            : payload.Zone.Trim().ToUpperInvariant();

        DateTimeOffset? generatedAt = null;
        if (!string.IsNullOrWhiteSpace(payload?.GeneratedAt) &&
            DateTimeOffset.TryParse(payload.GeneratedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedGen))
        {
            generatedAt = parsedGen;
        }

        var hourlyPoints = new List<ForecastHourlyPoint>();
        if (payload?.Hourly is { Count: > 0 })
        {
            foreach (var group in payload.Hourly
                .OrderBy(h => h.TimestampMs)
                .GroupBy(h => h.TimestampMs))
            {
                var item = group.First();
                var utc = DateTimeOffset.FromUnixTimeMilliseconds(item.TimestampMs);
                var local = LatviaTime.ToRigaLocal(utc, timeZone);

                hourlyPoints.Add(new ForecastHourlyPoint(
                    StartUtc: utc,
                    LocalStart: local,
                    PredictedCkwh: item.PredictedCkwh,
                    PredictedUnscaledCkwh: item.PredictedUnscaledCkwh ?? item.PredictedCkwh,
                    ActualCkwh: item.ActualCkwh,
                    SpikeRisk: item.SpikeRisk,
                    VolatileLikelihood: item.VolatileLikelihood,
                    BalticWindMw: item.BalticWindMw,
                    HydroLvMw: item.HydroLvMw));
            }
        }

        var dailyAverages = new List<ForecastDailyAverage>();
        if (payload?.DailyAverages is { Count: > 0 })
        {
            foreach (var d in payload.DailyAverages)
            {
                if (DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    dailyAverages.Add(new ForecastDailyAverage(
                        Date: date,
                        AvgPredictedCkwh: d.AvgPredictedCkwh,
                        MinPredictedCkwh: d.MinPredictedCkwh,
                        MaxPredictedCkwh: d.MaxPredictedCkwh));
                }
            }
            dailyAverages.Sort((a, b) => a.Date.CompareTo(b.Date));
        }

        return new PriceForecastSnapshot(
            Zone: zone,
            GeneratedAtUtc: generatedAt,
            HourlyPoints: hourlyPoints,
            DailyAverages: dailyAverages,
            HoldoutMaeCkwh: payload?.ModelMetrics?.Holdout30dMaeCkwh,
            LoadedFromCache: loadedFromCache,
            FetchedAtUtc: fetchedAtUtc);
    }

    private sealed class ForecastDocument
    {
        [JsonPropertyName("zone")]
        public string? Zone { get; set; }

        [JsonPropertyName("generated_at")]
        public string? GeneratedAt { get; set; }

        [JsonPropertyName("model_metrics")]
        public ModelMetricsItem? ModelMetrics { get; set; }

        [JsonPropertyName("daily_averages")]
        public List<DailyAverageItem>? DailyAverages { get; set; }

        [JsonPropertyName("hourly")]
        public List<HourlyItem>? Hourly { get; set; }
    }

    private sealed class ModelMetricsItem
    {
        [JsonPropertyName("holdout_30d_mae_ckwh")]
        public double? Holdout30dMaeCkwh { get; set; }
    }

    private sealed class DailyAverageItem
    {
        [JsonPropertyName("date")]
        public string Date { get; set; } = string.Empty;

        [JsonPropertyName("avg_predicted_ckwh")]
        public double AvgPredictedCkwh { get; set; }

        [JsonPropertyName("min_predicted_ckwh")]
        public double MinPredictedCkwh { get; set; }

        [JsonPropertyName("max_predicted_ckwh")]
        public double MaxPredictedCkwh { get; set; }
    }

    private sealed class HourlyItem
    {
        [JsonPropertyName("timestamp_ms")]
        public long TimestampMs { get; set; }

        [JsonPropertyName("predicted_ckwh")]
        public double PredictedCkwh { get; set; }

        [JsonPropertyName("predicted_unscaled_ckwh")]
        public double? PredictedUnscaledCkwh { get; set; }

        [JsonPropertyName("actual_ckwh")]
        public double? ActualCkwh { get; set; }

        [JsonPropertyName("spike_risk")]
        public bool SpikeRisk { get; set; }

        [JsonPropertyName("volatile_likelihood")]
        public double? VolatileLikelihood { get; set; }

        [JsonPropertyName("baltic_wind_mw")]
        public double? BalticWindMw { get; set; }

        [JsonPropertyName("hydro_lv_mw")]
        public double? HydroLvMw { get; set; }
    }
}
