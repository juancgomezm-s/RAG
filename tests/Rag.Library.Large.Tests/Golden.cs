using System.Text;
using Rag.Core;

/// <summary>
/// Extraction of thousands of small documents, valid and invalid, reduced to one digest per case. Run it with the previous
/// Rag.Core.dll and with this one: both files must be identical, because published identifiers depend on them.
/// </summary>
internal static class Golden
{
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    internal static void Run(string output, string scratch)
    {
        Directory.CreateDirectory(scratch);
        using var writer = new StreamWriter(output);
        void Case(string name, object value) => writer.WriteLine(name + " " + Wire.Hash(Wire.Encode(value)));
        var random = new Random(20261228);

        var csv = new DocumentCorpusSpec("s", ["a.csv"], MaxFileBytes: 1048576) { CsvExtractor = DocumentCsvExtraction.Extractor };
        void Csv(string name, byte[] bytes, DocumentCorpusSpec spec)
        {
            var result = DocumentCsvExtraction.Extract("s", "a.csv", bytes, Hash(bytes), spec, default);
            Case(name + " " + result.State + " " + result.DiagnosticCode + " " + result.Segments.Count, result);
            writer.WriteLine("  " + DocumentCsvExtraction.ValidateContent(bytes, default));
        }
        var alphabet = new[] { "a", "b", ",", ",", "\"", "\"", "\r\n", "\n", "\r", "é", "😀", "\t", " ", "x,y", "\"a\"", "\"q\"\"q\"", "\u0001", "\ufeff", "a,b\n", "c,d\r\n" };
        for (var i = 0; i < 6000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(0, 18)).Select(_ => alphabet[random.Next(alphabet.Length)]));
            Csv("csv-" + i, Encoding.UTF8.GetBytes(i % 3 == 0 ? "h1,h2\n" + text : text), i % 7 == 0 ? csv with { MaxSegments = 2 } : csv);
        }
        string Rows(int columns, int rows, int width) => string.Join(",", Enumerable.Range(0, columns).Select(c => "c" + c)) + "\n"
            + string.Concat(Enumerable.Range(0, rows).Select(r => string.Join(",", Enumerable.Range(0, columns).Select(c => new string('v', width) + r)) + "\n"));
        foreach (var (columns, rows, width) in new[] { (64, 3, 1), (65, 3, 1), (2, 5000, 1), (2, 5001, 1), (3, 9, 700), (3, 9, 3000), (1, 1, 60000), (1, 0, 1), (4, 32, 5), (4, 33, 5), (1, 3, 90000) })
            foreach (var segments in new[] { 32, 5000 })
                Csv($"csv-size-{columns}-{rows}-{width}-{segments}", Encoding.UTF8.GetBytes(Rows(columns, rows, width)), csv with { MaxSegments = segments });
        Csv("csv-header-long", Encoding.UTF8.GetBytes(new string('h', 257) + ",b\n1,2\n"), csv);
        Csv("csv-quoted-long", Encoding.UTF8.GetBytes("a,b\n\"" + new string('q', 200000) + "\",2\n"), csv);
        Csv("csv-invalid-utf8", [97, 44, 98, 10, 0xff, 44, 98, 10], csv);
        Csv("csv-surrogate-boundary", Encoding.UTF8.GetBytes("a,b\n" + new string('x', 32765) + "😀" + new string('y', 40) + ",2\n"), csv);
        Csv("csv-utf16", [0xff, 0xfe, 97, 0], csv);
        Csv("csv-empty", [], csv);

        void Package(string kind, string name, (string, Action<TextWriter>)[] parts, int segments)
        {
            var file = Path.Combine(scratch, "x.zip");
            Files.Zip(file, parts);
            var bytes = File.ReadAllBytes(file);
            var spec = new DocumentCorpusSpec("s", ["a." + kind], MaxFileBytes: 1048576, MaxSegments: segments)
            { DocxExtractor = kind == "docx" ? DocumentDocxExtraction.Extractor : null, XlsxExtractor = kind == "xlsx" ? DocumentXlsxExtraction.Extractor : null };
            if (kind == "docx")
            {
                var r = DocumentDocxExtraction.Extract("s", "a.docx", bytes, Hash(bytes), spec, default);
                Case(name + " " + r.State + " " + r.DiagnosticCode + " " + r.Segments.Count, r);
                writer.WriteLine("  " + DocumentDocxExtraction.ValidatePackage(bytes, default));
            }
            else
            {
                var r = DocumentXlsxExtraction.Extract("s", "a.xlsx", bytes, Hash(bytes), spec, default);
                Case(name + " " + r.State + " " + r.DiagnosticCode + " " + r.Segments.Count, r);
                writer.WriteLine("  " + DocumentXlsxExtraction.ValidateContent(bytes, default));
            }
        }
        var pieces = new[] { "<w:p/>", Files.Paragraph("texto ficticio"), Files.Paragraph(new string('ñ', 1500)), Files.Paragraph("a\tb"), "<w:p><w:pPr><w:pStyle w:val='Titulo'/></w:pPr><w:r><w:t>x</w:t></w:r></w:p>",
            "<w:p><w:r><w:br/></w:r></w:p>", "<w:p><w:r><w:drawing/></w:r></w:p>", "<w:p><w:ins><w:r><w:t>x</w:t></w:r></w:ins></w:p>", "<w:p><w:pPr><w:numPr/></w:pPr></w:p>",
            "<w:tbl><w:tblPr/><w:tblGrid/><w:tr><w:tc>" + Files.Paragraph("celda") + "</w:tc></w:tr></w:tbl>", "<w:tbl><w:tr><w:tc/></w:tr></w:tbl>", "<w:sectPr/>", "<w:p><w:hyperlink><w:r><w:t>enlace</w:t></w:r></w:hyperlink></w:p>", "<w:sdt/>" };
        for (var i = 0; i < 1500; i++)
        {
            var good = i % 2 == 0;
            var body = string.Concat(Enumerable.Range(0, random.Next(1, 7)).Select(_ => pieces[random.Next(good ? 4 : pieces.Length)]));
            Package("docx", "docx-" + i, Files.DocxParts(w => w.Write(body)), i % 5 == 0 ? 3 : 32);
        }
        foreach (var count in new[] { 31, 32, 33, 5000, 5001 })
            Package("docx", "docx-count-" + count, Files.DocxParts(w => { for (var i = 0; i < count; i++) w.Write(Files.Paragraph("p" + i)); }), count > 100 ? 5000 : 32);

        var cells = new[] { "<c r='A{0}'><v>12.50</v></c>", "<c r='A{0}' t='str'><v>texto</v></c>", "<c r='B{0}' t='d'><v>2026-01-15</v></c>", "<c r='C{0}'/>", "<c r='B{0}'><f>1+1</f><v>2</v></c>", "<c r='B{0}' t='e'><v>#N/A</v></c>",
            "<c r='D{0}'><v>1</v></c>", "<c r='A{0}' s='3'><v>1</v></c>", "<c r='A{0}' t='s'><v>0</v></c>", "<c r='A9{0}'><v>1</v></c>" };
        for (var i = 0; i < 1500; i++)
        {
            var good = i % 2 == 0;
            var rows = new StringBuilder("<row r='1'>" + Files.Cell("A1", "uno") + Files.Cell("B1", "dos") + Files.Cell("C1", "tres") + "</row>");
            for (var row = 2; row < 2 + random.Next(0, 6); row++)
                rows.Append(good || random.Next(8) > 0 ? $"<row r='{row}'>" : $"<row r='{row}' hidden='1'>")
                    .Append(string.Concat(Enumerable.Range(0, random.Next(0, 4)).Select(_ => string.Format(cells[random.Next(good ? 4 : cells.Length)], row)))).Append("</row>");
            if (random.Next(12) == 0) rows.Append(random.Next(2) == 0 ? "<mergeCells/>" : "<otro/>");
            Package("xlsx", "xlsx-" + i, Files.XlsxParts(1 + random.Next(2), (w, _) => w.Write(rows), i % 9 == 0 ? w => w.Write("<sst xmlns='http://schemas.openxmlformats.org/spreadsheetml/2006/main'><si><t>compartido</t></si></sst>") : null), i % 5 == 0 ? 2 : 32);
        }
        foreach (var (sheets, count) in new[] { (8, 4), (9, 4), (1, 32), (1, 33), (1, 5000), (1, 5001), (2, 2500), (2, 2501) })
            Package("xlsx", $"xlsx-count-{sheets}-{count}", Files.XlsxParts(sheets, (w, _) =>
            {
                w.Write("<row r='1'>" + Files.Cell("A1", "uno") + "</row>");
                for (var i = 2; i <= count + 1; i++) w.Write($"<row r='{i}'><c r='A{i}'><v>{i}</v></c></row>");
            }), 5000);

        // Whole versions, as they are published.
        foreach (var (name, text) in new[] { ("a.txt", "Texto ficticio.\r\nSegunda línea."), ("b.md", "\ufeff# Título\n\n" + new string('x', 5000)), ("c.csv", "a,b\r\n1,2\r\n3,4"), ("e.txt", "") })
        {
            if (text.Length == 0) continue;
            var bundle = Workspace.ExtractLibraryVersion(scratch, Wire.Hash(name), name, Encoding.UTF8.GetBytes(text), 32);
            // The snapshot holds the scratch folder, so only the extraction is comparable.
            Case("version-" + name, bundle.Result.Resources.Single().Segments.Select(s => new { s.Number, s.Text, s.Location, s.Sha256 }).ToList());
        }
    }
}
