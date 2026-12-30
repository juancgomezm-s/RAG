using System.Security.Cryptography;
using System.Text;

namespace Rag.Core;

/// <summary>
/// Bounded window of a document stored as several index versions. Start and Length count bytes of the original
/// (text, CSV), fragments of the document (DOCX, XLSX) or pages (PDF, Start is the first page).
/// </summary>
public sealed record DocumentCorpusPart(string Profile, int Number, long Start, long Length);

/// <summary>A document that cannot be read. The message is written for the person who added the file.</summary>
public sealed class DocumentUnreadableException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

internal sealed record DocumentPart(int Number, long Start, long Length, int BomBytes, List<DocumentSegment> Segments)
{
    internal DocumentCsvOrigin? Csv { get; init; }
    internal DocumentXlsxOrigin? Xlsx { get; init; }
    internal DocumentDocxOrigin? Docx { get; init; }
    internal DocumentPdfOrigin? Pdf { get; init; }
}

/// <summary>What a full read of a document found, used to describe every part with the totals of its document.</summary>
internal sealed record DocumentLargeTotals(int Parts, int Fragments, int Rows, int Sheets, int Blocks);

/// <summary>
/// Reads documents of any admitted size as a sequence of parts of at most <see cref="PartFragments"/> fragments or
/// <see cref="PartBytes"/> of text. Memory depends on the part, not on the file: text and CSV are read in windows and
/// OOXML parts are streamed from the package. The same file always produces the same parts.
/// </summary>
internal static class DocumentLargeExtraction
{
    internal const string Profile = "library-part/1";
    internal const int PartFragments = 256;
    internal const int PartBytes = 512 * 1024;
    internal const int MaxFragments = 100_000;
    internal const int MaxParts = 20_000;
    internal const long MaxFileBytes = 256L * 1024 * 1024;
    internal const long MaxPackageBytes = 64L * 1024 * 1024;
    /// <summary>What <see cref="MaxFragments"/> hold in plain text, so a file is refused by its size and not after reading it.</summary>
    internal const long MaxTextBytes = 192L * 1024 * 1024;
    internal const int MaxTextSegmentBytes = 2048;
    internal const int MaxRowSegmentBytes = 8192;
    private const string FragmentLimit = "El documento supera 100 000 fragmentos, el máximo por archivo.";

    /// <summary>Largest file admitted for this format in an indexed library.</summary>
    internal static long FileLimit(string path) =>
        DocumentTextExtraction.IsDocx(path) || DocumentTextExtraction.IsXlsx(path) ? MaxPackageBytes
        : DocumentTextExtraction.IsCsv(path) || DocumentPdfExtraction.IsPdf(path) ? MaxFileBytes : MaxTextBytes;

    internal static DocumentCorpusSpec Spec(LibraryDocument document, string name, DocumentCorpusPart part) =>
        new(document.VersionId, [name], MaxFileBytes: checked((int)FileLimit(name)), MaxTotalBytes: 4 * 1024 * 1024,
            MaxSegmentBytes: DocumentTextExtraction.IsCsv(name) || DocumentTextExtraction.IsXlsx(name) ? MaxRowSegmentBytes : MaxTextSegmentBytes,
            MaxSegments: PartFragmentLimit(name, document.TextSegmenter))
        {
            PdfExtractor = DocumentPdfExtraction.IsPdf(name) ? document.PdfExtractor ?? DocumentPdfExtraction.Extractor : null,
            DocxExtractor = DocumentTextExtraction.IsDocx(name) ? document.DocxExtractor ?? DocumentDocxExtraction.Extractor : null,
            CsvExtractor = DocumentTextExtraction.IsCsv(name) ? document.CsvExtractor ?? DocumentCsvExtraction.Extractor : null,
            XlsxExtractor = DocumentTextExtraction.IsXlsx(name) ? document.XlsxExtractor ?? DocumentXlsxExtraction.Extractor : null,
            TextSegmenter = document.TextSegmenter,
            Part = part
        };

    /// <summary>What a rejection code means for the person who added the file.</summary>
    internal static string Reason(string code) => code switch
    {
        "DOCX_INVALID_PACKAGE" => "El archivo está dañado o no es un documento de Word.",
        "DOCX_UNSUPPORTED_STRUCTURE" => "El documento de Word tiene elementos que no se pueden leer completos: imágenes, numeración automática, comentarios o control de cambios.",
        "DOCX_BUDGET_EXCEEDED" => "El contenido del documento de Word supera los límites de lectura.",
        "CSV_INVALID_FORMAT" => "El archivo CSV no tiene cabecera válida, separa con otro carácter o tiene filas con distinto número de columnas.",
        "CSV_UNSUPPORTED_ENCODING" => "El archivo CSV no está en UTF-8.",
        "CSV_BUDGET_EXCEEDED" => "El archivo CSV tiene más de 64 columnas o una fila demasiado larga.",
        "XLSX_INVALID_PACKAGE" => "El archivo está dañado o no es un libro de Excel.",
        "XLSX_EXTERNAL_REFERENCE" => "El libro de Excel depende de otros archivos o enlaces.",
        "XLSX_UNSUPPORTED_STRUCTURE" => "El libro de Excel tiene elementos que no se pueden leer completos: fórmulas, celdas combinadas, tablas, hojas ocultas o una primera fila sin títulos.",
        "XLSX_BUDGET_EXCEEDED" => "El libro de Excel supera los límites de lectura: 64 columnas, 64 hojas o una fila demasiado larga.",
        "PDF_NO_TEXT" => "El PDF no contiene texto; parece escaneado.",
        "PDF_UNREADABLE" => "El PDF está dañado, protegido o no se pudo leer completo.",
        "PDF_TIMEOUT" => "El PDF tardó demasiado en leerse. Se volverá a intentar en la próxima publicación.",
        "PDF_TOO_MANY_PAGES" => "El PDF supera 5000 páginas.",
        "PDF_INVALID_TEXT" => "El texto del PDF contiene caracteres que no se pueden guardar.",
        "NO_TEXT" => "El archivo no contiene texto.",
        "FILE_TOO_LARGE" => "El archivo supera el tamaño máximo de su formato.",
        "TOO_MANY_FRAGMENTS" => FragmentLimit,
        "TEXT_ENCODING" or "TEXT_NOT_UTF8" => "El archivo no es texto UTF-8 válido o contiene caracteres de control.",
        _ => "No se pudo leer el archivo."
    };

    /// <summary>Reads the whole document without keeping it and returns its totals; throws when it cannot be read.</summary>
    internal static DocumentLargeTotals Inspect(string path, string name, CancellationToken cancellation, string? textSegmenter = null)
    {
        int parts = 0, fragments = 0, rows = 0, sheets = 0, blocks = 0;
        Read(path, name, "", null, _ => "", part =>
        {
            parts++;
            fragments += part.Segments.Count;
            rows = Math.Max(rows, part.Csv?.DataRowCount ?? part.Xlsx?.DataRowCount ?? 0);
            sheets = Math.Max(sheets, part.Xlsx?.SheetCount ?? 0);
            blocks = Math.Max(blocks, part.Docx?.BlockCount ?? 0);
        }, cancellation, textSegmenter);
        if (fragments == 0) throw new DocumentUnreadableException("NO_TEXT", Reason("NO_TEXT"));
        return new(parts, fragments, rows, sheets, blocks);
    }

    /// <summary>
    /// Sends every part to <paramref name="sink"/> in order. Without totals, row and block counts are those seen so far.
    /// PDF files are read by the Docling worker instead.
    /// </summary>
    internal static void Read(string path, string name, string sourceSha256, DocumentLargeTotals? totals, Func<int, string> partSource,
        Action<DocumentPart> sink, CancellationToken cancellation, string? textSegmenter = null)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.SequentialScan);
        if (stream.Length > FileLimit(name))
            throw new DocumentUnreadableException("FILE_TOO_LARGE", $"El archivo supera {FileLimit(name) / 1048576} MiB, el máximo de su formato.");
        var fragments = 0;
        var number = 0;
        void Emit(DocumentPart part)
        {
            cancellation.ThrowIfCancellationRequested();
            fragments = checked(fragments + part.Segments.Count);
            if (fragments > MaxFragments || number >= MaxParts) throw new DocumentUnreadableException("TOO_MANY_FRAGMENTS", FragmentLimit);
            sink(part with { Number = number++ });
        }
        string Source() => partSource(number);
        if (DocumentTextExtraction.IsCsv(name)) DocumentCsvExtraction.ReadParts(stream, name, Source, sourceSha256, totals, Emit, cancellation);
        else if (DocumentTextExtraction.IsXlsx(name)) DocumentXlsxExtraction.ReadParts(stream, name, Source, sourceSha256, totals, Emit, cancellation);
        else if (DocumentTextExtraction.IsDocx(name)) DocumentDocxExtraction.ReadParts(stream, name, Source, sourceSha256, totals, Emit, cancellation);
        else if (Path.GetExtension(name).ToLowerInvariant() is ".txt" or ".md") ReadText(stream, textSegmenter, Emit, cancellation);
        else throw new DocumentUnreadableException("UNSUPPORTED_FORMAT", "Formato no admitido.");
    }

    private static void ReadText(Stream stream, string? textSegmenter, Action<DocumentPart> emit, CancellationToken cancellation)
    {
        var spec = new DocumentCorpusSpec("window", ["window.txt"], MaxSegmentBytes: MaxTextSegmentBytes) { TextSegmenter = textSegmenter };
        var buffer = new byte[PartBytes];
        long start = 0;
        int held = 0;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var read = stream.ReadAtLeast(buffer.AsSpan(held), buffer.Length - held, throwOnEndOfStream: false);
            var available = held + read;
            var last = available < buffer.Length;
            if (available == 0) return;
            var length = last ? available : WindowEnd(buffer);
            var draft = DocumentTextExtraction.Extract(buffer.AsSpan(0, length).ToArray(), "utf-8", spec, int.MaxValue, cancellation);
            if (draft.State is not (DocumentTextState.Ready or DocumentTextState.Empty))
                throw new DocumentUnreadableException(draft.State == DocumentTextState.EncodingMismatch ? "TEXT_ENCODING" : "TEXT_NOT_UTF8",
                    Reason("TEXT_NOT_UTF8"));
            var origin = start;
            if (draft.Segments.Count > 0)
                emit(new(0, origin, length, draft.BomBytes, draft.Segments.Select(segment => segment with
                {
                    Location = segment.Location with { ByteOffset = segment.Location.ByteOffset + origin }
                }).ToList()));
            start += length;
            held = available - length;
            if (last) return;
            buffer.AsSpan(length, held).CopyTo(buffer);
        }
    }

    /// <summary>Cuts a full window after its last line break, or its last space, or at a character boundary.</summary>
    private static int WindowEnd(ReadOnlySpan<byte> window)
    {
        var half = window.Length / 2;
        var line = window[half..].LastIndexOf((byte)'\n');
        if (line >= 0) return half + line + 1;
        var space = window[half..].LastIndexOfAny((byte)' ', (byte)'\t');
        if (space >= 0) return half + space + 1;
        var end = window.Length;
        // A window never starts or ends inside a UTF-8 sequence (at most three continuation bytes).
        for (var back = 1; back <= 4 && back < end; back++)
        {
            var value = window[end - back];
            if ((value & 0xC0) == 0x80) continue;
            var size = value < 0x80 ? 1 : value >= 0xF0 ? 4 : value >= 0xE0 ? 3 : 2;
            return size > back ? end - back : end;
        }
        return end;
    }

    /// <summary>
    /// The version bundle of one part, with the same identifiers formula as a document stored whole: the snapshot lists the
    /// original file and every fragment has its own evidence.
    /// </summary>
    internal static LibraryVersionBundle Bundle(LibraryDocument document, string folder, string partVersionId, DocumentPart part,
        AnalysisProfile profile, DateTimeOffset now)
    {
        var name = Path.GetFileName(document.Path);
        var spec = Spec(document, name, new(Profile, part.Number, part.Start, part.Length));
        var snapshot = new Snapshot
        {
            SourceId = partVersionId, Root = Paths.Full(folder), Profile = profile, Extensions = [Path.GetExtension(name)], CapturedUtc = now,
            Entries = [new(name, false, document.Bytes, document.Sha256, EntryState.Incluida, null, null)]
        };
        snapshot = snapshot with { Id = snapshot.CalculateId() };
        const long generation = 1;
        const int attempt = 1;
        var version = DocumentTextExtraction.VersionFor(spec);
        var planId = Wire.Id(version, snapshot.Id, "1", Wire.Encode(spec));
        var plan = new DocumentCorpusPlan(planId, version, snapshot.Id, generation, spec, Wire.Id("library-part-task/1", planId), 1);
        var resourceId = Wire.Id(plan.Id, "1", name, document.Sha256);
        var evidence = new List<EvidenceRecord>(part.Segments.Count);
        var dependencies = Wire.Hash(Wire.Encode(Array.Empty<string>()));
        var segments = part.Segments.Select((segment, index) =>
        {
            Wire.Require(ValidLocation(segment.Location, name, document.Bytes), "Localizador de fragmento incompatible con el documento.");
            var location = Wire.Encode(segment.Location);
            var id = Wire.Id(resourceId, index.ToString(System.Globalization.CultureInfo.InvariantCulture), location, segment.Sha256);
            var claim = Workspace.DocumentClaim(segment.Location, id);
            var evidenceId = Wire.Id(snapshot.SourceId, snapshot.Id, profile.Fingerprint, "1", name, document.Sha256, location,
                Support.Extraido.ToString(), claim, plan.TaskId, "1", dependencies);
            evidence.Add(new(evidenceId, snapshot.SourceId, snapshot.Id, profile.Fingerprint, generation, name, document.Sha256,
                segment.Location, Support.Extraido, claim, version, now, plan.TaskId, attempt, dependencies, false));
            return segment with { Id = id, Number = index, EvidenceId = evidenceId };
        }).ToList();
        var resource = new DocumentResource(resourceId, name, document.Sha256,
            new(name, EvidenceAuditStatus.VerifiedAtRead, document.Bytes, document.Bytes, document.Sha256, [], null),
            segments.Count == 0 ? DocumentTextState.Empty : DocumentTextState.Ready, part.BomBytes, segments)
        { Csv = part.Csv, Xlsx = part.Xlsx, Docx = part.Docx, Pdf = part.Pdf };
        var resultId = Wire.Id(plan.TaskId, "1", Wire.Encode(new List<DocumentResource> { resource }));
        var bundle = new LibraryVersionBundle(partVersionId, new(resultId, version, plan.Id, plan.TaskId, attempt, true, [resource]),
            plan, snapshot, evidence);
        LibraryIndexStore.ValidateBundle(bundle);
        return bundle;
    }

    private static int PartFragmentLimit(string name, string? textSegmenter) => DocumentPdfExtraction.IsPdf(name) ? 5000
        : textSegmenter is null ? 2 * PartBytes / MaxTextSegmentBytes : PartBytes / DocumentTextExtraction.MinimumSectionBytes + 2;

    private static bool ValidLocation(EvidenceLocation location, string name, long bytes)
    {
        var derived = location is { ByteOffset: 0, ByteLength: 0, Symbol: null };
        if (DocumentTextExtraction.IsCsv(name))
            return derived && location is { Xlsx: null, Docx: null, PdfPage: null } && DocumentCsvValidation.IsValidLocator(location.Csv, MaxFragments + 1);
        if (DocumentTextExtraction.IsXlsx(name))
            return derived && location is { Csv: null, Docx: null, PdfPage: null } && DocumentXlsxValidation.IsValidLocator(location.Xlsx, large: true);
        if (DocumentTextExtraction.IsDocx(name))
            return derived && location is { Csv: null, Xlsx: null, PdfPage: null } && DocumentDocxValidation.IsValidLocator(location.Docx, DocumentDocxExtraction.MaxLargeParagraphs);
        if (DocumentPdfExtraction.IsPdf(name))
            return derived && location is { Csv: null, Xlsx: null, Docx: null, PdfPage: >= 1 and <= DocumentPdfExtraction.MaxLargePages };
        return location is { Csv: null, Xlsx: null, Docx: null, PdfPage: null, Symbol: null, ByteOffset: >= 0, ByteLength: > 0 and <= MaxTextSegmentBytes }
            && location.ByteOffset <= bytes - location.ByteLength;
    }

    /// <summary>Hashes a file by streaming, in bounded memory.</summary>
    internal static string HashFile(string path, CancellationToken cancellation)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan);
        return HashStream(stream, cancellation);
    }

    internal static string HashStream(Stream stream, CancellationToken cancellation, Stream? copy = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[256 * 1024];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
            copy?.Write(buffer, 0, read);
        }
        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
