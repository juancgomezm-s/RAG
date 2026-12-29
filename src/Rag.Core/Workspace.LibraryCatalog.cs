namespace Rag.Core;

public sealed record LibraryCatalogMigrationResult(string Library, string State, long Revision, long Rows, string Digest);
public sealed record DocumentLibraryPage(string LibraryId, string? PublicationId, long AccessRevision, int Total,
    int Offset, int Limit, List<LibraryDocument> Documents);
public sealed record DocumentLibraryAdministrationPage(bool Maintained, bool Active, int All, int Total,
    List<LibraryAccessDocument> Documents)
{
    /// <summary>Published files that could not be read, in the whole library.</summary>
    public int Unreadable { get; init; }
}

/// <summary>
/// Bloque 2: moves an indexed library between the rows of workspace-catalog.sqlite and the single JSON manifest of earlier
/// versions. Both directions keep the exact library (identifiers, order, access, jobs), so either can be applied at any time.
/// </summary>
public sealed partial class Workspace
{
    private const string InlineCatalog = "workspace-json";

    public object DocumentLibraryCatalogStatus(string id) => _store.Read(state =>
    {
        var library = RequireLibrary(state, id);
        var pointer = state.DocumentCatalog?.GetValueOrDefault(id);
        return new
        {
            library = id, format = pointer?.Format ?? InlineCatalog, revision = pointer?.Revision, rows = pointer?.Rows,
            canMigrate = pointer is null && IsIndexedLibrary(library), canRollback = pointer is not null
        };
    });

    private static List<string> CatalogBlockers(WorkspaceState state, DocumentLibraryState library, bool rollback)
    {
        var catalogued = state.DocumentCatalog?.ContainsKey(library.Id) == true;
        var blockers = new List<string>();
        if (!rollback && catalogued) blockers.Add("La biblioteca ya usa el catálogo por filas.");
        if (!rollback && !IsIndexedLibrary(library)) blockers.Add("Primero migra la biblioteca al índice SQLite; el catálogo sólo admite bibliotecas indexadas.");
        if (rollback && !catalogued) blockers.Add("La biblioteca no usa el catálogo por filas.");
        return blockers;
    }

    private static string CatalogPreviewKey(WorkspaceState state, DocumentLibraryState library, bool rollback) =>
        Wire.Id("library-catalog-preview/1", library.Id, Wire.Encode(library), rollback.ToString(),
            state.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public LibraryIndexMigrationPreview PreviewDocumentLibraryCatalog(string id, bool rollback = false, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        return _store.Read(state =>
        {
            var library = RequireLibrary(state, id);
            var blockers = CatalogBlockers(state, library, rollback);
            return new LibraryIndexMigrationPreview(id, rollback ? WorkspaceCatalog.Format : InlineCatalog, rollback ? InlineCatalog : WorkspaceCatalog.Format,
                library.Published?.Manifest.Id ?? "sin publicación", library.Published?.Manifest.Documents.Count ?? 0,
                VisibleLibraryDocuments(library).Count(), library.ReadAudiences?.Count ?? 0,
                blockers.Count == 0 ? CatalogPreviewKey(state, library, rollback) : null, blockers.Count == 0, blockers, rollback, state.Revision);
        });
    }

    public LibraryCatalogMigrationResult ApplyDocumentLibraryCatalog(string id, string expectedPreview, bool confirm, bool rollback = false,
        CancellationToken cancellation = default)
    {
        Wire.Require(confirm && LibraryDigest(expectedPreview), "Confirma explícitamente la vista previa de esta biblioteca.");
        using var producer = HoldDocumentLibraryPublish(id);
        using var synchronization = OpenLibraryLock("sync", create: true);
        using var access = OpenLibraryLock("access", create: true);
        _store.Update(state =>
        {
            var library = RequireLibrary(state, id);
            Wire.Require(CatalogBlockers(state, library, rollback).Count == 0, "La biblioteca ya no admite esta operación. Revisa una nueva vista previa.");
            Wire.Require(expectedPreview == CatalogPreviewKey(state, library, rollback), "La vista previa quedó obsoleta. No se modificó la biblioteca.");
            if (rollback)
            {
                // The rows on disk, not only the shared copy, must still be the committed library.
                WorkspaceCatalog.Verify(_store.DirectoryPath, state);
                state.DocumentCatalog!.Remove(id);
                if (state.DocumentCatalog.Count == 0) state.DocumentCatalog = null;
            }
            else (state.DocumentCatalog ??= new(StringComparer.Ordinal))[id] = LibraryCatalogPointer.New;
            // Last cancellable moment: from here the store writes the rows and replaces workspace.json atomically.
            cancellation.ThrowIfCancellationRequested();
            return true;
        });
        return _store.Read(state => state.DocumentCatalog?.GetValueOrDefault(id) is { } pointer
            ? new LibraryCatalogMigrationResult(id, "Converted", pointer.Revision, pointer.Rows, pointer.Digest)
            : new LibraryCatalogMigrationResult(id, "RolledBack", 0, 0, ""));
    }

    /// <summary>One page of what the current reader may see, in publication order: revocations, audiences and prefilter apply.</summary>
    public DocumentLibraryPage ListDocumentLibraryPage(string libraryId, int offset, int limit)
    {
        Wire.Require(ValidLibraryId(libraryId) && offset >= 0 && limit is >= 1 and <= 200, "Página de catálogo inválida.");
        return _store.Read(state =>
        {
            var library = RequireLibrary(state, libraryId);
            var total = 0;
            var documents = new List<LibraryDocument>(limit);
            foreach (var step in VisibleLibraryDocuments(library))
                if (total++ >= offset && documents.Count < limit) documents.Add(step.Document);
            return new DocumentLibraryPage(libraryId, library.Published?.Manifest.Id, library.AccessRevision, total, offset, limit, documents);
        });
    }

    /// <summary>One page of the published documents for administration, by path, without copying the rest of the library.</summary>
    public DocumentLibraryAdministrationPage? ListDocumentLibraryAdministrationPage(string libraryId, int offset, int limit, string? filter = null,
        bool onlyUnreadable = false)
    {
        Wire.Require(ValidLibraryId(libraryId) && offset >= 0 && limit is >= 1 and <= 1000 && (filter?.Length ?? 0) <= 240, "Página administrativa inválida.");
        filter = string.IsNullOrWhiteSpace(filter) ? null : filter.Trim();
        return _store.Read(state =>
        {
            if (state.DocumentLibraries?.GetValueOrDefault(libraryId) is not { } library) return null;
            var documents = library.Published?.Manifest.Documents ?? [];
            var unreadable = UnreadableDocuments(library);
            var matching = onlyUnreadable ? documents.FindAll(document => unreadable?.ContainsKey(document.ResourceId) == true)
                : filter is null ? new List<LibraryDocument>(documents)
                : documents.FindAll(document => document.Path.Contains(filter, StringComparison.OrdinalIgnoreCase));
            matching.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));
            var denied = library.Revoked.ToHashSet(StringComparer.Ordinal);
            var page = matching.Skip(offset).Take(limit).Select(document =>
            {
                var exclusion = LibraryReadExclusion(library, document) ?? (denied.Contains(document.ResourceId) ? "Revoked" : null);
                return new LibraryAccessDocument(document, exclusion is null, exclusion)
                { Audiences = library.ReadAudiences?.GetValueOrDefault(document.ResourceId) ?? [], Unreadable = unreadable?.GetValueOrDefault(document.ResourceId) };
            }).ToList();
            return new DocumentLibraryAdministrationPage(library.Maintenance is not null, library.Maintenance?.Active ?? true,
                documents.Count, matching.Count, page) { Unreadable = unreadable?.Count ?? 0 };
        });
    }
}
