using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Elektrum.App.Controls;
using Elektrum.Core.Models;

namespace Elektrum.App.ViewModels;

public sealed partial class EditableRatePeriodViewModel : ObservableObject
{
    [ObservableProperty] private string _effectiveFrom = "2025-01";
    [ObservableProperty] private string _minKwhText = "0";
    [ObservableProperty] private string _fixedPriceText = "0.00000";
    [ObservableProperty] private string _tradingFeeText = "0.00000";
    [ObservableProperty] private string _monthlyFeeText = "0.00";
    [ObservableProperty] private string _notes = string.Empty;

    public static EditableRatePeriodViewModel FromModel(ProductRatePeriod m) => new()
    {
        EffectiveFrom = m.EffectiveFrom,
        MinKwhText = m.MinKwh.ToString("0.##", CultureInfo.InvariantCulture),
        FixedPriceText = m.FixedPriceEurPerKwh.ToString("0.00000", CultureInfo.InvariantCulture),
        TradingFeeText = m.TradingFeeEurPerKwh.ToString("0.00000", CultureInfo.InvariantCulture),
        MonthlyFeeText = m.MonthlyFeeEur.ToString("0.00", CultureInfo.InvariantCulture),
        Notes = m.Notes
    };

    public ProductRatePeriod ToModel() => new()
    {
        EffectiveFrom = string.IsNullOrWhiteSpace(EffectiveFrom) ? "2025-01" : EffectiveFrom.Trim(),
        MinKwh = Math.Max(0, ParseDouble(MinKwhText)),
        FixedPriceEurPerKwh = ParseDouble(FixedPriceText),
        TradingFeeEurPerKwh = ParseDouble(TradingFeeText),
        MonthlyFeeEur = ParseDouble(MonthlyFeeText),
        Notes = Notes?.Trim() ?? string.Empty
    };

    private static double ParseDouble(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var norm = text.Trim().Replace(',', '.');
        return double.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) ? val : 0;
    }
}

public sealed partial class EditableProductViewModel : ObservableObject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];

    [ObservableProperty] private string _name = string.Empty;
    [ObservableProperty] private int _pricingKindIndex; // 0 = Spot, 1 = Fixed
    [ObservableProperty] private bool _isEnabledForComparison = true;
    [ObservableProperty] private string _colorHex = "#1791E8";

    public ObservableCollection<EditableRatePeriodViewModel> RatePeriods { get; } = [];

    public bool IsSpot => PricingKindIndex == 0;
    public bool IsFixed => PricingKindIndex == 1;
    public string PricingBadge => IsSpot ? "Spot" : "Fixed";
    public IBrush ColorBrush => ChartHelpers.ParseBrush(ColorHex);

    partial void OnPricingKindIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsSpot));
        OnPropertyChanged(nameof(IsFixed));
        OnPropertyChanged(nameof(PricingBadge));
    }

    public static EditableProductViewModel FromModel(ElectricityProduct m)
    {
        var vm = new EditableProductViewModel
        {
            Id = m.Id,
            Name = m.Name,
            PricingKindIndex = m.PricingKind == ProductPricingKind.Spot ? 0 : 1,
            IsEnabledForComparison = m.IsEnabledForComparison,
            ColorHex = string.IsNullOrWhiteSpace(m.ColorHex) ? "#1791E8" : m.ColorHex
        };

        foreach (var rp in m.RatePeriods.OrderBy(r => r.EffectiveFrom, StringComparer.Ordinal).ThenBy(r => r.MinKwh))
        {
            vm.RatePeriods.Add(EditableRatePeriodViewModel.FromModel(rp));
        }

        if (vm.RatePeriods.Count == 0)
        {
            vm.RatePeriods.Add(new EditableRatePeriodViewModel());
        }

        return vm;
    }

    public ElectricityProduct ToModel() => new()
    {
        Id = Id,
        Name = string.IsNullOrWhiteSpace(Name) ? "Unnamed Product" : Name.Trim(),
        PricingKind = PricingKindIndex == 0 ? ProductPricingKind.Spot : ProductPricingKind.Fixed,
        IsEnabledForComparison = IsEnabledForComparison,
        ColorHex = ColorHex,
        RatePeriods = RatePeriods
            .Select(r => r.ToModel())
            .OrderBy(r => r.EffectiveFrom, StringComparer.Ordinal)
            .ThenBy(r => r.MinKwh)
            .ToList()
    };

    public override string ToString() => Name;
}

public sealed record ProductComparisonDisplayRow(
    string ProductName,
    string PricingType,
    bool IsPrimary,
    IBrush ColorBrush,
    string ElectricityText,
    string DistributionText,
    string FeesText,
    string SubtotalText,
    string VatText,
    string TotalInclVatText,
    string EffectiveRateText,
    string DifferenceText,
    IBrush DifferenceBrush);

public sealed record InvoiceLineDisplayRow(
    string Section,
    string Description,
    string QuantityText,
    string RateText,
    string AmountText,
    bool IsSubtotal = false);
