using Elektrum.Core.Models;

namespace Elektrum.Core.Parsing;

/// <summary>
/// Scans a directory for Excel files matching the Elektrum format and returns them sorted chronologically.
/// </summary>
public static class ElektrumDirectoryLoader
{
    public static DirectoryLoadResult LoadDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return new DirectoryLoadResult(
                directoryPath ?? string.Empty,
                [],
                [new SkippedFileInfo(directoryPath ?? "(none)", "Directory does not exist.")]);
        }

        var months = new List<MonthlyUsageFile>();
        var skipped = new List<SkippedFileInfo>();

        var files = Directory.EnumerateFiles(directoryPath, "*.xlsx", SearchOption.TopDirectoryOnly)
            .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            // Ignore temporary Excel lock files
            if (fileName.StartsWith("~$", StringComparison.Ordinal))
                continue;

            var result = ElektrumExcelParser.ParseFile(file);
            if (result.Success && result.Data is not null)
            {
                months.Add(result.Data);
            }
            else
            {
                skipped.Add(new SkippedFileInfo(fileName, result.ErrorReason ?? "Unrecognized format."));
            }
        }

        months.Sort((a, b) =>
        {
            int cmp = string.Compare(a.MonthKey, b.MonthKey, StringComparison.Ordinal);
            return cmp != 0 ? cmp : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
        });

        return new DirectoryLoadResult(directoryPath, months, skipped);
    }
}
