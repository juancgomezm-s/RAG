using System.Globalization;
using System.IO.Compression;
using System.Text;
using Rag.Core;

var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new Exception("Fresh synthetic output required");
Directory.CreateDirectory(root);
var checks = new List<object>();
void Check(string name, bool pass)
{
    checks.Add(new { name, pass });
    File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(checks));
    Console.WriteLine((pass ? "PASS " : "FAIL ") + name);
    if (!pass) throw new Exception(name);
}
string Hash(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
var spec = new DocumentCorpusSpec("xlsx-fixture", ["finance.xlsx"], MaxFileBytes: 1048576, MaxTotalBytes: 4194304, MaxSegmentBytes: 8192, MaxSegments: 32)
{ XlsxExtractor = DocumentXlsxExtraction.Extractor };
DocumentXlsxExtractionResult Extract(byte[] bytes, DocumentCorpusSpec? custom = null) =>
    DocumentXlsxExtraction.Extract("synthetic", "finance.xlsx", bytes, Hash(bytes), custom ?? spec, default);
void Rejected(string name, Action<Dictionary<string, string>> change, string? code = null)
{
    var parts = Fixture.Parts();
    change(parts);
    var bytes = Fixture.Zip(parts);
    var parsed = Extract(bytes);
    Check(name, parsed.State == DocumentTextState.UnsupportedXlsx && parsed.Segments.Count == 0 && parsed.Origin is null
        && parsed.DiagnosticCode is not null && (code is null || parsed.DiagnosticCode == code)
        && DocumentXlsxExtraction.ValidateContent(bytes, default) == parsed.DiagnosticCode);
}
var valid = Fixture.Zip(Fixture.Parts());
File.WriteAllBytes(Path.Combine(root, "finance.xlsx"), valid);
var invalidFormula = Fixture.Parts();
invalidFormula[Fixture.Sheet] = invalidFormula[Fixture.Sheet].Replace("<v>1250.00</v>", "<f>1+1</f><v>1250.00</v>");
File.WriteAllBytes(Path.Combine(root, "formula.xlsx"), Fixture.Zip(invalidFormula));
var result = Extract(valid);
Check("literal-XLSX-not-CSV", result.State == DocumentTextState.Ready && result.Segments.Count == 4
    && result.Segments.All(s => s.Location.Xlsx is not null && s.Location.Csv is null && s.Location.PdfPage is null));
Check("same-period-MXN-and-USD-stay-distinct", result.Segments[0].Text.Contains("1250.00")
    && result.Segments[0].Text.Contains("MXN") && !result.Segments[0].Text.Contains("USD")
    && result.Segments[1].Text.Contains("50.00") && result.Segments[1].Text.Contains("USD") && !result.Segments[1].Text.Contains("1250.00"));
Check("zero-is-literal-not-missing", result.Segments[2].Text.Contains("importe [B4, número]: 0")
    && result.Segments[3].Text.Contains("importe [B5, sin valor]: (sin valor guardado)")
    && !result.Segments.Any(s => s.Text.Contains("abril", StringComparison.OrdinalIgnoreCase)));
Check("worksheet-range-cell-and-type", result.Segments[0].Location.Xlsx is { Sheet: "Cierre ficticio", Range: "A2:D2", Part: "xl/worksheets/sheet1.xml" }
    && result.Segments[0].Text.Contains("fecha [D2, fecha]: 2026-01-15"));
Check("same-input-same-locators-and-hashes", Wire.Encode(result) == Wire.Encode(Extract(valid)));
var previousCulture = CultureInfo.CurrentCulture;
try { CultureInfo.CurrentCulture = new("es-MX"); Check("numeric-and-date-culture-independent", Wire.Encode(result) == Wire.Encode(Extract(valid))); }
finally { CultureInfo.CurrentCulture = previousCulture; }
var mismatch = DocumentXlsxExtraction.Extract("synthetic", "finance.xlsx", valid, new string('0', 64), spec, default);
Check("source-hash-mismatch-no-segments", mismatch.DiagnosticCode == "XLSX_SOURCE_HASH_MISMATCH" && mismatch.Segments.Count == 0);
Check("context-budget-rejects-whole-workbook", Extract(valid, spec with { MaxSegments = 3 }).DiagnosticCode == "XLSX_BUDGET_EXCEEDED"
    && Extract(valid, spec with { MaxSegmentBytes = 128 }).Segments.Count == 0);
using (var c = new CancellationTokenSource())
{
    c.Cancel(); var cancelled = false;
    try { DocumentXlsxExtraction.ValidateContent(valid, c.Token); } catch (OperationCanceledException) { cancelled = true; }
    Check("cancellation-is-not-valid-or-partial", cancelled);
}
Rejected("formula-even-with-cached-value-rejected", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<v>1250.00</v>", "<f>1+1</f><v>1250.00</v>"));
Rejected("formula-without-value-rejected", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<v>1250.00</v>", "<f>1+1</f>"));
Rejected("unknown-error-cell-not-zero", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<c r='B2'>", "<c r='B2' t='e'>"));
Rejected("external-reference-never-followed", p => p["xl/_rels/workbook.xml.rels"] = p["xl/_rels/workbook.xml.rels"].Replace("Target='worksheets/sheet1.xml'", "Target='https://unused.example.invalid/book.xml' TargetMode='External'"), "XLSX_EXTERNAL_REFERENCE");
Rejected("internal-relationship-path-escape-rejected", p => p["xl/_rels/workbook.xml.rels"] = p["xl/_rels/workbook.xml.rels"].Replace("worksheets/sheet1.xml", "../book.xml"), "XLSX_EXTERNAL_REFERENCE");
Rejected("extra-zip-file-rejected", p => p["not-a-workbook.txt"] = "synthetic");
Rejected("zip-path-escape-rejected", p => p["../synthetic.txt"] = "synthetic", "XLSX_INVALID_PACKAGE");
Rejected("macro-part-rejected", p => p["xl/vbaProject.bin"] = "not executable; synthetic sentinel");
Rejected("hidden-sheet-rejected", p => p["xl/workbook.xml"] = p["xl/workbook.xml"].Replace("sheetId='1'", "sheetId='1' state='hidden'"));
Rejected("hidden-row-rejected", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<row r='2'>", "<row r='2' hidden='1'>"));
Rejected("merged-cells-rejected", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("</worksheet>", "<mergeCells><mergeCell ref='A2:B2'/></mergeCells></worksheet>"));
Rejected("duplicate-cell-address-rejected", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<c r='B2'>", "<c r='A2'>"));
Rejected("mismatched-row-address-rejected", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<c r='B2'>", "<c r='B3'>"));
Rejected("missing-required-header-not-inferred", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("r='A1'", "r='F1'"));
Rejected("missing-worksheet-rejected", p => p.Remove(Fixture.Sheet), "XLSX_INVALID_PACKAGE");
Rejected("DTD-declaration-rejected", p => p["docProps/core.xml"] = "<!DOCTYPE x [<!ENTITY sample 'synthetic'>]><x>&sample;</x>", "XLSX_INVALID_PACKAGE");
Rejected("expanded-part-limit-enforced", p => p["docProps/core.xml"] = "<x>" + new string('a', 2 * 1024 * 1024) + "</x>", "XLSX_BUDGET_EXCEEDED");
Rejected("unsupported-style-not-guessed-as-date-or-number", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<c r='B2'>", "<c r='B2' s='20'>"), "XLSX_INVALID_PACKAGE");
Rejected("invalid-shared-string-index", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("<c r='B2'>", "<c r='B2' t='s'>"));
Rejected("row-limit-rejects-whole-book", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("r='5'", "r='5002'"), "XLSX_BUDGET_EXCEEDED");
Rejected("column-limit-rejects-whole-book", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("r='D1'", "r='BM1'"), "XLSX_BUDGET_EXCEEDED");
Rejected("protected-worksheet-not-bypassed", p => p[Fixture.Sheet] = p[Fixture.Sheet].Replace("</worksheet>", "<sheetProtection sheet='1'/></worksheet>"));
Rejected("two-zip-names-with-different-case", p => p["XL/workbook.xml"] = p["xl/workbook.xml"]);
var dateParts = Fixture.Parts();
dateParts["xl/styles.xml"] = "<styleSheet xmlns='" + Fixture.Ns + "'><cellXfs count='2'><xf numFmtId='0'/><xf numFmtId='14'/></cellXfs></styleSheet>";
dateParts[Fixture.Sheet] = dateParts[Fixture.Sheet].Replace("<c r='B2'><v>1250.00</v></c>", "<c r='B2' s='1'><v>45292</v></c>");
Check("Excel-1900-serial-date", Extract(Fixture.Zip(dateParts)).Segments[0].Text.Contains("2024-01-01"));
dateParts[Fixture.Sheet] = dateParts[Fixture.Sheet].Replace("45292", "0");
dateParts["xl/workbook.xml"] = dateParts["xl/workbook.xml"].Replace("<sheets>", "<workbookPr date1904='true'/><sheets>");
Check("Excel-1904-serial-date", Extract(Fixture.Zip(dateParts)).Segments[0].Text.Contains("1904-01-01"));
var shared = Fixture.Parts();
var rooted = Fixture.Parts();
rooted["xl/_rels/workbook.xml.rels"] = rooted["xl/_rels/workbook.xml.rels"].Replace("Target='worksheets/", "Target='/xl/worksheets/");
var rootedResult = Extract(Fixture.Zip(rooted));
Check("package-root-relative-parts-not-host-paths", rootedResult.State == DocumentTextState.Ready
    && Wire.Encode(rootedResult.Segments) == Wire.Encode(result.Segments)
    && rootedResult.Origin!.ContentVersionId != result.Origin!.ContentVersionId);
shared["xl/sharedStrings.xml"] = "<sst xmlns='" + Fixture.Ns + "'><si><t>enero 2026</t></si></sst>";
shared[Fixture.Sheet] = shared[Fixture.Sheet].Replace("<c r='A2' t='inlineStr'><is><t>enero 2026</t></is></c>", "<c r='A2' t='s'><v>0</v></c>");
Check("shared-strings-are-literal", Extract(Fixture.Zip(shared)).Segments[0].Text == result.Segments[0].Text);
var two = Fixture.Parts();
two["xl/workbook.xml"] = two["xl/workbook.xml"].Replace("</sheets>", "<sheet name='Segundo corte' sheetId='2' r:id='r2'/></sheets>");
two["xl/_rels/workbook.xml.rels"] = two["xl/_rels/workbook.xml.rels"].Replace("</Relationships>", "<Relationship Id='r2' Type='" + Fixture.Rel + "/worksheet' Target='worksheets/sheet2.xml'/></Relationships>");
two["xl/worksheets/sheet2.xml"] = two[Fixture.Sheet].Replace("1250.00", "999.00");
var second = Extract(Fixture.Zip(two));
Check("two-sheets-separate-locators", second.Origin?.SheetCount == 2 && second.Segments[0].Location.Xlsx != second.Segments[4].Location.Xlsx
    && second.Segments[4].Text.Contains("999.00") && !second.Segments[0].Text.Contains("999.00"));
// Publish/reload/citation/revocation through the real Workspace pipeline, both formats.
using var embeddings = new Synthetic();
foreach (bool indexed in new[] { false, true })
{
    string name = indexed ? "sqlite" : "legacy";
    string source = Path.Combine(root, name + "-source"), state = Path.Combine(root, name + "-state");
    Directory.CreateDirectory(source); File.WriteAllBytes(Path.Combine(source, "finance.xlsx"), valid);
    var workspace = new Workspace(state); if (indexed) workspace.RegisterIndexedDocumentLibrary("finance", source);
    var report = await workspace.SyncDocumentLibraryAsync("finance", source, embeddings);
    Check(name + "-normal-publication", report.Outcome == LibrarySyncOutcome.Published);
    var publicationBefore = workspace.GetDocumentLibraryStatus("finance").PublishedId;
    var batch = Guid.NewGuid(); var badParts = Fixture.Parts();
    badParts[Fixture.Sheet] = badParts[Fixture.Sheet].Replace("<v>1250.00</v>", "<f>1+1</f><v>1250.00</v>");
    bool batchRejected = false;
    try { workspace.UploadDocumentBatch("finance", source, batch,
        [new("a.csv", "es", Encoding.UTF8.GetBytes("id,value\n1,synthetic\n")), new("z.xlsx", "es", Fixture.Zip(badParts))], false); }
    catch (DocumentXlsxInputException) { batchRejected = true; }
    Check(name + "-invalid-batch-is-atomic", batchRejected && !Directory.Exists(Path.Combine(source, "inbox-" + batch.ToString("N")))
        && workspace.GetDocumentLibraryStatus("finance").PublishedId == publicationBefore);
    var reloaded = new Workspace(state);
    var found = reloaded.SearchDocumentLibraryLexical("finance", new("1250.00", DocumentHybridMode.Lexical));
    var evidence = found.Search!.Hits.First().Citation.Id;
    var citation = reloaded.ResolveDocumentLibraryCitation("finance", evidence);
    Check(name + "-citation-reparsed-with-range", citation.Segment.Location.Xlsx?.Range == "A2:D2"
        && citation.Segment.Text.Contains("1250.00") && citation.XlsxBytes!.SequenceEqual(valid) && citation.XlsxOrigin is not null);
    reloaded.SetDocumentLibraryAccess("finance", "finance.xlsx", false);
    bool denied = false; try { reloaded.ResolveDocumentLibraryCitation("finance", evidence); } catch (InvalidOperationException) { denied = true; }
    Check(name + "-saved-citation-revoked-after-reload", denied && (new Workspace(state).SearchDocumentLibraryLexical("finance", new("1250.00", DocumentHybridMode.Lexical)).Search?.Hits.Count ?? 0) == 0);
    reloaded.SetDocumentLibraryAccess("finance", "finance.xlsx", true);
    File.WriteAllBytes(Path.Combine(source, "finance.xlsx"), Fixture.Zip(Fixture.Parts("8800.00")));
    bool changed = false; try { reloaded.ResolveDocumentLibraryCitation("finance", evidence); } catch (InvalidOperationException) { changed = true; }
    // Unmaintained legacy libraries retain the sealed publication; they do not reinterpret it.
    Check(name + "-source-change-never-substitutes-new-values", changed || !reloaded.ResolveDocumentLibraryCitation("finance", evidence).Segment.Text.Contains("8800.00"));
    var next = await reloaded.SyncDocumentLibraryAsync("finance", source, embeddings);
    var updated = new Workspace(state);
    var newCitation = updated.SearchDocumentLibraryLexical("finance", new("8800.00", DocumentHybridMode.Lexical)).Search!.Hits.First().Citation.Id;
    DocumentLibraryCitation? historical = null; bool explicitUnavailable = false;
    try { historical = updated.ResolveDocumentLibraryCitation("finance", evidence, default, publicationBefore); }
    catch (InvalidOperationException ex) { explicitUnavailable = ex.Message.Contains("publicación anterior", StringComparison.Ordinal); }
    Check(name + "-history-keeps-existing-policy-no-version-substitution", next.Outcome == LibrarySyncOutcome.Published && newCitation != evidence
        && updated.ResolveDocumentLibraryCitation("finance", newCitation).Segment.Text.Contains("8800.00")
        && (indexed ? historical?.XlsxBytes?.SequenceEqual(valid) == true
            : explicitUnavailable || historical?.XlsxBytes?.SequenceEqual(valid) == true));
    updated.SetDocumentLibraryAccess("finance", "finance.xlsx", false);
    bool historicalDenied = false; try { new Workspace(state).ResolveDocumentLibraryCitation("finance", evidence, default, publicationBefore); } catch (InvalidOperationException) { historicalDenied = true; }
    Check(name + "-historical-citation-uses-current-revocation", historicalDenied);
}
File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = checks.Count, synthetic = true, inference = "deterministic fixture only", formats = new[] { "legacy", "sqlite" } }));
Console.WriteLine("PASS " + checks.Count + " XLSX checks");

sealed class Synthetic : IDocumentEmbeddings
{
    public DocumentVectorSpace Space => new("synthetic", "xlsx", 2);
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => Task.FromResult(texts.Select(_ => new double[] { 1, 0 }).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => EmbedDocumentsAsync(texts, cancellation);
    public void Dispose() { }
}
static class Fixture
{
    internal const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main",
        Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships",
        Sheet = "xl/worksheets/sheet1.xml";
    internal static Dictionary<string, string> Parts(string amount = "1250.00") => new()
    {
        ["[Content_Types].xml"] = "<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/><Override PartName='/xl/worksheets/sheet1.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml'/></Types>",
        ["_rels/.rels"] = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='office' Type='" + Rel + "/officeDocument' Target='xl/workbook.xml'/></Relationships>",
        ["xl/workbook.xml"] = "<workbook xmlns='" + Ns + "' xmlns:r='" + Rel + "'><sheets><sheet name='Cierre ficticio' sheetId='1' r:id='r1'/></sheets></workbook>",
        ["xl/_rels/workbook.xml.rels"] = "<Relationships xmlns='http://schemas.openxmlformats.org/package/2006/relationships'><Relationship Id='r1' Type='" + Rel + "/worksheet' Target='worksheets/sheet1.xml'/></Relationships>",
        [Sheet] = "<worksheet xmlns='" + Ns + "'><sheetData>" +
            "<row r='1'>" + Text("A1", "periodo") + Text("B1", "importe") + Text("C1", "moneda") + Text("D1", "fecha") + "</row>" +
            "<row r='2'>" + Text("A2", "enero 2026") + "<c r='B2'><v>" + amount + "</v></c>" + Text("C2", "MXN") + "<c r='D2' t='d'><v>2026-01-15</v></c></row>" +
            "<row r='3'>" + Text("A3", "enero 2026") + "<c r='B3'><v>50.00</v></c>" + Text("C3", "USD") + "</row>" +
            "<row r='4'>" + Text("A4", "febrero 2026") + "<c r='B4'><v>0</v></c>" + Text("C4", "MXN") + "</row>" +
            "<row r='5'>" + Text("A5", "marzo 2026") + Text("C5", "MXN") + "</row></sheetData></worksheet>"
    };
    private static string Text(string cell, string value) => "<c r='" + cell + "' t='inlineStr'><is><t>" + value + "</t></is></c>";
    internal static byte[] Zip(Dictionary<string, string> parts)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
            foreach (var (name, xml) in parts)
            { using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false)); writer.Write(xml); }
        return output.ToArray();
    }
}

