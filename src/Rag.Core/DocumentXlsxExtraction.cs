using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
namespace Rag.Core;

/// <summary>Bounded, literal OOXML reader. No Excel automation, formula engine or network client.</summary>
internal static class DocumentXlsxExtraction
{
    internal const string Extractor = "xlsx-literal-rows/1", Version = "document-xlsx-corpus/1";
    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const int MaxXml = 2 * 1024 * 1024, MaxExpanded = 8 * 1024 * 1024;
    private sealed class Rejected(string code) : Exception { internal string Code => code; }
    private sealed record Cell(string Address, string Kind, string Value, string Format);
    private sealed record Row(string Sheet, string Part, int Number, List<Cell> Header, List<Cell> Cells);
    private sealed record Book(List<Row> Rows, int Sheets);
    internal static string? ValidateContent(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        try { Parse(bytes, token); return null; }
        catch (OperationCanceledException) { throw; }
        catch (Rejected ex) { return ex.Code; }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or FormatException or OverflowException or ArgumentException)
        { return "XLSX_INVALID_PACKAGE"; }
    }
    internal static string ReportHash(IEnumerable<DocumentSegment> segments) =>
        Wire.Hash(Wire.Encode(segments.Select(s => new { s.Location.Xlsx, s.Sha256 }).ToList()));
    internal static DocumentXlsxExtractionResult Extract(string sourceId, string unitPath, ReadOnlyMemory<byte> bytes,
        string expectedSourceSha256, DocumentCorpusSpec spec, CancellationToken token)
    {
        DocumentXlsxExtractionResult Fail(string code) => new(DocumentTextState.UnsupportedXlsx, [], null, code);
        token.ThrowIfCancellationRequested();
        if (bytes.Length > spec.MaxFileBytes || spec.MaxSegments is < 1 or > 5000
            || spec.MaxSegmentBytes is < 128 or > 8192 || spec.MaxTotalBytes is < 1 or > 4194304)
            return Fail("XLSX_BUDGET_EXCEEDED");
        if (spec.XlsxExtractor != Extractor || spec.PdfExtractor is not null || spec.CsvExtractor is not null
            || spec.DocxExtractor is not null || !Paths.SafeRelative(unitPath)
            || !unitPath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
            || spec.Units.Count != 1 || spec.Units[0] != unitPath) return Fail("XLSX_INVALID_PACKAGE");
        if (Convert.ToHexStringLower(SHA256.HashData(bytes.Span)) != expectedSourceSha256) return Fail("XLSX_SOURCE_HASH_MISMATCH");
        try
        {
            var book = Parse(bytes, token);
            var segments = new List<DocumentSegment>();
            long total = 0;
            foreach (var row in book.Rows)
            {
                token.ThrowIfCancellationRequested();
                var text = new StringBuilder().Append("Hoja: ").Append(row.Sheet).Append('\n');
                var range = "A" + row.Number + ":" + DocumentXlsxLocator.ColumnName(row.Header.Count) + row.Number;
                text.Append("Rango: ").Append(range).Append('\n');
                for (var i = 0; i < row.Cells.Count; i++)
                {
                    var cell = row.Cells[i];
                    text.Append(row.Header[i].Value).Append(" [").Append(cell.Address).Append(", ").Append(cell.Kind);
                    if (cell.Format.Length > 0) text.Append(", formato guardado: ").Append(cell.Format);
                    text.Append("]: ").Append(cell.Value).Append('\n');
                }
                var rendered = text.ToString().TrimEnd('\n');
                int length = Encoding.UTF8.GetByteCount(rendered);
                total = checked(total + length);
                Require(length <= spec.MaxSegmentBytes && total <= spec.MaxTotalBytes && segments.Count < spec.MaxSegments, "XLSX_BUDGET_EXCEEDED");
                var locator = new DocumentXlsxLocator(row.Sheet, row.Part, row.Number, row.Header.Count,
                    Wire.Hash(Wire.Encode(row.Header)), Wire.Hash(Wire.Encode(row.Cells)), length);
                segments.Add(new("", segments.Count, rendered, new(0, 0, null) { Xlsx = locator },
                    Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rendered))), ""));
            }
            var resource = Wire.Id("document-source-unit/1", sourceId, unitPath);
            return new(segments.Count == 0 ? DocumentTextState.Empty : DocumentTextState.Ready, segments,
                new(resource, Wire.Id(resource, expectedSourceSha256, Extractor), Extractor, ReportHash(segments), segments.Count, book.Sheets), null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Rejected ex) { return Fail(ex.Code); }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or FormatException or OverflowException or ArgumentException)
        { return Fail("XLSX_INVALID_PACKAGE"); }
    }
    private static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool value, string code = "XLSX_UNSUPPORTED_STRUCTURE")
    { if (!value) throw new Rejected(code); }
    private static Book Parse(ReadOnlyMemory<byte> input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Require(input.Length is > 0 and <= 1048576, "XLSX_BUDGET_EXCEEDED");
        using var stream = new MemoryStream(input.ToArray(), writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Require(zip.Entries.Count >= 5, "XLSX_INVALID_PACKAGE");
        Require(zip.Entries.Count <= 128, "XLSX_BUDGET_EXCEEDED");
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var caseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            string name = entry.FullName;
            Require(caseNames.Add(name) && !name.Contains('\\') && name.Split('/').All(p => p is not (".." or "." or "")), "XLSX_INVALID_PACKAGE");
            Require(Regex.IsMatch(name, @"\A(?:\[Content_Types\]\.xml|_rels/\.rels|docProps/(?:app|core)\.xml|xl/(?:workbook|styles|sharedStrings)\.xml|xl/_rels/workbook\.xml\.rels|xl/worksheets/sheet[1-8]\.xml|xl/worksheets/_rels/sheet[1-8]\.xml\.rels|xl/theme/theme1\.xml)\z"), "XLSX_UNSUPPORTED_STRUCTURE");
            Require((entry.ExternalAttributes & 0x400) == 0 && ((entry.ExternalAttributes >> 16) & 0xf000) != 0xa000, "XLSX_INVALID_PACKAGE");
            Require(entry.Length <= MaxXml && (expanded += entry.Length) <= MaxExpanded, "XLSX_BUDGET_EXCEEDED");
            using var source = entry.Open();
            using var output = new MemoryStream();
            var buffer = new byte[8192];
            int read;
            while ((read = source.Read(buffer)) != 0)
            {
                token.ThrowIfCancellationRequested();
                Require(output.Length + read <= entry.Length && output.Length + read <= MaxXml, "XLSX_BUDGET_EXCEEDED");
                output.Write(buffer, 0, read);
            }
            Require(output.Length == entry.Length, "XLSX_INVALID_PACKAGE");
            entries.Add(name, output.ToArray());
        }
        XDocument Xml(string part)
        {
            Require(entries.TryGetValue(part, out var bytes), "XLSX_INVALID_PACKAGE");
            using var data = new MemoryStream(bytes!, writable: false);
            using var reader = XmlReader.Create(data, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null, MaxCharactersInDocument = MaxXml, MaxCharactersFromEntities = 0 });
            return XDocument.Load(reader, LoadOptions.None);
        }
        foreach (var name in entries.Keys) _ = Xml(name); // Validate even unused parts.
        var contentTypes = Xml("[Content_Types].xml");
        Require(contentTypes.Root?.Name == XName.Get("Types", "http://schemas.openxmlformats.org/package/2006/content-types"), "XLSX_INVALID_PACKAGE");
        var workbookTypes = contentTypes.Root.Elements().Where(e => (string?)e.Attribute("PartName") == "/xl/workbook.xml").ToList();
        Require(workbookTypes.Count == 1 && (string?)workbookTypes[0].Attribute("ContentType")
            == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", "XLSX_INVALID_PACKAGE");
        Require(!contentTypes.Descendants().Attributes().Any(a => a.Value.Contains("macro", StringComparison.OrdinalIgnoreCase)
            || a.Value.Contains("externalLink", StringComparison.OrdinalIgnoreCase)), "XLSX_UNSUPPORTED_STRUCTURE");
        foreach (var name in entries.Keys.Where(n => n.EndsWith(".rels", StringComparison.Ordinal)))
            foreach (var rel in Relationships(name))
            {
                var target = (string?)rel.Attribute("Target") ?? "";
                Require((string?)rel.Attribute("TargetMode") is null or "Internal", "XLSX_EXTERNAL_REFERENCE");
                // A leading slash denotes a package part, never a host filesystem path.
                var relative = target.StartsWith('/') ? target[1..] : target;
                Require(relative.Length > 0 && !relative.Contains(':') && !relative.Contains('\\')
                    && relative.Split('/').All(p => p is not (".." or "." or "")), "XLSX_EXTERNAL_REFERENCE");
                var owner = name == "_rels/.rels" ? "" : name == "xl/_rels/workbook.xml.rels" ? "xl/" : "xl/worksheets/";
                Require(entries.ContainsKey(target.StartsWith('/') ? relative : owner + relative), "XLSX_INVALID_PACKAGE");
            }
        IEnumerable<XElement> Relationships(string part)
        {
            var root = Xml(part).Root;
            Require(root?.Name == P + "Relationships" && root.Elements().All(x => x.Name == P + "Relationship"), "XLSX_INVALID_PACKAGE");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rel in root!.Elements())
            {
                Require(ids.Add((string?)rel.Attribute("Id") ?? ""), "XLSX_INVALID_PACKAGE");
                var type = (string?)rel.Attribute("Type") ?? "";
                Require(type == R.NamespaceName + "/officeDocument" || type == R.NamespaceName + "/worksheet"
                    || type == R.NamespaceName + "/styles" || type == R.NamespaceName + "/sharedStrings"
                    || type == R.NamespaceName + "/theme" || type == R.NamespaceName + "/extended-properties"
                    || type == "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties",
                    "XLSX_UNSUPPORTED_STRUCTURE");
            }
            return root.Elements();
        }
        var roots = Xml("_rels/.rels");
        Require(roots.Root?.Name == P + "Relationships", "XLSX_INVALID_PACKAGE");
        var office = roots.Root!.Elements(P + "Relationship").Where(x => (string?)x.Attribute("Type") == R.NamespaceName + "/officeDocument").ToList();
        Require(office.Count == 1 && (string?)office[0].Attribute("Target") is "xl/workbook.xml" or "/xl/workbook.xml", "XLSX_INVALID_PACKAGE");
        var workbook = Xml("xl/workbook.xml");
        Require(workbook.Root?.Name == S + "workbook", "XLSX_INVALID_PACKAGE");
        Require(workbook.Root.Elements(S + "sheets").Count() == 1
            && !workbook.Root.Descendants(S + "definedName").Any(), "XLSX_UNSUPPORTED_STRUCTURE");
        var calendar = (string?)workbook.Root!.Element(S + "workbookPr")?.Attribute("date1904");
        Require(calendar is null or "0" or "1" or "true" or "false", "XLSX_INVALID_PACKAGE");
        bool date1904 = calendar is "1" or "true";
        var relations = Xml("xl/_rels/workbook.xml.rels").Root;
        Require(relations?.Name == P + "Relationships", "XLSX_INVALID_PACKAGE");
        var rels = new Dictionary<string, XElement>(StringComparer.Ordinal);
        foreach (var rel in relations!.Elements(P + "Relationship")) Require(rels.TryAdd((string?)rel.Attribute("Id") ?? "", rel), "XLSX_INVALID_PACKAGE");
        var strings = new List<string>();
        if (entries.ContainsKey("xl/sharedStrings.xml"))
        {
            var table = Xml("xl/sharedStrings.xml").Root;
            Require(table?.Name == S + "sst", "XLSX_INVALID_PACKAGE");
            foreach (var item in table!.Elements(S + "si"))
            { Require(strings.Count < 20000, "XLSX_BUDGET_EXCEEDED"); strings.Add(Text(item)); }
        }
        var custom = new Dictionary<int, string>();
        var styles = new List<int>();
        if (entries.ContainsKey("xl/styles.xml"))
        {
            var style = Xml("xl/styles.xml").Root;
            Require(style?.Name == S + "styleSheet", "XLSX_INVALID_PACKAGE");
            foreach (var fmt in style!.Element(S + "numFmts")?.Elements(S + "numFmt") ?? [])
            { Require(custom.Count < 256 && custom.TryAdd((int)fmt.Attribute("numFmtId")!, (string?)fmt.Attribute("formatCode") ?? ""), "XLSX_UNSUPPORTED_STRUCTURE"); }
            foreach (var xf in style.Element(S + "cellXfs")?.Elements(S + "xf") ?? [])
            { Require(styles.Count < 256, "XLSX_BUDGET_EXCEEDED"); styles.Add((int?)xf.Attribute("numFmtId") ?? 0); }
        }
        var sheets = workbook.Root!.Element(S + "sheets")?.Elements(S + "sheet").ToList() ?? [];
        Require(sheets.Count is >= 1 and <= 8, "XLSX_BUDGET_EXCEEDED");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheetIds = new HashSet<uint>();
        var parts = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Row>();
        foreach (var sheet in sheets)
        {
            token.ThrowIfCancellationRequested();
            string name = (string?)sheet.Attribute("name") ?? "", id = (string?)sheet.Attribute(R + "id") ?? "";
            Require(uint.TryParse((string?)sheet.Attribute("sheetId"), NumberStyles.None, CultureInfo.InvariantCulture, out var sheetId)
                && sheetId > 0 && sheetIds.Add(sheetId), "XLSX_INVALID_PACKAGE");
            Require(name.Length is >= 1 and <= 31 && name.All(c => !char.IsControl(c)) && names.Add(name)
                && ((string?)sheet.Attribute("state") is null or "visible"), "XLSX_UNSUPPORTED_STRUCTURE");
            Require(rels.TryGetValue(id, out var rel) && (string?)rel.Attribute("Type") == R.NamespaceName + "/worksheet", "XLSX_INVALID_PACKAGE");
            string targetPart = (string)rel!.Attribute("Target")!;
            string part = targetPart.StartsWith('/') ? targetPart[1..] : "xl/" + targetPart;
            Require(parts.Add(part), "XLSX_INVALID_PACKAGE");
            var document = Xml(part).Root;
            Require(document?.Name == S + "worksheet", "XLSX_INVALID_PACKAGE");
            Require(document.DescendantsAndSelf().All(x => x.Name.Namespace == S)
                && document.Elements(S + "sheetData").Count() == 1
                && document.Element(S + "sheetData")!.Elements().All(x => x.Name == S + "row"), "XLSX_UNSUPPORTED_STRUCTURE");
            Require(!document!.Descendants().Any(x => x.Name == S + "f" || x.Name == S + "mergeCells" || x.Name == S + "sheetProtection"
                || x.Name == S + "hyperlinks" || x.Name == S + "tableParts"
                || (string?)x.Attribute("hidden") is "1" or "true"), "XLSX_UNSUPPORTED_STRUCTURE");
            int previous = 0;
            List<Cell>? header = null;
            foreach (var row in document.Element(S + "sheetData")?.Elements(S + "row") ?? [])
            {
                token.ThrowIfCancellationRequested();
                Require(row.Elements().All(x => x.Name == S + "c"), "XLSX_UNSUPPORTED_STRUCTURE");
                int number = (int?)row.Attribute("r") ?? 0;
                Require(number > previous && number <= 5001, "XLSX_BUDGET_EXCEEDED"); previous = number;
                var cells = new Dictionary<int, Cell>();
                int lastColumn = 0;
                foreach (var cell in row.Elements(S + "c"))
                {
                    Require(cell.Elements().All(x => x.Name == S + "v" || x.Name == S + "is")
                        && cell.Elements(S + "v").Count() <= 1 && cell.Elements(S + "is").Count() <= 1,
                        "XLSX_UNSUPPORTED_STRUCTURE");
                    string address = (string?)cell.Attribute("r") ?? "";
                    var match = Regex.Match(address, @"\A([A-Z]{1,2})([1-9][0-9]{0,3})\z");
                    Require(match.Success && int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) == number, "XLSX_INVALID_PACKAGE");
                    int column = 0;
                    foreach (char c in match.Groups[1].Value) column = checked(column * 26 + c - 'A' + 1);
                    Require(column > lastColumn && column <= 64, "XLSX_BUDGET_EXCEEDED"); lastColumn = column;
                    int styleIndex = (int?)cell.Attribute("s") ?? 0;
                    Require(styleIndex >= 0 && (styles.Count == 0 ? styleIndex == 0 : styleIndex < styles.Count), "XLSX_INVALID_PACKAGE");
                    int formatId = styles.Count == 0 ? 0 : styles[styleIndex];
                    Require(formatId is >= 0 and <= 17 or >= 37 and <= 44 or 48 or 49
                        || custom.GetValueOrDefault(formatId) is "yyyy-mm-dd" or "dd/mm/yyyy" or "0" or "0.00" or "#,##0" or "#,##0.00" or "0%" or "0.00%",
                        "XLSX_UNSUPPORTED_STRUCTURE");
                    string format = custom.GetValueOrDefault(formatId) ?? (formatId == 0 ? "" : "numFmtId=" + formatId);
                    Require(format.Length <= 128, "XLSX_BUDGET_EXCEEDED");
                    string type = (string?)cell.Attribute("t") ?? "n", value = (string?)cell.Element(S + "v") ?? "", kind;
                    if (type == "inlineStr") { value = Text(cell.Element(S + "is")); kind = "texto"; }
                    else if (type == "s")
                    {
                        Require(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                            && index >= 0 && index < strings.Count, "XLSX_INVALID_PACKAGE");
                        value = strings[index]; kind = "texto";
                    }
                    else if (type == "str") kind = "texto";
                    else if (type == "d")
                    {
                        Require(DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _), "XLSX_UNSUPPORTED_STRUCTURE");
                        kind = "fecha";
                    }
                    else if (type == "n")
                    {
                        if (value.Length == 0) { kind = "sin valor"; value = "(sin valor guardado)"; }
                        else
                        {
                            Require(decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var numberValue), "XLSX_UNSUPPORTED_STRUCTURE");
                            bool date = formatId is >= 14 and <= 17 || custom.GetValueOrDefault(formatId) is "yyyy-mm-dd" or "dd/mm/yyyy";
                            if (date)
                            {
                                Require(numberValue == decimal.Truncate(numberValue) && numberValue >= 0 && numberValue <= 2957000
                                    && (date1904 || numberValue != 60), "XLSX_UNSUPPORTED_STRUCTURE");
                                var start = date1904 ? new DateTime(1904, 1, 1)
                                    : numberValue < 60 ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30);
                                value = start.AddDays((double)numberValue).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); kind = "fecha";
                            }
                            else { Require(formatId is not (>= 18 and <= 22) && formatId is not (>= 45 and <= 47), "XLSX_UNSUPPORTED_STRUCTURE"); kind = "número"; }
                        }
                    }
                    else { throw new Rejected("XLSX_UNSUPPORTED_STRUCTURE"); }
                    Require(value.Length <= 4096 && value.All(c => c is '\n' or '\r' or '\t' || !char.IsControl(c)), "XLSX_BUDGET_EXCEEDED");
                    cells.Add(column, new(address, kind, value, format));
                }
                if (number == 1)
                {
                    Require(cells.Count > 0 && cells.Count == lastColumn, "XLSX_UNSUPPORTED_STRUCTURE");
                    header = cells.Values.ToList();
                    Require(header.All(c => c.Kind == "texto" && !string.IsNullOrWhiteSpace(c.Value)
                        && c.Value.Length <= 256 && !c.Value.Any(char.IsControl))
                        && header.Select(c => c.Value).Distinct(StringComparer.Ordinal).Count() == header.Count, "XLSX_UNSUPPORTED_STRUCTURE");
                    continue;
                }
                Require(header is not null && lastColumn <= header.Count, "XLSX_UNSUPPORTED_STRUCTURE");
                if (cells.Count == 0) continue;
                Require(rows.Count < 5000, "XLSX_BUDGET_EXCEEDED");
                var values = Enumerable.Range(1, header!.Count).Select(c => cells.GetValueOrDefault(c)
                    ?? new Cell(DocumentXlsxLocator.ColumnName(c) + number, "sin valor", "(sin valor guardado)", "")).ToList();
                rows.Add(new(name, part, number, header, values));
            }
            Require(header is not null, "XLSX_UNSUPPORTED_STRUCTURE");
        }
        return new(rows, sheets.Count);
    }
    private static string Text(XElement? element)
    {
        Require(element is not null, "XLSX_INVALID_PACKAGE");
        Require(!element.Descendants(S + "rPh").Any() && !element.Descendants(S + "phoneticPr").Any(), "XLSX_UNSUPPORTED_STRUCTURE");
        var result = string.Concat(element!.Descendants(S + "t").Select(x => x.Value));
        Require(result.Length <= 4096, "XLSX_BUDGET_EXCEEDED");
        return result;
    }
}

