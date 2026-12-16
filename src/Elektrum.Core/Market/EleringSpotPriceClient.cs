using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Elektrum.Core.Models;

namespace Elektrum.Core.Market;

public interface ISpotPriceClient
{
    Task<IReadOnlyList<SpotPricePoint>> FetchLatviaPricesAsync(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Fetches Latvia (LV) 15-minute Nord Pool day-ahead spot prices from the public Elering API.
/// </summary>
public sealed class EleringSpotPriceClient : ISpotPriceClient
{
    private const string BaseUrl = "https://dashboard.elering.ee/api/nps/price";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly TimeZoneInfo _timeZone;

    public EleringSpotPriceClient(HttpClient? httpClient = null, TimeZoneInfo? timeZone = null)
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
        client.DefaultRequestHeaders.UserAgent.ParseAdd("ElektrumDesktop/1.0");
        return client;
    }

    public async Task<IReadOnlyList<SpotPricePoint>> FetchLatviaPricesAsync(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        CancellationToken cancellationToken = default)
    {
        string startParam = Uri.EscapeDataString(startUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        string endParam = Uri.EscapeDataString(endUtc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
        string url = $"{BaseUrl}?start={startParam}&end={endParam}";

        using var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await ParseResponseStreamAsync(stream, _timeZone, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<SpotPricePoint>> ParseResponseStreamAsync(
        Stream jsonStream,
        TimeZoneInfo? timeZone = null,
        CancellationToken cancellationToken = default)
    {
        var payload = await JsonSerializer.DeserializeAsync<EleringResponse>(jsonStream, JsonOptions, cancellationToken)
            .ConfigureAwait(false);

        return ExtractPoints(payload, timeZone ?? LatviaTime.RigaTimeZone);
    }

    public static IReadOnlyList<SpotPricePoint> ParseResponseJson(string json, TimeZoneInfo? timeZone = null)
    {
        var payload = JsonSerializer.Deserialize<EleringResponse>(json, JsonOptions);
        return ExtractPoints(payload, timeZone ?? LatviaTime.RigaTimeZone);
    }

    private static IReadOnlyList<SpotPricePoint> ExtractPoints(EleringResponse? payload, TimeZoneInfo timeZone)
    {
        if (payload?.Data?.Lv is null || payload.Data.Lv.Count == 0)
            return [];

        return payload.Data.Lv
            .OrderBy(p => p.Timestamp)
            .GroupBy(p => p.Timestamp)
            .Select(g =>
            {
                var item = g.First();
                var utc = DateTimeOffset.FromUnixTimeSeconds(item.Timestamp);
                var local = LatviaTime.ToRigaLocal(utc, timeZone);
                return new SpotPricePoint(utc, local, item.Price);
            })
            .ToList();
    }

    private sealed class EleringResponse
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }

        [JsonPropertyName("data")]
        public EleringData? Data { get; set; }
    }

    private sealed class EleringData
    {
        [JsonPropertyName("lv")]
        public List<EleringPriceItem>? Lv { get; set; }
    }

    private sealed class EleringPriceItem
    {
        [JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }

        [JsonPropertyName("price")]
        public double Price { get; set; }
    }
}
