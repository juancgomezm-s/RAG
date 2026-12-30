using System.Text;
using Rag.Core;

/// <summary>El corte por páginas y secciones: nada se pierde, nada se repite y cada pasaje habla de una página.</summary>
internal static class SectionCases
{
    private static (DocumentTextState State, int BomBytes, List<DocumentSegment> Segments) Cut(string text, bool sections = true, bool bom = false, int limit = 5000)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        if (bom) bytes = [0xEF, 0xBB, 0xBF, .. bytes];
        return DocumentTextExtraction.Extract(bytes, "utf-8", new("corte", ["guia.md"]) { TextSegmenter = sections ? DocumentTextExtraction.SectionSegmenter : null }, limit, default);
    }

    /// <summary>Los pasajes, unidos, son el archivo; cada uno cita sus bytes exactos y ninguno supera el máximo.</summary>
    private static bool Exact(string text, List<DocumentSegment> segments, int start = 0)
    {
        var bytes = Encoding.UTF8.GetBytes(text); long at = start;
        foreach (var segment in segments)
        {
            var length = Encoding.UTF8.GetByteCount(segment.Text);
            if (segment.Location.ByteOffset != at || segment.Location.ByteLength != length || length is 0 or > 2048
                || Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes.AsSpan((int)(at - start), length))) != segment.Sha256) return false;
            at += length;
        }
        return at - start == bytes.Length && string.Concat(segments.Select(s => s.Text)) == text;
    }

    internal static void Run(Action<string, bool, string> check)
    {
        static string Page(int number, string body) => $"## Página original {number}\n\n{body}\n\n";
        static string Words(string word, int count) => string.Concat(Enumerable.Range(0, count).Select(i => $"{word} número {i} con ñ y ®. "));
        var pages = "# Guía ficticia\n\n" + string.Concat(Enumerable.Range(1, 9).Select(n => Page(n, Words($"producto{n}", 12))));
        var cut = Cut(pages).Segments;
        check("una-pagina-un-pasaje", cut.Count == 9 && cut.Select((s, i) => s.Text.Contains($"producto{i + 1} ") && !s.Text.Contains($"producto{i + 2} ")).All(x => x), $"{cut.Count}");
        check("el-titulo-suelto-va-con-su-primera-pagina", cut[0].Text.StartsWith("# Guía ficticia") && Exact(pages, cut), "");
        check("antes-mezclaba-paginas", Cut(pages, sections: false).Segments.Any(s => s.Text.Split("## Página original").Length > 2), "");
        var withBom = Cut(pages, bom: true);
        check("marca-de-orden-de-bytes", withBom.BomBytes == 3 && Exact(pages, withBom.Segments, 3) && withBom.Segments.Count == 9, "");
        check("paginas-muy-cortas-se-juntan", Cut(Page(1, "Uno.") + Page(2, "Dos.") + Page(3, Words("tres", 10))).Segments.Count == 1, "");

        var code = "## Instalar\n\n" + Words("paso", 8) + "\n\n```sh\n# esto es un comentario\n" + Words("orden", 4) + "\n# otro\n```\n\n## Usar\n\n" + Words("uso", 8);
        check("una-almohadilla-en-codigo-no-es-titulo", Cut(code).Segments is { Count: 2 } parts && parts[1].Text.StartsWith("## Usar"), "");
        check("sin-espacio-no-es-titulo", Cut(Words("texto", 12) + "\n#etiqueta\n" + Words("mas", 4)).Segments.Count == 1, "");

        var longer = "## Ficha larga\n\n" + Words("intro", 38) + "\n\n### Ingredientes\n\n" + Words("lista", 30);
        var halves = Cut(longer).Segments;
        check("una-seccion-larga-se-corta-en-su-subtitulo", halves.Count == 2 && halves[1].Text.StartsWith("### Ingredientes") && Exact(longer, halves), string.Join(" | ", halves.Select(h => h.Text[..20])));
        var paragraphs = Words("primero", 44) + "\n\n" + Words("segundo", 30);
        check("o-entre-parrafos", Cut(paragraphs).Segments is { Count: 2 } two && two[1].Text.StartsWith("segundo"), "");
        check("windows-y-linux-igual", Cut(pages.Replace("\n", "\r\n")).Segments.Count == 9, "");
        check("texto-vacio", Cut("").State == DocumentTextState.Empty, "");
        check("respeta-el-maximo-de-fragmentos", Cut(pages, limit: 5).State == DocumentTextState.SegmentBudget, "");
        check("solo-markdown", DocumentTextExtraction.SegmenterFor("a/guia.MD", 10) is not null && DocumentTextExtraction.SegmenterFor("a.txt", 10) is null
            && DocumentTextExtraction.SegmenterFor("a.md", 17L * 1024 * 1024) is null, "");

        // Documentos al azar: el corte nunca pierde un byte ni deja pasajes diminutos en medio.
        var random = new Random(20261229); var failures = 0; string[] pieces = ["\n", "\n\n", "## Título\n", "# Otro\n", "### Sub\n", "```\n", "palabra ", "año® ", "😀 ", "\r\n", new string('x', 700), new string('ñ', 1500), "| a | b |\n"];
        for (var n = 0; n < 400; n++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 400)).Select(_ => pieces[random.Next(100) < 60 ? 6 : random.Next(pieces.Length)]));
            var result = Cut(text);
            if (result.State != DocumentTextState.Ready || !Exact(text, result.Segments)
                || result.Segments.SkipLast(1).Any(s => s.Location.ByteLength < DocumentTextExtraction.MinimumSectionBytes && !text.Contains(new string('x', 700)) && !text.Contains(new string('ñ', 1500)))) failures++;
        }
        check("cuatrocientos-documentos-al-azar-sin-perder-un-byte", failures == 0, $"{failures}");
    }
}
