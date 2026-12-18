namespace DayAhead.Core.Models;

public enum SpotPriceDayRange
{
    Today,
    Tomorrow,
    Both
}

public enum SpotPriceDisplayMode
{
    Raw,
    InclVat,
    InclVatAndFees
}

/// <summary>
/// A single 15-minute Nord Pool spot price interval for Latvia (LV).
/// </summary>
public sealed record SpotPricePoint(
    DateTimeOffset StartUtc,
    DateTime LocalStart,
    double PriceEurPerMwh)
{
    public DateTime LocalEnd => LocalStart.AddMinutes(15);
    public DateOnly LocalDate => DateOnly.FromDateTime(LocalStart);
    public double RawEurPerKwh => PriceEurPerMwh / 1000.0;
}

public sealed record SpotPricesSnapshot(
    DateOnly TodayDate,
    DateOnly TomorrowDate,
    IReadOnlyList<SpotPricePoint> TodayPrices,
    IReadOnlyList<SpotPricePoint> TomorrowPrices,
    bool LoadedFromCache,
    DateTimeOffset? FetchedAtUtc,
    string? ErrorMessage = null)
{
    /// <summary>
    /// Minimum 15-minute intervals for a full calendar day (23h spring DST = 92, normal = 96, 25h fall DST = 100).
    /// Nord Pool's CET delivery day always spills 4 intervals (00:00–00:45 Riga time) into tomorrow before
    /// tomorrow's auction is published, so fewer than 92 intervals means tomorrow is not published yet.
    /// </summary>
    public const int MinCompleteDayIntervals = 92;

    public bool HasToday => TodayPrices.Count > 0;
    public bool HasTomorrow => TomorrowPrices.Count >= MinCompleteDayIntervals;
}

public sealed record SpotPriceFeeContext(
    double VatRatePercent,
    double DistributionDeliveryEurPerKwh,
    double TradingFeeEurPerKwh,
    string ProductName)
{
    public double VatMultiplier => 1.0 + VatRatePercent / 100.0;
    public double VariableFeesExclVatEurPerKwh => DistributionDeliveryEurPerKwh + TradingFeeEurPerKwh;
}

public sealed record SpotPriceWindowSummary(
    DateTime Start,
    DateTime End,
    double AveragePriceEurPerKwh);

public static class LatviaTime
{
    public static TimeZoneInfo RigaTimeZone { get; } = ResolveRigaTimeZone();

    private static TimeZoneInfo ResolveRigaTimeZone()
    {
        foreach (var id in new[] { "FLE Standard Time", "Europe/Riga" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.Local;
    }

    public static DateTime ToRigaLocal(DateTimeOffset utc, TimeZoneInfo? tz = null)
        => TimeZoneInfo.ConvertTime(utc, tz ?? RigaTimeZone).DateTime;

    public static DateOnly GetRigaDate(DateTimeOffset utc, TimeZoneInfo? tz = null)
        => DateOnly.FromDateTime(ToRigaLocal(utc, tz));

    /// <summary>
    /// Returns the exact UTC start (inclusive) and end (inclusive, 1 second before next midnight)
    /// for a given local calendar date in Riga time, handling 23h/25h DST days safely.
    /// </summary>
    public static (DateTimeOffset StartUtc, DateTimeOffset EndUtc) GetDayUtcBounds(DateOnly date, TimeZoneInfo? tz = null)
    {
        var zone = tz ?? RigaTimeZone;
        var startLocal = date.ToDateTime(TimeOnly.MinValue);
        var nextLocal = date.AddDays(1).ToDateTime(TimeOnly.MinValue);

        var startUtc = new DateTimeOffset(startLocal, zone.GetUtcOffset(startLocal)).ToUniversalTime();
        var nextUtc = new DateTimeOffset(nextLocal, zone.GetUtcOffset(nextLocal)).ToUniversalTime();
        return (startUtc, nextUtc.AddSeconds(-1));
    }
}
