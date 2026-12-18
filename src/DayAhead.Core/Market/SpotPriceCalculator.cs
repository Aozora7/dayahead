using DayAhead.Core.Domain;
using DayAhead.Core.Models;

namespace DayAhead.Core.Market;

public static class SpotPriceCalculator
{
    /// <summary>
    /// Resolves the VAT, distribution delivery fee, and spot product trading fee from billing settings.
    /// Uses the primary product if it is a spot plan, otherwise falls back to the first spot product.
    /// </summary>
    public static SpotPriceFeeContext ResolveFeeContext(
        BillingSettings settings,
        IBillCalculator billCalculator,
        string monthKey,
        double referenceMonthlyKwh = 150.0)
    {
        var primary = settings.Products.FirstOrDefault(p => p.Id == settings.PrimaryProductId);
        var spotProduct = primary is { PricingKind: ProductPricingKind.Spot }
            ? primary
            : settings.Products.FirstOrDefault(p => p.PricingKind == ProductPricingKind.Spot);

        double tradingFee = 0;
        string productName = spotProduct?.Name ?? "Spot";

        if (spotProduct is not null)
        {
            var rate = billCalculator.ResolveRatePeriod(spotProduct, monthKey, referenceMonthlyKwh);
            tradingFee = rate.TradingFeeEurPerKwh;
        }

        return new SpotPriceFeeContext(
            VatRatePercent: settings.VatRatePercent,
            DistributionDeliveryEurPerKwh: settings.DistributionDeliveryEurPerKwh,
            TradingFeeEurPerKwh: tradingFee,
            ProductName: productName);
    }

    public static double ComputePrice(
        double rawEurPerKwh,
        SpotPriceDisplayMode mode,
        SpotPriceFeeContext fees) => mode switch
        {
            SpotPriceDisplayMode.Raw => rawEurPerKwh,
            SpotPriceDisplayMode.InclVat => rawEurPerKwh * fees.VatMultiplier,
            SpotPriceDisplayMode.InclVatAndFees => (rawEurPerKwh + fees.VariableFeesExclVatEurPerKwh) * fees.VatMultiplier,
            _ => rawEurPerKwh
        };

    /// <summary>
    /// Finds the cheapest consecutive window of <paramref name="slotCount"/> 15-minute intervals
    /// (e.g. 4 slots = 1 hour).
    /// </summary>
    public static SpotPriceWindowSummary? FindCheapestWindow(
        IReadOnlyList<SpotPricePoint> points,
        SpotPriceDisplayMode mode,
        SpotPriceFeeContext fees,
        int slotCount = 4)
    {
        if (points.Count < slotCount || slotCount <= 0)
            return null;

        double bestAvg = double.MaxValue;
        int bestIdx = 0;

        for (int i = 0; i <= points.Count - slotCount; i++)
        {
            double sum = 0;
            for (int j = 0; j < slotCount; j++)
            {
                sum += ComputePrice(points[i + j].RawEurPerKwh, mode, fees);
            }

            double avg = sum / slotCount;
            if (avg < bestAvg)
            {
                bestAvg = avg;
                bestIdx = i;
            }
        }

        return new SpotPriceWindowSummary(
            Start: points[bestIdx].LocalStart,
            End: points[bestIdx + slotCount - 1].LocalEnd,
            AveragePriceEurPerKwh: bestAvg);
    }
}
