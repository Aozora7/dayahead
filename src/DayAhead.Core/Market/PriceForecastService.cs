using DayAhead.Core.Models;
using DayAhead.Core.Persistence;

namespace DayAhead.Core.Market;

public interface IPriceForecastService
{
    Task<PriceForecastSnapshot> GetForecastAsync(
        string zone,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates local per-zone forecast caching with live fetches from nordpool-predict-baltics.
/// </summary>
public sealed class PriceForecastService : IPriceForecastService
{
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromHours(1);

    private readonly IBalticForecastClient _client;
    private readonly ForecastCacheStore _cacheStore;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly TimeSpan _cacheTtl;

    public PriceForecastService(
        IBalticForecastClient client,
        ForecastCacheStore cacheStore,
        Func<DateTimeOffset>? utcNowProvider = null,
        TimeSpan? cacheTtl = null)
    {
        _client = client;
        _cacheStore = cacheStore;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _cacheTtl = cacheTtl ?? DefaultCacheTtl;
    }

    public async Task<PriceForecastSnapshot> GetForecastAsync(
        string zone,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        string normalizedZone = BalticForecastClient.NormalizeZone(zone);
        var nowUtc = _utcNowProvider();
        var cached = _cacheStore.Load(normalizedZone);

        if (!forceRefresh &&
            cached is { HasData: true, FetchedAtUtc: { } fetchedAt } &&
            (nowUtc - fetchedAt) < _cacheTtl)
        {
            return cached with { LoadedFromCache = true };
        }

        try
        {
            var fetched = await _client.FetchForecastAsync(normalizedZone, cancellationToken).ConfigureAwait(false);
            var normalized = fetched with
            {
                LoadedFromCache = false,
                FetchedAtUtc = nowUtc,
                ErrorMessage = null
            };

            if (normalized.HasData)
            {
                _cacheStore.Save(normalizedZone, normalized);
            }

            return normalized;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (cached is { HasData: true })
            {
                return cached with
                {
                    LoadedFromCache = true,
                    ErrorMessage = $"Could not fetch latest forecast: {ex.Message}"
                };
            }

            return new PriceForecastSnapshot(
                Zone: normalizedZone.ToUpperInvariant(),
                GeneratedAtUtc: null,
                HourlyPoints: [],
                DailyAverages: [],
                HoldoutMaeCkwh: null,
                LoadedFromCache: false,
                FetchedAtUtc: null,
                ErrorMessage: $"Could not fetch forecast: {ex.Message}");
        }
    }
}
