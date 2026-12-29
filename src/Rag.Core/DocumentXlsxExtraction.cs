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
    // A workbook read in parts streams its sheets and keeps only the shared strings in memory.
    internal const int LastSheetRow = 1_048_576;
    private const long MaxLargeExpanded = 1024L * 1024 * 1024, MaxLargeStringsXml = 256L * 1024 * 1024;
    private const int MaxLargeEntries = 512, MaxLargeSheets = 64, MaxLargeStrings = 1_000_000, MaxLargeStringCharacters = 32 * 1024 * 1024;
    private const string PartNames = @"\A(?:\[Content_Types\]\.xml|_rels/\.rels|docProps/(?:app|core)\.xml|xl/(?:workbook|styles|sharedStrings)\.xml|xl/_rels/workbook\.xml\.rels|xl/worksheets/SHEET\.xml|xl/worksheets/_rels/SHEET\.xml\.rels|xl/theme/theme1\.xml)\z";
    private static readonly string SmallPartNames = PartNames.Replace("SHEET", "sheet[1-8]"), LargePartNames = PartNames.Replace("SHEET", "sheet[1-9][0-9]?");
    private sealed class Rejected(string code) : Exception { internal string Code => code; }
    private sealed record Cell(string Address, string Kind, string Value, string Format);
    private sealed record Row(string Sheet, string Part, int Number, List<Cell> Header, List<Cell> Cells);
    private sealed record Book(List<Row> Rows, int Sheets);
    private sealed record Formats(Dictionary<int, string> Custom, List<int> Styles, List<string> Strings, bool Date1904);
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
                var rendered = Render(row);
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
    private static string Render(Row row)
    {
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
        return text.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// Reads a workbook of any admitted size with the same package, sheet and cell checks, one row at a time.
    /// </summary>
    internal static void ReadParts(Stream stream, string unitPath, Func<string> partSource, string sourceSha256, DocumentLargeTotals? totals,
        Action<DocumentPart> emit, CancellationToken token)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            Require(zip.Entries.Count >= 5, "XLSX_INVALID_PACKAGE");
            Require(zip.Entries.Count <= MaxLargeEntries, "XLSX_BUDGET_EXCEEDED");
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            var caseNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long expanded = 0;
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                RequireEntry(entry, caseNames, LargePartNames);
                var limit = entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) ? MaxLargeExpanded
                    : entry.FullName == "xl/sharedStrings.xml" ? MaxLargeStringsXml : MaxXml;
                Require(entry.Length <= limit && (expanded += entry.Length) <= MaxLargeExpanded, "XLSX_BUDGET_EXCEEDED");
                entries.Add(entry.FullName, entry);
            }
            XmlReader Open(string part, long limit)
            {
                Require(entries.TryGetValue(part, out var entry), "XLSX_INVALID_PACKAGE");
                return XmlReader.Create(entry!.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                    MaxCharactersInDocument = limit, MaxCharactersFromEntities = 0, CloseInput = true, IgnoreComments = true,
                    IgnoreProcessingInstructions = true });
            }
            XDocument Xml(string part) { using var reader = Open(part, MaxXml); return XDocument.Load(reader, LoadOptions.None); }
            foreach (var name in entries.Keys.Where(name => !name.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && name != "xl/sharedStrings.xml"))
                _ = Xml(name);
            var (workbook, rels, date1904) = ReadWorkbook(entries.Keys, Xml);
            var strings = new List<string>();
            if (entries.ContainsKey("xl/sharedStrings.xml"))
            {
                using var reader = Open("xl/sharedStrings.xml", MaxLargeStringsXml);
                Require(reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "sst" && reader.NamespaceURI == S.NamespaceName, "XLSX_INVALID_PACKAGE");
                long characters = 0;
                foreach (var item in Children(reader, token))
                {
                    if (item.Name != S + "si") continue;
                    strings.Add(Text(item));
                    characters += strings[^1].Length;
                    Require(strings.Count <= MaxLargeStrings && characters <= MaxLargeStringCharacters, "XLSX_BUDGET_EXCEEDED");
                }
            }
            var (custom, styles) = ReadStyles(entries.ContainsKey("xl/styles.xml") ? Xml("xl/styles.xml") : null);
            var formats = new Formats(custom, styles, strings, date1904);

            var segments = new List<DocumentSegment>();
            long first = 0;
            int text = 0, rows = 0, sheets = 0;
            void Flush()
            {
                if (segments.Count == 0) return;
                var stable = Wire.Id("document-source-unit/1", partSource(), unitPath);
                emit(new(0, first, segments.Count, 0, segments)
                {
                    Xlsx = new(stable, Wire.Id(stable, sourceSha256, Extractor), Extractor, ReportHash(segments),
                        totals?.Rows ?? rows, totals?.Sheets ?? sheets)
                });
                first += segments.Count;
                segments = [];
                text = 0;
            }
            foreach (var (name, part) in Sheets(workbook, rels, MaxLargeSheets, token))
            {
                sheets++;
                using var reader = Open(part, MaxLargeExpanded);
                Require(reader.MoveToContent() == XmlNodeType.Element && reader.LocalName == "worksheet" && reader.NamespaceURI == S.NamespaceName, "XLSX_INVALID_PACKAGE");
                var sheet = new SheetRows(name, part, formats, LastSheetRow, @"\A([A-Z]{1,2})([1-9][0-9]{0,6})\z");
                var headerSha256 = "";
                var data = 0;
                foreach (var row in Children(reader, token, "sheetData", () => data++))
                {
                    RequireSupported(row);
                    if (row.Name != S + "row" || data == 0) { Require(row.Name != S + "row", "XLSX_UNSUPPORTED_STRUCTURE"); continue; }
                    if (sheet.Next(row) is not { } value) continue;
                    if (headerSha256.Length == 0) headerSha256 = Wire.Hash(Wire.Encode(value.Header));
                    rows++;
                    var rendered = Render(value);
                    var bytes = Encoding.UTF8.GetBytes(rendered);
                    Require(bytes.Length <= DocumentLargeExtraction.MaxRowSegmentBytes, "XLSX_BUDGET_EXCEEDED");
                    segments.Add(new("", segments.Count, rendered, new(0, 0, null)
                    {
                        Xlsx = new(name, part, value.Number, value.Header.Count, headerSha256, Wire.Hash(Wire.Encode(value.Cells)), bytes.Length)
                    }, Convert.ToHexStringLower(SHA256.HashData(bytes)), ""));
                    text += bytes.Length;
                    if (segments.Count >= DocumentLargeExtraction.PartFragments || text >= DocumentLargeExtraction.PartBytes) Flush();
                }
                Require(data == 1 && sheet.HasHeader, "XLSX_UNSUPPORTED_STRUCTURE");
            }
            Flush();
        }
        catch (Rejected ex) { throw new DocumentUnreadableException(ex.Code, DocumentLargeExtraction.Reason(ex.Code)); }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or FormatException or OverflowException or ArgumentException)
        { throw new DocumentUnreadableException("XLSX_INVALID_PACKAGE", DocumentLargeExtraction.Reason("XLSX_INVALID_PACKAGE")); }
    }

    /// <summary>
    /// Child elements of the current element, one at a time. The children of <paramref name="open"/> are returned instead of
    /// the element itself, so a sheet with a million rows never becomes one tree.
    /// </summary>
    private static IEnumerable<XElement> Children(XmlReader reader, CancellationToken token, string? open = null, Action? opened = null)
    {
        if (reader.IsEmptyElement) yield break;
        var depth = reader.Depth;
        reader.Read();
        while (!reader.EOF && reader.Depth > depth)
        {
            token.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element) { reader.Read(); continue; }
            if (open is not null && reader.Depth == depth + 1 && reader.LocalName == open && reader.NamespaceURI == S.NamespaceName)
            {
                opened?.Invoke();
                reader.Read();
                continue;
            }
            yield return (XElement)XNode.ReadFrom(reader);
        }
    }

    private static void RequireSupported(XElement element)
    {
        foreach (var x in element.DescendantsAndSelf())
            Require(x.Name.Namespace == S && x.Name.LocalName is not ("f" or "mergeCells" or "sheetProtection" or "hyperlinks" or "tableParts")
                && (string?)x.Attribute("hidden") is not ("1" or "true"), "XLSX_UNSUPPORTED_STRUCTURE");
    }

    private static void RequireEntry(ZipArchiveEntry entry, HashSet<string> caseNames, string names)
    {
        string name = entry.FullName;
        Require(caseNames.Add(name) && !name.Contains('\\') && name.Split('/').All(p => p is not (".." or "." or "")), "XLSX_INVALID_PACKAGE");
        Require(Regex.IsMatch(name, names), "XLSX_UNSUPPORTED_STRUCTURE");
        Require((entry.ExternalAttributes & 0x400) == 0 && ((entry.ExternalAttributes >> 16) & 0xf000) != 0xa000, "XLSX_INVALID_PACKAGE");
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
            RequireEntry(entry, caseNames, SmallPartNames);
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
        var (workbook, rels, date1904) = ReadWorkbook(entries.Keys, Xml);
        var strings = new List<string>();
        if (entries.ContainsKey("xl/sharedStrings.xml"))
        {
            var table = Xml("xl/sharedStrings.xml").Root;
            Require(table?.Name == S + "sst", "XLSX_INVALID_PACKAGE");
            foreach (var item in table!.Elements(S + "si"))
            { Require(strings.Count < 20000, "XLSX_BUDGET_EXCEEDED"); strings.Add(Text(item)); }
        }
        var (custom, styles) = ReadStyles(entries.ContainsKey("xl/styles.xml") ? Xml("xl/styles.xml") : null);
        var formats = new Formats(custom, styles, strings, date1904);
        var rows = new List<Row>();
        var sheetCount = 0;
        foreach (var (name, part) in Sheets(workbook, rels, 8, token))
        {
            sheetCount++;
            var document = Xml(part).Root;
            Require(document?.Name == S + "worksheet", "XLSX_INVALID_PACKAGE");
            Require(document.DescendantsAndSelf().All(x => x.Name.Namespace == S)
                && document.Elements(S + "sheetData").Count() == 1
                && document.Element(S + "sheetData")!.Elements().All(x => x.Name == S + "row"), "XLSX_UNSUPPORTED_STRUCTURE");
            Require(!document!.Descendants().Any(x => x.Name == S + "f" || x.Name == S + "mergeCells" || x.Name == S + "sheetProtection"
                || x.Name == S + "hyperlinks" || x.Name == S + "tableParts"
                || (string?)x.Attribute("hidden") is "1" or "true"), "XLSX_UNSUPPORTED_STRUCTURE");
            var sheet = new SheetRows(name, part, formats, 5001, @"\A([A-Z]{1,2})([1-9][0-9]{0,3})\z");
            foreach (var row in document.Element(S + "sheetData")?.Elements(S + "row") ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (sheet.Next(row) is not { } value) continue;
                Require(rows.Count < 5000, "XLSX_BUDGET_EXCEEDED");
                rows.Add(value);
            }
            Require(sheet.HasHeader, "XLSX_UNSUPPORTED_STRUCTURE");
        }
        return new(rows, sheetCount);
    }

    private static (XDocument Workbook, Dictionary<string, XElement> Relations, bool Date1904) ReadWorkbook(ICollection<string> partNames,
        Func<string, XDocument> Xml)
    {
        var contentTypes = Xml("[Content_Types].xml");
        Require(contentTypes.Root?.Name == XName.Get("Types", "http://schemas.openxmlformats.org/package/2006/content-types"), "XLSX_INVALID_PACKAGE");
        var workbookTypes = contentTypes.Root.Elements().Where(e => (string?)e.Attribute("PartName") == "/xl/workbook.xml").ToList();
        Require(workbookTypes.Count == 1 && (string?)workbookTypes[0].Attribute("ContentType")
            == "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml", "XLSX_INVALID_PACKAGE");
        Require(!contentTypes.Descendants().Attributes().Any(a => a.Value.Contains("macro", StringComparison.OrdinalIgnoreCase)
            || a.Value.Contains("externalLink", StringComparison.OrdinalIgnoreCase)), "XLSX_UNSUPPORTED_STRUCTURE");
        foreach (var name in partNames.Where(n => n.EndsWith(".rels", StringComparison.Ordinal)))
            foreach (var rel in Relationships(name))
            {
                var target = (string?)rel.Attribute("Target") ?? "";
                Require((string?)rel.Attribute("TargetMode") is null or "Internal", "XLSX_EXTERNAL_REFERENCE");
                // A leading slash denotes a package part, never a host filesystem path.
                var relative = target.StartsWith('/') ? target[1..] : target;
                Require(relative.Length > 0 && !relative.Contains(':') && !relative.Contains('\\')
                    && relative.Split('/').All(p => p is not (".." or "." or "")), "XLSX_EXTERNAL_REFERENCE");
                var owner = name == "_rels/.rels" ? "" : name == "xl/_rels/workbook.xml.rels" ? "xl/" : "xl/worksheets/";
                Require(partNames.Contains(target.StartsWith('/') ? relative : owner + relative), "XLSX_INVALID_PACKAGE");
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
        return (workbook, rels, date1904);
    }

    private static (Dictionary<int, string> Custom, List<int> Styles) ReadStyles(XDocument? document)
    {
        var custom = new Dictionary<int, string>();
        var styles = new List<int>();
        if (document is not null)
        {
            var style = document.Root;
            Require(style?.Name == S + "styleSheet", "XLSX_INVALID_PACKAGE");
            foreach (var fmt in style!.Element(S + "numFmts")?.Elements(S + "numFmt") ?? [])
            { Require(custom.Count < 256 && custom.TryAdd((int)fmt.Attribute("numFmtId")!, (string?)fmt.Attribute("formatCode") ?? ""), "XLSX_UNSUPPORTED_STRUCTURE"); }
            foreach (var xf in style.Element(S + "cellXfs")?.Elements(S + "xf") ?? [])
            { Require(styles.Count < 256, "XLSX_BUDGET_EXCEEDED"); styles.Add((int?)xf.Attribute("numFmtId") ?? 0); }
        }
        return (custom, styles);
    }

    private static IEnumerable<(string Name, string Part)> Sheets(XDocument workbook, Dictionary<string, XElement> rels, int maximum,
        CancellationToken token)
    {
        var sheets = workbook.Root!.Element(S + "sheets")?.Elements(S + "sheet").ToList() ?? [];
        Require(sheets.Count >= 1 && sheets.Count <= maximum, "XLSX_BUDGET_EXCEEDED");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheetIds = new HashSet<uint>();
        var parts = new HashSet<string>(StringComparer.Ordinal);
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
            yield return (name, part);
        }
    }

    /// <summary>The rows of one sheet, read in order; the first one is the header.</summary>
    private sealed class SheetRows(string name, string part, Formats formats, int lastRow, string addresses)
    {
        private int _previous;
        private List<Cell>? _header;
        internal bool HasHeader => _header is not null;

        /// <summary>The next data row, or null for the header and for empty rows.</summary>
        internal Row? Next(XElement row)
        {
            Require(row.Elements().All(x => x.Name == S + "c"), "XLSX_UNSUPPORTED_STRUCTURE");
            int number = (int?)row.Attribute("r") ?? 0;
            Require(number > _previous && number <= lastRow, "XLSX_BUDGET_EXCEEDED"); _previous = number;
            var cells = new Dictionary<int, Cell>();
            int lastColumn = 0;
            foreach (var cell in row.Elements(S + "c"))
            {
                Require(cell.Elements().All(x => x.Name == S + "v" || x.Name == S + "is")
                    && cell.Elements(S + "v").Count() <= 1 && cell.Elements(S + "is").Count() <= 1,
                    "XLSX_UNSUPPORTED_STRUCTURE");
                string address = (string?)cell.Attribute("r") ?? "";
                var match = Regex.Match(address, addresses);
                Require(match.Success && int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) == number, "XLSX_INVALID_PACKAGE");
                int column = 0;
                foreach (char c in match.Groups[1].Value) column = checked(column * 26 + c - 'A' + 1);
                Require(column > lastColumn && column <= 64, "XLSX_BUDGET_EXCEEDED"); lastColumn = column;
                int styleIndex = (int?)cell.Attribute("s") ?? 0;
                Require(styleIndex >= 0 && (formats.Styles.Count == 0 ? styleIndex == 0 : styleIndex < formats.Styles.Count), "XLSX_INVALID_PACKAGE");
                int formatId = formats.Styles.Count == 0 ? 0 : formats.Styles[styleIndex];
                Require(formatId is >= 0 and <= 17 or >= 37 and <= 44 or 48 or 49
                    || formats.Custom.GetValueOrDefault(formatId) is "yyyy-mm-dd" or "dd/mm/yyyy" or "0" or "0.00" or "#,##0" or "#,##0.00" or "0%" or "0.00%",
                    "XLSX_UNSUPPORTED_STRUCTURE");
                string format = formats.Custom.GetValueOrDefault(formatId) ?? (formatId == 0 ? "" : "numFmtId=" + formatId);
                Require(format.Length <= 128, "XLSX_BUDGET_EXCEEDED");
                string type = (string?)cell.Attribute("t") ?? "n", value = (string?)cell.Element(S + "v") ?? "", kind;
                if (type == "inlineStr") { value = Text(cell.Element(S + "is")); kind = "texto"; }
                else if (type == "s")
                {
                    Require(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                        && index >= 0 && index < formats.Strings.Count, "XLSX_INVALID_PACKAGE");
                    value = formats.Strings[index]; kind = "texto";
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
                        bool date = formatId is >= 14 and <= 17 || formats.Custom.GetValueOrDefault(formatId) is "yyyy-mm-dd" or "dd/mm/yyyy";
                        if (date)
                        {
                            Require(numberValue == decimal.Truncate(numberValue) && numberValue >= 0 && numberValue <= 2957000
                                && (formats.Date1904 || numberValue != 60), "XLSX_UNSUPPORTED_STRUCTURE");
                            var start = formats.Date1904 ? new DateTime(1904, 1, 1)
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
                _header = cells.Values.ToList();
                Require(_header.All(c => c.Kind == "texto" && !string.IsNullOrWhiteSpace(c.Value)
                    && c.Value.Length <= 256 && !c.Value.Any(char.IsControl))
                    && _header.Select(c => c.Value).Distinct(StringComparer.Ordinal).Count() == _header.Count, "XLSX_UNSUPPORTED_STRUCTURE");
                return null;
            }
            Require(_header is not null && lastColumn <= _header.Count, "XLSX_UNSUPPORTED_STRUCTURE");
            if (cells.Count == 0) return null;
            var values = Enumerable.Range(1, _header!.Count).Select(c => cells.GetValueOrDefault(c)
                ?? new Cell(DocumentXlsxLocator.ColumnName(c) + number, "sin valor", "(sin valor guardado)", "")).ToList();
            return new(name, part, number, _header, values);
        }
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

