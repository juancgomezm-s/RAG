namespace Rag.Core;

public sealed partial class Workspace
{
    private sealed record LibraryPublicationProof(string LibraryId, LibrarySync Manifest, string AccessSha256);
    // An indexed manifest takes about 500 bytes per document (F7-H6).
    private const long LibraryProofMaximumBytes = 64L * 1024 * 1024;

    private string LibraryPublicationProofPath(string publicationId) =>
        Path.Combine(LibraryStorage, "publication-proofs", publicationId + ".json");

    private static bool SameLibraryContent(LibrarySync first, LibrarySync second) =>
        first.Documents.SequenceEqual(second.Documents)
        && first.IngestionBudget?.Id == second.IngestionBudget?.Id
        && CompletedContent(first.Completed) == CompletedContent(second.Completed);

    // Segment IDs derive from the result; an indexed library keeps only their count (F7-H6), so compare by count.
    private static string CompletedContent(List<LibraryCheckpoint> completed) => Wire.Encode(completed.OrderBy(item => item.Document.ResourceId, StringComparer.Ordinal).Select(item =>
        new LibraryCheckpoint(item.Document, item.ResultId, []) { SegmentCount = CheckpointSegments(item) }).ToList());

    internal static int CheckpointSegments(LibraryCheckpoint checkpoint) => checkpoint.SegmentCount ?? checkpoint.SegmentIds.Count;

    private void PreserveLibraryPublication(DocumentLibraryState library, CancellationToken cancellation)
    {
        if (library.Published is not { } published) return;

        var proof = new LibraryPublicationProof(library.Id, published.Manifest, ReviewScope(library, published).AccessSha256);
        var path = LibraryPublicationProofPath(published.Manifest.Id);
        var directory = Path.GetDirectoryName(path)!;
        Paths.NoLinks(directory);
        if (File.Exists(path))
        {
            var saved = ReadLibraryPublicationProof(published.Manifest.Id);
            Wire.Require(saved is not null && saved.LibraryId == library.Id && SameLibraryContent(saved.Manifest, proof.Manifest),
                "El comprobante previo de publicación difiere del estado vigente.");
            return;
        }

        Directory.CreateDirectory(directory);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                System.Text.Json.JsonSerializer.Serialize(stream, proof, Wire.Json);
                stream.Flush(flushToDisk: true);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public bool HasDocumentLibraryPublicationProof(string libraryId, string publicationId, string accessSha256)
    {
        if (!ValidLibraryId(libraryId) || !LibraryDigest(publicationId) || !LibraryDigest(accessSha256)
            || !Directory.Exists(LibraryStorage)) return false;
        using var access = OpenLibraryLock("access", sharedRead: true);
        var library = _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId));
        return library?.Published is { } current && ReviewScope(library, current).AccessSha256 == accessSha256
            && IsEquivalentPublication(ReadLibraryPublicationProof(publicationId), libraryId, current.Manifest, accessSha256);
    }

    public List<DocumentLibraryReviewScope> DocumentLibraryHistoricalReviewScopes(string libraryId, string? publicationId = null)
    {
        Wire.Require(ValidLibraryId(libraryId) && (publicationId is null || LibraryDigest(publicationId)),
            "Identificador de biblioteca o publicación inválido.");
        if (!Directory.Exists(LibraryStorage)) return [];
        using var access = OpenLibraryLock("access", sharedRead: true);
        var library = _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId));
        if (library?.Published is not { } current) return [];
        var currentScope = ReviewScope(library, current);
        var directory = Path.GetDirectoryName(LibraryPublicationProofPath(currentScope.PublicationId))!;
        Paths.NoLinks(directory);
        if (!Directory.Exists(directory)) return [];
        IEnumerable<string> ids = publicationId is not null ? [publicationId]
            : Directory.EnumerateFiles(directory, "*.json").Select(path => Path.GetFileNameWithoutExtension(path)!);
        var scopes = ids.Where(id => LibraryDigest(id) && id != currentScope.PublicationId
                && IsEquivalentPublication(ReadLibraryPublicationProof(id), libraryId, current.Manifest, currentScope.AccessSha256))
            .Select(id => new DocumentLibraryReviewScope(id, currentScope.AccessSha256)).ToList();
        if (scopes.Count == 0) return scopes;
        try
        {
            foreach (var checkpoint in VisibleLibraryDocuments(library))
            {
                var document = checkpoint.Document;
                VerifyLibraryDependency(library, library.Root, document, document.Path);
                VerifyLibraryDependency(library, LibraryVersionRoot(document), document, Path.GetFileName(document.Path));
            }
        }
        catch (LibrarySourceChangedException) { return []; }
        return scopes;
    }

    private static bool IsEquivalentPublication(LibraryPublicationProof? proof, string libraryId, LibrarySync current, string accessSha256) =>
        proof is not null && proof.LibraryId == libraryId && proof.AccessSha256 == accessSha256
        && SameLibraryContent(proof.Manifest, current);

    private LibraryPublicationProof? ReadLibraryPublicationProof(string publicationId)
    {
        var path = LibraryPublicationProofPath(publicationId);
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) return null;
        Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),
            "El comprobante de publicación debe ser un archivo local.");
        using var stream = File.OpenRead(path);
        Wire.Require(stream.Length <= LibraryProofMaximumBytes, "El comprobante de publicación excede el tamaño permitido.");
        try
        {
            var proof = System.Text.Json.JsonSerializer.Deserialize<LibraryPublicationProof>(stream, Wire.Json);
            Wire.Require(proof is not null && ValidLibraryId(proof.LibraryId) && proof.Manifest is not null
                && proof.Manifest.Id == publicationId && LibraryDigest(proof.AccessSha256)
                && proof.Manifest.Space is not null && proof.Manifest.Documents is not null && proof.Manifest.Completed is not null
                && (proof.Manifest.IngestionBudget is null || ValidIngestionBudgetProfile(proof.Manifest.IngestionBudget)
                    && proof.Manifest.IngestionBudget.MaxSegmentsPerDocument != LibraryDefaultMaxSegmentsPerDocument)
                && LibraryManifestId(proof.LibraryId, proof.Manifest.Space, proof.Manifest.Documents,
                    proof.Manifest.IngestionBudget) == publicationId
                && proof.Manifest.Documents.All(document => document is not null
                    && document.IngestionBudget?.Id == proof.Manifest.IngestionBudget?.Id
                    && document.VersionId == LibraryVersionId(document.ResourceId, document.Sha256,
                        document.IdentityPath is null ? null : document.Path, document.PdfExtractor, document.DocxExtractor,
                        document.CsvExtractor, document.IngestionBudget, document.XlsxExtractor))
                && proof.Manifest.Completed.All(item => item is not null && LibraryDigest(item.ResultId)
                    && item.Document is not null && item.SegmentIds is not null && item.SegmentIds.All(LibraryDigest)
                    && item.SegmentIds.Count <= MaxSegmentsFor(item.Document)
                    && item.SegmentIds.Distinct(StringComparer.Ordinal).Count() == item.SegmentIds.Count
                    && (item.SegmentCount is null || item.SegmentIds.Count == 0 && item.SegmentCount >= 0
                        && item.SegmentCount <= MaxSegmentsFor(item.Document)))
                // Tras editar un documento, los pasos completados quedan en otro orden que los documentos: importa que sean los mismos.
                && proof.Manifest.Documents.Count == proof.Manifest.Completed.Count
                && proof.Manifest.Documents.ToHashSet().SetEquals(proof.Manifest.Completed.Select(item => item.Document)),
                "El comprobante no acredita esa publicación.");
            return proof;
        }
        catch (System.Text.Json.JsonException)
        {
            throw new InvalidOperationException("El comprobante de publicación no es legible.");
        }
    }
}
