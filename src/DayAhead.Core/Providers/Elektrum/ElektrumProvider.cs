using DayAhead.Core.Domain;
using DayAhead.Core.Models;

namespace DayAhead.Core.Providers.Elektrum;

/// <summary>
/// Built-in electricity provider for Elektrum (Latvia) .xlsx exports and Sadales tīkls distribution tariffs.
/// </summary>
public sealed class ElektrumProvider : IElectricityProvider
{
    public const string ProviderId = "elektrum-lv";

    public string Id => ProviderId;
    public string DisplayName => "Elektrum (Latvia)";
    public string CountryCode => "LV";
    public IUsageFileParser FileParser { get; } = new ElektrumExcelParser();
    public IBillCalculator BillCalculator { get; } = new ElektrumBillCalculator();
    public IReadOnlyList<string> DistributionPresetOptions { get; } = ["Pamata-1", "Speciālais-1", "Custom"];

    public BillingSettings CreateDefaultBillingSettings() => CreateDefaultSettings();

    public (double DeliveryPerKwh, double CapacityPerAmp) GetDistributionPreset(string preset, int phases)
        => GetSadalesTiklsPreset(preset, phases);

    public static (double DeliveryPerKwh, double CapacityPerAmp) GetSadalesTiklsPreset(string preset, int phases)
    {
        bool isThreePhase = phases >= 3;
        return preset switch
        {
            "Speciālais-1" => (0.07925, isThreePhase ? 0.37 : 0.16),
            _ => (0.03962, isThreePhase ? 0.82 : 0.34)
        };
    }

    public static BillingSettings CreateDefaultSettings() => new()
    {
        ProviderId = ProviderId,
        PrimaryProductId = "dinamiskais",
        Phases = 1,
        Amperage = 16,
        DistributionTariffPreset = "Pamata-1",
        DistributionDeliveryEurPerKwh = 0.03962,
        CapacityRatePerAmpEur = 0.34,
        VatRatePercent = 21.0,
        Products =
        [
            new ElectricityProduct
            {
                Id = "dinamiskais",
                Name = "Elektrum Dinamiskais",
                PricingKind = ProductPricingKind.Spot,
                IsEnabledForComparison = true,
                ColorHex = "#1791E8",
                RatePeriods =
                [
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 0,
                        TradingFeeEurPerKwh = 0.00000,
                        MonthlyFeeEur = 2.07,
                        Notes = "0–49.99 kWh: €2.50/mo incl. VAT, €0 trading fee"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 50,
                        TradingFeeEurPerKwh = 0.01238,
                        MonthlyFeeEur = 1.65,
                        Notes = "50–149.99 kWh: €2.00/mo + €0.01498/kWh incl. VAT"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 150,
                        TradingFeeEurPerKwh = 0.01238,
                        MonthlyFeeEur = 1.24,
                        Notes = "150–399.99 kWh: €1.50/mo + €0.01498/kWh incl. VAT"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        MinKwh = 400,
                        TradingFeeEurPerKwh = 0.01238,
                        MonthlyFeeEur = 0.83,
                        Notes = "400+ kWh: €1.00/mo + €0.01498/kWh incl. VAT"
                    }
                ]
            },
            new ElectricityProduct
            {
                Id = "izdevigais",
                Name = "Elektrum Izdevīgais",
                PricingKind = ProductPricingKind.Fixed,
                IsEnabledForComparison = true,
                ColorHex = "#12B886",
                RatePeriods =
                [
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        FixedPriceEurPerKwh = 0.11710,
                        MonthlyFeeEur = 0.83,
                        Notes = "Default estimate (~€0.1417/kWh, €1.00/mo incl. VAT) — edit to match offer"
                    },
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2026-07",
                        FixedPriceEurPerKwh = 0.12210,
                        MonthlyFeeEur = 0.83,
                        Notes = "Default H2 2026 estimate (~€0.1477/kWh incl. VAT) — edit as needed"
                    }
                ]
            },
            new ElectricityProduct
            {
                Id = "stabilais",
                Name = "Elektrum Stabilais",
                PricingKind = ProductPricingKind.Fixed,
                IsEnabledForComparison = true,
                ColorHex = "#DFA638",
                RatePeriods =
                [
                    new ProductRatePeriod
                    {
                        EffectiveFrom = "2025-01",
                        FixedPriceEurPerKwh = 0.12500,
                        MonthlyFeeEur = 1.65,
                        Notes = "Default estimate (~€0.1513/kWh, €2.00/mo incl. VAT) — edit to match offer"
                    }
                ]
            }
        ]
    };
}
