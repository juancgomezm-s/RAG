namespace Rag.Core;

public sealed partial class Workspace
{
    internal const int LibraryMaximumDocuments = 8;
    internal const int LibraryMaximumBytes = 1048576;
    private static readonly AnalysisProfile LibraryProfile = new() { Name = "biblioteca-documental", EncodingName = "utf-8" };
    private static readonly string[] LibraryExtensions = [".csv", ".xlsx", ".docx", ".md", ".txt", ".pdf"];
    /// <summary>F7-H2: límites vigentes de una biblioteca, para declararlos antes de subir archivos.</summary>
    public static int LibraryDocumentLimit => LibraryMaximumDocuments;
    public static int LibraryFileByteLimit => LibraryMaximumBytes;
    public static IReadOnlyList<string> LibraryFileExtensions => LibraryExtensions;
    private string LibraryStorage => Path.Combine(_store.DirectoryPath, "document-library");

    internal static bool ValidLibraryId(string? id) => id is { Length: >= 1 and <= 64 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    internal static bool LibraryDigest(string? id) => id is { Length: 64 }
        && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string LibraryResourceId(string library, string path) => Wire.Id("library-resource/1", library, path);
    internal static string LibraryVersionId(string resource, string hash, string? relocatedPath = null, string? pdfExtractor = null,
        string? docxExtractor = null, string? csvExtractor = null, LibraryIngestionBudgetProfile? ingestionBudget = null, string? xlsxExtractor = null, string? textSegmenter = null)
    {
        if (textSegmenter is not null)
        {
            Wire.Require(textSegmenter == DocumentTextExtraction.SectionSegmenter && xlsxExtractor is null && docxExtractor is null && csvExtractor is null
                && pdfExtractor is null && (ingestionBudget is null || ValidIngestionBudgetProfile(ingestionBudget)), "Corte de texto no admitido.");
            return Wire.Id("library-version/text/1", resource, hash, relocatedPath ?? "", textSegmenter, ingestionBudget?.Id ?? "utf-8/2048/32");
        }
        if (xlsxExtractor is not null)
        {
            Wire.Require(xlsxExtractor == DocumentXlsxExtraction.Extractor && pdfExtractor is null && docxExtractor is null && csvExtractor is null
                && (ingestionBudget is null || ValidIngestionBudgetProfile(ingestionBudget)), "Extractor XLSX no admitido.");
            return Wire.Id("library-version/xlsx/1", resource, hash, relocatedPath ?? "", xlsxExtractor, ingestionBudget?.Id ?? "utf-8/2048/32");
        }
        if (ingestionBudget is not null)
        {
            Wire.Require(ValidIngestionBudgetProfile(ingestionBudget)
                && ingestionBudget.MaxSegmentsPerDocument != LibraryDefaultMaxSegmentsPerDocument,
                "Perfil de presupuesto de ingesta no admitido en una versión documental.");
            Wire.Require((pdfExtractor is null || DocumentPdfExtraction.IsStructuredExtractor(pdfExtractor))
                && (docxExtractor is null || docxExtractor == DocumentDocxExtraction.Extractor && pdfExtractor is null)
                && (csvExtractor is null || csvExtractor == DocumentCsvExtraction.Extractor && pdfExtractor is null && docxExtractor is null),
                "Extractor documental no admitido en la versión con presupuesto.");
            var budgetExtractor = pdfExtractor ?? "";
            return relocatedPath is null
                ? Wire.Id("library-version/9", resource, hash, budgetExtractor, docxExtractor ?? "", csvExtractor ?? "", ingestionBudget.Id)
                : Wire.Id("library-version/10", resource, relocatedPath, hash, budgetExtractor, docxExtractor ?? "", csvExtractor ?? "", ingestionBudget.Id);
        }
        if (csvExtractor is not null)
        {
            Wire.Require(csvExtractor == DocumentCsvExtraction.Extractor && pdfExtractor is null && docxExtractor is null,
                "Extractor CSV de biblioteca no admitido.");
            return relocatedPath is null
                ? Wire.Id("library-version/7", resource, hash, csvExtractor, "utf-8/2048/32")
                : Wire.Id("library-version/8", resource, relocatedPath, hash, csvExtractor, "utf-8/2048/32");
        }
        if (docxExtractor is not null)
        {
            Wire.Require(docxExtractor == DocumentDocxExtraction.Extractor && pdfExtractor is null,
                "Extractor DOCX de biblioteca no admitido.");
            return relocatedPath is null
                ? Wire.Id("library-version/5", resource, hash, docxExtractor, "utf-8/2048/32")
                : Wire.Id("library-version/6", resource, relocatedPath, hash, docxExtractor, "utf-8/2048/32");
        }
        var extractor = pdfExtractor ?? DocumentPdfExtraction.Extractor;
        if (extractor == DocumentPdfExtraction.Extractor)
            return relocatedPath is null
                ? Wire.Id("library-version/1", resource, hash, DocumentPdfExtraction.Extractor, "utf-8/2048/32")
                : Wire.Id("library-version/2", resource, relocatedPath, hash, DocumentPdfExtraction.Extractor, "utf-8/2048/32");
        Wire.Require(extractor == DocumentPdfExtraction.StructuredExtractor, "Extractor de biblioteca PDF no admitido.");
        return relocatedPath is null
            ? Wire.Id("library-version/3", resource, hash, extractor, "utf-8/2048/32")
            : Wire.Id("library-version/4", resource, relocatedPath, hash, extractor, "utf-8/2048/32");
    }
    internal static string LibraryManifestId(string library, DocumentVectorSpace space, List<LibraryDocument> documents,
        LibraryIngestionBudgetProfile? ingestionBudget = null)
    {
        if (ingestionBudget is not null)
        {
            Wire.Require(ValidIngestionBudgetProfile(ingestionBudget)
                && ingestionBudget.MaxSegmentsPerDocument != LibraryDefaultMaxSegmentsPerDocument,
                "Perfil de presupuesto de ingesta no admitido en el manifiesto.");
            return WireIdentity.Of(documents, "library-manifest/2", library, Wire.Encode(space), ingestionBudget.Id);
        }
        return WireIdentity.Of(documents, "library-manifest/1", library, Wire.Encode(space));
    }

    public DocumentLibraryStatus GetDocumentLibraryStatus(string libraryId) =>
        _store.Read(state => LibraryStatus(RequireLibrary(state, libraryId)));

    public List<DocumentLibraryStatus> DocumentLibraries() => _store.Read(state =>
        (state.DocumentLibraries?.Values ?? Enumerable.Empty<DocumentLibraryState>())
            .OrderBy(x => x.Id, StringComparer.Ordinal).Select(LibraryStatus).ToList());

    public Task<DocumentLibrarySyncReport> SyncRegisteredDocumentLibraryAsync(string libraryId,
        IDocumentEmbeddings embeddings, Func<string, CancellationToken, Task<DocumentPdfReport>>? extractPdf = null,
        int maxDocuments = LibraryMaximumDocuments, CancellationToken cancellation = default, string? previewId = null)
    {
        var root = _store.Read(state => RequireLibrary(state, libraryId).Root);
        return SyncDocumentLibraryCoreAsync(libraryId, root, embeddings, LegacyPdfCallback(extractPdf), maxDocuments,
            cancellation, previewId, structuredPdf: false);
    }

    public Task<DocumentLibrarySyncReport> SyncRegisteredDocumentLibraryWithExtractionAsync(string libraryId,
        IDocumentEmbeddings embeddings, Func<string, string, CancellationToken, Task<DocumentPdfReport>> extractPdfByExtractor,
        int maxDocuments = LibraryMaximumDocuments, CancellationToken cancellation = default, string? previewId = null,
        bool structuredPdf = false, LibraryPdfBytesExtractor? extractPdfFromVerifiedBytes = null,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews = null, DocumentPdfWindowExtractor? extractPdfWindows = null)
    {
        var root = _store.Read(state => RequireLibrary(state, libraryId).Root);
        return SyncDocumentLibraryCoreAsync(libraryId, root, embeddings, extractPdfByExtractor, maxDocuments,
            cancellation, previewId, structuredPdf, extractPdfFromVerifiedBytes, expectedPdfPreviews, extractPdfWindows);
    }

    public Task<DocumentLibrarySyncReport> SyncDocumentLibraryAsync(string libraryId, string root,
        IDocumentEmbeddings embeddings, Func<string, CancellationToken, Task<DocumentPdfReport>>? extractPdf = null,
        int maxDocuments = LibraryMaximumDocuments, CancellationToken cancellation = default, string? previewId = null)
        => SyncDocumentLibraryCoreAsync(libraryId, root, embeddings, LegacyPdfCallback(extractPdf), maxDocuments,
            cancellation, previewId, structuredPdf: false);

    public Task<DocumentLibrarySyncReport> SyncDocumentLibraryWithExtractionAsync(string libraryId, string root,
        IDocumentEmbeddings embeddings, Func<string, string, CancellationToken, Task<DocumentPdfReport>> extractPdfByExtractor,
        int maxDocuments = LibraryMaximumDocuments, CancellationToken cancellation = default, string? previewId = null,
        bool structuredPdf = false, LibraryPdfBytesExtractor? extractPdfFromVerifiedBytes = null,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews = null, DocumentPdfWindowExtractor? extractPdfWindows = null)
        => SyncDocumentLibraryCoreAsync(libraryId, root, embeddings, extractPdfByExtractor, maxDocuments,
            cancellation, previewId, structuredPdf, extractPdfFromVerifiedBytes, expectedPdfPreviews, extractPdfWindows);

    private static Func<string, string, CancellationToken, Task<DocumentPdfReport>>? LegacyPdfCallback(
        Func<string, CancellationToken, Task<DocumentPdfReport>>? extractPdf) => extractPdf is null ? null : (path, extractor, token) =>
    {
        if (extractor != DocumentPdfExtraction.Extractor)
            throw new LibrarySourceChangedException("Este worker admite el extractor PDF legado; use la ruta de extracción por versión.");
        return extractPdf(path, token);
    };

    private async Task<DocumentLibrarySyncReport> SyncDocumentLibraryCoreAsync(string libraryId, string root,
        IDocumentEmbeddings embeddings, Func<string, string, CancellationToken, Task<DocumentPdfReport>>? extractPdfByExtractor,
        int maxDocuments, CancellationToken cancellation, string? previewId, bool structuredPdf,
        LibraryPdfBytesExtractor? extractPdfFromVerifiedBytes = null,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews = null, DocumentPdfWindowExtractor? extractPdfWindows = null)
    {
        Wire.Require(ValidLibraryId(libraryId) && embeddings is not null && maxDocuments is >= 1 and <= LibraryIndexedMaximumDocuments,
            "Identificador, proveedor o presupuesto de sincronización inválido.");
        root = Paths.Full(root);
        Paths.Separate(root, _store.DirectoryPath);
        using var synchronization = OpenLibraryLock("sync", create: true);

        try
        {
            // This is the owning writable workspace. Its first synchronization has no
            // workspace.json or lock yet; a mounted read-only store must keep requiring
            // both. Read under the owner's lock without publishing or saving state.
            var registered = _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId));
            var alreadyRegistered = registered is not null;
            if (registered is not null) Wire.Require(registered.Root == root, "La biblioteca ya está vinculada a otra carpeta.");
            if (!alreadyRegistered && expectedPdfPreviews is { Count: > 0 }) throw new LibraryPdfPreviewStaleException();
            registered ??= new(libraryId, root, null, null, [], null);
            var indexed = IsIndexedLibrary(registered);
            GuardProductSynchronization(registered);
            Wire.Require(maxDocuments <= (indexed ? LibraryIndexedMaximumDocuments : LibraryMaximumDocuments), "Presupuesto de sincronización superior a la capacidad de la biblioteca.");
            if (registered.Maintenance?.Active == false)
                throw new LibrarySourceChangedException("La fuente está retirada. Reactívala antes de sincronizar.");
            var documents = EligibleLibraryDocuments(registered,
                ScanLibrary(libraryId, root, cancellation, structuredPdf, LibraryCapacity(registered)), structuredPdf);
            RequirePendingPdfMode(registered, documents, structuredPdf);
            var refreshId = registered.Maintenance is { Active: true } ? RefreshId(registered, documents) : null;
            var contentBudget = StoredContentIngestionBudget(IngestionBudgetFor(registered));
            if (expectedPdfPreviews is { Count: > 0 })
            {
                if (previewId is null || refreshId != previewId) throw new LibraryPdfPreviewStaleException();
                ValidatePdfPreviewExpectations(registered, documents, structuredPdf, expectedPdfPreviews, cancellation);
            }
            var expectedSpace = embeddings is IRoutedDocumentEmbeddings ? registered.Published?.Manifest.Space : null;
            var selectedSpace = await DocumentEmbeddingRouting.SelectSpaceAsync(embeddings, expectedSpace, cancellation).ConfigureAwait(false);
            var id = LibraryManifestId(libraryId, selectedSpace, documents, contentBudget);
            if (registered.Maintenance is not null && registered.Published?.Manifest.Id != id && previewId != refreshId)
                throw new LibrarySourceChangedException("La vista previa de publicación cambió o no está indicada. Revisa las diferencias antes de publicar.");

            _store.Phase("library.preflight.before-transaction");
            // Do not mutate/register the library until source, preview ID, cache tokens, and reusable checkpoints are validated.
            _store.Update(state =>
            {
                state.DocumentLibraries ??= new(StringComparer.Ordinal);
                if (state.DocumentLibraries.TryGetValue(libraryId, out var current))
                {
                    var unchanged = false;
                    if (alreadyRegistered && current.Root == root)
                    {
                        // A catalogued library is one shared instance per revision; only other cases compare its content.
                        _store.Phase("library.compare-current.begin");
                        unchanged = ReferenceEquals(current, registered);
                        var currentJson = unchanged ? "" : Wire.Encode(current);
                        _store.Phase("library.compare-current.end");
                        _store.Phase("library.compare-registered.begin");
                        var registeredJson = unchanged ? "" : Wire.Encode(registered);
                        _store.Phase("library.compare-registered.end");
                        unchanged = unchanged || currentJson == registeredJson;
                        _store.Phase("library.compare.end");
                    }
                    Wire.Require(unchanged,
                        "El estado de la biblioteca cambió durante el preflight; revisa un nuevo diff.");
                }
                else
                {
                    Wire.Require(!alreadyRegistered && registered.Maintenance is null && registered.Published is null && registered.Pending is null,
                        "El estado de la biblioteca cambió durante el preflight; revisa un nuevo diff.");
                    state.DocumentLibraries.Add(libraryId, new(libraryId, root, null, null, [], null) { Storage = registered.Storage });
                }
                return true;
            });
            var selectedDocuments = documents.ToHashSet();
            // En una biblioteca indexada un paso completado ya tiene sus vectores: solo sirve para el mismo modelo.
            // Con otro modelo se recorren todos los documentos, pero el texto extraído se toma del índice.
            bool SameVectors(LibrarySync earlier) => !indexed || earlier.Space == selectedSpace;
            var library = ChangeLibrary(libraryId, current => BindProductPublishSpace(current with
            {
                Blocked = null,
                Pending = current.Published?.Manifest.Id == id ? null
                    : current.Pending?.Id == id ? current.Pending : new LibrarySync(id, selectedSpace, documents,
                        current.Pending is { } previous && previous.Documents.SequenceEqual(documents) && SameVectors(previous) ? previous.Completed
                            : current.Published?.Manifest.Completed.Where(step => SameVectors(current.Published.Manifest) &&
                                selectedDocuments.Contains(step.Document) && ReusableCheckpoint(step)).ToList() ?? [])
                        { IngestionBudget = contentBudget }
            }, selectedSpace));
            if (library.Pending is not { } pending)
            {
                if (library.Storage == ExternalLibraryStorage) ReadLibraryIndex(library.Published);
                if(ActiveProductPublish.Value is {} operation&&operation.Directory==_store.DirectoryPath&&operation.Library==libraryId)
                    library=ChangeLibrary(libraryId,current=>SealProductPublication(current,current));
                return new(LibrarySyncOutcome.Unchanged, LibraryStatus(library));
            }
            var done = pending.Completed.Select(x => x.Document.ResourceId).ToHashSet(StringComparer.Ordinal);
            if (indexed)
            {
                library = await StageIndexedLibraryDocumentsAsync(libraryId, root,
                    documents.Where(x => !done.Contains(x.ResourceId)).Take(maxDocuments).ToList(), embeddings, selectedSpace,
                    extractPdfByExtractor, extractPdfFromVerifiedBytes, expectedPdfPreviews, extractPdfWindows, cancellation).ConfigureAwait(false);
                pending = library.Pending!;
                if (pending.Completed.Count != pending.Documents.Count)
                    return new(LibrarySyncOutcome.Pending, LibraryStatus(library));
                return PublishIndexedLibrary(libraryId, root, registered, id, pending, documents, contentBudget, structuredPdf, cancellation);
            }
            var staging = LibraryWorkspace();
            foreach (var document in documents.Where(x => !done.Contains(x.ResourceId)).Take(maxDocuments))
            {
                cancellation.ThrowIfCancellationRequested();
                var step = await StageLibraryDocument(staging, root, document, extractPdfByExtractor,
                    extractPdfFromVerifiedBytes, expectedPdfPreviews, cancellation).ConfigureAwait(false);
                library = ChangeLibrary(libraryId, current => current with
                {
                    Pending = current.Pending! with { Completed = [.. current.Pending.Completed, step] }
                });
            }
            pending = library.Pending!;
            if (pending.Completed.Count != pending.Documents.Count)
                return new(LibrarySyncOutcome.Pending, LibraryStatus(library));

            var selected = pending.Completed.Where(x => x.SegmentIds.Count > 0).Select(x => x.ResultId)
                .Order(StringComparer.Ordinal).ToList();
            ValidateLibraryIndexBudget(pending.Completed, selectedSpace);
            var index = selected.Count == 0 ? null
                : await staging.BuildIncrementalLibraryEmbeddingIndexAsync(selected, embeddings, selectedSpace,
                    ReadLibraryIndex(registered.Published), cancellation, registered.Storage == ExternalLibraryStorage).ConfigureAwait(false);
            var indexFile = index is not null && registered.Storage == ExternalLibraryStorage ? WriteLibraryIndex(libraryId, index, cancellation) : null;
            var publishedSpace = index?.Spec.Space ?? selectedSpace;
            var publishedId = LibraryManifestId(libraryId, publishedSpace, documents, contentBudget);
            var completed = pending with { Id = publishedId, Space = publishedSpace };
            cancellation.ThrowIfCancellationRequested();
            var latest = ScanLibrary(libraryId, root, cancellation, structuredPdf, LibraryCapacity(registered));
            foreach (var document in pending.Documents)
                ReadLibraryBytes(LibraryVersionRoot(document), document, Path.GetFileName(document.Path), cancellation);
            using var access = OpenLibraryLock("access");
            library = ChangeLibrary(libraryId, current =>
            {
                if (current.Published?.Manifest.Id != registered.Published?.Manifest.Id
                    || current.Pending?.Id != id
                    || LibraryManifestId(libraryId, publishedSpace, EligibleLibraryDocuments(current, latest, structuredPdf), contentBudget) != publishedId)
                    throw new LibrarySourceChangedException("La fuente cambió durante la sincronización. Se conserva la publicación anterior.");
                PreserveLibraryPublication(current, cancellation);
                return current with { Pending = null, Published = new(completed, indexFile is null ? index : null, Now) { IndexFile = indexFile }, Blocked = null };
            });
            return new(LibrarySyncOutcome.Published, LibraryStatus(library));
        }
        catch (LibrarySourceChangedException ex)
        {
            if (expectedPdfPreviews is { Count: > 0 }) throw new LibraryPdfPreviewStaleException();
            if (!_store.Read(state => state.DocumentLibraries?.ContainsKey(libraryId) == true))
                _store.Update(state => (state.DocumentLibraries ??= new(StringComparer.Ordinal))
                    .TryAdd(libraryId, new(libraryId, root, null, null, [], null)));
            var library = ChangeLibrary(libraryId, current => current with { Blocked = ex.Message });
            return new(LibrarySyncOutcome.Blocked, LibraryStatus(library));
        }
    }

    private static List<LibraryDocument> EligibleLibraryDocuments(DocumentLibraryState state, List<LibraryDocument> observed,
        bool structuredPdf = false)
    {
        var ingestionBudget = StoredContentIngestionBudget(IngestionBudgetFor(state));
        // Keyed lookups keep the scan linear for large (indexed) libraries; first match wins as before.
        static Dictionary<(string, string), LibraryDocument> Keyed(List<LibraryDocument>? documents)
        {
            var keyed = new Dictionary<(string, string), LibraryDocument>();
            foreach (var item in documents ?? []) keyed.TryAdd((item.ResourceId, item.Sha256), item);
            return keyed;
        }
        var pendingDocuments = Keyed(state.Pending?.Documents);
        var publishedDocuments = Keyed(state.Published?.Manifest.Documents);
        LibraryDocument? Previous(string resourceId, string hash) =>
            pendingDocuments.GetValueOrDefault((resourceId, hash)) ?? publishedDocuments.GetValueOrDefault((resourceId, hash));

        bool SameIngestionBudget(LibraryDocument? document) => document is not null
            && EffectiveIngestionBudget(document.IngestionBudget).Id == EffectiveIngestionBudget(ingestionBudget).Id;

        LibraryDocument WithBudget(LibraryDocument source, LibraryDocument? prior, string? relocatedPath = null)
        {
            // Null on an existing PDF is the legacy extractor, not an absent
            // choice. Preserve the extractor alongside its reused version ID.
            var extractor = prior is null ? source.PdfExtractor : prior.PdfExtractor;
            var docxExtractor = prior is null ? source.DocxExtractor : prior.DocxExtractor;
            var csvExtractor = prior is null ? source.CsvExtractor : prior.CsvExtractor;
            var xlsxExtractor = prior is null ? source.XlsxExtractor : prior.XlsxExtractor;
            return source with
            {
                IdentityPath = prior?.IdentityPath,
                PdfExtractor = extractor,
                DocxExtractor = docxExtractor,
                CsvExtractor = csvExtractor,
                XlsxExtractor = xlsxExtractor,
                IngestionBudget = ingestionBudget,
                VersionId = SameIngestionBudget(prior) && relocatedPath is null && prior!.TextSegmenter == source.TextSegmenter
                    ? prior!.VersionId
                    : LibraryVersionId(source.ResourceId, source.Sha256, relocatedPath, extractor, docxExtractor, csvExtractor, ingestionBudget, xlsxExtractor, source.TextSegmenter)
            };
        }

        if (state.Maintenance is not { } maintenance)
        {
            var previousIds = state.Published?.Manifest.Documents.Select(item => item.ResourceId).ToHashSet(StringComparer.Ordinal) ?? [];
            if (state.Revoked.Count > 0 && observed.Any(item => !previousIds.Contains(item.ResourceId) && !state.Revoked.Contains(item.ResourceId)))
                throw new LibrarySourceChangedException("Hay rutas nuevas y revocaciones vigentes. Confirma los movimientos o altas desde Mantenimiento antes de publicar.");
            return observed.Select(source => WithBudget(source, Previous(source.ResourceId, source.Sha256))).ToList();
        }
        if (!maintenance.Active) throw new LibrarySourceChangedException("La fuente está retirada. Reactívala antes de sincronizar.");
        var byPath = observed.ToDictionary(item => item.Path, StringComparer.Ordinal);
        var eligible = new List<LibraryDocument>();
        foreach (var route in maintenance.Documents.Values.Where(item => !item.Retired).OrderBy(item => item.Path, StringComparer.Ordinal))
        {
            if (!byPath.TryGetValue(route.Path, out var source))
                throw new LibrarySourceChangedException($"Falta {route.Path}. Confirma el movimiento o la retirada antes de publicar.");
            var prior = Previous(route.ResourceId, source.Sha256);
            var routed = source with { ResourceId = route.ResourceId };
            var budgeted = WithBudget(routed, prior, route.Moved ? route.Path : null);
            eligible.Add(budgeted with { IdentityPath = route.Moved ? route.IdentityPath : null });
        }
        return eligible;
    }

    /// <param name="preview">Reuses the digest of large files with the same size and dates. A publication reads every file.</param>
    private List<LibraryDocument> ScanLibrary(string id, string root, CancellationToken cancellation, bool structuredPdf = false,
        int capacity = LibraryMaximumDocuments, bool preview = false, IReadOnlySet<string>? only = null)
    {
        Snapshot snapshot;
        try { snapshot = new InventoryScanner(_clock).Scan(root, id, LibraryProfile, LibraryExtensions, cancellation, preview, only); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new LibrarySourceChangedException("La carpeta no se pudo enumerar de forma segura."); }
        cancellation.ThrowIfCancellationRequested();
        if (snapshot.Issues.Count > 0 || snapshot.Entries.Any(x => x.State is EntryState.Inaccesible or EntryState.Inestable
            || x.Reason?.StartsWith("Enlace/reparse point", StringComparison.Ordinal) == true))
            throw new LibrarySourceChangedException("La enumeración documental quedó incompleta o contiene enlaces.");
        var units = snapshot.Entries.Where(x => x.State == EntryState.Incluida).OrderBy(x => x.Path, StringComparer.Ordinal).ToList();
        if (capacity == LibraryMaximumDocuments)
        {
            if (units.Count > capacity || units.Any(x => x.Bytes > LibraryMaximumBytes))
                throw new LibrarySourceChangedException("La carpeta excede el límite de ocho documentos o 1 MiB por archivo.");
        }
        else
        {
            if (units.Count > capacity) throw new LibrarySourceChangedException($"La carpeta excede el límite de {capacity} documentos.");
            if (units.FirstOrDefault(x => x.Bytes > DocumentLargeExtraction.FileLimit(x.Path)) is { } oversized)
                throw new LibrarySourceChangedException($"{oversized.Path} pesa más de {DocumentLargeExtraction.FileLimit(oversized.Path) / 1048576} MiB, el máximo de su formato. Quítalo de la carpeta para publicar.");
        }
        return units.Select(unit =>
        {
            var resource = LibraryResourceId(id, unit.Path);
            var extractor = DocumentPdfExtraction.IsPdf(unit.Path)
                ? structuredPdf ? DocumentPdfExtraction.StructuredExtractor : DocumentPdfExtraction.Extractor : null;
            var docxExtractor = DocumentTextExtraction.IsDocx(unit.Path) ? DocumentDocxExtraction.Extractor : null;
            var csvExtractor = DocumentTextExtraction.IsCsv(unit.Path) ? DocumentCsvExtraction.Extractor : null;
            var xlsxExtractor = DocumentTextExtraction.IsXlsx(unit.Path) ? DocumentXlsxExtraction.Extractor : null;
            // A document can need more fragments than before, and only the library index stores it in parts.
            var textSegmenter = capacity == LibraryIndexedMaximumDocuments ? DocumentTextExtraction.SegmenterFor(unit.Path, unit.Bytes!.Value) : null;
            return new LibraryDocument(resource, LibraryVersionId(resource, unit.Sha256!, pdfExtractor: extractor, docxExtractor: docxExtractor, csvExtractor: csvExtractor, xlsxExtractor: xlsxExtractor, textSegmenter: textSegmenter),
                unit.Path, unit.Bytes!.Value, unit.Sha256!)
            {
                PdfExtractor = extractor == DocumentPdfExtraction.StructuredExtractor ? extractor : null,
                DocxExtractor = docxExtractor,
                CsvExtractor = csvExtractor,
                XlsxExtractor = xlsxExtractor,
                TextSegmenter = textSegmenter
            };
        }).ToList();
    }

    private async Task<LibraryCheckpoint> StageLibraryDocument(Workspace staging, string root, LibraryDocument document,
        Func<string, string, CancellationToken, Task<DocumentPdfReport>>? extractPdfByExtractor,
        LibraryPdfBytesExtractor? extractPdfFromVerifiedBytes,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews,
        CancellationToken cancellation)
    {
        var folder = LibraryVersionRoot(document);
        var name = Path.GetFileName(document.Path);
        var path = Path.Combine(folder, name);
        Paths.NoLinks(folder);
        var pdf = DocumentPdfExtraction.IsPdf(name);
        var docx = DocumentTextExtraction.IsDocx(name);
        var csv = DocumentTextExtraction.IsCsv(name);
        var xlsx = DocumentTextExtraction.IsXlsx(name);
        byte[]? verifiedSourceBytes = null;
        if ((pdf && extractPdfFromVerifiedBytes is not null) || docx || csv || xlsx || !File.Exists(path))
            verifiedSourceBytes = ReadLibraryBytes(root, document, document.Path, cancellation);
        if (!File.Exists(path))
        {
            var bytes = verifiedSourceBytes ?? ReadLibraryBytes(root, document, document.Path, cancellation);
            Directory.CreateDirectory(folder);
            var temporary = Path.Combine(LibraryStorage, $".stage-{Guid.NewGuid():N}.tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(flushToDisk: true); }
            File.Move(temporary, path);
        }
        var stagedBytes = ReadLibraryBytes(folder, document, name, cancellation);
        if (verifiedSourceBytes is not null && !verifiedSourceBytes.AsSpan().SequenceEqual(stagedBytes))
            throw new LibrarySourceChangedException("El origen cambió durante la copia de la versión documental.");
        var extension = Path.GetExtension(name);
        var spec = new DocumentCorpusSpec(document.VersionId, [name],
            MaxFileBytes: LibraryMaximumBytes, MaxSegments: MaxSegmentsFor(document))
        {
            PdfExtractor = pdf ? document.PdfExtractor ?? DocumentPdfExtraction.Extractor : null,
            DocxExtractor = docx ? document.DocxExtractor ?? DocumentDocxExtraction.Extractor : null,
            CsvExtractor = csv ? document.CsvExtractor ?? DocumentCsvExtraction.Extractor : null,
            XlsxExtractor = xlsx ? document.XlsxExtractor ?? DocumentXlsxExtraction.Extractor : null,
            TextSegmenter = document.TextSegmenter
        };
        var carried = ReadRelocatedLibraryCheckpoint(staging, folder, document, name, extension, spec);
        if (carried is not null)
        {
            ValidatePdfCheckpointReport(carried.ResultId, name, document, expectedPdfPreviews);
            return carried;
        }

        staging.Scan(folder, document.VersionId, LibraryProfile, [extension], cancellation);
        var plan = staging.PrepareDocuments(document.VersionId, spec);
        var result = staging.DocumentResults(plan.Id).Select(x => x.Result).SingleOrDefault(x => x.Complete);
        if (result is not null)
        {
            ValidatePdfResultReport(result, name, document, expectedPdfPreviews);
            return new(document, result.Id, result.Resources.Single().Segments.Select(x => x.Id).ToList());
        }
        if (result is null)
        {
            DocumentPdfReport? extraction = null;
            if (pdf)
            {
                if (extractPdfFromVerifiedBytes is not null)
                {
                    var sourceBytes = verifiedSourceBytes ?? ReadLibraryBytes(root, document, document.Path, cancellation);
                    extraction = await extractPdfFromVerifiedBytes(document, sourceBytes, spec.PdfExtractor!, cancellation).ConfigureAwait(false);
                }
                else
                {
                    Wire.Require(extractPdfByExtractor is not null, "Configure el worker Docling para incorporar archivos PDF.");
                    extraction = await extractPdfByExtractor(path, spec.PdfExtractor!, cancellation).ConfigureAwait(false);
                }
                ValidatePdfReportForApply(document, spec.PdfExtractor!, extraction, expectedPdfPreviews);
            }
            staging.RecoverExpired();
            var task = staging.Tasks().Single(x => x.Task.Id == plan.TaskId).Task;
            if (task.State is WorkState.Fallida or WorkState.Parcial or WorkState.Cancelada)
                staging.Retry(task.Id, "Reanudar sincronización documental.");
            var run = pdf ? staging.RunPdfDocuments(plan.Id, extraction!, leaseSeconds: 30, cancellation: cancellation)
                : staging.RunDocuments(plan.Id, leaseSeconds: 30, cancellation: cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (run.TaskState != nameof(WorkState.Resuelta)) throw new LibraryIngestionIncompleteException(extraction);
            result = staging.DocumentResults(plan.Id).Select(x => x.Result).Single(x => x.Id == run.ResultId);
        }
        ValidatePdfResultReport(result, name, document, expectedPdfPreviews);
        return new(document, result.Id, result.Resources.Single().Segments.Select(x => x.Id).ToList());
    }

    private static void ValidatePdfReportForApply(LibraryDocument document, string extractor, DocumentPdfReport report,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews)
    {
        if (expectedPdfPreviews is null || !expectedPdfPreviews.TryGetValue(document.ResourceId, out var expected)) return;
        if (report.Extractor != extractor || report.SourceSha256 != document.Sha256
            || Wire.Hash(Wire.Encode(report)) != expected.ReportSha256)
            throw new LibraryPdfPreviewCheckpointConflictException();
    }

    private static void ValidatePdfResultReport(DocumentCorpusResult result, string name, LibraryDocument document,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews)
    {
        if (expectedPdfPreviews is null || !expectedPdfPreviews.TryGetValue(document.ResourceId, out var expected)) return;
        var reportSha = result.Resources.SingleOrDefault(resource => resource.UnitPath == name)?.Pdf?.ExtractionSha256;
        if (!string.Equals(reportSha, expected.ReportSha256, StringComparison.Ordinal))
            throw new LibraryPdfPreviewCheckpointConflictException();
    }

    private void ValidatePdfCheckpointReport(string resultId, string name, LibraryDocument document,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews)
    {
        if (expectedPdfPreviews is null || !expectedPdfPreviews.TryGetValue(document.ResourceId, out var expected)) return;
        var reportSha = ReadStagedPdfExtractionSha(resultId, name);
        if (!string.Equals(reportSha, expected.ReportSha256, StringComparison.Ordinal))
            throw new LibraryPdfPreviewCheckpointConflictException();
    }

    private static LibraryCheckpoint? ReadRelocatedLibraryCheckpoint(Workspace staging, string folder,
        LibraryDocument document, string name, string extension, DocumentCorpusSpec spec)
    {
        if (!File.Exists(Path.Combine(staging._store.DirectoryPath, "workspace.json"))) return null;
        return staging._store.Read(state =>
        {
            if (!state.Latest.TryGetValue(document.VersionId, out var snapshotId)) return null;
            var snapshot = state.Snapshots[snapshotId];
            if (Paths.Full(snapshot.Root) == Paths.Full(folder)) return null;

            // Keep the extraction bound to its original snapshot. The copied version's
            // original has already been checked against the same bytes and hash above.
            var generation = state.SourceGenerations[document.VersionId];
            var planId = DocumentPlanId(snapshotId, generation, spec);
            var complete = state.DocumentCorpusResults.Values.SingleOrDefault(result =>
                result.PlanId == planId && result.Complete && CurrentAbl(state, result.TaskId, result.Attempt));
            Wire.Require(snapshot.RepositorySourceId is null && snapshot.Profile.Fingerprint == LibraryProfile.Fingerprint
                && snapshot.Extensions.SequenceEqual([extension]) && snapshot.Issues.Count == 0
                && snapshot.Entries is [{ State: EntryState.Incluida, IsDirectory: false } entry]
                && entry.Path == name && entry.Bytes == document.Bytes && entry.Sha256 == document.Sha256
                && complete is not null, "El original copiado requiere una extracción vigente del mismo inventario.");
            return new LibraryCheckpoint(document, complete.Id, complete.Resources.Single().Segments.Select(x => x.Id).ToList());
        });
    }

    private static byte[] ReadLibraryBytes(string root, LibraryDocument document, string relative, CancellationToken cancellation)
    {
        byte[]? bytes = null;
        var observation = EvidenceAuditReader.Read(root, new(relative, document.Sha256, document.Bytes, []),
            new(MaxFileBytes: LibraryMaximumBytes), LibraryMaximumBytes, cancellation, value => bytes = value);
        cancellation.ThrowIfCancellationRequested();
        if (observation.Status != EvidenceAuditStatus.VerifiedAtRead || bytes is null)
            throw new LibrarySourceChangedException($"No se pudieron verificar los bytes de {document.Path} ({observation.Status}).");
        return bytes;
    }

    private Workspace LibraryWorkspace()
    {
        var stateDirectory = Path.Combine(LibraryStorage, "state");
        return _store.IsReadOnly
            ? new Workspace(WorkspaceStore.OpenReadOnly(stateDirectory), _clock)
            : new Workspace(stateDirectory, _clock);
    }
    private string LibraryVersionRoot(LibraryDocument document) => Path.Combine(LibraryStorage, "originals", document.VersionId);
    private static DocumentLibraryState RequireLibrary(WorkspaceState state, string id) =>
        state.DocumentLibraries?.GetValueOrDefault(id) ?? throw new KeyNotFoundException("Biblioteca documental desconocida.");
    private static bool SameLibrary(DocumentLibraryState left, DocumentLibraryState right) =>
        ReferenceEquals(left, right) || Wire.Encode(left) == Wire.Encode(right);
    private DocumentLibraryState ChangeLibrary(string id, Func<DocumentLibraryState, DocumentLibraryState> change) =>
        _store.Update(state => state.DocumentLibraries![id] = change(RequireLibrary(state, id)));

    private static DocumentLibraryStatus LibraryStatus(DocumentLibraryState state)
    {
        var published = state.Published?.Manifest.Documents;
        var completed = state.Pending?.Completed.Count ?? 0;
        return new(state.Id, state.Published?.Manifest.Id, state.Published?.PublishedUtc, published?.Count ?? 0,
            VisibleLibraryDocuments(state).Count(),
            state.Pending?.Id, completed, (state.Pending?.Documents.Count ?? 0) - completed, state.Blocked);
    }

    private FileStream OpenLibraryLock(string name, bool create = false, bool sharedRead = false, CancellationToken cancellation = default)
    {
        if (_store.IsReadOnly)
        {
            Wire.Require(!create && sharedRead,
                "El almacenamiento montado en solo lectura no puede crear bloqueos ni adquirir bloqueos de escritura.");
            Paths.NoLinks(LibraryStorage);
            if (!Directory.Exists(LibraryStorage))
                throw new DirectoryNotFoundException("Falta el directorio de la biblioteca en la copia de solo lectura.");
            var readOnlyPath = Path.Combine(LibraryStorage, name + ".lock");
            var attributes = File.GetAttributes(readOnlyPath);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("El bloqueo de biblioteca debe ser un archivo regular, no un enlace.");
            return name == "access" ? OpenLibraryAccessLock(readOnlyPath, true, true, cancellation)
                : new(readOnlyPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        }

        Paths.NoLinks(LibraryStorage);
        if (create) Directory.CreateDirectory(LibraryStorage);
        var path = Path.Combine(LibraryStorage, name + ".lock");
        if (name == "access") return OpenLibraryAccessLock(path, sharedRead, false, cancellation);
        if (File.Exists(path))
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("El bloqueo de biblioteca no puede ser un enlace.");
            if (sharedRead) return new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
}
