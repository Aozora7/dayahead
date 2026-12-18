using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using DayAhead.Core.Models;

namespace DayAhead.Core.Providers.Elektrum;

/// <summary>
/// Reads electricity usage intervals from the second worksheet of Elektrum .xlsx exports
/// using pure OpenXML (ZipArchive + XDocument) with zero external dependencies.
/// </summary>
public sealed class ElektrumExcelParser : IUsageFileParser
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    private static readonly string[] DateFormats =
    [
        "dd.MM.yyyy HH:mm",
        "dd.MM.yyyy HH:mm:ss",
        "dd.MM.yyyy H:mm",
        "yyyy-MM-dd HH:mm",
        "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-ddTHH:mm:ss"
    ];

    public string ProviderId => ElektrumProvider.ProviderId;
    public string DisplayName => "Elektrum Latvia (.xlsx)";
    public IReadOnlyList<string> SupportedExtensions { get; } = [".xlsx"];

    public bool CanParseExtension(string filePath)
        => string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase);

    UsageParseResult IUsageFileParser.ParseFile(string filePath) => ParseFile(filePath);
    UsageParseResult IUsageFileParser.ParseStream(Stream stream, string filePath) => ParseStream(stream, filePath);

    public static UsageParseResult ParseFile(string filePath)
    {
        if (!File.Exists(filePath))
            return new UsageParseResult(false, null, "File does not exist.");

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return ParseStream(stream, filePath);
        }
        catch (InvalidDataException)
        {
            return new UsageParseResult(false, null, "Not a valid .xlsx archive.");
        }
        catch (Exception ex)
        {
            return new UsageParseResult(false, null, $"Failed to read file: {ex.Message}");
        }
    }

    public static UsageParseResult ParseStream(Stream xlsxStream, string filePath)
    {
        using var zip = new ZipArchive(xlsxStream, ZipArchiveMode.Read, leaveOpen: true);

        var secondSheetPath = ResolveSecondWorksheetPath(zip);
        if (secondSheetPath is null)
            return new UsageParseResult(false, null, "Workbook does not have a second worksheet.");

        var sheetEntry = zip.GetEntry(secondSheetPath);
        if (sheetEntry is null)
            return new UsageParseResult(false, null, $"Second worksheet entry '{secondSheetPath}' not found.");

        var sharedStrings = ReadSharedStrings(zip);

        XDocument sheetDoc;
        using (var s = sheetEntry.Open())
        {
            sheetDoc = XDocument.Load(s);
        }

        var rows = sheetDoc.Descendants(MainNs + "sheetData").Elements(MainNs + "row").ToList();
        if (rows.Count == 0)
            return new UsageParseResult(false, null, "Second worksheet is empty.");

        // Locate header row and column letters
        ColumnMap? columns = null;
        int headerRowIndex = -1;

        int scanLimit = Math.Min(rows.Count, 20);
        for (int i = 0; i < scanLimit; i++)
        {
            var cells = ReadRowCells(rows[i], sharedStrings);
            var candidate = TryMapColumns(cells);
            if (candidate is not null)
            {
                columns = candidate;
                headerRowIndex = i;
                break;
            }
        }

        if (columns is null)
            return new UsageParseResult(false, null, "Second worksheet does not match Elektrum usage format (expected date, kWh, price, cost columns).");

        var rawRows = new List<(DateTime TimestampEnd, string Eic, double Kwh, double Price, double Cost)>();
        double? reportedTotalKwh = null;
        double? reportedTotalCost = null;
        double? reportedAvgPrice = null;

        for (int i = headerRowIndex + 1; i < rows.Count; i++)
        {
            var cells = ReadRowCells(rows[i], sharedStrings);
            if (cells.Count == 0)
                continue;

            cells.TryGetValue(columns.DateCol, out var dateText);
            dateText = dateText?.Trim() ?? string.Empty;

            if (dateText.Equals("Kopsumma", StringComparison.OrdinalIgnoreCase) ||
                dateText.Equals("Total", StringComparison.OrdinalIgnoreCase))
            {
                if (cells.TryGetValue(columns.KwhCol, out var tk) && TryParseDouble(tk, out var totalKwh))
                    reportedTotalKwh = totalKwh;
                if (cells.TryGetValue(columns.CostCol, out var tc) && TryParseDouble(tc, out var totalCost))
                    reportedTotalCost = totalCost;
                continue;
            }

            if (dateText.Contains("Cena", StringComparison.OrdinalIgnoreCase) ||
                dateText.Contains("Average", StringComparison.OrdinalIgnoreCase))
            {
                if (cells.TryGetValue(columns.CostCol, out var ap) && TryParseDouble(ap, out var avgPrice))
                    reportedAvgPrice = avgPrice;
                continue;
            }

            if (!TryParseDateTime(dateText, out var timestampEnd))
                continue;

            if (!cells.TryGetValue(columns.KwhCol, out var kwhText) || !TryParseDouble(kwhText, out var kwh))
                continue;

            if (!cells.TryGetValue(columns.PriceCol, out var priceText) || !TryParseDouble(priceText, out var price))
                continue;

            double cost;
            if (cells.TryGetValue(columns.CostCol, out var costText) && TryParseDouble(costText, out var parsedCost))
                cost = parsedCost;
            else
                cost = kwh * price;

            string eic = columns.EicCol is not null && cells.TryGetValue(columns.EicCol, out var eicText)
                ? eicText.Trim()
                : string.Empty;

            rawRows.Add((timestampEnd, eic, kwh, price, cost));
        }

        if (rawRows.Count == 0)
            return new UsageParseResult(false, null, "No valid electricity usage rows found on the second worksheet.");

        int intervalMinutes = DetectIntervalMinutes(rawRows);
        var intervals = new List<UsageInterval>(rawRows.Count);
        foreach (var r in rawRows)
        {
            var periodStart = r.TimestampEnd.AddMinutes(-intervalMinutes);
            intervals.Add(new UsageInterval(
                PeriodStart: periodStart,
                PeriodEnd: r.TimestampEnd,
                DurationMinutes: intervalMinutes,
                ObjectEic: r.Eic,
                ConsumptionKwh: r.Kwh,
                SpotPriceEurPerKwh: r.Price,
                CalculatedCostEur: r.Cost));
        }

        // Determine canonical month key from the majority of interval PeriodStart values
        string monthKey = intervals
            .GroupBy(i => i.MonthKey)
            .OrderByDescending(g => g.Count())
            .First().Key;

        string displayLabel = FormatMonthLabel(monthKey);
        string objectEic = intervals.Select(i => i.ObjectEic).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? string.Empty;

        var monthlyFile = new MonthlyUsageFile(
            FilePath: filePath,
            FileName: Path.GetFileName(filePath),
            MonthKey: monthKey,
            DisplayLabel: displayLabel,
            ObjectEic: objectEic,
            IntervalMinutes: intervalMinutes,
            Intervals: intervals,
            ReportedTotalKwh: reportedTotalKwh,
            ReportedTotalCostEur: reportedTotalCost,
            ReportedAveragePriceEurPerKwh: reportedAvgPrice,
            ProviderId: ElektrumProvider.ProviderId);

        return new UsageParseResult(true, monthlyFile, null);
    }

    private static string? ResolveSecondWorksheetPath(ZipArchive zip)
    {
        var wbEntry = zip.GetEntry("xl/workbook.xml");
        if (wbEntry is null)
            return null;

        XDocument wbDoc;
        using (var s = wbEntry.Open())
        {
            wbDoc = XDocument.Load(s);
        }

        var sheets = wbDoc.Descendants(MainNs + "sheet").ToList();
        if (sheets.Count < 2)
            return null;

        var secondSheet = sheets[1];
        var relId = secondSheet.Attribute(RelNs + "id")?.Value;
        if (string.IsNullOrEmpty(relId))
            return "xl/worksheets/sheet2.xml";

        var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (relsEntry is null)
            return "xl/worksheets/sheet2.xml";

        XDocument relsDoc;
        using (var s = relsEntry.Open())
        {
            relsDoc = XDocument.Load(s);
        }

        var target = relsDoc.Descendants(PkgRelNs + "Relationship")
            .FirstOrDefault(r => string.Equals(r.Attribute("Id")?.Value, relId, StringComparison.Ordinal))
            ?.Attribute("Target")?.Value;

        if (string.IsNullOrEmpty(target))
            return "xl/worksheets/sheet2.xml";

        target = target.Replace('\\', '/');
        if (target.StartsWith('/'))
            return target.TrimStart('/');
        if (target.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
            return target;
        return "xl/" + target;
    }

    private static List<string> ReadSharedStrings(ZipArchive zip)
    {
        var list = new List<string>();
        var entry = zip.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
            return list;

        using var s = entry.Open();
        var doc = XDocument.Load(s);
        foreach (var si in doc.Descendants(MainNs + "si"))
        {
            var text = string.Concat(si.Descendants(MainNs + "t").Select(t => t.Value));
            list.Add(text);
        }
        return list;
    }

    private static Dictionary<string, string> ReadRowCells(XElement row, List<string> sharedStrings)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var cell in row.Elements(MainNs + "c"))
        {
            var cellRef = cell.Attribute("r")?.Value;
            if (string.IsNullOrEmpty(cellRef))
                continue;

            var col = ExtractColumnLetters(cellRef);
            var type = cell.Attribute("t")?.Value;

            string value;
            if (type == "inlineStr")
            {
                value = string.Concat(cell.Descendants(MainNs + "t").Select(t => t.Value));
            }
            else
            {
                var raw = cell.Element(MainNs + "v")?.Value ?? string.Empty;
                if (type == "s" && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)
                    && idx >= 0 && idx < sharedStrings.Count)
                {
                    value = sharedStrings[idx];
                }
                else
                {
                    value = raw;
                }
            }

            map[col] = value;
        }
        return map;
    }

    private static string ExtractColumnLetters(string cellRef)
    {
        int i = 0;
        while (i < cellRef.Length && char.IsLetter(cellRef[i]))
            i++;
        return cellRef[..i];
    }

    private sealed record ColumnMap(string? EicCol, string DateCol, string KwhCol, string PriceCol, string CostCol);

    private static ColumnMap? TryMapColumns(Dictionary<string, string> cells)
    {
        string? eicCol = null;
        string? dateCol = null;
        string? kwhCol = null;
        string? priceCol = null;
        string? costCol = null;

        foreach (var (col, rawVal) in cells)
        {
            var val = rawVal.Trim();
            if (string.IsNullOrEmpty(val))
                continue;

            if (val.Contains("EIC", StringComparison.OrdinalIgnoreCase) ||
                val.Contains("Objekt", StringComparison.OrdinalIgnoreCase))
            {
                eicCol = col;
            }
            else if (val.Contains("Datums", StringComparison.OrdinalIgnoreCase) ||
                     val.Contains("Date", StringComparison.OrdinalIgnoreCase))
            {
                dateCol = col;
            }
            else if (val.Contains("kWh", StringComparison.OrdinalIgnoreCase) ||
                     val.Contains("Patēriņš", StringComparison.OrdinalIgnoreCase) ||
                     val.Contains("Consumption", StringComparison.OrdinalIgnoreCase))
            {
                kwhCol = col;
            }
            else if (val.Contains("cena", StringComparison.OrdinalIgnoreCase) ||
                     val.Contains("price", StringComparison.OrdinalIgnoreCase))
            {
                priceCol = col;
            }
            else if (val.Contains("maksa", StringComparison.OrdinalIgnoreCase) ||
                     val.Contains("cost", StringComparison.OrdinalIgnoreCase) ||
                     val.Contains("charge", StringComparison.OrdinalIgnoreCase))
            {
                costCol = col;
            }
        }

        if (dateCol is not null && kwhCol is not null && priceCol is not null && costCol is not null)
            return new ColumnMap(eicCol, dateCol, kwhCol, priceCol, costCol);

        return null;
    }

    private static bool TryParseDateTime(string text, out DateTime result)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            result = default;
            return false;
        }

        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
            return true;

        // Excel OADate serial fallback (only plausible modern dates: 2000-01-01 to 2100-01-01)
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double oaDate)
            && oaDate >= 36526 && oaDate <= 73050)
        {
            try
            {
                result = DateTime.FromOADate(oaDate);
                return true;
            }
            catch
            {
                // ignore
            }
        }

        result = default;
        return false;
    }

    private static bool TryParseDouble(string? text, out double value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0;
            return false;
        }

        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return true;

        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static int DetectIntervalMinutes(List<(DateTime TimestampEnd, string Eic, double Kwh, double Price, double Cost)> rows)
    {
        var diffs = new List<int>();
        for (int i = 1; i < Math.Min(rows.Count, 20); i++)
        {
            int mins = (int)Math.Round((rows[i].TimestampEnd - rows[i - 1].TimestampEnd).TotalMinutes);
            if (mins is > 0 and <= 120)
                diffs.Add(mins);
        }

        if (diffs.Count == 0)
            return 15;

        return diffs.GroupBy(d => d).OrderByDescending(g => g.Count()).First().Key;
    }

    public static string FormatMonthLabel(string monthKey)
    {
        if (DateTime.TryParseExact(monthKey + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("MMM yyyy", CultureInfo.InvariantCulture);
        return monthKey;
    }
}
