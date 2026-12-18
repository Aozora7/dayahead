using DayAhead.Core.Models;
using DayAhead.Core.Providers;

namespace DayAhead.Core.Parsing;

/// <summary>
/// Loads electricity usage exports from files, directories, or mixed drag-and-drop paths
/// using the registered <see cref="ProviderRegistry"/> and returns them sorted chronologically.
/// </summary>
public sealed class UsageFileLoader
{
    private readonly ProviderRegistry _registry;

    public UsageFileLoader() : this(ProviderRegistry.CreateDefault())
    {
    }

    public UsageFileLoader(ProviderRegistry registry)
    {
        _registry = registry;
    }

    public UsageLoadResult LoadDirectory(string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath))
        {
            return new UsageLoadResult(
                [],
                [new SkippedFileInfo(directoryPath ?? "(none)", "Directory does not exist.")]);
        }

        return LoadPaths([directoryPath]);
    }

    public UsageLoadResult LoadFiles(IEnumerable<string> filePaths)
    {
        var months = new List<MonthlyUsageFile>();
        var skipped = new List<SkippedFileInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawPath in filePaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            var fullPath = Path.GetFullPath(rawPath);
            if (!seen.Add(fullPath))
                continue;

            var fileName = Path.GetFileName(fullPath);
            if (fileName.StartsWith("~$", StringComparison.Ordinal))
                continue;

            if (!File.Exists(fullPath))
            {
                skipped.Add(new SkippedFileInfo(fileName, "File does not exist."));
                continue;
            }

            var result = _registry.ParseFile(fullPath);
            if (result.Success && result.Data is not null)
            {
                months.Add(result.Data);
            }
            else
            {
                skipped.Add(new SkippedFileInfo(fileName, result.ErrorReason ?? "Unrecognized format."));
            }
        }

        SortMonthsChronologically(months);
        return new UsageLoadResult(months, skipped);
    }

    public UsageLoadResult LoadPaths(IEnumerable<string> paths)
    {
        var candidateFiles = new List<string>();
        var preSkipped = new List<SkippedFileInfo>();
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var supportedExtensions = new HashSet<string>(_registry.AllSupportedExtensions, StringComparer.OrdinalIgnoreCase);

        foreach (var rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            var fullPath = Path.GetFullPath(rawPath);
            if (Directory.Exists(fullPath))
            {
                if (!seenDirs.Add(fullPath))
                    continue;

                var dirFiles = Directory.EnumerateFiles(fullPath, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f => supportedExtensions.Contains(Path.GetExtension(f)))
                    .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);

                candidateFiles.AddRange(dirFiles);
            }
            else if (File.Exists(fullPath))
            {
                candidateFiles.Add(fullPath);
            }
            else
            {
                preSkipped.Add(new SkippedFileInfo(Path.GetFileName(fullPath), "Path does not exist."));
            }
        }

        var fileResult = LoadFiles(candidateFiles);
        if (preSkipped.Count == 0)
            return fileResult;

        var combinedSkipped = new List<SkippedFileInfo>(preSkipped.Count + fileResult.SkippedFiles.Count);
        combinedSkipped.AddRange(preSkipped);
        combinedSkipped.AddRange(fileResult.SkippedFiles);
        return new UsageLoadResult(fileResult.Months, combinedSkipped);
    }

    private static void SortMonthsChronologically(List<MonthlyUsageFile> months)
    {
        months.Sort((a, b) =>
        {
            int cmp = string.Compare(a.MonthKey, b.MonthKey, StringComparison.Ordinal);
            return cmp != 0 ? cmp : string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase);
        });
    }
}
