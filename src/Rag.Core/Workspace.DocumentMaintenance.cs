namespace Rag.Core;

public sealed partial class Workspace
{
    public LibraryMaintenanceView DocumentMaintenance(string id, string? authorizedRoot) => _store.Read(state =>
    {
        var library = state.DocumentLibraries?.GetValueOrDefault(id);
        return new LibraryMaintenanceView(id, library is not null || authorizedRoot is not null, library?.Maintenance,
            library is null ? null : LibraryStatus(library));
    });

    public List<LibraryDocument> PreviewDocumentSource(string id, string? authorizedRoot, CancellationToken cancellation = default,
        bool indexedWhenNew = false)
    {
        var library = _store.Read(state =>
        {
            var candidate = MaintenanceLibrary(state, id, authorizedRoot);
            return indexedWhenNew && state.DocumentLibraries?.ContainsKey(id) != true
                ? candidate with { Storage = LibraryIndexStorage } : candidate;
        });
        Wire.Require(library.Maintenance?.Active != false, "Reactiva la fuente antes de enumerar sus archivos.");
        return ReadMaintenanceSource(library, cancellation);
    }

    /// <summary>The file is the same, but now it is cut in another way and has to be read again.</summary>
    public const string RereadChange = "Se vuelve a leer por secciones";

    public LibraryRefreshPreview PreviewLibraryRefresh(string id, CancellationToken cancellation = default, bool structuredPdf = false)
    {
        var reader = Workspace.OpenReadOnly(_store.DirectoryPath);
        var library = reader._store.Read(state => RequireLibrary(state, id));
        Wire.Require(library.Maintenance is { Active: true }, "Registra o reactiva la fuente antes de previsualizar esta publicación.");
        try
        {
            var observed = ScanLibrary(id, library.Root, cancellation, structuredPdf, LibraryCapacity(library), preview: true);
            var eligible = EligibleLibraryDocuments(library, observed, structuredPdf);
            var before = (library.Published?.Manifest.Documents ?? []).ToDictionary(item => item.ResourceId);
            var after = eligible.ToDictionary(item => item.ResourceId);
            var changes = new List<UnitChange>();
            foreach (var document in eligible)
            {
                if (!before.TryGetValue(document.ResourceId, out var prior)) changes.Add(new(document.Path, "Añadida"));
                else if (document.Path != prior.Path) changes.Add(new(document.Path, "Movimiento confirmado desde " + prior.Path));
                else if (document.VersionId != prior.VersionId)
                {
                    var onlyBudgetChanged = document.Sha256 == prior.Sha256
                        && document.PdfExtractor == prior.PdfExtractor && document.DocxExtractor == prior.DocxExtractor
                        && document.CsvExtractor == prior.CsvExtractor && document.XlsxExtractor == prior.XlsxExtractor
                        && EffectiveIngestionBudget(document.IngestionBudget).Id != EffectiveIngestionBudget(prior.IngestionBudget).Id;
                    var reread = document.Sha256 == prior.Sha256 && document.TextSegmenter != prior.TextSegmenter;
                    changes.Add(new(document.Path, reread ? RereadChange : onlyBudgetChanged ? "Presupuesto de ingesta modificado" : "Contenido modificado"));
                }
            }
            foreach (var prior in before.Values.Where(item => !after.ContainsKey(item.ResourceId))) changes.Add(new(prior.Path, "Retirada de la publicación"));
            var registered = library.Maintenance.Documents.Values.Select(item => item.Path).ToHashSet(StringComparer.Ordinal);
            return new(RefreshId(library, eligible), library.Maintenance.Revision, library.Published?.Manifest.Id, changes,
                observed.Where(item => !registered.Contains(item.Path)).Select(item => item.Path).ToList())
            {
                PdfPreviewCandidates = PdfPreviewCandidates(library, eligible)
            };
        }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    public async Task<LibraryPdfPreviewExtraction> PreviewLibraryPdfAsync(string id, string refreshId, string path,
        bool structuredPdf, LibraryPdfBytesExtractor extract, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(extract);
        Wire.Require(ValidLibraryId(id) && LibraryDigest(refreshId), "La vista previa de PDF requiere una biblioteca y un refresh válidos.");
        if (!ValidDocumentPath(path)) throw new LibraryPdfPreviewNotFoundException();
        cancellation.ThrowIfCancellationRequested();

        var reader = Workspace.OpenReadOnly(_store.DirectoryPath);
        var library = reader._store.Read(state => RequireLibrary(state, id));
        Wire.Require(library.Maintenance is { Active: true }, "Registra o reactiva la fuente antes de previsualizar esta publicación.");

        List<LibraryDocument> eligible;
        LibraryPdfPreviewCandidate candidate;
        try
        {
            var observed = ScanLibrary(id, library.Root, cancellation, structuredPdf, LibraryCapacity(library));
            eligible = EligibleLibraryDocuments(library, observed, structuredPdf);
            RequirePendingPdfMode(library, eligible, structuredPdf);
            if (RefreshId(library, eligible) != refreshId) throw new LibraryPdfPreviewStaleException();
            candidate = PdfPreviewCandidates(library, eligible).SingleOrDefault(item => item.Path == path)
                ?? throw new LibraryPdfPreviewNotFoundException();
        }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }

        var document = eligible.Single(item => item.Path == candidate.Path && item.ResourceId == candidate.ResourceId);
        if (!DocumentPdfExtraction.IsPdf(document.Path)) throw new LibraryPdfPreviewNotFoundException();
        var expectedMode = structuredPdf ? "structured" : "legacy";
        if (candidate.Mode != expectedMode) throw new LibraryPdfModeConflictException();
        var extractor = document.PdfExtractor ?? DocumentPdfExtraction.Extractor;
        if (!string.Equals(candidate.Extractor, extractor, StringComparison.Ordinal)) throw new LibraryPdfModeConflictException();

        byte[] bytes;
        try { bytes = ReadLibraryBytes(library.Root, document, document.Path, cancellation); }
        catch (LibrarySourceChangedException) { throw new LibraryPdfPreviewStaleException(); }
        if (bytes.Length < 5 || !bytes.AsSpan(0, 5).SequenceEqual("%PDF-"u8))
            throw new LibraryPdfPreviewExtractionException();
        var name = Path.GetFileName(document.Path);
        var spec = new DocumentCorpusSpec(document.VersionId, [name], MaxFileBytes: LibraryMaximumBytes,
            MaxSegments: MaxSegmentsFor(document)) { PdfExtractor = extractor };

        DocumentPdfReport report;
        try
        {
            report = await extract(document, bytes, extractor, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            DocumentPdfExtraction.ValidateReport(spec, document.Sha256, report);
            var projection = DocumentPdfExtraction.Project(spec, report, cancellation);
            if (projection.State is not (DocumentTextState.Ready or DocumentTextState.Empty or DocumentTextState.PdfNoText))
                throw new LibraryPdfPreviewExtractionException();
        }
        catch (OperationCanceledException) { throw; }
        catch (LibraryPdfPreviewExtractionException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException
            or System.Text.Json.JsonException or OverflowException)
        { throw new LibraryPdfPreviewExtractionException(ex); }

        // A fresh read-only scan rejects changes during the worker call without creating or updating state.
        cancellation.ThrowIfCancellationRequested();
        var latestReader = Workspace.OpenReadOnly(_store.DirectoryPath);
        var latestLibrary = latestReader._store.Read(state => RequireLibrary(state, id));
        Wire.Require(latestLibrary.Maintenance is { Active: true }, "La fuente cambió durante la vista previa. Genera un nuevo diff.");
        try
        {
            var latestObserved = ScanLibrary(id, latestLibrary.Root, cancellation, structuredPdf, LibraryCapacity(latestLibrary));
            var latestEligible = EligibleLibraryDocuments(latestLibrary, latestObserved, structuredPdf);
            RequirePendingPdfMode(latestLibrary, latestEligible, structuredPdf);
            if (RefreshId(latestLibrary, latestEligible) != refreshId
                || !PdfPreviewCandidates(latestLibrary, latestEligible).Any(item => item.Path == path
                    && item.ResourceId == document.ResourceId && item.SourceSha256 == document.Sha256))
                throw new LibraryPdfPreviewStaleException();
        }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        byte[] afterBytes;
        try { afterBytes = ReadLibraryBytes(latestLibrary.Root, document, document.Path, cancellation); }
        catch (LibrarySourceChangedException) { throw new LibraryPdfPreviewStaleException(); }
        if (!bytes.AsSpan().SequenceEqual(afterBytes)) throw new LibraryPdfPreviewStaleException();
        cancellation.ThrowIfCancellationRequested();
        return new(document, report);
    }

    public void ValidateLibraryPdfPreviewTokens(string id, string refreshId, bool structuredPdf,
        IReadOnlyList<LibraryPdfPreviewExpectation> previews, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(previews);
        Wire.Require(ValidLibraryId(id) && LibraryDigest(refreshId) && previews.Count is >= 1 and <= 8
            && previews.All(item => item is not null)
            && previews.Select(item => item.ResourceId).Distinct(StringComparer.Ordinal).Count() == previews.Count,
            "La lista de informes PDF previsualizados no es válida.");
        cancellation.ThrowIfCancellationRequested();

        var reader = Workspace.OpenReadOnly(_store.DirectoryPath);
        var library = reader._store.Read(state => RequireLibrary(state, id));
        Wire.Require(library.Maintenance is { Active: true }, "Registra o reactiva la fuente antes de aplicar el diff.");
        List<LibraryDocument> eligible;
        try
        {
            var observed = ScanLibrary(id, library.Root, cancellation, structuredPdf, LibraryCapacity(library));
            eligible = EligibleLibraryDocuments(library, observed, structuredPdf);
            RequirePendingPdfMode(library, eligible, structuredPdf);
            if (RefreshId(library, eligible) != refreshId) throw new LibraryPdfPreviewStaleException();
        }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }

        ValidatePdfPreviewExpectations(library, eligible, structuredPdf,
            previews.ToDictionary(item => item.ResourceId, StringComparer.Ordinal), cancellation);
        cancellation.ThrowIfCancellationRequested();
    }

    private void ValidatePdfPreviewExpectations(DocumentLibraryState library, List<LibraryDocument> eligible,
        bool structuredPdf, IReadOnlyDictionary<string, LibraryPdfPreviewExpectation> previews,
        CancellationToken cancellation)
    {
        if (previews.Count is < 1 or > 8) throw new LibraryPdfPreviewStaleException();
        var candidates = PdfPreviewCandidates(library, eligible);
        foreach (var (resourceId, preview) in previews)
        {
            cancellation.ThrowIfCancellationRequested();
            if (preview is null || resourceId != preview.ResourceId || !LibraryDigest(preview.SourceSha256)
                || !LibraryDigest(preview.ReportSha256)) throw new LibraryPdfPreviewStaleException();
            var candidate = candidates.SingleOrDefault(item => item.ResourceId == resourceId);
            if (candidate is null || candidate.SourceSha256 != preview.SourceSha256
                || candidate.Mode != preview.Mode || candidate.Extractor != preview.Extractor)
                throw new LibraryPdfPreviewStaleException();
            if (preview.Mode != (structuredPdf ? "structured" : "legacy")) throw new LibraryPdfModeConflictException();
            var document = eligible.Single(item => item.ResourceId == resourceId);
            EnsureExistingPdfExtractionMatches(library, document, preview.ReportSha256, cancellation);
        }
    }

    private void EnsureExistingPdfExtractionMatches(DocumentLibraryState library, LibraryDocument document,
        string expectedReportSha256, CancellationToken cancellation)
    {
        var pending = library.Pending?.Completed.SingleOrDefault(item => item.Document.ResourceId == document.ResourceId
            && item.Document.VersionId == document.VersionId && item.Document.Sha256 == document.Sha256);
        if (IsIndexedLibrary(library))
        {
            // The index is the only extraction store of an indexed library; a version it lacks is extracted on apply.
            var store = LibraryIndex(library);
            if (store.VersionInfo(document.VersionId) is not { } stored) return;
            var indexedSha = IndexedPdfExtractionSha(store, document.VersionId, stored.ResultId, Path.GetFileName(document.Path));
            if (!string.Equals(indexedSha, expectedReportSha256, StringComparison.Ordinal))
                throw new LibraryPdfPreviewCheckpointConflictException();
            return;
        }
        if (pending is not null)
        {
            var completedSha = ReadStagedPdfExtractionSha(pending.ResultId, Path.GetFileName(document.Path));
            if (!string.Equals(completedSha, expectedReportSha256, StringComparison.Ordinal))
                throw new LibraryPdfPreviewCheckpointConflictException();
            return;
        }

        var stagingDirectory = Path.Combine(LibraryStorage, "state");
        var statePath = Path.Combine(stagingDirectory, "workspace.json");
        if (!File.Exists(statePath)) return;
        Paths.NoLinks(stagingDirectory);
        var staging = Workspace.OpenReadOnly(stagingDirectory);
        var folder = LibraryVersionRoot(document);
        var name = Path.GetFileName(document.Path);
        var extension = Path.GetExtension(name);
        var spec = new DocumentCorpusSpec(document.VersionId, [name], MaxFileBytes: LibraryMaximumBytes,
            MaxSegments: MaxSegmentsFor(document)) { PdfExtractor = document.PdfExtractor ?? DocumentPdfExtraction.Extractor };

        var carried = ReadRelocatedLibraryCheckpoint(staging, folder, document, name, extension, spec);
        if (carried is not null)
        {
            var carriedSha = ReadStagedPdfExtractionSha(carried.ResultId, name);
            if (!string.Equals(carriedSha, expectedReportSha256, StringComparison.Ordinal))
                throw new LibraryPdfPreviewCheckpointConflictException();
            return;
        }

        var existing = staging._store.Read(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            if (!state.Latest.TryGetValue(document.VersionId, out var snapshotId)
                || !state.Snapshots.TryGetValue(snapshotId, out var snapshot)
                || !string.Equals(Paths.Full(snapshot.Root), Paths.Full(folder), StringComparison.OrdinalIgnoreCase)
                || !state.SourceGenerations.TryGetValue(document.VersionId, out var generation))
                return (Found: false, Sha256: (string?)null);
            var planId = DocumentPlanId(snapshotId, generation, spec);
            var complete = state.DocumentCorpusResults.Values.SingleOrDefault(result => result.PlanId == planId
                && result.Complete && CurrentDocumentPlan(state, state.DocumentCorpusPlans[result.PlanId])
                && CurrentAbl(state, result.TaskId, result.Attempt));
            if (complete is null) return (Found: false, Sha256: (string?)null);
            var resource = complete.Resources.SingleOrDefault(item => item.UnitPath == name);
            return (Found: true, Sha256: resource?.Pdf?.ExtractionSha256);
        });
        if (existing.Found && !string.Equals(existing.Sha256, expectedReportSha256, StringComparison.Ordinal))
            throw new LibraryPdfPreviewCheckpointConflictException();
    }

    private string? ReadStagedPdfExtractionSha(string resultId, string unitName)
    {
        var stagingDirectory = Path.Combine(LibraryStorage, "state");
        var statePath = Path.Combine(stagingDirectory, "workspace.json");
        if (!File.Exists(statePath)) return null;
        Paths.NoLinks(stagingDirectory);
        var staging = Workspace.OpenReadOnly(stagingDirectory);
        return staging._store.Read(state => state.DocumentCorpusResults.TryGetValue(resultId, out var result)
            ? result.Resources.SingleOrDefault(item => item.UnitPath == unitName)?.Pdf?.ExtractionSha256 : null);
    }

    private static List<LibraryPdfPreviewCandidate> PdfPreviewCandidates(DocumentLibraryState library,
        List<LibraryDocument> eligible)
    {
        var published = (library.Published?.Manifest.Documents ?? []).ToDictionary(item => item.ResourceId, StringComparer.Ordinal);
        return eligible.Where(document => DocumentPdfExtraction.IsPdf(document.Path)
                && (!published.TryGetValue(document.ResourceId, out var prior)
                    || !string.Equals(prior.Sha256, document.Sha256, StringComparison.Ordinal)))
            .Select(document =>
            {
                var extractor = document.PdfExtractor ?? DocumentPdfExtraction.Extractor;
                return new LibraryPdfPreviewCandidate(document.Path, document.ResourceId, document.Sha256,
                    DocumentPdfExtraction.IsStructuredExtractor(extractor) ? "structured" : "legacy", extractor);
            }).ToList();
    }

    private static void RequirePendingPdfMode(DocumentLibraryState library, List<LibraryDocument> eligible, bool structuredPdf)
    {
        if (library.Pending is not { } pending) return;
        var candidates = PdfPreviewCandidates(library, eligible).Select(item => item.ResourceId).ToHashSet(StringComparer.Ordinal);
        foreach (var document in eligible.Where(item => DocumentPdfExtraction.IsPdf(item.Path) && candidates.Contains(item.ResourceId)))
        {
            var saved = pending.Documents.SingleOrDefault(item => item.ResourceId == document.ResourceId);
            if (saved is null || saved.Sha256 != document.Sha256) continue;
            var savedStructured = DocumentPdfExtraction.IsStructuredExtractor(saved.PdfExtractor);
            if (savedStructured != structuredPdf) throw new LibraryPdfModeConflictException();
        }
    }

    private static string RefreshId(DocumentLibraryState library, List<LibraryDocument> eligible)
    {
        var maintenanceRevision = library.Maintenance!.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var publicationId = library.Published?.Manifest.Id ?? "";
        var encodedEligible = Wire.Encode(eligible);
        // Preserve the byte-for-byte legacy identity while the optional setting is absent.
        if (library.IngestionBudget is null)
            return Wire.Id("library-refresh/1", library.Id, maintenanceRevision, publicationId, encodedEligible);
        return Wire.Id("library-refresh/2", library.Id, maintenanceRevision,
            library.IngestionBudget.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            library.IngestionBudget.Profile.Id, publicationId, library.Pending?.Id ?? "", encodedEligible);
    }

    private List<LibraryDocument> ReadMaintenanceSource(DocumentLibraryState library, CancellationToken cancellation, IReadOnlySet<string>? only = null)
    {
        try { return ScanLibrary(library.Id, library.Root, cancellation, capacity: LibraryCapacity(library), preview: true, only: only); }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
    }

    public LibraryMaintenancePreview PreviewDocumentMaintenance(string id, string? authorizedRoot, LibraryMaintenanceChange change,
        CancellationToken cancellation = default)
    {
        var library = _store.Read(state => MaintenanceLibrary(state, id, authorizedRoot));
        return PrepareMaintenance(library, change, cancellation).Preview;
    }

    public LibraryMaintenanceView ApplyDocumentMaintenance(string id, string? authorizedRoot, LibraryMaintenanceChange change,
        string previewId, CancellationToken cancellation = default)
    {
        Wire.Require(LibraryDigest(previewId), "Genera una vista previa antes de aplicar.");
        using var synchronization = OpenLibraryLock("sync", create: true);
        using var access = OpenLibraryLock("access");
        return _store.Update(state =>
        {
            var library = MaintenanceLibrary(state, id, authorizedRoot);
            var replay = library.Maintenance?.History.SingleOrDefault(item => item.OperationId == change.OperationId);
            if (replay is not null)
            {
                Wire.Require(replay.PreviewId == previewId && replay.RequestSha256 == Wire.Hash(Wire.Encode(change)),
                    "La operación ya fue aplicada con otros datos.");
                return new LibraryMaintenanceView(id, true, library.Maintenance, LibraryStatus(library));
            }
            var plan = PrepareMaintenance(library, change, cancellation);
            Wire.Require(plan.Preview.Id == previewId, "La fuente o el acceso cambió. Revisa una nueva vista previa.");
            cancellation.ThrowIfCancellationRequested();
            var maintenance = plan.Maintenance;
            maintenance.History.Add(new(maintenance.Revision, change.OperationId, Wire.Hash(Wire.Encode(change)), previewId, Now,
                change.Action, maintenance.Title, maintenance.Active, plan.Preview.From, plan.Preview.Document));
            TrimMaintenanceHistory(library, maintenance.History);
            var updated = library with { Maintenance = maintenance };
            if (change.Action == LibraryMaintenanceAction.Add)
                updated = UpdateLibraryAccess(updated, plan.Preview.Document!.ResourceId, allowed: false);
            if (change.Action is LibraryMaintenanceAction.Add or LibraryMaintenanceAction.Move or LibraryMaintenanceAction.Retire
                or LibraryMaintenanceAction.Restore or LibraryMaintenanceAction.Disable or LibraryMaintenanceAction.Enable)
                updated = updated with { Pending = null, Blocked = null };
            (state.DocumentLibraries ??= new(StringComparer.Ordinal))[id] = updated;
            return new LibraryMaintenanceView(id, true, maintenance, LibraryStatus(updated));
        });
    }

    private DocumentLibraryState MaintenanceLibrary(WorkspaceState state, string id, string? authorizedRoot)
    {
        Wire.Require(ValidLibraryId(id), "Identificador de biblioteca inválido.");
        var library = state.DocumentLibraries?.GetValueOrDefault(id);
        var root = library?.Root ?? authorizedRoot;
        Wire.Require(root is not null && Path.IsPathFullyQualified(root) && !root.StartsWith(@"\\", StringComparison.Ordinal),
            "Configura una carpeta local autorizada al iniciar la aplicación.");
        root = Paths.Full(root);
        var volume = Path.GetPathRoot(root)!;
        Wire.Require(root != volume && new DriveInfo(volume).DriveType != DriveType.Network, "La fuente requiere una carpeta concreta de una unidad local.");
        Wire.Require(authorizedRoot is null || string.Equals(Paths.Full(authorizedRoot), root, StringComparison.OrdinalIgnoreCase),
            "La biblioteca está vinculada a otra carpeta.");
        Paths.Separate(root, _store.DirectoryPath);
        return library ?? new(id, root, null, null, [], null);
    }

    private (LibraryMaintenancePreview Preview, LibraryMaintenance Maintenance) PrepareMaintenance(DocumentLibraryState library,
        LibraryMaintenanceChange change, CancellationToken cancellation)
    {
        var existing = library.Maintenance;
        Wire.Require(change.OperationId != Guid.Empty && change.ExpectedRevision == (existing?.Revision ?? 0)
            && change.ExpectedRevision < MaintenanceRevisionLimit(library) && (existing is null) == (change.Action == LibraryMaintenanceAction.Register),
            "Cambió el mantenimiento o se agotó su historial. Recarga la fuente.");
        var title = existing?.Title ?? "";
        var active = existing?.Active ?? true;
        var documents = existing?.Documents is { } saved ? new(saved, StringComparer.Ordinal) : new Dictionary<string, MaintainedDocument>(StringComparer.Ordinal);
        var paths = existing?.KnownPaths is { } known ? new(known, StringComparer.Ordinal) : new Dictionary<string, string>(StringComparer.Ordinal);
        var document = change.ResourceId is null ? null : documents.GetValueOrDefault(change.ResourceId);
        var previousPath = document?.Path;
        LibraryDocument? observed = null;
        switch (change.Action)
        {
            case LibraryMaintenanceAction.Register:
                Wire.Require(library.Pending is null, "Termina la sincronización pendiente antes de activar el mantenimiento.");
                Paths.NoLinks(library.Root);
                Wire.Require(Directory.Exists(library.Root), "La carpeta documental no está disponible.");
                foreach (var item in library.Published?.Manifest.Documents ?? [])
                {
                    documents.Add(item.ResourceId, new(item.ResourceId, item.Path, item.Path, false, false, null));
                    paths.Add(item.Path, item.ResourceId);
                }
                goto case LibraryMaintenanceAction.Title;
            case LibraryMaintenanceAction.Title:
                Wire.Require(ValidText(change.Title, 120) && !string.IsNullOrWhiteSpace(change.Title), "Indica un nombre de fuente de hasta 120 caracteres.");
                title = change.Title;
                break;
            case LibraryMaintenanceAction.Disable:
            case LibraryMaintenanceAction.Enable:
                Wire.Require(active == (change.Action == LibraryMaintenanceAction.Disable), "La fuente ya tiene ese estado.");
                active = !active;
                if (active)
                {
                    Paths.NoLinks(library.Root);
                    Wire.Require(Directory.Exists(library.Root), "La carpeta documental no está disponible.");
                }
                break;
            case LibraryMaintenanceAction.Add:
            case LibraryMaintenanceAction.Move:
            case LibraryMaintenanceAction.Restore:
                Wire.Require(active, "Reactiva la fuente antes de incorporar archivos.");
                var path = change.Action == LibraryMaintenanceAction.Restore ? document?.Path : change.Path;
                Wire.Require(ValidDocumentPath(path), "Selecciona una ruta de documento dentro de la fuente.");
                var listed = ReadMaintenanceSource(library, cancellation);
                observed = listed.SingleOrDefault(item => item.Path == path);
                Wire.Require(observed is not null, "El archivo elegido no está disponible en la fuente.");
                var binding = paths.FirstOrDefault(item => string.Equals(item.Key, path, StringComparison.OrdinalIgnoreCase)).Value;
                if (change.Action == LibraryMaintenanceAction.Add)
                {
                    Wire.Require(binding is null && documents.Count < Math.Max(64, LibraryCapacity(library)), "La ruta ya pertenece a un documento histórico o se agotó el catálogo.");
                    ValidatePresentation(change.Presentation);
                    document = new(observed.ResourceId, path, path, false, false, change.Presentation);
                }
                else if (change.Action == LibraryMaintenanceAction.Move)
                {
                    Wire.Require(document is { Retired: false } && (binding is null || binding == document.ResourceId)
                        && document.Path != path && listed.All(item => item.Path != document.Path),
                        "El movimiento requiere un documento activo, la ruta anterior ausente y un destino disponible de esa identidad.");
                    document = document with { Path = path, Moved = true };
                }
                else
                {
                    Wire.Require(document is { Retired: true }, "Selecciona un documento retirado para reactivarlo.");
                    document = document with { Retired = false };
                }
                paths[path] = document.ResourceId;
                break;
            case LibraryMaintenanceAction.Retire:
                Wire.Require(document is { Retired: false }, "Selecciona un documento vigente para retirarlo.");
                document = document with { Retired = true };
                break;
            case LibraryMaintenanceAction.Edit:
                Wire.Require(document is not null && change.Presentation is not null, "Selecciona un documento y sus metadatos.");
                ValidatePresentation(change.Presentation);
                document = document with { Presentation = change.Presentation };
                break;
            default:
                throw new InvalidOperationException("Acción de mantenimiento no admitida.");
        }
        if (document is not null) documents[document.ResourceId] = document;
        var previewId = Wire.Id("library-maintenance-preview/1", library.Id, Wire.Encode(change),
            Wire.Encode(observed), library.Published?.Manifest.Id ?? "", library.Pending?.Id ?? "", Wire.Encode(library.Revoked));
        bool? denied = document is null ? null : change.Action == LibraryMaintenanceAction.Add || library.Revoked.Contains(document.ResourceId);
        var next = new LibraryMaintenance(change.ExpectedRevision + 1, title, active, documents, paths, existing?.History.ToList() ?? []);
        return (new(previewId, next.Revision, change.Action, previousPath, document, title, active, denied), next);
    }

    internal static bool ValidDocumentPath([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? path) => path is { Length: <= 240 } && Paths.SafeRelative(path)
        && !path.Any(ch => ch == ':' || char.IsControl(ch)) && path.Split('/').All(piece => piece == piece.Trim() && !piece.EndsWith('.'));

    private static bool ValidText(string? value, int max) => value is null || value.Length <= max && value.All(ch => !char.IsControl(ch));

    private static void ValidatePresentation(LibraryPresentation? value)
    {
        if (value is null) return;
        Wire.Require(ValidText(value.Title, 120) && ValidText(value.Summary, 500) && ValidText(value.Language, 35)
            && (value.Aliases is null || value.Aliases.Count <= 8 && value.Aliases.All(item => !string.IsNullOrWhiteSpace(item) && ValidText(item, 80)))
            && (value.Contributors is null || value.Contributors.Count <= 8 && value.Contributors.All(item => !string.IsNullOrWhiteSpace(item) && ValidText(item, 80))),
            "Los metadatos exceden los límites de presentación o contienen caracteres inválidos.");
    }
}
