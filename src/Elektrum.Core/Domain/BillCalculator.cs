using Elektrum.Core.Models;

namespace Elektrum.Core.Domain;

/// <summary>
/// Calculates itemized Latvian electricity bills matching the Elektrum invoice rounding rules:
/// each line item is rounded to 2 decimal places per month, summed to the VAT-taxable subtotal,
/// then VAT is applied and rounded to 2 decimal places.
/// </summary>
public interface IBillCalculator
{
    ProductRatePeriod ResolveRatePeriod(ElectricityProduct product, string monthKey, double monthlyKwh = 0);
    BillBreakdown CalculateMonth(MonthlyUsageFile month, ElectricityProduct product, BillingSettings settings);
    BillBreakdown CalculatePeriod(IReadOnlyList<MonthlyUsageFile> months, ElectricityProduct product, BillingSettings settings);
    List<ProductComparisonRow> CompareProducts(IReadOnlyList<MonthlyUsageFile> months, BillingSettings settings);
}

public sealed class BillCalculator : IBillCalculator
{
    private static double Round2(double value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public ProductRatePeriod ResolveRatePeriod(ElectricityProduct product, string monthKey, double monthlyKwh = 0)
    {
        if (product.RatePeriods.Count == 0)
            return new ProductRatePeriod();

        var orderedDates = product.RatePeriods
            .Select(r => r.EffectiveFrom ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(d => d, StringComparer.Ordinal)
            .ToList();

        string activeDate = orderedDates[0];
        foreach (var d in orderedDates)
        {
            if (string.Compare(d, monthKey, StringComparison.Ordinal) <= 0)
                activeDate = d;
            else
                break;
        }

        var tiersForDate = product.RatePeriods
            .Where(r => string.Equals(r.EffectiveFrom ?? string.Empty, activeDate, StringComparison.Ordinal))
            .OrderBy(r => r.MinKwh)
            .ToList();

        ProductRatePeriod selected = tiersForDate[0];
        foreach (var tier in tiersForDate)
        {
            if (monthlyKwh + 1e-9 >= tier.MinKwh)
                selected = tier;
            else
                break;
        }

        return selected;
    }

    public BillBreakdown CalculateMonth(MonthlyUsageFile month, ElectricityProduct product, BillingSettings settings)
    {
        double kwh = month.TotalKwh;
        var rate = ResolveRatePeriod(product, month.MonthKey, kwh);

        double electricity = product.PricingKind == ProductPricingKind.Spot
            ? Round2(month.TotalSpotCostEur)
            : Round2(kwh * rate.FixedPriceEurPerKwh);

        double delivery = Round2(kwh * settings.DistributionDeliveryEurPerKwh);
        int billedAmps = Math.Max(16, settings.Amperage);
        double capacity = Round2(billedAmps * settings.CapacityRatePerAmpEur);

        double monthlyFee = Round2(rate.MonthlyFeeEur);
        double tradingFee = Round2(kwh * rate.TradingFeeEurPerKwh);

        double subtotal = Round2(electricity + delivery + capacity + monthlyFee + tradingFee);
        double vat = Round2(subtotal * (settings.VatRatePercent / 100.0));
        double total = Round2(subtotal + vat);

        return new BillBreakdown(
            ProductId: product.Id,
            ProductName: product.Name,
            MonthCount: 1,
            TotalKwh: kwh,
            ElectricityCostEur: electricity,
            DistributionDeliveryEur: delivery,
            DistributionCapacityEur: capacity,
            MonthlyFeeEur: monthlyFee,
            TradingFeeEur: tradingFee,
            SubtotalExclVatEur: subtotal,
            VatAmountEur: vat,
            TotalInclVatEur: total,
            VatRatePercent: settings.VatRatePercent);
    }

    public BillBreakdown CalculatePeriod(IReadOnlyList<MonthlyUsageFile> months, ElectricityProduct product, BillingSettings settings)
    {
        if (months.Count == 0)
        {
            return new BillBreakdown(product.Id, product.Name, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, settings.VatRatePercent);
        }

        if (months.Count == 1)
        {
            return CalculateMonth(months[0], product, settings);
        }

        double totalKwh = 0;
        double electricity = 0;
        double delivery = 0;
        double capacity = 0;
        double monthlyFee = 0;
        double tradingFee = 0;
        double subtotal = 0;
        double vat = 0;
        double total = 0;

        foreach (var m in months)
        {
            var b = CalculateMonth(m, product, settings);
            totalKwh += b.TotalKwh;
            electricity += b.ElectricityCostEur;
            delivery += b.DistributionDeliveryEur;
            capacity += b.DistributionCapacityEur;
            monthlyFee += b.MonthlyFeeEur;
            tradingFee += b.TradingFeeEur;
            subtotal += b.SubtotalExclVatEur;
            vat += b.VatAmountEur;
            total += b.TotalInclVatEur;
        }

        return new BillBreakdown(
            ProductId: product.Id,
            ProductName: product.Name,
            MonthCount: months.Count,
            TotalKwh: totalKwh,
            ElectricityCostEur: Round2(electricity),
            DistributionDeliveryEur: Round2(delivery),
            DistributionCapacityEur: Round2(capacity),
            MonthlyFeeEur: Round2(monthlyFee),
            TradingFeeEur: Round2(tradingFee),
            SubtotalExclVatEur: Round2(subtotal),
            VatAmountEur: Round2(vat),
            TotalInclVatEur: Round2(total),
            VatRatePercent: settings.VatRatePercent);
    }

    public List<ProductComparisonRow> CompareProducts(IReadOnlyList<MonthlyUsageFile> months, BillingSettings settings)
    {
        var products = settings.Products;
        if (products.Count == 0)
            return [];

        var primary = products.FirstOrDefault(p => p.Id == settings.PrimaryProductId) ?? products[0];
        var primaryBill = CalculatePeriod(months, primary, settings);

        var rows = new List<ProductComparisonRow>();
        foreach (var product in products)
        {
            bool isPrimary = product.Id == primary.Id;
            if (!isPrimary && !product.IsEnabledForComparison)
                continue;

            var monthlyBills = new List<(string MonthKey, string DisplayLabel, BillBreakdown MonthlyBill)>(months.Count);
            foreach (var m in months)
            {
                monthlyBills.Add((m.MonthKey, m.DisplayLabel, CalculateMonth(m, product, settings)));
            }

            var periodBill = CalculatePeriod(months, product, settings);
            double diff = Round2(periodBill.TotalInclVatEur - primaryBill.TotalInclVatEur);
            double diffPct = primaryBill.TotalInclVatEur > 0 ? (diff / primaryBill.TotalInclVatEur) * 100.0 : 0;

            rows.Add(new ProductComparisonRow(
                Product: product,
                Bill: periodBill,
                IsPrimary: isPrimary,
                DifferenceVsPrimaryEur: diff,
                DifferenceVsPrimaryPct: diffPct,
                MonthlyBills: monthlyBills));
        }

        // Primary first, then cheapest to most expensive
        return rows
            .OrderByDescending(r => r.IsPrimary)
            .ThenBy(r => r.Bill.TotalInclVatEur)
            .ToList();
    }
}
