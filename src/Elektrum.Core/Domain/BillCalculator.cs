using Elektrum.Core.Models;

namespace Elektrum.Core.Domain;

/// <summary>
/// Calculates electricity bill components from usage intervals and a pricing profile.
/// Currently defaults to spot electricity cost excluding VAT; designed so VAT, trading fees,
/// and distribution charges can be enabled later without changing analytics or UI contracts.
/// </summary>
public interface IBillCalculator
{
    BillBreakdown Calculate(IReadOnlyList<UsageInterval> intervals, int monthCount, PricingProfile? profile = null);
}

public sealed class BillCalculator : IBillCalculator
{
    public BillBreakdown Calculate(IReadOnlyList<UsageInterval> intervals, int monthCount, PricingProfile? profile = null)
    {
        var p = profile ?? PricingProfile.SpotExclVat;
        double totalKwh = intervals.Sum(i => i.ConsumptionKwh);
        double spotCost = intervals.Sum(i => i.CalculatedCostEur);
        double tradingFee = totalKwh * p.TradingFeeEurPerKwh;
        double distVar = totalKwh * p.DistributionVariableEurPerKwh;
        double distFixed = Math.Max(0, monthCount) * p.DistributionFixedEurPerMonth;

        double subtotal = spotCost + tradingFee + distVar + distFixed;
        double vat = p.IncludeVat ? subtotal * p.VatRate : 0.0;
        double total = subtotal + vat;

        return new BillBreakdown(
            SpotElectricityCostEur: spotCost,
            TradingFeeEur: tradingFee,
            DistributionVariableEur: distVar,
            DistributionFixedEur: distFixed,
            SubtotalExclVatEur: subtotal,
            VatAmountEur: vat,
            TotalEur: total,
            IncludesVat: p.IncludeVat);
    }
}
