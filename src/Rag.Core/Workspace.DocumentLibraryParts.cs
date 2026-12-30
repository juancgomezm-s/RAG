using System.Globalization;
using System.Runtime.CompilerServices;

namespace Rag.Core;

/// <summary>What the publication of a library is reading now, for the progress shown to the person who publishes.</summary>
public sealed record LibraryStagingProgress(string Path, string Stage, int Done, int Total);

/// <summary>
/// Documents of an indexed library that do not fit in one version. A file over 1 MiB, or with more fragments than the
/// ingestion budget of a version, is stored as consecutive parts. Each part is an ordinary version of the index, so
/// search, vectors and citations work as before, and memory depends on the part instead of the file.
/// </summary>
public sealed partial class Workspace
{
    private static readonly ConditionalWeakTable<LibraryCheckpoint, string[]> PartVersionIds = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, LibraryStagingProgress> StagingProgress = new(StringComparer.OrdinalIgnoreCase);

    private class LibrarySourceChangedException(string message) : Exception(message);

    /// <summary>The document could not be stored as one version. An indexed library then reads it in parts.</summary>
    private sealed class LibraryIngestionIncompleteException(DocumentPdfReport? report)
        : LibrarySourceChangedException("Un documento no produjo una ingesta completa. Se conserva la publicación anterior.")
    {
        internal DocumentPdfReport? Report { get; } = report;
    }

    /// <summary>Largest file an indexed library admits for the format of this name.</summary>
    public static long IndexedLibraryFileByteLimit(string path) => DocumentLargeExtraction.FileLimit(path);

    /// <summary>What a stored rejection code means, in plain words.</summary>
    public static string LibraryUnreadableReason(string code) => DocumentLargeExtraction.Reason(code);

    /// <summary>The document being read by the publication of this library in this process, if any.</summary>
    public LibraryStagingProgress? DocumentLibraryStagingProgress(string libraryId) => StagingProgress.GetValueOrDefault(StagingKey(libraryId));
    private string StagingKey(string libraryId) => _store.DirectoryPath + "\n" + libraryId;

    internal static string LibraryPartVersionId(string versionId, int number) =>
        Wire.Id("library-version-part/1", versionId, number.ToString(CultureInfo.InvariantCulture));

    /// <summary>The index versions that hold a published document: one, several parts, or none when it could not be read.</summary>
    internal static IReadOnlyList<string> CheckpointVersions(LibraryCheckpoint step)
    {
        if (step.Unreadable is not null) return [];
        if (step.Parts is null) return [step.Document.VersionId];
        return PartVersionIds.GetValue(step, static item => Enumerable.Range(0, item.Parts!.Value)
            .Select(number => LibraryPartVersionId(item.Document.VersionId, number)).ToArray());
    }

    internal static IEnumerable<string> ManifestVersions(LibrarySync? manifest) => (manifest?.Completed ?? []).SelectMany(CheckpointVersions);

    internal static bool ValidIndexedCheckpoint(LibraryCheckpoint step) => step.SegmentIds.Count == 0 && step.SegmentCount is { } count && count >= 0
        && (step.Unreadable is { } code
            ? step.Parts is null && count == 0 && code.Length is >= 1 and <= 64 && code.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '_')
            : step.Parts is { } parts
                ? parts is >= 1 and <= DocumentLargeExtraction.MaxParts && count is >= 1 and <= DocumentLargeExtraction.MaxFragments
                : count <= MaxSegmentsFor(step.Document) && step.Document.Bytes <= LibraryMaximumBytes);

    private static string PartsResultId(string versionId, IReadOnlyList<string> results) =>
        Wire.Id("library-document-parts/1", versionId, results.Count.ToString(CultureInfo.InvariantCulture), WireIdentity.Of(results, "library-part-results/1"));

    private static LibraryCheckpoint UnreadableCheckpoint(LibraryDocument document, string code) =>
        new(document, Wire.Id("library-document-unreadable/1", document.VersionId, code), []) { SegmentCount = 0, Unreadable = code };

    /// <summary>A reading that failed for lack of time is tried again in the next publication; the others depend only on the file.</summary>
    private static bool ReusableCheckpoint(LibraryCheckpoint step) => step.Unreadable is not "PDF_TIMEOUT";

    /// <summary>
    /// Reads a document in parts. Parts already in the index are kept, so an interrupted reading continues where it was. A
    /// file whose content cannot be read gives a step without fragments that says why, and the rest of the library goes on.
    /// </summary>
    private async Task<LibraryCheckpoint> StageLibraryDocumentPartsAsync(LibraryIndexStore store, string libraryId, string root, LibraryDocument document,
        IAsyncEnumerable<DocumentPdfWindow>? windows, DocumentPdfWindowExtractor? extractPdfWindows, CancellationToken cancellation)
    {
        var name = Path.GetFileName(document.Path);
        var folder = LibraryVersionRoot(document);
        var path = Path.Combine(folder, name);
        EnsureLibraryOriginal(root, document, cancellation);
        var results = new List<string>();
        var segments = 0;

        void Put(DocumentPart part)
        {
            var id = LibraryPartVersionId(document.VersionId, part.Number);
            Wire.Require(part.Number == results.Count, "Las partes del documento deben ser consecutivas.");
            segments = checked(segments + part.Segments.Count);
            if (segments > DocumentLargeExtraction.MaxFragments || part.Number >= DocumentLargeExtraction.MaxParts)
                throw new DocumentUnreadableException("TOO_MANY_FRAGMENTS", DocumentLargeExtraction.Reason("TOO_MANY_FRAGMENTS"));
            if (store.VersionInfo(id) is { } stored)
            {
                Wire.Require(stored.Segments == part.Segments.Count, "Una parte guardada del documento no coincide con su original.");
                results.Add(stored.ResultId);
                return;
            }
            var bundle = DocumentLargeExtraction.Bundle(document, folder, id, part, LibraryProfile, Now);
            store.PutVersion(bundle, cancellation);
            results.Add(bundle.Result.Id);
        }

        try
        {
            if (!DocumentPdfExtraction.IsPdf(name))
            {
                // The first pass checks the whole file and counts it, so nothing is stored from a file that fails at the end.
                var totals = DocumentLargeExtraction.Inspect(path, name, cancellation, document.TextSegmenter);
                DocumentLargeExtraction.Read(path, name, document.Sha256, totals,
                    number => LibraryPartVersionId(document.VersionId, number), part =>
                    {
                        Put(part);
                        Report(part.Number + 1, totals.Parts);
                    }, cancellation, document.TextSegmenter);
                Wire.Require(results.Count == totals.Parts && segments == totals.Fragments, "El documento cambió durante la lectura por partes.");
            }
            else await StagePdfWindowsAsync().ConfigureAwait(false);
        }
        catch (DocumentUnreadableException ex)
        {
            return UnreadableCheckpoint(document, ex.Code);
        }
        return new(document, PartsResultId(document.VersionId, results), []) { SegmentCount = segments, Parts = results.Count };

        void Report(int done, int total) => StagingProgress[StagingKey(libraryId)] = new(document.Path, "Reading", done, total);

        async Task StagePdfWindowsAsync()
        {
            var pages = 0;
            while (store.VersionInfo(LibraryPartVersionId(document.VersionId, results.Count)) is { } stored)
            {
                cancellation.ThrowIfCancellationRequested();
                if (results.Count == 0)
                {
                    var id = LibraryPartVersionId(document.VersionId, 0);
                    pages = store.ReadVersions([id], cancellation)[id].Result.Resources.Single().Pdf!.PageCount;
                }
                segments += stored.Segments;
                results.Add(stored.ResultId);
            }
            var total = (pages + DocumentPdfExtraction.WindowPages - 1) / DocumentPdfExtraction.WindowPages;
            if (pages > 0 && results.Count == total) return;
            var from = results.Count * DocumentPdfExtraction.WindowPages + 1;
            if (windows is null)
            {
                Wire.Require(extractPdfWindows is not null, "Configure el worker Docling para incorporar archivos PDF grandes.");
                windows = extractPdfWindows(path, document.PdfExtractor ?? DocumentPdfExtraction.Extractor, from, cancellation);
            }
            // Pages without text at the start wait here: a scanned file stores nothing.
            var empty = new List<DocumentPart>();
            await foreach (var window in windows.WithCancellation(cancellation).ConfigureAwait(false))
            {
                if (window.Report.Pages is [{ Page: var page }, ..] && page < from) continue;
                Wire.Require(pages == 0 || pages == window.PageCount, "El PDF cambió de cantidad de páginas durante la lectura.");
                pages = window.PageCount;
                total = (pages + DocumentPdfExtraction.WindowPages - 1) / DocumentPdfExtraction.WindowPages;
                var number = results.Count + empty.Count;
                var part = DocumentPdfExtraction.WindowPart(document, name, LibraryPartVersionId(document.VersionId, number), number, window, cancellation);
                Report(number + 1, total);
                if (part.Segments.Count == 0 && segments == 0) { empty.Add(part); continue; }
                foreach (var blank in empty) Put(blank);
                empty.Clear();
                Put(part);
            }
            if (segments == 0) throw new DocumentUnreadableException("PDF_NO_TEXT", DocumentLargeExtraction.Reason("PDF_NO_TEXT"));
            Wire.Require(pages > 0 && results.Count == total, "La lectura del PDF terminó antes de la última página.");
        }
    }

    // ---------------------------------------------------------------- originals

    /// <summary>Checks that a file still has the published bytes, in bounded memory for a file of any size.</summary>
    private static void VerifyLibraryBytes(string root, LibraryDocument document, string relative, CancellationToken cancellation)
    {
        if (document.Bytes <= LibraryMaximumBytes) { ReadLibraryBytes(root, document, relative, cancellation); return; }
        CopyVerifiedLibraryBytes(root, document, relative, null, cancellation);
    }

    private static void CopyVerifiedLibraryBytes(string root, LibraryDocument document, string relative, Stream? copy, CancellationToken cancellation)
    {
        LibrarySourceChangedException Failure(string status) => new($"No se pudieron verificar los bytes de {document.Path} ({status}).");
        try
        {
            if (!Paths.SafeRelative(relative)) throw Failure(nameof(EvidenceAuditStatus.UnsafePath));
            var path = Paths.Full(Path.Combine(root, relative));
            void Safe()
            {
                try { Paths.NoLinks(root); Paths.NoLinks(Path.GetDirectoryName(path)!); }
                catch (IOException) { throw Failure(nameof(EvidenceAuditStatus.UnsafePath)); }
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw Failure(nameof(EvidenceAuditStatus.UnsafePath));
            }
            if (!Paths.Within(path, root)) throw Failure(nameof(EvidenceAuditStatus.UnsafePath));
            Safe();
            var before = new FileInfo(path);
            var (length, written) = (before.Length, before.LastWriteTimeUtc);
            if (length != document.Bytes) throw Failure(nameof(EvidenceAuditStatus.Changed));
            string digest;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan))
                digest = DocumentLargeExtraction.HashStream(stream, cancellation, copy);
            Safe();
            var after = new FileInfo(path);
            if (after.Length != length || after.LastWriteTimeUtc != written) throw Failure(nameof(EvidenceAuditStatus.Unstable));
            if (digest != document.Sha256) throw Failure(nameof(EvidenceAuditStatus.Changed));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { throw Failure(nameof(EvidenceAuditStatus.Missing)); }
        catch (UnauthorizedAccessException) { throw Failure(nameof(EvidenceAuditStatus.AccessDenied)); }
    }

    private void EnsureLibraryOriginal(string root, LibraryDocument document, CancellationToken cancellation)
    {
        var folder = LibraryVersionRoot(document);
        var name = Path.GetFileName(document.Path);
        Paths.NoLinks(folder);
        if (!File.Exists(Path.Combine(folder, name)))
        {
            Directory.CreateDirectory(folder);
            var temporary = Path.Combine(LibraryStorage, $".stage-{Guid.NewGuid():N}.tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (document.Bytes <= LibraryMaximumBytes) stream.Write(ReadLibraryBytes(root, document, document.Path, cancellation));
                    else CopyVerifiedLibraryBytes(root, document, document.Path, stream, cancellation);
                    stream.Flush(flushToDisk: true);
                }
                File.Move(temporary, Path.Combine(folder, name));
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        VerifyLibraryBytes(folder, document, name, cancellation);
    }

    // ---------------------------------------------------------------- citations

    /// <summary>
    /// Checks a citation of a document stored in parts. The original is hashed, unless it is over 1 MiB and its size and
    /// dates have not changed since the last check in this process. Then text and CSV are read again from the cited bytes;
    /// DOCX, XLSX and PDF keep the extraction sealed in the index, because repeating it would read the whole file.
    /// </summary>
    private DocumentLibraryCitation ResolvePartCitation(DocumentLibraryState library, string generation, LibraryCitationSelection selection,
        bool verifySource, CancellationToken cancellation)
    {
        var (document, segment, _, resource, plan, _) = selection;
        var name = Path.GetFileName(document.Path);
        var part = plan.Spec.Part!;
        Wire.Require(Wire.Encode(plan.Spec) == Wire.Encode(DocumentLargeExtraction.Spec(document, name, part)),
            "La cita no coincide con la parte fijada en la publicación.");
        var folder = LibraryVersionRoot(document);
        byte[]? bytes = null;
        try
        {
            if (document.Bytes > LibraryMaximumBytes)
            {
                if (verifySource) VerifyLibraryDependency(library, library.Root, document, document.Path);
                VerifyLibraryDependency(library, folder, document, name);
            }
            else
            {
                if (verifySource) ReadLibraryBytes(library.Root, document, document.Path, cancellation);
                bytes = ReadLibraryBytes(folder, document, name, cancellation);
            }
        }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        var path = Path.Combine(folder, name);
        var location = segment.Location;
        var citation = new DocumentLibraryCitation(generation, document, segment, location.PdfPage is null ? null : bytes)
        { OriginalPath = bytes is null ? path : null };
        if (location.Csv is not null)
        {
            Wire.Require(resource.Csv is not null, "La cita CSV no conserva el extractor registrado.");
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var parsed = DocumentCsvExtraction.ReadPart(stream, resource.UnitPath, selection.Snapshot.SourceId, document.Sha256, part,
                resource.Segments[0].Location.Csv!.RowOrdinal, resource.Csv.DataRowCount, cancellation);
            var verified = parsed.Segments.SingleOrDefault(item => item.Location.Csv == location.Csv);
            Wire.Require(Wire.Encode(parsed.Csv) == Wire.Encode(resource.Csv) && verified is not null
                && verified.Text == segment.Text && verified.Sha256 == segment.Sha256,
                "El original CSV de la biblioteca ya no coincide con la extracción citada.");
            return citation with { CsvBytes = bytes, CsvOrigin = resource.Csv };
        }
        if (location.Xlsx is not null) return citation with { XlsxBytes = bytes, XlsxOrigin = resource.Xlsx };
        if (location.Docx is not null) return citation with { DocxBytes = bytes };
        if (location.PdfPage is null)
        {
            var range = ReadFileRange(path, location.ByteOffset, location.ByteLength);
            Wire.Require(range is not null && Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(range)) == segment.Sha256,
                "El original de texto de la biblioteca ya no coincide con el fragmento citado.");
            return citation with { TextBytes = bytes };
        }
        return citation;
    }

    private static byte[]? ReadFileRange(string path, long offset, long length)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        if (offset < 0 || length is < 0 or > 1024 * 1024 || offset > stream.Length - length) return null;
        var bytes = new byte[length];
        stream.Position = offset;
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The cited bytes of a text original, from memory for a small document and from disk for a large one.</summary>
    private static byte[]? CitedTextRange(DocumentLibraryCitation citation)
    {
        var location = citation.Segment.Location;
        if (citation.OriginalPath is { } path) return ReadFileRange(path, location.ByteOffset, location.ByteLength);
        return citation.TextBytes is { } bytes && location.ByteOffset >= 0 && location.ByteOffset <= bytes.Length - location.ByteLength
            ? bytes.AsSpan((int)location.ByteOffset, (int)location.ByteLength).ToArray() : null;
    }
}
