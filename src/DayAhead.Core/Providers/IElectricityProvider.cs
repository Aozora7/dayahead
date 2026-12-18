using DayAhead.Core.Domain;
using DayAhead.Core.Models;

namespace DayAhead.Core.Providers;

/// <summary>
/// Encapsulates an electricity provider's export file parser, billing rules, distribution presets, and default plans.
/// </summary>
public interface IElectricityProvider
{
    string Id { get; }
    string DisplayName { get; }
    string CountryCode { get; }
    IUsageFileParser FileParser { get; }
    IBillCalculator BillCalculator { get; }
    BillingSettings CreateDefaultBillingSettings();
    IReadOnlyList<string> DistributionPresetOptions { get; }
    (double DeliveryPerKwh, double CapacityPerAmp) GetDistributionPreset(string preset, int phases);
}
