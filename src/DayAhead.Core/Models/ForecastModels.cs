namespace DayAhead.Core.Models;

public enum ForecastHorizonRange
{
    Hours48,
    SevenDays,
    All
}

/// <summary>
/// A single 1-hour Nord Pool spot price forecast entry from nordpool-predict-baltics (c/kWh, excl. VAT).
/// </summary>
public sealed record ForecastHourlyPoint(
    DateTimeOffset StartUtc,
    DateTime LocalStart,
    double PredictedCkwh,
    double PredictedUnscaledCkwh,
    double? ActualCkwh,
    bool SpikeRisk,
    double? VolatileLikelihood,
    double? BalticWindMw,
    double? HydroLvMw)
{
    public DateTime LocalEnd => LocalStart.AddHours(1);
    public DateOnly LocalDate => DateOnly.FromDateTime(LocalStart);
    public bool HasActual => ActualCkwh.HasValue;
    public double EffectiveCkwh => ActualCkwh ?? PredictedCkwh;
    public double EffectiveEurPerKwh => EffectiveCkwh / 100.0;
    public double PredictedEurPerKwh => PredictedCkwh / 100.0;
    public double PredictedUnscaledEurPerKwh => PredictedUnscaledCkwh / 100.0;
    public double? ActualEurPerKwh => ActualCkwh.HasValue ? ActualCkwh.Value / 100.0 : null;
}

public sealed record ForecastDailyAverage(
    DateOnly Date,
    double AvgPredictedCkwh,
    double MinPredictedCkwh,
    double MaxPredictedCkwh)
{
    public double AvgEurPerKwh => AvgPredictedCkwh / 100.0;
    public double MinEurPerKwh => MinPredictedCkwh / 100.0;
    public double MaxEurPerKwh => MaxPredictedCkwh / 100.0;
}

public sealed record PriceForecastSnapshot(
    string Zone,
    DateTimeOffset? GeneratedAtUtc,
    IReadOnlyList<ForecastHourlyPoint> HourlyPoints,
    IReadOnlyList<ForecastDailyAverage> DailyAverages,
    double? HoldoutMaeCkwh,
    bool LoadedFromCache,
    DateTimeOffset? FetchedAtUtc,
    string? ErrorMessage = null)
{
    public bool HasData => HourlyPoints.Count > 0;
}
