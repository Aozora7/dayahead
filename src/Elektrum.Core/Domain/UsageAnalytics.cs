using System.Globalization;
using Elektrum.Core.Models;

namespace Elektrum.Core.Domain;

public sealed record CostBucketDefinition(string Label, double? MinExclusive, double? MaxInclusive)
{
    public bool Matches(double priceEurPerKwh)
    {
        bool aboveMin = MinExclusive is null || priceEurPerKwh > MinExclusive.Value;
        bool belowMax = MaxInclusive is null || priceEurPerKwh <= MaxInclusive.Value;
        return aboveMin && belowMax;
    }
}

public sealed record ConsumptionBucketDefinition(string Label, double? MinInclusive, double? MaxExclusive)
{
    public bool Matches(double hourlyKwh)
    {
        bool aboveMin = MinInclusive is null || hourlyKwh >= MinInclusive.Value;
        bool belowMax = MaxExclusive is null || hourlyKwh < MaxExclusive.Value;
        return aboveMin && belowMax;
    }
}

public sealed record CostBucketPoint(
    string Label,
    double TotalKwh,
    double TotalCostEur,
    double Hours,
    double ShareOfKwhPct,
    double ShareOfCostPct);

public sealed record TimeOfDayPoint(
    int Hour,
    string Label,
    double TotalKwh,
    double AverageKwhPerDay,
    double TotalCostEur,
    double WeightedAvgPriceEurPerKwh,
    double SimpleAvgPriceEurPerKwh,
    double ShareOfKwhPct);

public sealed record ConsumptionBucketPoint(
    string Label,
    int Hours,
    double ShareOfHoursPct,
    double TotalKwh,
    double TotalCostEur);

public sealed record ContinuousDistributionPoint(
    double X,
    double BinStart,
    double BinEnd,
    double Value,
    double SharePct,
    double Hours,
    double TotalKwh,
    double TotalCostEur);

public sealed record PeriodTrendPoint(
    string Key,
    string Label,
    double TotalKwh,
    double TotalCostEur,
    double WeightedAvgPriceEurPerKwh,
    double SimpleAvgPriceEurPerKwh,
    double Hours);

public sealed record UsageSummary(
    double TotalKwh,
    double TotalSpotCostEur,
    double WeightedAvgPriceEurPerKwh,
    double SimpleAvgPriceEurPerKwh,
    double MinPriceEurPerKwh,
    double MaxPriceEurPerKwh,
    double PeakHourlyKwh,
    double TotalHours,
    int DayCount,
    double AverageDailyKwh,
    double AverageHourlyKwh);

public sealed record MonthlyTableRow(
    string MonthKey,
    string DisplayLabel,
    string FileName,
    double TotalHours,
    double TotalKwh,
    double TotalSpotCostEur,
    double WeightedAvgPriceEurPerKwh,
    double SimpleAvgPriceEurPerKwh,
    double PeakHourlyKwh);

public static class UsageAnalytics
{
    public static IReadOnlyList<CostBucketDefinition> DefaultCostBuckets { get; } =
    [
        new("≤ €0.00", null, 0.00),
        new("€0.00–0.05", 0.00, 0.05),
        new("€0.05–0.10", 0.05, 0.10),
        new("€0.10–0.15", 0.10, 0.15),
        new("€0.15–0.20", 0.15, 0.20),
        new("€0.20–0.25", 0.20, 0.25),
        new("€0.25–0.30", 0.25, 0.30),
        new("€0.30–0.40", 0.30, 0.40),
        new("€0.40+", 0.40, null)
    ];

    public static IReadOnlyList<ConsumptionBucketDefinition> DefaultConsumptionBuckets { get; } =
    [
        new("0–0.1", 0.0, 0.1),
        new("0.1–0.2", 0.1, 0.2),
        new("0.2–0.3", 0.2, 0.3),
        new("0.3–0.4", 0.3, 0.4),
        new("0.4–0.5", 0.4, 0.5),
        new("0.5–0.75", 0.5, 0.75),
        new("0.75–1.0", 0.75, 1.0),
        new("1.0–1.5", 1.0, 1.5),
        new("1.5+", 1.5, null)
    ];

    /// <summary>
    /// Aggregates sub-hourly intervals (e.g. 15-min) into clock hours.
    /// Correctly splits DST fall-back repeated hours so consumption is never doubled.
    /// </summary>
    public static List<(DateTime HourStart, double Kwh, double CostEur)> AggregateToClockHours(
        IReadOnlyList<UsageInterval> intervals)
    {
        var result = new List<(DateTime HourStart, double Kwh, double CostEur)>();
        if (intervals.Count == 0)
            return result;

        // Group by (Date, Hour) while chunking by expected slots per hour to preserve DST repeated hours
        var grouped = intervals.GroupBy(i => new DateTime(i.PeriodStart.Year, i.PeriodStart.Month, i.PeriodStart.Day, i.PeriodStart.Hour, 0, 0));
        foreach (var group in grouped)
        {
            var items = group.ToList();
            int slotsPerHour = Math.Max(1, 60 / Math.Max(1, items[0].DurationMinutes));

            for (int offset = 0; offset < items.Count; offset += slotsPerHour)
            {
                int count = Math.Min(slotsPerHour, items.Count - offset);
                double kwh = 0;
                double cost = 0;
                for (int j = 0; j < count; j++)
                {
                    kwh += items[offset + j].ConsumptionKwh;
                    cost += items[offset + j].CalculatedCostEur;
                }
                result.Add((group.Key, kwh, cost));
            }
        }

        return result;
    }

    public static UsageSummary ComputeSummary(IReadOnlyList<UsageInterval> intervals)
    {
        if (intervals.Count == 0)
        {
            return new UsageSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        double totalKwh = 0;
        double totalCost = 0;
        double totalHours = 0;
        double sumPriceWeightedByTime = 0;
        double minPrice = double.MaxValue;
        double maxPrice = double.MinValue;
        var distinctDays = new HashSet<DateOnly>();

        foreach (var item in intervals)
        {
            totalKwh += item.ConsumptionKwh;
            totalCost += item.CalculatedCostEur;
            totalHours += item.DurationHours;
            sumPriceWeightedByTime += item.SpotPriceEurPerKwh * item.DurationHours;
            if (item.SpotPriceEurPerKwh < minPrice) minPrice = item.SpotPriceEurPerKwh;
            if (item.SpotPriceEurPerKwh > maxPrice) maxPrice = item.SpotPriceEurPerKwh;
            distinctDays.Add(item.Date);
        }

        var hourly = AggregateToClockHours(intervals);
        double peakHourlyKwh = hourly.Count > 0 ? hourly.Max(h => h.Kwh) : 0;

        double weightedAvg = totalKwh > 0 ? totalCost / totalKwh : 0;
        double simpleAvg = totalHours > 0 ? sumPriceWeightedByTime / totalHours : 0;
        int dayCount = distinctDays.Count;
        double avgDailyKwh = dayCount > 0 ? totalKwh / dayCount : 0;
        double avgHourlyKwh = totalHours > 0 ? totalKwh / totalHours : 0;

        return new UsageSummary(
            TotalKwh: totalKwh,
            TotalSpotCostEur: totalCost,
            WeightedAvgPriceEurPerKwh: weightedAvg,
            SimpleAvgPriceEurPerKwh: simpleAvg,
            MinPriceEurPerKwh: minPrice,
            MaxPriceEurPerKwh: maxPrice,
            PeakHourlyKwh: peakHourlyKwh,
            TotalHours: totalHours,
            DayCount: dayCount,
            AverageDailyKwh: avgDailyKwh,
            AverageHourlyKwh: avgHourlyKwh);
    }

    public static List<CostBucketPoint> ComputeCostBuckets(
        IReadOnlyList<UsageInterval> intervals,
        IReadOnlyList<CostBucketDefinition>? buckets = null)
    {
        var defs = buckets ?? DefaultCostBuckets;
        var kwhSums = new double[defs.Count];
        var costSums = new double[defs.Count];
        var hourSums = new double[defs.Count];

        double grandKwh = 0;
        double grandCost = 0;

        foreach (var item in intervals)
        {
            grandKwh += item.ConsumptionKwh;
            grandCost += item.CalculatedCostEur;

            for (int i = 0; i < defs.Count; i++)
            {
                if (defs[i].Matches(item.SpotPriceEurPerKwh))
                {
                    kwhSums[i] += item.ConsumptionKwh;
                    costSums[i] += item.CalculatedCostEur;
                    hourSums[i] += item.DurationHours;
                    break;
                }
            }
        }

        var result = new List<CostBucketPoint>(defs.Count);
        for (int i = 0; i < defs.Count; i++)
        {
            double kwhPct = grandKwh > 0 ? (kwhSums[i] / grandKwh) * 100.0 : 0;
            double costPct = Math.Abs(grandCost) > 1e-9 ? (costSums[i] / grandCost) * 100.0 : 0;
            result.Add(new CostBucketPoint(
                Label: defs[i].Label,
                TotalKwh: kwhSums[i],
                TotalCostEur: costSums[i],
                Hours: hourSums[i],
                ShareOfKwhPct: kwhPct,
                ShareOfCostPct: costPct));
        }

        return result;
    }

    public static List<TimeOfDayPoint> ComputeTimeOfDayUsage(IReadOnlyList<UsageInterval> intervals)
    {
        var kwhByHour = new double[24];
        var costByHour = new double[24];
        var hoursByHour = new double[24];
        var priceHoursByHour = new double[24];
        var daysByHour = new HashSet<DateOnly>[24];
        for (int h = 0; h < 24; h++) daysByHour[h] = [];

        double grandKwh = 0;
        foreach (var item in intervals)
        {
            int h = item.HourOfDay;
            kwhByHour[h] += item.ConsumptionKwh;
            costByHour[h] += item.CalculatedCostEur;
            hoursByHour[h] += item.DurationHours;
            priceHoursByHour[h] += item.SpotPriceEurPerKwh * item.DurationHours;
            daysByHour[h].Add(item.Date);
            grandKwh += item.ConsumptionKwh;
        }

        var result = new List<TimeOfDayPoint>(24);
        for (int h = 0; h < 24; h++)
        {
            int days = daysByHour[h].Count;
            double avgPerDay = days > 0 ? kwhByHour[h] / days : 0;
            double weightedPrice = kwhByHour[h] > 0 ? costByHour[h] / kwhByHour[h] : 0;
            double simplePrice = hoursByHour[h] > 0 ? priceHoursByHour[h] / hoursByHour[h] : 0;
            double sharePct = grandKwh > 0 ? (kwhByHour[h] / grandKwh) * 100.0 : 0;

            result.Add(new TimeOfDayPoint(
                Hour: h,
                Label: $"{h:00}:00",
                TotalKwh: kwhByHour[h],
                AverageKwhPerDay: avgPerDay,
                TotalCostEur: costByHour[h],
                WeightedAvgPriceEurPerKwh: weightedPrice,
                SimpleAvgPriceEurPerKwh: simplePrice,
                ShareOfKwhPct: sharePct));
        }

        return result;
    }

    public static List<ConsumptionBucketPoint> ComputeConsumptionBuckets(
        IReadOnlyList<UsageInterval> intervals,
        IReadOnlyList<ConsumptionBucketDefinition>? buckets = null)
    {
        var defs = buckets ?? DefaultConsumptionBuckets;
        var hourCounts = new int[defs.Count];
        var kwhSums = new double[defs.Count];
        var costSums = new double[defs.Count];

        var hourly = AggregateToClockHours(intervals);
        int totalHours = hourly.Count;

        foreach (var (_, kwh, cost) in hourly)
        {
            for (int i = 0; i < defs.Count; i++)
            {
                if (defs[i].Matches(kwh))
                {
                    hourCounts[i]++;
                    kwhSums[i] += kwh;
                    costSums[i] += cost;
                    break;
                }
            }
        }

        var result = new List<ConsumptionBucketPoint>(defs.Count);
        for (int i = 0; i < defs.Count; i++)
        {
            double pct = totalHours > 0 ? (hourCounts[i] / (double)totalHours) * 100.0 : 0;
            result.Add(new ConsumptionBucketPoint(
                Label: defs[i].Label,
                Hours: hourCounts[i],
                ShareOfHoursPct: pct,
                TotalKwh: kwhSums[i],
                TotalCostEur: costSums[i]));
        }

        return result;
    }

    /// <summary>
    /// Computes a uniform continuous-X distribution of kWh consumed by spot price (€/kWh).
    /// </summary>
    public static List<ContinuousDistributionPoint> ComputePriceDistribution(
        IReadOnlyList<UsageInterval> intervals,
        double stepEur = 0.01)
    {
        if (intervals.Count == 0 || stepEur <= 0)
            return [];

        double minPrice = intervals.Min(i => i.SpotPriceEurPerKwh);
        double maxPrice = intervals.Max(i => i.SpotPriceEurPerKwh);

        int minBin = (int)Math.Floor(Math.Min(0, minPrice) / stepEur);
        int maxBin = (int)Math.Floor(maxPrice / stepEur);
        int binCount = Math.Max(1, maxBin - minBin + 1);

        var kwhSums = new double[binCount];
        var costSums = new double[binCount];
        var hourSums = new double[binCount];
        double grandKwh = 0;

        foreach (var item in intervals)
        {
            int bin = Math.Clamp((int)Math.Floor(item.SpotPriceEurPerKwh / stepEur) - minBin, 0, binCount - 1);
            kwhSums[bin] += item.ConsumptionKwh;
            costSums[bin] += item.CalculatedCostEur;
            hourSums[bin] += item.DurationHours;
            grandKwh += item.ConsumptionKwh;
        }

        var result = new List<ContinuousDistributionPoint>(binCount);
        for (int i = 0; i < binCount; i++)
        {
            double start = Math.Round((minBin + i) * stepEur, 4);
            double end = Math.Round(start + stepEur, 4);
            double center = Math.Round(start + stepEur * 0.5, 4);
            double pct = grandKwh > 0 ? (kwhSums[i] / grandKwh) * 100.0 : 0;

            result.Add(new ContinuousDistributionPoint(
                X: center,
                BinStart: start,
                BinEnd: end,
                Value: kwhSums[i],
                SharePct: pct,
                Hours: hourSums[i],
                TotalKwh: kwhSums[i],
                TotalCostEur: costSums[i]));
        }

        return result;
    }

    /// <summary>
    /// Computes a uniform continuous-X distribution of clock hours by hourly consumption (kWh/h).
    /// </summary>
    public static List<ContinuousDistributionPoint> ComputeConsumptionDistribution(
        IReadOnlyList<UsageInterval> intervals,
        double stepKwh = 0.05)
    {
        var hourly = AggregateToClockHours(intervals);
        if (hourly.Count == 0 || stepKwh <= 0)
            return [];

        double maxKwh = hourly.Max(h => h.Kwh);
        int binCount = Math.Max(1, (int)Math.Floor(maxKwh / stepKwh) + 1);

        var hourCounts = new int[binCount];
        var kwhSums = new double[binCount];
        var costSums = new double[binCount];
        int totalHours = hourly.Count;

        foreach (var (_, kwh, cost) in hourly)
        {
            int bin = Math.Clamp((int)Math.Floor(Math.Max(0, kwh) / stepKwh), 0, binCount - 1);
            hourCounts[bin]++;
            kwhSums[bin] += kwh;
            costSums[bin] += cost;
        }

        var result = new List<ContinuousDistributionPoint>(binCount);
        for (int i = 0; i < binCount; i++)
        {
            double start = Math.Round(i * stepKwh, 4);
            double end = Math.Round(start + stepKwh, 4);
            double center = Math.Round(start + stepKwh * 0.5, 4);
            double pct = totalHours > 0 ? (hourCounts[i] / (double)totalHours) * 100.0 : 0;

            result.Add(new ContinuousDistributionPoint(
                X: center,
                BinStart: start,
                BinEnd: end,
                Value: hourCounts[i],
                SharePct: pct,
                Hours: hourCounts[i],
                TotalKwh: kwhSums[i],
                TotalCostEur: costSums[i]));
        }

        return result;
    }

    public static List<PeriodTrendPoint> ComputeMonthlyTrend(IReadOnlyList<MonthlyUsageFile> months)
    {
        var result = new List<PeriodTrendPoint>(months.Count);
        foreach (var m in months)
        {
            var summary = ComputeSummary(m.Intervals);
            result.Add(new PeriodTrendPoint(
                Key: m.MonthKey,
                Label: m.DisplayLabel,
                TotalKwh: summary.TotalKwh,
                TotalCostEur: summary.TotalSpotCostEur,
                WeightedAvgPriceEurPerKwh: summary.WeightedAvgPriceEurPerKwh,
                SimpleAvgPriceEurPerKwh: summary.SimpleAvgPriceEurPerKwh,
                Hours: summary.TotalHours));
        }
        return result;
    }

    public static List<PeriodTrendPoint> ComputeDailyTrend(IReadOnlyList<UsageInterval> intervals)
    {
        var result = new List<PeriodTrendPoint>();
        foreach (var group in intervals.GroupBy(i => i.Date).OrderBy(g => g.Key))
        {
            var items = group.ToList();
            double kwh = items.Sum(i => i.ConsumptionKwh);
            double cost = items.Sum(i => i.CalculatedCostEur);
            double hours = items.Sum(i => i.DurationHours);
            double priceTime = items.Sum(i => i.SpotPriceEurPerKwh * i.DurationHours);
            double weightedPrice = kwh > 0 ? cost / kwh : 0;
            double simplePrice = hours > 0 ? priceTime / hours : 0;

            result.Add(new PeriodTrendPoint(
                Key: group.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Label: group.Key.ToString("dd MMM", CultureInfo.InvariantCulture),
                TotalKwh: kwh,
                TotalCostEur: cost,
                WeightedAvgPriceEurPerKwh: weightedPrice,
                SimpleAvgPriceEurPerKwh: simplePrice,
                Hours: hours));
        }
        return result;
    }

    public static List<MonthlyTableRow> BuildMonthlyTable(IReadOnlyList<MonthlyUsageFile> months)
    {
        var rows = new List<MonthlyTableRow>(months.Count);
        foreach (var m in months)
        {
            var s = ComputeSummary(m.Intervals);
            rows.Add(new MonthlyTableRow(
                MonthKey: m.MonthKey,
                DisplayLabel: m.DisplayLabel,
                FileName: m.FileName,
                TotalHours: s.TotalHours,
                TotalKwh: s.TotalKwh,
                TotalSpotCostEur: s.TotalSpotCostEur,
                WeightedAvgPriceEurPerKwh: s.WeightedAvgPriceEurPerKwh,
                SimpleAvgPriceEurPerKwh: s.SimpleAvgPriceEurPerKwh,
                PeakHourlyKwh: s.PeakHourlyKwh));
        }
        return rows;
    }
}
