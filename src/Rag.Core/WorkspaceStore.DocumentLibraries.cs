using System.Text.Json;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    /// <summary>
    /// A library that becomes indexed keeps its rows in the catalog from then on, and one that returns to an earlier storage
    /// leaves it. Libraries that were already indexed in workspace.json change only by their explicit migration.
    /// </summary>
    private static void SelectCatalogedLibraries(WorkspaceState state)
    {
        foreach (var id in state.DocumentCatalog?.Keys.ToList() ?? [])
            if (state.DocumentLibraries?.GetValueOrDefault(id) is not { } current || !Workspace.IsIndexedLibrary(current)) state.DocumentCatalog!.Remove(id);
        if (state.DocumentCatalog is { Count: 0 }) state.DocumentCatalog = null;
        foreach (var (id, library) in state.DocumentLibraries ?? [])
            if (library is not null && Workspace.IsIndexedLibrary(library) && state.LoadedIndexedLibraries?.Contains(id) != true
                && state.DocumentCatalog?.ContainsKey(id) != true)
                (state.DocumentCatalog ??= new(StringComparer.Ordinal))[id] = LibraryCatalogPointer.New;
    }

    private static void SerializeState(Stream target, WorkspaceState state, WorkspaceCatalog.Prepared catalog)
    {
        var (libraries, pointers) = (state.DocumentLibraries, state.DocumentCatalog);
        try
        {
            if (catalog.Pointers.Count > 0)
                state.DocumentLibraries = libraries!.ToDictionary(item => item.Key,
                    item => catalog.Pointers.ContainsKey(item.Key) ? WorkspaceCatalog.Light(item.Value) : item.Value, StringComparer.Ordinal);
            state.DocumentCatalog = catalog.Pointers.Count > 0 ? catalog.Pointers : null;
            JsonSerializer.Serialize(target, state, Wire.Json);
        }
        finally { (state.DocumentLibraries, state.DocumentCatalog) = (libraries, pointers); }
    }

    private static void ValidateDocumentLibraries(WorkspaceState state)
    {
        var libraries = state.DocumentLibraries;
        Wire.Require((state.DocumentCatalog?.Keys ?? Enumerable.Empty<string>()).All(id => libraries?.GetValueOrDefault(id) is { } library
            && Workspace.IsIndexedLibrary(library)), "El catálogo documental nombra una biblioteca ausente o sin índice.");
        if (libraries is null) return;
        foreach (var (id, library) in libraries)
        {
            var pointer = state.DocumentCatalog?.GetValueOrDefault(id);
            if (pointer is not null)
            {
                WorkspaceCatalog.ValidatePointer(pointer, allowNew: state.CatalogHydrated);
                // The shared instance was fully validated when it was read or saved and never changes in place.
                if (state.CatalogHydrated && WorkspaceCatalog.IsValidated(library)) continue;
                Wire.Require(state.CatalogHydrated || WorkspaceCatalog.IsLight(library), "La biblioteca guarda filas fuera de su catálogo.");
            }
            ValidateDocumentLibrary(id, library, state.CatalogEntries?.GetValueOrDefault(id)?.Library);
            if (pointer is not null && state.CatalogHydrated) WorkspaceCatalog.MarkValidated(library);
        }
    }

    /// <summary>
    /// Validates a library. <paramref name="known"/> is the validated instance it was derived from: a document equal to one
    /// it already holds is not hashed again.
    /// </summary>
    private static void ValidateDocumentLibrary(string id, DocumentLibraryState library, DocumentLibraryState? known)
    {
        if (known is not null && !WorkspaceCatalog.IsValidated(known)) known = null;
        {
            Wire.Require(library is not null && id == library.Id && Workspace.ValidLibraryId(id)
                && Path.IsPathFullyQualified(library.Root) && library.Revoked is not null
                && library.Revoked.All(Workspace.LibraryDigest)
                && library.Revoked.SequenceEqual(library.Revoked.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)),
                "Estado de biblioteca documental inválido.");
            Workspace.ValidateProductPublish(library);
            Workspace.ValidateLibraryMigration(library);
            Workspace.ValidateLibraryGeneration(library);
            Workspace.ValidateLibraryGenerationBatch(library);
            Wire.Require(library.Storage is null or Workspace.LibraryIndexStorage or Workspace.LibraryGenerationStorage or Workspace.LibraryAdmittedGenerationStorage or Workspace.ExternalLibraryStorage,
                "Almacenamiento de biblioteca documental no admitido.");
            var indexed = Workspace.IsIndexedLibrary(library);
            Workspace.ValidateIngestionBudgetConfiguration(library.IngestionBudget);
            var capacity = Workspace.LibraryCapacity(library);
            Wire.Require(library.ReadAudiences is null || library.ReadAudiences.Count is >= 1 and <= 100000
                && library.ReadAudiences.All(item => Workspace.LibraryDigest(item.Key) && item.Value is { Count: >= 1 and <= 16 }
                    && item.Value.All(DocumentReaderScope.ValidAudience)
                    && item.Value.SequenceEqual(item.Value.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))),
                "Audiencias de lectura de la biblioteca inválidas.");
            if (library.Maintenance is { } maintenance)
            {
                Wire.Require(maintenance.Revision >= 1 && maintenance.Revision <= Workspace.MaintenanceRevisionLimit(library)
                    && maintenance.History.Count == Workspace.MaintenanceHistoryCount(library, maintenance.Revision)
                    && maintenance.History.Select(item => item.OperationId).Distinct().Count() == maintenance.History.Count
                    && maintenance.History[^1].Revision == maintenance.Revision
                    && maintenance.History.All(item => item.Archive is not { } archive || item.Action == LibraryMaintenanceAction.Add
                        && item.Document is not null && Workspace.LibraryDigest(archive.ArchiveSha256) && Workspace.LibraryDigest(archive.ContentSha256)
                        && archive.ArchivePath is { Length: > 0 and <= 1024 } && Paths.SafeRelative(archive.ArchivePath))
                    && maintenance.Documents.Count <= Math.Max(64, capacity) && maintenance.Documents.All(pair => pair.Key == pair.Value.ResourceId
                        && (known?.Maintenance?.Documents.GetValueOrDefault(pair.Key) is { } same && ReferenceEquals(same, pair.Value)
                            || pair.Key == Workspace.LibraryResourceId(id, pair.Value.IdentityPath)
                                && Workspace.ValidDocumentPath(pair.Value.Path) && Workspace.ValidDocumentPath(pair.Value.IdentityPath))
                        && maintenance.KnownPaths.GetValueOrDefault(pair.Value.Path) == pair.Key)
                    && maintenance.KnownPaths.All(pair => Workspace.ValidDocumentPath(pair.Key) && maintenance.Documents.ContainsKey(pair.Value)),
                    "Identidades o historial de mantenimiento documental inválidos.");
            }
            LibrarySync?[] previous = [known?.Published?.Manifest, known?.Pending];
            if (library.Pending is { } pending) ValidateLibrarySync(id, pending, capacity, indexed, previous);
            if (library.Published is not { } publication) return;
            ValidateLibrarySync(id, publication.Manifest, capacity, indexed, previous);
            Wire.Require(publication.Manifest.Completed.Count == publication.Manifest.Documents.Count,
                "La publicación documental contiene trabajo pendiente.");
            if (indexed)
            {
                // The versions, segments and vectors of an indexed publication live in its SQLite index.
                Wire.Require(publication.Index is null && publication.IndexFile is null, "Una biblioteca indexada no guarda el índice en el estado.");
                return;
            }
            Workspace.ValidateLibraryIndexBudget(publication.Manifest.Completed, publication.Manifest.Space);
            var withText = publication.Manifest.Completed.Where(x => x.SegmentIds.Count > 0).ToList();
            if (withText.Count == 0)
            {
                Wire.Require(publication.Index is null && publication.IndexFile is null, "Una publicación sin texto no puede tener índice.");
                return;
            }
            if (library.Storage == Workspace.ExternalLibraryStorage)
            {
                Wire.Require(publication.Index is null && publication.IndexFile is { } file
                    && file.LibraryId == id && Workspace.LibraryDigest(file.Sha256) && Workspace.LibraryDigest(file.IndexSha256)
                    && file.Bytes is > 0 and <= Workspace.ExternalLibraryIndexByteLimit, "Referencia de índice externo inválida.");
                return;
            }
            Wire.Require(publication.IndexFile is null, "Una biblioteca legada no admite un índice externo.");
            var index = publication.Index;
            Wire.Require(index is not null && index.Spec is not null && index.Spec.Space == publication.Manifest.Space
                && index.Spec.CorpusResultIds.SequenceEqual(withText.Select(x => x.ResultId).Order(StringComparer.Ordinal))
                && index.Spec.Vectors.Select(x => x.SegmentId).Order(StringComparer.Ordinal)
                    .SequenceEqual(withText.SelectMany(x => x.SegmentIds).Order(StringComparer.Ordinal)),
                "Índice ajeno a la publicación documental.");
        }
    }

    private static void ValidateLibrarySync(string library, LibrarySync sync, int capacity, bool indexed,
        LibrarySync?[] previous)
    {
        if (previous.Any(item => ReferenceEquals(item, sync))) return;
        // Same list, space and budget: the identifier was already checked against them.
        var sameManifest = previous.Any(item => item is not null && item.Id == sync.Id && ReferenceEquals(item.Documents, sync.Documents)
            && item.Space == sync.Space && item.IngestionBudget == sync.IngestionBudget);
        var verified = new Dictionary<string, LibraryDocument>(StringComparer.Ordinal);
        foreach (var item in previous)
            if (item is not null)
                foreach (var document in item.Documents) verified[document.VersionId] = document;
        Wire.Require(sync.Space is not null && sync.Documents is not null && sync.Documents.Count <= capacity
            && sync.Completed is not null
            && (sync.IngestionBudget is null || Workspace.ValidIngestionBudgetProfile(sync.IngestionBudget)
                && sync.IngestionBudget.MaxSegmentsPerDocument != Workspace.LibraryDefaultMaxSegmentsPerDocument)
            && (sameManifest || sync.Id == Workspace.LibraryManifestId(library, sync.Space, sync.Documents, sync.IngestionBudget)),
            "Manifiesto de sincronización documental inválido.");
        var documents = new Dictionary<string, LibraryDocument>(StringComparer.Ordinal);
        foreach (var document in sync.Documents)
        {
            if (document is not null && verified.TryGetValue(document.VersionId, out var checkedDocument) && checkedDocument == document)
            {
                Wire.Require(document.IngestionBudget?.Id == sync.IngestionBudget?.Id && documents.TryAdd(document.ResourceId, document),
                    "Documento duplicado o ajeno a la biblioteca.");
                continue;
            }
            Wire.Require(document is not null && Paths.SafeRelative(document.Path) && document.Bytes >= 0
                && document.Bytes <= (indexed ? DocumentLargeExtraction.FileLimit(document.Path) : Workspace.LibraryMaximumBytes)
                && (document.IdentityPath is null || Workspace.ValidDocumentPath(document.IdentityPath))
                && Workspace.LibraryDigest(document.Sha256) && document.ResourceId == Workspace.LibraryResourceId(library, document.IdentityPath ?? document.Path)
                && (document.PdfExtractor is null || DocumentPdfExtraction.IsPdf(document.Path)
                    && DocumentPdfExtraction.IsStructuredExtractor(document.PdfExtractor))
                && (document.CsvExtractor is null || DocumentTextExtraction.IsCsv(document.Path)
                    && document.CsvExtractor == DocumentCsvExtraction.Extractor && document.PdfExtractor is null && document.DocxExtractor is null)
                && (DocumentTextExtraction.IsXlsx(document.Path)
                    ? document.XlsxExtractor == DocumentXlsxExtraction.Extractor && document.PdfExtractor is null && document.DocxExtractor is null && document.CsvExtractor is null
                    : document.XlsxExtractor is null)
                && (DocumentTextExtraction.IsCsv(document.Path)
                    ? document.CsvExtractor == DocumentCsvExtraction.Extractor && document.PdfExtractor is null && document.DocxExtractor is null
                    : document.CsvExtractor is null)
                && (DocumentTextExtraction.IsDocx(document.Path)
                    ? document.DocxExtractor == DocumentDocxExtraction.Extractor && document.PdfExtractor is null
                    : document.DocxExtractor is null)
                && (document.TextSegmenter is null || indexed && DocumentTextExtraction.ValidSegmenter(document.TextSegmenter, document.Path))
                && (document.IngestionBudget is null || Workspace.ValidIngestionBudgetProfile(document.IngestionBudget)
                    && document.IngestionBudget.MaxSegmentsPerDocument != Workspace.LibraryDefaultMaxSegmentsPerDocument)
                && document.IngestionBudget?.Id == sync.IngestionBudget?.Id
                && document.VersionId == Workspace.LibraryVersionId(document.ResourceId, document.Sha256,
                    document.IdentityPath is null ? null : document.Path, document.PdfExtractor, document.DocxExtractor,
                    document.CsvExtractor, document.IngestionBudget, document.XlsxExtractor, document.TextSegmenter)
                && documents.TryAdd(document.ResourceId, document), "Documento duplicado o ajeno a la biblioteca.");
        }
        var completed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var step in sync.Completed)
            Wire.Require(step is not null && step.Document is not null && documents.GetValueOrDefault(step.Document.ResourceId) == step.Document
                && Workspace.LibraryDigest(step.ResultId) && step.SegmentIds is not null
                && step.SegmentIds.Count <= Workspace.MaxSegmentsFor(step.Document)
                && (indexed ? Workspace.ValidIndexedCheckpoint(step) : step.SegmentCount is null && step.Parts is null && step.Unreadable is null)
                && step.SegmentIds.All(Workspace.LibraryDigest) && completed.Add(step.Document.ResourceId),
                "Checkpoint documental ajeno al manifiesto.");
    }
}
