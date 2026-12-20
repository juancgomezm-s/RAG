using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

internal static class DocumentTextExtraction
{
    internal const string Version = "document-corpus/1";
    internal const string Kind = "local.document-corpus.v1";
    internal static string VersionFor(DocumentCorpusSpec spec) => spec.XlsxExtractor is not null ? DocumentXlsxExtraction.Version : spec.CsvExtractor is not null
        ? DocumentCsvExtraction.Version
        : spec.DocxExtractor is not null ? DocumentDocxExtraction.Version
        : spec.PdfExtractor is null ? Version : DocumentPdfExtraction.VersionFor(spec);
    internal static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is ".txt" or ".md" or ".docx" or ".csv" or ".xlsx";

    internal static void ValidateSpec(DocumentCorpusSpec spec)
    {
        Wire.Require(spec is not null && spec.Key is { Length: >= 1 and <= 128 }
            && spec.Key.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'), "Clave del corpus documental inválida.");
        var formatExtractors = (spec.PdfExtractor is null ? 0 : 1) + (spec.DocxExtractor is null ? 0 : 1)
            + (spec.CsvExtractor is null ? 0 : 1) + (spec.XlsxExtractor is null ? 0 : 1);
        Wire.Require(formatExtractors <= 1, "El corpus debe elegir un único extractor de formato.");
        if (spec.XlsxExtractor is not null)
            Wire.Require(spec.XlsxExtractor == DocumentXlsxExtraction.Extractor && spec.Units is { Count: 1 }
                && Paths.SafeRelative(spec.Units[0]) && IsXlsx(spec.Units[0]), "Cada plan XLSX procesa un único libro local.");
        else if (spec.CsvExtractor is not null)
            Wire.Require(spec.CsvExtractor == DocumentCsvExtraction.Extractor && spec.Units is { Count: 1 }
                && spec.Units.All(path => Paths.SafeRelative(path) && IsCsv(path))
                && spec.Units.SequenceEqual(spec.Units.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
                "Cada plan CSV procesa exactamente una unidad .csv con el extractor local.");
        else if (spec.DocxExtractor is not null)
            Wire.Require(spec.DocxExtractor == DocumentDocxExtraction.Extractor
                && spec.Units is { Count: 1 }
                && spec.Units.All(path => Paths.SafeRelative(path) && IsDocx(path))
                && spec.Units.SequenceEqual(spec.Units.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
                "Cada plan DOCX procesa exactamente una unidad .docx con el extractor local.");
        else if (spec.PdfExtractor is null)
            Wire.Require(spec.Units is { Count: >= 1 and <= 32 } && spec.Units.All(path => Paths.SafeRelative(path) && Supports(path))
                && spec.Units.All(path => !IsDocx(path) && !IsCsv(path) && !IsXlsx(path))
                && spec.Units.SequenceEqual(spec.Units.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), "Seleccione de 1 a 32 documentos .txt/.md distintos y ordenados.");
        else
            Wire.Require(DocumentPdfExtraction.SupportsExtractor(spec.PdfExtractor) && spec.Units is { Count: 1 }
                && Paths.SafeRelative(spec.Units[0]) && DocumentPdfExtraction.IsPdf(spec.Units[0]), "Seleccione un PDF con el extractor admitido.");
        Wire.Require(spec.MaxFileBytes is >= 1 and <= 1048576 && spec.MaxTotalBytes is >= 1 and <= 4194304
            && spec.MaxSegmentBytes is >= 128 and <= 8192 && spec.MaxSegments is >= 1 and <= 5000,
            "Presupuestos de corpus documental fuera de rango.");
    }

    internal static bool IsDocx(string path) => Path.GetExtension(path).Equals(".docx", StringComparison.OrdinalIgnoreCase);
    internal static bool IsXlsx(string path) => Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase);
    internal static bool IsCsv(string path) => Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    internal static (DocumentTextState State, int BomBytes, List<DocumentSegment> Segments) Extract(
        byte[] bytes, string? encodingName, DocumentCorpusSpec spec, int remainingSegments, CancellationToken cancellation)
    {
        if (!AblAnalyzer.TryEncoding(encodingName, out var encoding)) return (DocumentTextState.EncodingUnknown, 0, []);
        var bom = AblAnalyzer.Bom(bytes);
        if (bom.Length > 0 && bom.CodePage != encoding.CodePage) return (DocumentTextState.EncodingMismatch, 0, []);
        string text;
        try { text = encoding.GetString(bytes, bom.Length, bytes.Length - bom.Length); }
        catch (DecoderFallbackException) { return (DocumentTextState.InvalidText, 0, []); }
        if (text.Length == 0) return (DocumentTextState.Empty, bom.Length, []);
        var segments = new List<DocumentSegment>();
        int start = 0, position = 0, byteStart = bom.Length, byteLength = 0, preferredEnd = 0, preferredBytes = 0;
        while (position < text.Length)
        {
            cancellation.ThrowIfCancellationRequested();
            var status = Rune.DecodeFromUtf16(text.AsSpan(position), out var rune, out var consumed);
            if (status != OperationStatus.Done || Rune.IsControl(rune) && rune.Value is not (9 or 10 or 13))
                return (DocumentTextState.InvalidText, 0, []);
            var length = encoding.GetByteCount(text.AsSpan(position, consumed));
            if (byteLength + length > spec.MaxSegmentBytes)
            {
                if (segments.Count == remainingSegments) return (DocumentTextState.SegmentBudget, 0, []);
                var end = preferredEnd > start ? preferredEnd : position;
                var count = preferredEnd > start ? preferredBytes : byteLength;
                segments.Add(Segment(bytes, text, segments.Count, start, end, byteStart, count));
                start = end; position = end; byteStart += count; byteLength = 0; preferredEnd = end; preferredBytes = 0;
                continue;
            }
            position += consumed;
            byteLength += length;
            if (Rune.IsWhiteSpace(rune)) { preferredEnd = position; preferredBytes = byteLength; }
        }
        if (segments.Count == remainingSegments) return (DocumentTextState.SegmentBudget, 0, []);
        segments.Add(Segment(bytes, text, segments.Count, start, position, byteStart, byteLength));
        return (DocumentTextState.Ready, bom.Length, segments);
    }

    private static DocumentSegment Segment(byte[] bytes, string text, int number, int start, int end, int offset, int length) =>
        new("", number, text[start..end], new(offset, length, null),
            Convert.ToHexString(SHA256.HashData(bytes.AsSpan(offset, length))).ToLowerInvariant(), "");

    internal static List<DocumentResource> Read(Snapshot snapshot, DocumentCorpusPlan plan, CancellationToken cancellation)
    {
        if (plan.Spec.DocxExtractor is not null)
            return ReadDocx(snapshot, plan, cancellation);
        if (plan.Spec.XlsxExtractor is not null) return ReadXlsx(snapshot, plan, cancellation);
        if (plan.Spec.CsvExtractor is not null)
            return ReadCsv(snapshot, plan, cancellation);

        var spec = plan.Spec;
        var inventory = snapshot.Entries.ToDictionary(e => e.Path, StringComparer.Ordinal);
        var files = new List<DocumentResource>();
        var remaining = spec.MaxSegments;
        long bytesRead = 0;
        var limits = new EvidenceAuditLimits(MaxFileBytes: spec.MaxFileBytes);
        foreach (var path in spec.Units)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = inventory[path];
            var draft = (State: DocumentTextState.Unavailable, BomBytes: 0, Segments: new List<DocumentSegment>());
            var observation = EvidenceAuditReader.Read(snapshot.Root, new(path, entry.Sha256!, entry.Bytes!.Value, []),
                limits, spec.MaxTotalBytes - bytesRead, cancellation,
                bytes => draft = Extract(bytes, snapshot.Profile.EncodingName, spec, remaining, cancellation));
            cancellation.ThrowIfCancellationRequested();
            files.Add(new("", path, entry.Sha256!, observation, draft.State, draft.BomBytes, draft.Segments));
            bytesRead += observation.BytesRead;
            remaining -= draft.Segments.Count;
        }
        return files;
    }

    private static List<DocumentResource> ReadDocx(Snapshot snapshot, DocumentCorpusPlan plan, CancellationToken cancellation)
    {
        var spec = plan.Spec;
        var inventory = snapshot.Entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var resources = new List<DocumentResource>(spec.Units.Count);
        var remainingSegments = spec.MaxSegments;
        var limits = new EvidenceAuditLimits(MaxFileBytes: spec.MaxFileBytes);
        foreach (var path in spec.Units)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = inventory[path];
            var extraction = new DocumentDocxExtractionResult(DocumentTextState.Unavailable, [], null, null);
            var observation = EvidenceAuditReader.Read(snapshot.Root,
                new(path, entry.Sha256!, entry.Bytes!.Value, []), limits, spec.MaxFileBytes, cancellation,
                bytes => extraction = DocumentDocxExtraction.Extract(snapshot.SourceId, path, bytes,
                    entry.Sha256!, spec, cancellation));
            cancellation.ThrowIfCancellationRequested();
            if (observation.Status == EvidenceAuditStatus.VerifiedAtRead && extraction.Segments.Count > remainingSegments)
                extraction = new(DocumentTextState.SegmentBudget, [], null, null);
            resources.Add(new("", path, entry.Sha256!, observation, extraction.State, 0, extraction.Segments)
            {
                Docx = extraction.Origin,
                DiagnosticCode = extraction.DiagnosticCode
            });
            remainingSegments -= extraction.Segments.Count;
        }
        return resources;
    }

    private static List<DocumentResource> ReadCsv(Snapshot snapshot, DocumentCorpusPlan plan, CancellationToken cancellation)
    {
        var spec = plan.Spec;
        var inventory = snapshot.Entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var resources = new List<DocumentResource>(spec.Units.Count);
        var limits = new EvidenceAuditLimits(MaxFileBytes: spec.MaxFileBytes);
        foreach (var path in spec.Units)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = inventory[path];
            var extraction = new DocumentCsvExtractionResult(DocumentTextState.Unavailable, [], null, null);
            var observation = EvidenceAuditReader.Read(snapshot.Root,
                new(path, entry.Sha256!, entry.Bytes!.Value, []), limits, spec.MaxFileBytes, cancellation,
                bytes => extraction = DocumentCsvExtraction.Extract(snapshot.SourceId, path, bytes,
                    entry.Sha256!, spec, cancellation));
            cancellation.ThrowIfCancellationRequested();
            resources.Add(new("", path, entry.Sha256!, observation, extraction.State, 0, extraction.Segments)
            {
                Csv = extraction.Origin,
                DiagnosticCode = extraction.DiagnosticCode
            });
        }
        return resources;
    }

    private static List<DocumentResource> ReadXlsx(Snapshot snapshot, DocumentCorpusPlan plan, CancellationToken cancellation)
    {
        var spec = plan.Spec;
        var inventory = snapshot.Entries.ToDictionary(entry => entry.Path, StringComparer.Ordinal);
        var resources = new List<DocumentResource>(spec.Units.Count);
        var limits = new EvidenceAuditLimits(MaxFileBytes: spec.MaxFileBytes);
        foreach (var path in spec.Units)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = inventory[path];
            var extraction = new DocumentXlsxExtractionResult(DocumentTextState.Unavailable, [], null, null);
            var observation = EvidenceAuditReader.Read(snapshot.Root,
                new(path, entry.Sha256!, entry.Bytes!.Value, []), limits, spec.MaxFileBytes, cancellation,
                bytes => extraction = DocumentXlsxExtraction.Extract(snapshot.SourceId, path, bytes,
                    entry.Sha256!, spec, cancellation));
            cancellation.ThrowIfCancellationRequested();
            resources.Add(new("", path, entry.Sha256!, observation, extraction.State, 0, extraction.Segments)
            {
                Xlsx = extraction.Origin,
                DiagnosticCode = extraction.DiagnosticCode
            });
        }
        return resources;
    }

    internal static bool Accepted(DocumentResource resource) => resource.Observation.Status == EvidenceAuditStatus.VerifiedAtRead
        && resource.TextState is DocumentTextState.Ready or DocumentTextState.Empty;
}
