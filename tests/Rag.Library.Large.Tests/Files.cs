using System.IO.Compression;
using System.Security;
using System.Text;

/// <summary>Synthetic documents of any size, written to disk without building them in memory.</summary>
internal static class Files
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly UTF8Encoding Utf8 = new(false);

    internal static void Text(string path, int lines, string tag = "contrato")
    {
        using var writer = new StreamWriter(path, false, Utf8);
        for (var i = 1; i <= lines; i++) writer.Write($"Línea {i}: el {tag} ficticio número {i} vence el día {i % 28 + 1} y su clave es TX{i:000000}.\n");
    }

    internal static void Csv(string path, int rows, string newline = "\r\n")
    {
        using var writer = new StreamWriter(path, false, Utf8);
        writer.Write("folio,cliente,nota,importe" + newline);
        for (var i = 1; i <= rows; i++) writer.Write($"CS{i:000000},\"Compañía ficticia, {i}\",\"nota {i}\ncon dos líneas y \"\"comillas\"\"\",{i * 3}.50{newline}");
    }

    internal static void Zip(string path, IEnumerable<(string Name, Action<TextWriter> Write)> parts)
    {
        using var file = new FileStream(path, FileMode.Create);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        foreach (var (name, write) in parts)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
            entry.LastWriteTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero); // the date is part of the package and of its hash
            using var writer = new StreamWriter(entry.Open(), Utf8);
            write(writer);
        }
    }

    internal static (string, Action<TextWriter>)[] DocxParts(Action<TextWriter> body, string? extra = null) =>
    [
        ("[Content_Types].xml", w => w.Write("<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/word/document.xml' ContentType='application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml'/></Types>")),
        ("_rels/.rels", w => w.Write($"<Relationships xmlns='{P}'><Relationship Id='r1' Type='{R}/officeDocument' Target='word/document.xml'/></Relationships>")),
        ("word/document.xml", w => { w.Write($"<w:document xmlns:w='{W}'><w:body>"); body(w); w.Write((extra ?? "") + "</w:body></w:document>"); })
    ];

    internal static string Paragraph(string text) => "<w:p><w:r><w:t xml:space='preserve'>" + SecurityElement.Escape(text) + "</w:t></w:r></w:p>";

    internal static void Docx(string path, int paragraphs, int padding = 0) => Zip(path, DocxParts(w =>
    {
        var random = new Random(5);
        for (var i = 1; i <= paragraphs; i++)
        {
            var noise = padding == 0 ? "" : " " + new string(Enumerable.Range(0, padding).Select(_ => (char)('a' + random.Next(26))).ToArray());
            if (i % 50 == 0)
                w.Write($"<w:tbl><w:tblPr/><w:tblGrid><w:gridCol/><w:gridCol/></w:tblGrid><w:tr><w:tc>{Paragraph("Clave DX" + i.ToString("000000"))}</w:tc><w:tc>{Paragraph("valor ficticio " + i)}</w:tc></w:tr></w:tbl>");
            else w.Write(Paragraph($"Párrafo {i}: la cláusula ficticia DX{i:000000} aplica al año {2000 + i % 30}.{noise}"));
        }
    }));

    internal static (string, Action<TextWriter>)[] XlsxParts(int sheets, Action<TextWriter, int> data, Action<TextWriter>? shared = null)
    {
        var parts = new List<(string, Action<TextWriter>)>
        {
            ("[Content_Types].xml", w => w.Write("<Types xmlns='http://schemas.openxmlformats.org/package/2006/content-types'><Default Extension='rels' ContentType='application/vnd.openxmlformats-package.relationships+xml'/><Default Extension='xml' ContentType='application/xml'/><Override PartName='/xl/workbook.xml' ContentType='application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml'/></Types>")),
            ("_rels/.rels", w => w.Write($"<Relationships xmlns='{P}'><Relationship Id='office' Type='{R}/officeDocument' Target='xl/workbook.xml'/></Relationships>")),
            ("xl/workbook.xml", w => w.Write($"<workbook xmlns='{S}' xmlns:r='{R}'><sheets>" + string.Concat(Enumerable.Range(1, sheets).Select(i => $"<sheet name='Hoja {i}' sheetId='{i}' r:id='r{i}'/>")) + "</sheets></workbook>")),
            ("xl/_rels/workbook.xml.rels", w => w.Write($"<Relationships xmlns='{P}'>" + string.Concat(Enumerable.Range(1, sheets).Select(i => $"<Relationship Id='r{i}' Type='{R}/worksheet' Target='worksheets/sheet{i}.xml'/>"))
                + (shared is null ? "" : $"<Relationship Id='s1' Type='{R}/sharedStrings' Target='sharedStrings.xml'/>") + "</Relationships>"))
        };
        if (shared is not null) parts.Add(("xl/sharedStrings.xml", shared));
        for (var i = 1; i <= sheets; i++)
        {
            var sheet = i;
            parts.Add(($"xl/worksheets/sheet{i}.xml", w => { w.Write($"<worksheet xmlns='{S}'><sheetData>"); data(w, sheet); w.Write("</sheetData></worksheet>"); }));
        }
        return [.. parts];
    }

    internal static string Cell(string address, string text) => $"<c r='{address}' t='inlineStr'><is><t>{SecurityElement.Escape(text)}</t></is></c>";

    internal static void Xlsx(string path, int sheets, int rows, bool shared = false) => Zip(path, XlsxParts(sheets, (w, sheet) =>
    {
        w.Write("<row r='1'>" + Cell("A1", "folio") + Cell("B1", "cliente") + Cell("C1", "importe") + "</row>");
        for (var i = 2; i <= rows + 1; i++)
            w.Write($"<row r='{i}'>" + Cell("A" + i, $"XL{sheet:00}{i:000000}") + (shared ? $"<c r='B{i}' t='s'><v>{i - 2}</v></c>" : Cell("B" + i, "Empresa ficticia " + i)) + $"<c r='C{i}'><v>{i}.25</v></c></row>");
    }, shared ? w =>
    {
        w.Write($"<sst xmlns='{S}' count='{rows}' uniqueCount='{rows}'>");
        for (var i = 0; i < rows; i++) w.Write($"<si><t>Empresa compartida {i}</t></si>");
        w.Write("</sst>");
    } : null));

    /// <summary>A PDF with one text line per entry, a valid cross-reference table and optional padding per page.</summary>
    internal static void Pdf(string path, int pages, int lines = 12, int padding = 0, bool text = true)
    {
        using var file = new FileStream(path, FileMode.Create);
        var offsets = new long[pages * 2 + 3];
        var random = new Random(9);
        void Write(string value) => file.Write(Encoding.Latin1.GetBytes(value));
        void Object(int number, string value) { offsets[number] = file.Position; Write($"{number} 0 obj\n{value}\nendobj\n"); }
        Write("%PDF-1.4\n");
        for (var page = 1; page <= pages; page++)
        {
            var content = new StringBuilder("BT /F1 10 Tf 50 780 Td 14 TL\n");
            for (var line = 1; text && line <= lines; line++) content.Append($"(Pagina {page} linea {line}: la poliza ficticia PD{page:00000}L{line:00} ampara el lote {page * 100 + line}.) Tj T*\n");
            content.Append("ET\n");
            if (padding > 0) content.Append("% ").Append(new string(Enumerable.Range(0, padding).Select(_ => (char)('a' + random.Next(26))).ToArray())).Append('\n');
            Object(page * 2 + 1, $"<< /Length {content.Length} >>\nstream\n{content}endstream");
            Object(page * 2 + 2, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 842] /Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >> /Contents {page * 2 + 1} 0 R >>");
        }
        Object(2, $"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(1, pages).Select(p => p * 2 + 2 + " 0 R"))}] >>");
        Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        var start = file.Position;
        Write($"xref\n0 {offsets.Length}\n0000000000 65535 f \n");
        for (var i = 1; i < offsets.Length; i++) Write($"{offsets[i]:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Length} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
    }
}
