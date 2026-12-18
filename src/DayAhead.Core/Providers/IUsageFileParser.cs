using DayAhead.Core.Models;

namespace DayAhead.Core.Providers;

public sealed record UsageParseResult(
    bool Success,
    MonthlyUsageFile? Data,
    string? ErrorReason);

/// <summary>
/// Parses electricity usage export files for a specific electricity provider format.
/// </summary>
public interface IUsageFileParser
{
    string ProviderId { get; }
    string DisplayName { get; }
    IReadOnlyList<string> SupportedExtensions { get; }
    bool CanParseExtension(string filePath);
    UsageParseResult ParseFile(string filePath);
    UsageParseResult ParseStream(Stream stream, string filePath);
}
