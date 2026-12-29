using System.Security.Cryptography;

namespace Rag.Core;

/// <summary>
/// Explicit local fixture-only authorization. Principal references are caller declarations, not
/// authenticated identities or an enterprise ACL adapter.
/// </summary>
public sealed record SnapshotFixtureImportAuthorization(string PolicyId, string FixtureDatasetId,
    bool ExplicitFictionalFixture, List<string> AuthorizedReadPrincipalReferences);

public sealed record DocumentSnapshotImportReport(string ProposalId, DocumentSnapshotValidation Validation,
    string LibraryId, DocumentLibraryStatus Library, int ImportedItems, List<string> DeniedExternalIds,
    List<string> TombstonedExternalIds, bool PreviousPublicationPreservedUntilCommit, List<string> Limits);

public sealed partial class Workspace
{
    /// <summary>
    /// Imports a coordinator-validated final snapshot through the existing text/PDF/DOCX/CSV corpus pipeline,
    /// then atomically replaces the library publication. Only explicit fictional-fixture principal
    /// declarations can grant local read access; unknown ACLs are denied by omission.
    /// </summary>
    public async Task<DocumentSnapshotImportReport> ImportDocumentSnapshotFixtureAsync(
        DocumentSnapshotCheckpoint checkpoint, DocumentSnapshotSourceSpec source, string libraryId,
        SnapshotFixtureImportAuthorization authorization, IDocumentEmbeddings embeddings,
        string? expectedPublicationId,
        Func<string, CancellationToken, Task<DocumentPdfReport>>? extractPdf = null,
        CancellationToken cancellation = default,
        string? expectedPreviewAccessSha256 = null)
    {
        Wire.Require(ValidLibraryId(libraryId) && embeddings is not null, "Identificador de biblioteca o proveedor inválido.");
        ValidateFixtureAuthorization(authorization);

        // Propose revalidates the checkpoint id, counters, page identities, final state, and payload hashes.
        var proposal = RequireSnapshotFixtureProposal(checkpoint, source);

        using var synchronization = OpenLibraryLock("sync", create: true);
        var initial = _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId));
        Wire.Require(initial?.Maintenance is null, "El importador de snapshots requiere una biblioteca sin mantenimiento de rutas activo; no omite transiciones de alta/movimiento/retiro.");
        var ingestionBudget = initial is null ? null : StoredContentIngestionBudget(IngestionBudgetFor(initial));
        var initialBudgetRevision = initial?.IngestionBudget?.Revision ?? 0;
        var initialPublicationId = initial?.Published?.Manifest.Id;
        var sourceRoot = SnapshotImportSourceRoot(source.SourceId);
        Wire.Require(initialPublicationId == expectedPublicationId
            && (initial is null || Paths.Within(initial.Root, sourceRoot))
            && (expectedPreviewAccessSha256 is null || expectedPreviewAccessSha256 == SnapshotFixtureAccessSha256(initial)),
            "La publicación o su acceso cambió, o la biblioteca pertenece a otra fuente.");
        var initialRevoked = (initial?.Revoked ?? []).ToHashSet(StringComparer.Ordinal);
        var initialMaintenanceRevision = initial?.Maintenance?.Revision;
        var previouslyPublishedResources = (initial?.Published?.Manifest.Documents ?? [])
            .Select(x => x.ResourceId).ToHashSet(StringComparer.Ordinal);

        var allowedPrincipals = authorization.AuthorizedReadPrincipalReferences.ToHashSet(StringComparer.Ordinal);
        var denied = new List<string>();
        var accepted = new List<DocumentSnapshotItem>();
        foreach (var candidate in proposal.Items)
        {
            cancellation.ThrowIfCancellationRequested();
            var item = candidate.Item;
            // ACL state other than Present and any non-read grant are never treated as read access.
            var permitted = SnapshotFixtureReadAllowed(item, allowedPrincipals);
            if (!permitted) { denied.Add(item.ExternalId); continue; }
            VerifyPayload(item, cancellation);
            accepted.Add(item);
        }
        var candidates = accepted.OrderBy(item => item.ExternalId, StringComparer.Ordinal)
            .Select(item => (Item: item, Document: SnapshotLibraryDocument(libraryId, item, ingestionBudget))).ToList();
        RequireSnapshotFixtureRevocations(initialRevoked, previouslyPublishedResources, candidates.Select(candidate => candidate.Document));

        var root = Paths.Full(Path.Combine(sourceRoot, proposal.Id));
        Paths.Separate(root, _store.DirectoryPath);
        Paths.NoLinks(root);
        Directory.CreateDirectory(root);
        // F7-H6: an indexed library extracts each version in a throwaway workspace and keeps it in its index.
        var indexed = initial is not null && IsIndexedLibrary(initial);
        var store = indexed ? LibraryIndex(initial!) : null;
        var staging = indexed ? null : LibraryWorkspace();
        var completed = new List<LibraryCheckpoint>();
        var documents = new List<LibraryDocument>();
        foreach (var (item, document) in candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            MaterializeSnapshotItem(root, document.Path, item);
            // Reuse the same bytes-verifying, corpus extraction and citation pipeline as local library sync.
            var staged = indexed
                ? await StageIndexedLibraryDocumentAsync(store!, libraryId, root, document, LegacyPdfCallback(extractPdf),
                    extractPdfFromVerifiedBytes: null, expectedPdfPreviews: null, extractPdfWindows: null, cancellation).ConfigureAwait(false)
                : await StageLibraryDocument(staging!, root, document, LegacyPdfCallback(extractPdf),
                    extractPdfFromVerifiedBytes: null, expectedPdfPreviews: null, cancellation: cancellation).ConfigureAwait(false);
            Wire.Require(staged.Unreadable is null, $"No se pudo leer {document.Path}. " + LibraryUnreadableReason(staged.Unreadable ?? ""));
            documents.Add(document);
            completed.Add(staged);
        }

        cancellation.ThrowIfCancellationRequested();
        var tombstones = proposal.Tombstones.OrderBy(x => x.ExternalId, StringComparer.Ordinal).ToList();
        var selected = completed.Where(x => x.SegmentIds.Count > 0).Select(x => x.ResultId).Order(StringComparer.Ordinal).ToList();
        var expectedSpace = embeddings is IRoutedDocumentEmbeddings ? initial?.Published?.Manifest.Space : null;
        var selectedSpace = await DocumentEmbeddingRouting.SelectSpaceAsync(embeddings, expectedSpace, cancellation).ConfigureAwait(false);
        DocumentHybridIndex? index = null;
        if (indexed)
        {
            // Vectors are content-addressed in the index: segments already embedded in this space are not embedded again.
            await EmbedIndexedVersionsAsync(store!, completed.SelectMany(CheckpointVersions).ToList(), embeddings, selectedSpace,
                cancellation).ConfigureAwait(false);
        }
        else
        {
            ValidateLibraryIndexBudget(completed, selectedSpace);
            index = selected.Count == 0 ? null
                : await staging!.BuildDocumentEmbeddingIndexAsync(new(selected), embeddings, expectedSpace, cancellation).ConfigureAwait(false);
        }
        var actualSpace = index?.Spec.Space ?? selectedSpace;
        cancellation.ThrowIfCancellationRequested();
        foreach (var document in documents)
            ReadLibraryBytes(LibraryVersionRoot(document), document, Path.GetFileName(document.Path), cancellation);
        cancellation.ThrowIfCancellationRequested();

        var manifest = new LibrarySync(LibraryManifestId(libraryId, actualSpace, documents, ingestionBudget), actualSpace,
            documents, completed) { IngestionBudget = ingestionBudget };
        if (indexed && completed.Count > 0)
        {
            var published = store!.Publish(manifest.Id, actualSpace, completed.SelectMany(CheckpointVersions).ToList(), Now, cancellation);
            if (published.Segments > 0) store!.Warm(manifest.Id, cancellation);
        }
        using var access = OpenLibraryLock("access");
        cancellation.ThrowIfCancellationRequested();
        var committed = _store.Update(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            var current = state.DocumentLibraries?.GetValueOrDefault(libraryId);
            Wire.Require((current is null) == (initial is null) && current?.Root == initial?.Root
                && current?.Published?.Manifest.Id == initialPublicationId
                && (current?.Revoked ?? []).ToHashSet(StringComparer.Ordinal).SetEquals(initialRevoked)
                && current?.Maintenance?.Revision == initialMaintenanceRevision
                && (current?.IngestionBudget?.Revision ?? 0) == initialBudgetRevision
                && current?.Maintenance is null
                && (current is not null && IsIndexedLibrary(current)) == indexed,
                "La biblioteca, sus revocaciones o su mantenimiento cambiaron durante la importación; no se publica el candidato.");
            if (current is not null && current.Published?.Manifest.Id == manifest.Id && current.Root == root)
                return LibraryStatus(current);
            var next = current is null
                ? new DocumentLibraryState(libraryId, root, null, new(manifest, index, Now), [], null)
                : current with { Root = root, Pending = null, Published = new(manifest, index, Now), Blocked = null };
            // This is the last cancellation point before committing the publication.
            cancellation.ThrowIfCancellationRequested();
            if (current is not null) PreserveLibraryPublication(current, cancellation);
            (state.DocumentLibraries ??= new(StringComparer.Ordinal))[libraryId] = next;
            return LibraryStatus(next);
        });
        // Imports retain historical/unclassified index data too. Current tombstones and
        // access still deny reads; publishing does not authorize historical pruning.

        return new(proposal.Id, proposal.Validation, libraryId, committed, accepted.Count,
            denied.Order(StringComparer.Ordinal).ToList(), tombstones.Select(x => x.ExternalId).ToList(), true,
            ["Autorización exclusivamente declarada para fixtures; no autentica personas, ACL de servidor ni permisos empresariales.",
             "ACL Unknown/Malformed o sin grant read de principal incluido se excluye por defecto.",
             "La publicación se conmuta en una sola actualización de estado tras ingestión, hash e índice completos.",
             "El importador no cambia la lista de revocaciones existente.",
             "Los tombstones eliminan el recurso de la nueva publicación; los IDs revocados permanecen revocados.",
             "La coordinadora deja CanPublish=false: esta transición pertenece solo a este importador local de fixtures."]);
    }

    internal static void ValidateFixtureAuthorization(SnapshotFixtureImportAuthorization authorization)
    {
        Wire.Require(authorization is not null && authorization.ExplicitFictionalFixture
            && !string.IsNullOrWhiteSpace(authorization.PolicyId) && authorization.PolicyId.Length <= 128
            && !string.IsNullOrWhiteSpace(authorization.FixtureDatasetId) && authorization.FixtureDatasetId.Length <= 128
            && authorization.AuthorizedReadPrincipalReferences is { Count: <= 4096 }
            && authorization.AuthorizedReadPrincipalReferences.All(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 512)
            && authorization.AuthorizedReadPrincipalReferences.Distinct(StringComparer.Ordinal).Count() == authorization.AuthorizedReadPrincipalReferences.Count,
            "La importación requiere una política local de fixture explícita, identificada y con principals únicos.");
    }

    private static void VerifyPayload(DocumentSnapshotItem item, CancellationToken cancellation)
    {
        Wire.Require(item.Payload is { Length: > 0 } && Convert.ToHexStringLower(SHA256.HashData(item.Payload)) == item.ContentSha256,
            "El payload cambió tras validar el checkpoint.");
        if (item.ContentType.Split(';', 2)[0].Trim().Equals(
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document", StringComparison.OrdinalIgnoreCase))
            DocumentDocxValidation.RequireValidPackage(item.Payload, cancellation);
        else if (item.ContentType.Split(';', 2)[0].Trim().Equals("text/csv", StringComparison.OrdinalIgnoreCase))
            DocumentCsvValidation.RequireValidContent(item.Payload, cancellation);
        else if (item.ContentType.Split(';', 2)[0].Trim().Equals("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", StringComparison.OrdinalIgnoreCase))
            DocumentXlsxValidation.RequireValidContent(item.Payload, cancellation);
    }

    private string SnapshotImportSourceRoot(string sourceId)
    {
        var parent = Path.GetDirectoryName(_store.DirectoryPath)!;
        var stateName = Path.GetFileName(_store.DirectoryPath);
        return Paths.Full(Path.Combine(parent, stateName + ".snapshot-imports", Wire.Hash(sourceId)));
    }

    private static LibraryDocument SnapshotLibraryDocument(string libraryId, DocumentSnapshotItem item,
        LibraryIngestionBudgetProfile? ingestionBudget = null)
    {
        var mediaType = item.ContentType.Split(';', 2)[0].Trim().ToLowerInvariant();
        var extension = mediaType switch
        {
            "text/plain" => ".txt",
            "text/markdown" => ".md",
            "text/csv" => ".csv",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" => ".xlsx",
            "application/pdf" => ".pdf",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
            _ => throw new InvalidDataException("Tipo de contenido fuera de las extensiones admitidas por la biblioteca.")
        };
        var identityPath = SnapshotFixtureIdentityPath(item.ExternalId);
        var relativePath = Path.ChangeExtension(identityPath, extension);
        var resourceId = LibraryResourceId(libraryId, identityPath);
        var docxExtractor = extension == ".docx" ? DocumentDocxExtraction.Extractor : null;
        var csvExtractor = extension == ".csv" ? DocumentCsvExtraction.Extractor : null;
        var xlsxExtractor = extension == ".xlsx" ? DocumentXlsxExtraction.Extractor : null;
        var versionId = LibraryVersionId(resourceId, item.ContentSha256, relativePath, docxExtractor: docxExtractor,
            csvExtractor: csvExtractor, ingestionBudget: ingestionBudget, xlsxExtractor: xlsxExtractor);
        return new(resourceId, versionId, relativePath, item.Payload.LongLength, item.ContentSha256)
        { IdentityPath = identityPath, DocxExtractor = docxExtractor, CsvExtractor = csvExtractor, XlsxExtractor = xlsxExtractor, IngestionBudget = ingestionBudget };
    }

    private static void MaterializeSnapshotItem(string root, string relative, DocumentSnapshotItem item)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        Wire.Require(Paths.Within(path, root), "La ruta materializada sale del directorio candidato.");
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "No se admite un enlace como payload materializado.");
            var existing = File.ReadAllBytes(path);
            Wire.Require(Convert.ToHexStringLower(SHA256.HashData(existing)) == item.ContentSha256,
                "El archivo existente del candidato tiene otra huella.");
            return;
        }
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(item.Payload);
        stream.Flush(flushToDisk: true);
    }
}
