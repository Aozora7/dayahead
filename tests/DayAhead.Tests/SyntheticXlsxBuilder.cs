using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace DayAhead.Tests;

/// <summary>
/// Creates minimal valid OpenXML .xlsx archives for testing without external dependencies or personal data.
/// </summary>
internal static class SyntheticXlsxBuilder
{
    public static void WriteElektrumWorkbook(
        string filePath,
        IReadOnlyList<(string TimestampEnd, double Kwh, double Price, double Cost)> rows,
        double? reportedTotalKwh = null,
        double? reportedTotalCost = null,
        double? reportedAvgPrice = null,
        bool includeSecondSheet = true,
        bool validHeaders = true)
    {
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        WriteEntry(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);

        WriteEntry(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);

        var sheet2Decl = includeSecondSheet
            ? """<sheet name="Detalizēts cenas aprēķins" sheetId="2" r:id="rId2"/>"""
            : string.Empty;

        WriteEntry(zip, "xl/workbook.xml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                      xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="Kopsavilkums" sheetId="1" r:id="rId1"/>
                {sheet2Decl}
              </sheets>
            </workbook>
            """);

        WriteEntry(zip, "xl/_rels/workbook.xml.rels", """
            <?xml version="1.0" encoding="UTF-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet2.xml"/>
            </Relationships>
            """);

        WriteEntry(zip, "xl/worksheets/sheet1.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData/>
            </worksheet>
            """);

        if (includeSecondSheet)
        {
            var sb = new StringBuilder();
            sb.AppendLine("""<?xml version="1.0" encoding="UTF-8"?>""");
            sb.AppendLine("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
            sb.AppendLine("""<row r="1"><c r="A1" t="inlineStr"><is><t>Objekti</t></is></c></row>""");

            if (validHeaders)
            {
                sb.AppendLine("""
                    <row r="3">
                      <c r="A3" t="inlineStr"><is><t>Objekta EIC</t></is></c>
                      <c r="B3" t="inlineStr"><is><t>Datums, laiks</t></is></c>
                      <c r="C3" t="inlineStr"><is><t>Patēriņš, kWh</t></is></c>
                      <c r="D3" t="inlineStr"><is><t>NPS biržas cena</t></is></c>
                      <c r="E3" t="inlineStr"><is><t>Aprēķinātā maksa</t></is></c>
                    </row>
                    """);
            }
            else
            {
                sb.AppendLine("""
                    <row r="3">
                      <c r="A3" t="inlineStr"><is><t>Column1</t></is></c>
                      <c r="B3" t="inlineStr"><is><t>Column2</t></is></c>
                    </row>
                    """);
            }

            int rowNum = 4;
            foreach (var (ts, kwh, price, cost) in rows)
            {
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    """<row r="{0}"><c r="A{0}" t="inlineStr"><is><t>TEST-EIC-001</t></is></c><c r="B{0}" t="inlineStr"><is><t>{1}</t></is></c><c r="C{0}"><v>{2}</v></c><c r="D{0}"><v>{3}</v></c><c r="E{0}"><v>{4}</v></c></row>""",
                    rowNum, ts, kwh, price, cost);
                sb.AppendLine();
                rowNum++;
            }

            if (reportedTotalKwh.HasValue || reportedTotalCost.HasValue)
            {
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    """<row r="{0}"><c r="B{0}" t="inlineStr"><is><t>Kopsumma</t></is></c><c r="C{0}"><v>{1}</v></c><c r="E{0}"><v>{2}</v></c></row>""",
                    rowNum, reportedTotalKwh ?? 0, reportedTotalCost ?? 0);
                sb.AppendLine();
                rowNum++;
            }

            if (reportedAvgPrice.HasValue)
            {
                sb.AppendFormat(
                    CultureInfo.InvariantCulture,
                    """<row r="{0}"><c r="B{0}" t="inlineStr"><is><t>Cena bez tirdzniecības pakalpojuma</t></is></c><c r="E{0}"><v>{1}</v></c></row>""",
                    rowNum, reportedAvgPrice.Value);
                sb.AppendLine();
            }

            sb.AppendLine("</sheetData></worksheet>");
            WriteEntry(zip, "xl/worksheets/sheet2.xml", sb.ToString());
        }
    }

    private static void WriteEntry(ZipArchive zip, string path, string content)
    {
        var entry = zip.CreateEntry(path);
        using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
        sw.Write(content);
    }
}
