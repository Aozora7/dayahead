using DayAhead.Core.Models;

namespace DayAhead.Core.Domain;

/// <summary>
/// Provider-specific itemized electricity bill calculator.
/// </summary>
public interface IBillCalculator
{
    ProductRatePeriod ResolveRatePeriod(ElectricityProduct product, string monthKey, double monthlyKwh = 0);
    BillBreakdown CalculateMonth(MonthlyUsageFile month, ElectricityProduct product, BillingSettings settings);
    BillBreakdown CalculatePeriod(IReadOnlyList<MonthlyUsageFile> months, ElectricityProduct product, BillingSettings settings);
    List<ProductComparisonRow> CompareProducts(IReadOnlyList<MonthlyUsageFile> months, BillingSettings settings);
}
