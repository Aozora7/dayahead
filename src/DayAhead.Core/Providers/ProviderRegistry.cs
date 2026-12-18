using DayAhead.Core.Providers.Elektrum;

namespace DayAhead.Core.Providers;

/// <summary>
/// Registry of configured electricity providers used for parsing usage exports and selecting billing calculators.
/// </summary>
public sealed class ProviderRegistry
{
    public IReadOnlyList<IElectricityProvider> Providers { get; }
    public IElectricityProvider DefaultProvider { get; }
    public IReadOnlyList<string> AllSupportedExtensions { get; }

    public ProviderRegistry(IEnumerable<IElectricityProvider> providers)
    {
        var list = providers.ToList();
        if (list.Count == 0)
            throw new ArgumentException("At least one electricity provider must be registered.", nameof(providers));

        Providers = list;
        DefaultProvider = list[0];
        AllSupportedExtensions = list
            .SelectMany(p => p.FileParser.SupportedExtensions)
            .Select(ext => ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static ProviderRegistry CreateDefault() => new([new ElektrumProvider()]);

    public IElectricityProvider GetProvider(string? providerId)
    {
        if (string.IsNullOrWhiteSpace(providerId))
            return DefaultProvider;

        return Providers.FirstOrDefault(p => string.Equals(p.Id, providerId, StringComparison.OrdinalIgnoreCase))
            ?? DefaultProvider;
    }

    public UsageParseResult ParseFile(string filePath)
    {
        var candidates = Providers
            .Where(p => p.FileParser.CanParseExtension(filePath))
            .ToList();

        if (candidates.Count == 0)
        {
            var ext = Path.GetExtension(filePath);
            return new UsageParseResult(
                false,
                null,
                string.IsNullOrEmpty(ext)
                    ? "Unsupported file without an extension."
                    : $"Unsupported file extension '{ext}'.");
        }

        string? firstError = null;
        foreach (var provider in candidates)
        {
            var result = provider.FileParser.ParseFile(filePath);
            if (result.Success && result.Data is not null)
            {
                var data = string.Equals(result.Data.ProviderId, provider.Id, StringComparison.OrdinalIgnoreCase)
                    ? result.Data
                    : result.Data with { ProviderId = provider.Id };
                return new UsageParseResult(true, data, null);
            }

            firstError ??= result.ErrorReason;
        }

        return new UsageParseResult(false, null, firstError ?? "Unrecognized file format.");
    }
}
