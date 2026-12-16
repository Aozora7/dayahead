using Elektrum.Core.Models;
using Elektrum.Core.Persistence;

namespace Elektrum.Core.Market;

public interface ISpotPriceService
{
    Task<SpotPricesSnapshot> GetTodayAndTomorrowAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
}

/// <summary>
/// Coordinates local today/tomorrow caching with live Elering API fetches.
/// </summary>
public sealed class SpotPriceService : ISpotPriceService
{
    private readonly ISpotPriceClient _client;
    private readonly SpotPriceCacheStore _cacheStore;
    private readonly TimeZoneInfo _timeZone;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public SpotPriceService(
        ISpotPriceClient client,
        SpotPriceCacheStore cacheStore,
        TimeZoneInfo? timeZone = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _client = client;
        _cacheStore = cacheStore;
        _timeZone = timeZone ?? LatviaTime.RigaTimeZone;
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<SpotPricesSnapshot> GetTodayAndTomorrowAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = _utcNowProvider();
        var today = LatviaTime.GetRigaDate(nowUtc, _timeZone);
        var tomorrow = today.AddDays(1);

        var cached = _cacheStore.Load(today, tomorrow);
        bool todayComplete = cached.TodayPrices.Count >= SpotPricesSnapshot.MinCompleteDayIntervals;
        bool tomorrowComplete = cached.TomorrowPrices.Count >= SpotPricesSnapshot.MinCompleteDayIntervals;

        if (!forceRefresh && todayComplete && tomorrowComplete)
        {
            return new SpotPricesSnapshot(
                TodayDate: today,
                TomorrowDate: tomorrow,
                TodayPrices: cached.TodayPrices,
                TomorrowPrices: cached.TomorrowPrices,
                LoadedFromCache: true,
                FetchedAtUtc: cached.FetchedAtUtc);
        }

        // Only query the missing range when not forcing a full refresh
        DateOnly fetchStartDate = (!forceRefresh && todayComplete) ? tomorrow : today;
        var (startUtc, _) = LatviaTime.GetDayUtcBounds(fetchStartDate, _timeZone);
        var (_, endUtc) = LatviaTime.GetDayUtcBounds(tomorrow, _timeZone);

        try
        {
            var fetched = await _client.FetchLatviaPricesAsync(startUtc, endUtc, cancellationToken).ConfigureAwait(false);

            var fetchedToday = fetched.Where(p => p.LocalDate == today).OrderBy(p => p.StartUtc).ToList();
            var fetchedTomorrow = fetched.Where(p => p.LocalDate == tomorrow).OrderBy(p => p.StartUtc).ToList();

            var finalToday = fetchedToday.Count > 0 ? fetchedToday : cached.TodayPrices;
            // Ignore the 4-interval CET->EET midnight spillover (00:00–00:45 Riga time) until tomorrow's full day is published
            var finalTomorrow = fetchedTomorrow.Count >= SpotPricesSnapshot.MinCompleteDayIntervals
                ? fetchedTomorrow
                : (cached.TomorrowPrices.Count >= SpotPricesSnapshot.MinCompleteDayIntervals ? cached.TomorrowPrices : []);

            _cacheStore.Save(today, tomorrow, finalToday, finalTomorrow, nowUtc);

            return new SpotPricesSnapshot(
                TodayDate: today,
                TomorrowDate: tomorrow,
                TodayPrices: finalToday,
                TomorrowPrices: finalTomorrow,
                LoadedFromCache: false,
                FetchedAtUtc: nowUtc);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new SpotPricesSnapshot(
                TodayDate: today,
                TomorrowDate: tomorrow,
                TodayPrices: cached.TodayPrices,
                TomorrowPrices: cached.TomorrowPrices,
                LoadedFromCache: cached.TodayPrices.Count > 0 || cached.TomorrowPrices.Count > 0,
                FetchedAtUtc: cached.FetchedAtUtc,
                ErrorMessage: $"Could not fetch live prices from Elering: {ex.Message}");
        }
    }
}
