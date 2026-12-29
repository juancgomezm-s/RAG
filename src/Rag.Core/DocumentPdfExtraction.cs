using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

internal static class DocumentPdfExtraction
{
    // Keep the legacy identifiers immutable. New structure-aware extraction is opt-in.
    internal const string Version = "document-pdf-corpus/1";
    internal const string StructuredVersion = "document-pdf-corpus/2";
    internal const string Extractor = "docling-native/2.139.0+core.2.99.0+parse.7.22.1";
    internal const string StructuredExtractor = LocalDoclingWorker.StructuredExtractor;
    private const string HistoricalExtractor = "docling-native/2.139.0+core.2.98.0+parse.7.22.1";
    internal const int MaxPages = 64;
    // A larger file is read in windows of pages; every window becomes one part of the document.
    internal const int MaxLargePages = 5000;
    internal const int WindowPages = 32;
    internal const int MaxStructuredBlocksPerPage = 8192;
    internal const int MaxStructuredBlocksTotal = 65536;
    internal const int MaxReportUtf8Bytes = 16 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);
    internal static bool IsStructuredExtractor(string? extractor) => extractor == StructuredExtractor;
    internal static bool SupportsExtractor(string? extractor) => extractor is Extractor or HistoricalExtractor or StructuredExtractor;
    internal static string VersionFor(DocumentCorpusSpec spec) => IsStructuredExtractor(spec.PdfExtractor) ? StructuredVersion : Version;

    internal static void ValidateReport(DocumentCorpusSpec spec, string sourceSha256, DocumentPdfReport report, int firstPage = 1)
    {
        Wire.Require(report is not null && report.Extractor == spec.PdfExtractor && report.SourceSha256 == sourceSha256,
            "El informe PDF requiere el extractor fijado y la huella de la versión seleccionada.");
        Wire.Require(report.Pages is { Count: >= 1 and <= MaxPages }, "El informe PDF requiere de 1 a 64 páginas.");
        var structuredMode = IsStructuredExtractor(report.Extractor);
        long total = 0;
        var totalBlocks = 0;
        for (var i = 0; i < report.Pages.Count; i++)
        {
            var page = report.Pages[i];
            Wire.Require(page is not null && page.Page == firstPage + i && page.Text is not null && page.Text.Length <= spec.MaxTotalBytes,
                "Las páginas PDF deben ser consecutivas y contener texto acotado.");
            byte[] pageBytes;
            try { pageBytes = Utf8.GetBytes(page.Text); }
            catch (EncoderFallbackException) { throw new InvalidOperationException("El texto PDF contiene Unicode inválido."); }
            total += pageBytes.Length;
            Wire.Require(total <= spec.MaxTotalBytes, "El texto extraído del PDF excede el presupuesto.");

            if (page.StructuredBlocks is null) continue;
            Wire.Require(structuredMode, "El extractor fijado no puede publicar metadatos estructurales.");
            Wire.Require(page.StructuredBlocks.Count <= MaxStructuredBlocksPerPage
                && (page.StructuredBlocks.Count > 0 || page.Text.Length == 0)
                && totalBlocks <= MaxStructuredBlocksTotal - page.StructuredBlocks.Count,
                "Los metadatos estructurales exceden el presupuesto de bloques.");
            totalBlocks += page.StructuredBlocks.Count;
            ValidateStructuredBlocks(page, pageBytes);
        }

        // Bound direct fixture/custom-extractor callers as well as LocalDoclingWorker output.
        var reportBytes = Utf8.GetByteCount(Wire.Encode(report));
        Wire.Require(reportBytes <= MaxReportUtf8Bytes, "El informe PDF excede el presupuesto JSON de 16 MiB.");
    }

    private static void ValidateStructuredBlocks(DocumentPdfPage page, byte[] pageBytes)
    {
        var offset = 0;
        for (var i = 0; i < page.StructuredBlocks!.Count; i++)
        {
            var block = page.StructuredBlocks[i];
            Wire.Require(block is not null && block.Order == i && block.Kind is ("paragraph" or "heading" or "list_item" or "other")
                && !string.IsNullOrEmpty(block.Text) && (block.HeadingLevel is null or >= 1 and <= 16)
                && (block.Kind == "heading" || block.HeadingLevel is null),
                "Bloque PDF estructurado inválido.");
            byte[] blockBytes;
            try { blockBytes = Utf8.GetBytes(block.Text); }
            catch (EncoderFallbackException) { throw new InvalidOperationException("El bloque PDF contiene Unicode inválido."); }
            Wire.Require(block.TextUtf8Start == offset && block.TextUtf8Length == blockBytes.Length
                && block.TextUtf8Length > 0 && block.TextUtf8Start >= 0
                && block.TextUtf8Start <= pageBytes.Length
                && block.TextUtf8Length <= pageBytes.Length - block.TextUtf8Start
                && pageBytes.AsSpan(block.TextUtf8Start, block.TextUtf8Length).SequenceEqual(blockBytes),
                "El bloque PDF no coincide exactamente con su tramo UTF-8 derivado.");
            offset += block.TextUtf8Length;
            if (i + 1 < page.StructuredBlocks.Count)
            {
                Wire.Require(offset < pageBytes.Length && pageBytes[offset] == (byte)'\n',
                    "Los bloques PDF deben separarse exactamente con LF.");
                offset++;
            }
        }
        Wire.Require(offset == pageBytes.Length, "Los bloques PDF no cubren todo el texto derivado de la página.");
    }

    internal static (DocumentTextState State, List<DocumentSegment> Segments) Project(DocumentCorpusSpec spec,
        DocumentPdfReport report, CancellationToken cancellation)
    {
        var segments = new List<DocumentSegment>();
        foreach (var page in report.Pages)
        {
            cancellation.ThrowIfCancellationRequested();
            var structured = page.StructuredBlocks is not null && ValidText(page.Text)
                ? TryProjectStructuredPage(page, spec, segments.Count, spec.MaxSegments - segments.Count, cancellation)
                : null;
            if (structured is not null)
            {
                segments.AddRange(structured);
                continue;
            }

            var draft = DocumentTextExtraction.Extract(Utf8.GetBytes(page.Text), "utf-8", spec,
                spec.MaxSegments - segments.Count, cancellation);
            if (draft.State is not (DocumentTextState.Ready or DocumentTextState.Empty))
                return (draft.State, []);
            if (draft.BomBytes != 0) return (DocumentTextState.InvalidText, []);
            foreach (var chunk in draft.Segments)
                segments.Add(chunk with { Number = segments.Count, Location = new(0, 0, null) { PdfPage = page.Page } });
        }
        return segments.Any(segment => !string.IsNullOrWhiteSpace(segment.Text))
            ? (DocumentTextState.Ready, segments) : (DocumentTextState.PdfNoText, []);
    }

    private static bool ValidText(string text)
    {
        if (text.StartsWith('\uFEFF')) return false;
        var position = 0;
        while (position < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(position), out var rune, out var consumed) != System.Buffers.OperationStatus.Done
                || Rune.IsControl(rune) && rune.Value is not (9 or 10 or 13)) return false;
            position += consumed;
        }
        return true;
    }

    private static List<DocumentSegment>? TryProjectStructuredPage(DocumentPdfPage page, DocumentCorpusSpec spec,
        int numberBase, int remainingSegments, CancellationToken cancellation)
    {
        var blocks = page.StructuredBlocks!;
        byte[] pageBytes;
        try { pageBytes = Utf8.GetBytes(page.Text); }
        catch (EncoderFallbackException) { return null; }

        // Do not cut a source block into fragments and then present one as a complete fact.
        if (blocks.Any(block => block.TextUtf8Length > spec.MaxSegmentBytes)) return null;

        var ranges = new List<(int Start, int End, int FirstBlock, int AfterLastBlock)>();
        var segmentStart = 0;
        var firstBlock = 0;
        for (var next = 1; next < blocks.Count; next++)
        {
            cancellation.ThrowIfCancellationRequested();
            var nextBlockEnd = blocks[next].TextUtf8Start + blocks[next].TextUtf8Length;
            if (nextBlockEnd - segmentStart <= spec.MaxSegmentBytes) continue;

            var previousBlockEnd = blocks[next - 1].TextUtf8Start + blocks[next - 1].TextUtf8Length;
            var boundary = blocks[next].TextUtf8Start;
            var end = boundary - segmentStart <= spec.MaxSegmentBytes ? boundary : previousBlockEnd;
            if (end <= segmentStart || end - segmentStart > spec.MaxSegmentBytes) return null;
            ranges.Add((segmentStart, end, firstBlock, next));
            segmentStart = end;
            firstBlock = next;
        }
        if (pageBytes.Length <= segmentStart || pageBytes.Length - segmentStart > spec.MaxSegmentBytes) return null;
        ranges.Add((segmentStart, pageBytes.Length, firstBlock, blocks.Count));
        if (ranges.Count > remainingSegments) return null;

        var projected = new List<DocumentSegment>(ranges.Count);
        foreach (var range in ranges)
        {
            cancellation.ThrowIfCancellationRequested();
            var bytes = pageBytes.AsSpan(range.Start, range.End - range.Start).ToArray();
            string text;
            try { text = Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { return null; }
            var localBlocks = blocks.Skip(range.FirstBlock).Take(range.AfterLastBlock - range.FirstBlock)
                .Select(block => new DocumentPdfSegmentBlock(block.Order, block.Kind,
                    block.TextUtf8Start - range.Start, block.TextUtf8Length, block.HeadingLevel)).ToList();
            if (localBlocks.Count == 0) return null;
            projected.Add(new("", numberBase + projected.Count, text, new(0, 0, null) { PdfPage = page.Page },
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), "")
            {
                PdfStructure = new(range.Start, localBlocks)
            });
        }
        return projected;
    }

    internal static DocumentPdfReport Rehydrate(string extractor, string sourceSha256, List<DocumentPdfPage> pages,
        DocumentPdfOrigin origin)
    {
        if (origin.StructuredPages is null) return new(extractor, sourceSha256, pages);
        var structuredPages = origin.StructuredPages;
        Wire.Require(structuredPages is { Count: >= 1 and <= MaxPages }
            && structuredPages.All(page => page is not null)
            && structuredPages.Select(p => p.Page).SequenceEqual(structuredPages.Select(p => p.Page).Distinct().Order()),
            "Páginas PDF estructuradas duplicadas o desordenadas.");
        var structures = structuredPages!.ToDictionary(page => page.Page);
        var totalBlocks = 0;
        foreach (var structure in structuredPages)
        {
            Wire.Require(structure.Blocks is { Count: <= MaxStructuredBlocksPerPage }
                && totalBlocks <= MaxStructuredBlocksTotal - structure.Blocks.Count
                && structure.Blocks.All(block => block is not null),
                "Bloques PDF persistidos ausentes o fuera de presupuesto.");
            totalBlocks += structure.Blocks.Count;
        }
        Wire.Require(structures.Keys.All(page => page >= 1 && page <= pages.Count), "Estructura PDF fuera de las páginas del documento.");
        var rehydrated = pages.Select(page =>
        {
            if (!structures.TryGetValue(page.Page, out var structure)) return page;
            var bytes = Utf8.GetBytes(page.Text);
            Wire.Require(structure.Blocks is not null, "Bloques de página PDF ausentes.");
            var blocks = structure.Blocks.Select(block =>
            {
                Wire.Require(block is not null, "Span de bloque PDF ausente.");
                Wire.Require(block.TextUtf8Start >= 0 && block.TextUtf8Start <= bytes.Length && block.TextUtf8Length > 0
                    && block.TextUtf8Length <= bytes.Length - block.TextUtf8Start,
                    "Tramo estructural PDF fuera del texto derivado.");
                string text;
                try { text = Utf8.GetString(bytes, block.TextUtf8Start, block.TextUtf8Length); }
                catch (DecoderFallbackException) { throw new InvalidOperationException("Tramo estructural PDF en límite Unicode inválido."); }
                return new DocumentPdfBlock(block.Order, block.Kind, text, block.TextUtf8Start,
                    block.TextUtf8Length, block.HeadingLevel);
            }).ToList() ?? throw new InvalidOperationException("Bloques de página PDF ausentes.");
            return page with { StructuredBlocks = blocks };
        }).ToList();
        return new(extractor, sourceSha256, rehydrated);
    }

    internal static DocumentPdfOrigin Origin(string sourceId, string path, DocumentPdfReport report)
    {
        var stable = Wire.Id("document-source-unit/1", sourceId, path);
        var structures = report.Pages.Where(page => page.StructuredBlocks is not null)
            .Select(page => new DocumentPdfPageStructure(page.Page, page.StructuredBlocks!
                .Select(block => new DocumentPdfBlockSpan(block.Order, block.Kind, block.TextUtf8Start,
                    block.TextUtf8Length, block.HeadingLevel)).ToList())).ToList();
        return new(stable, Wire.Id(stable, report.SourceSha256), report.Pages.Count, Wire.Hash(Wire.Encode(report)))
        {
            StructuredPages = structures.Count == 0 ? null : structures
        };
    }

    /// <summary>A complete report of a small file, cut at the same pages the worker uses for a large one.</summary>
    internal static IEnumerable<DocumentPdfWindow> Windows(DocumentPdfReport report, int fromPage) =>
        report.Pages.Where(page => page.Page >= fromPage).Chunk(WindowPages)
            .Select(pages => new DocumentPdfWindow(report.Pages.Count, report with { Pages = [.. pages] }));

    /// <summary>The part of a document held by one window of pages. A window without text gives a part without fragments.</summary>
    internal static DocumentPart WindowPart(LibraryDocument document, string name, string partVersionId, int number,
        DocumentPdfWindow window, CancellationToken cancellation)
    {
        var first = number * WindowPages + 1;
        var spec = DocumentLargeExtraction.Spec(document, name, new(DocumentLargeExtraction.Profile, number, first, window.Report.Pages.Count));
        Wire.Require(window.PageCount is >= 1 and <= MaxLargePages
            && window.Report.Pages.Count == Math.Min(WindowPages, window.PageCount - first + 1), "La ventana de páginas del PDF está incompleta.");
        ValidateReport(spec, document.Sha256, window.Report, first);
        var (state, segments) = Project(spec, window.Report, cancellation);
        if (state is not (DocumentTextState.Ready or DocumentTextState.PdfNoText))
            throw new DocumentUnreadableException(state == DocumentTextState.SegmentBudget ? "TOO_MANY_FRAGMENTS" : "PDF_INVALID_TEXT",
                DocumentLargeExtraction.Reason(state == DocumentTextState.SegmentBudget ? "TOO_MANY_FRAGMENTS" : "PDF_INVALID_TEXT"));
        return new(number, first, window.Report.Pages.Count, 0, segments)
        { Pdf = Origin(partVersionId, name, window.Report) with { PageCount = window.PageCount } };
    }

    internal static List<DocumentResource> Read(Snapshot snapshot, DocumentCorpusPlan plan, DocumentPdfReport report,
        CancellationToken cancellation)
    {
        var path = plan.Spec.Units.Single();
        var entry = snapshot.Entries.Single(e => e.Path == path);
        ValidateReport(plan.Spec, entry.Sha256!, report);
        var header = false;
        var observation = EvidenceAuditReader.Read(snapshot.Root, new(path, entry.Sha256!, entry.Bytes!.Value, []),
            new(MaxFileBytes: plan.Spec.MaxFileBytes), plan.Spec.MaxTotalBytes, cancellation,
            bytes => header = bytes.AsSpan().StartsWith("%PDF-"u8));
        cancellation.ThrowIfCancellationRequested();
        var draft = observation.Status != EvidenceAuditStatus.VerifiedAtRead
            ? (DocumentTextState.Unavailable, new List<DocumentSegment>())
            : header ? Project(plan.Spec, report, cancellation) : (DocumentTextState.InvalidText, []);
        return [new DocumentResource("", path, entry.Sha256!, observation, draft.Item1, 0, draft.Item2)
        {
            Pdf = draft.Item1 == DocumentTextState.Ready ? Origin(snapshot.SourceId, path, report) : null
        }];
    }

    internal static bool ValidAnchor(EvidenceLocation location, string unitPath, string version) =>
        location is { PdfPage: >= 1 and <= MaxPages, ByteOffset: 0, ByteLength: 0, Symbol: null }
        && IsPdf(unitPath) && version is Version or StructuredVersion;
}
