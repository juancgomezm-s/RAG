using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    internal const int LibraryDefaultMaxSegmentsPerDocument = 32;
    internal const int LibraryMaximumMaxSegmentsPerDocument = 512;
    internal const int LibraryMaximumIngestionBudgetHistory = 128;
    internal const int LibraryMaxSegmentBytes = 2048;
    internal const long LibraryMaxTotalDerivedBytes = 1048576;
    private const string LibraryIngestionBudgetVersion = "document-library-ingestion-budget/1";

    public LibraryIngestionBudgetView DocumentLibraryIngestionBudget(string libraryId)
    {
        var reader = Workspace.OpenReadOnly(_store.DirectoryPath);
        return reader._store.Read(state => IngestionBudgetView(RequireLibrary(state, libraryId)));
    }

    public LibraryIngestionBudgetPreview PreviewDocumentLibraryIngestionBudget(string libraryId,
        LibraryIngestionBudgetChange change)
    {
        ValidateIngestionBudgetChange(change);
        var reader = Workspace.OpenReadOnly(_store.DirectoryPath);
        var library = reader._store.Read(state => RequireLibrary(state, libraryId));
        var current = IngestionBudgetView(library);
        if (change.ExpectedRevision != current.Revision)
            throw BudgetError("budget_stale", "La configuración cambió. Actualiza la vista antes de continuar.");
        if (library.IngestionBudget?.History.Any(item => item.OperationId == change.OperationId) == true)
            throw BudgetError("budget_stale", "Esta operación ya fue aplicada. Actualiza la configuración vigente.");
        return IngestionBudgetPreviewFor(library, change, current);
    }

    public LibraryIngestionBudgetApplyResult ApplyDocumentLibraryIngestionBudget(string libraryId,
        LibraryIngestionBudgetChange change, string previewId)
    {
        ValidateIngestionBudgetChange(change);
        if (!LibraryDigest(previewId))
            throw BudgetError("budget_invalid", "La vista previa de configuración no es válida.");
        if (_store.IsReadOnly)
            throw BudgetError("budget_readonly", "El almacenamiento está montado en solo lectura.");

        // Reject unknown library IDs before the writer lock can create any lock artifact.
        var reader = Workspace.OpenReadOnly(_store.DirectoryPath);
        _ = reader._store.Read(state => RequireLibrary(state, libraryId));

        using var synchronization = OpenLibraryLock("sync", create: true);
        var current = _store.Read(state => RequireLibrary(state, libraryId));
        var requestSha256 = Wire.Hash(Wire.Encode(change));
        var prior = current.IngestionBudget?.History.SingleOrDefault(item => item.OperationId == change.OperationId);
        if (prior is not null)
        {
            if (prior.RequestSha256 != requestSha256 || prior.PreviewId != previewId)
                throw BudgetError("budget_operation_conflict", "El identificador de operación ya se usó con otros valores.");
            return new(prior, true, IngestionBudgetView(current));
        }

        var currentView = IngestionBudgetView(current);
        if (change.ExpectedRevision != currentView.Revision
            || previewId != IngestionBudgetPreviewFor(current, change, currentView).Id)
            throw BudgetError("budget_stale", "La vista previa de configuración quedó obsoleta. Revísala de nuevo.");
        if (currentView.Revision >= LibraryMaximumIngestionBudgetHistory)
            throw BudgetError("budget_history_full", "El historial de configuración llegó a su límite; no se aplicó el cambio.");

        var expectedPublicationId = current.Published?.Manifest.Id;
        var expectedPendingId = current.Pending?.Id;
        LibraryIngestionBudgetApplyResult? result = null;
        _store.Update(state =>
        {
            var latest = state.DocumentLibraries?.GetValueOrDefault(libraryId);
            if (latest is null || IngestionBudgetRevision(latest) != currentView.Revision
                || latest.Published?.Manifest.Id != expectedPublicationId
                || latest.Pending?.Id != expectedPendingId)
                throw BudgetError("budget_stale", "La biblioteca cambió durante la confirmación. No se aplicó el cambio.");
            var latestView = IngestionBudgetView(latest);
            if (change.ExpectedRevision != latestView.Revision
                || previewId != IngestionBudgetPreviewFor(latest, change, latestView).Id)
                throw BudgetError("budget_stale", "La vista previa de configuración quedó obsoleta. No se aplicó el cambio.");

            var nextRevision = checked(latestView.Revision + 1);
            var proposed = IngestionBudgetProfileFor(change.MaxSegmentsPerDocument);
            var applied = new LibraryIngestionBudgetEvent(nextRevision, change.OperationId,
                Wire.Hash(Wire.Encode(change)), previewId, Now, proposed);
            var oldHistory = latest.IngestionBudget?.History ?? [];
            var configuration = new LibraryIngestionBudgetConfiguration(nextRevision, proposed,
                [.. oldHistory, applied]);
            var updated = latest with { IngestionBudget = configuration };
            state.DocumentLibraries![libraryId] = updated;
            result = new(applied, false, IngestionBudgetView(updated));
            return true;
        });
        return result ?? throw new InvalidOperationException("No se pudo confirmar la configuración.");
    }

    internal static LibraryIngestionBudgetProfile EffectiveIngestionBudget(LibraryIngestionBudgetProfile? profile) =>
        profile ?? IngestionBudgetProfileFor(LibraryDefaultMaxSegmentsPerDocument);

    internal static LibraryIngestionBudgetProfile IngestionBudgetFor(DocumentLibraryState library) =>
        EffectiveIngestionBudget(library.IngestionBudget?.Profile);

    internal static LibraryIngestionBudgetProfile? StoredContentIngestionBudget(LibraryIngestionBudgetProfile profile) =>
        profile.MaxSegmentsPerDocument == LibraryDefaultMaxSegmentsPerDocument ? null : profile;

    internal static int MaxSegmentsFor(LibraryDocument document) =>
        EffectiveIngestionBudget(document.IngestionBudget).MaxSegmentsPerDocument;

    internal static LibraryIngestionBudgetProfile IngestionBudgetProfileFor(int maxSegmentsPerDocument)
    {
        var value = maxSegmentsPerDocument.ToString(CultureInfo.InvariantCulture);
        return new(Wire.Id(LibraryIngestionBudgetVersion, value), LibraryIngestionBudgetVersion, maxSegmentsPerDocument);
    }

    internal static bool ValidIngestionBudgetProfile(LibraryIngestionBudgetProfile? profile)
    {
        if (profile is null || profile.Version != LibraryIngestionBudgetVersion
            || profile.MaxSegmentsPerDocument is < 1 or > LibraryMaximumMaxSegmentsPerDocument) return false;
        return profile == IngestionBudgetProfileFor(profile.MaxSegmentsPerDocument);
    }

    internal static void ValidateIngestionBudgetConfiguration(LibraryIngestionBudgetConfiguration? configuration)
    {
        if (configuration is null) return;
        Wire.Require(configuration.Revision is >= 1 and <= LibraryMaximumIngestionBudgetHistory
            && configuration.History is { Count: > 0 and <= LibraryMaximumIngestionBudgetHistory }
            && configuration.History.Count == configuration.Revision
            && ValidIngestionBudgetProfile(configuration.Profile)
            && configuration.History[^1] is { } last && last.Profile == configuration.Profile
            && configuration.History.Select(item => item?.OperationId).Distinct().Count() == configuration.History.Count
            && configuration.History.Select((item, index) => item is not null
                && item.Revision == index + 1 && item.OperationId != Guid.Empty
                && LibraryDigest(item.RequestSha256) && LibraryDigest(item.PreviewId)
                && ValidIngestionBudgetProfile(item.Profile)
                && item.RequestSha256 == Wire.Hash(Wire.Encode(new LibraryIngestionBudgetChange(
                    item.Revision - 1, item.OperationId, item.Profile.MaxSegmentsPerDocument)))).All(valid => valid),
            "Configuración o historial de presupuesto de ingesta inválido.");
    }

    internal static void ValidateLibraryIndexBudget(IEnumerable<LibraryCheckpoint> completed, DocumentVectorSpace space)
    {
        var segments = completed.Sum(item => (long)item.SegmentIds.Count);
        if (space.Dimensions <= 0 || segments > HybridMaxSegments || segments > HybridMaxComponents / (long)space.Dimensions)
            throw BudgetError("budget_global_limit", "La suma de fragmentos o componentes supera el límite global del índice; se conserva la publicación anterior.");
    }

    private static void ValidateIngestionBudgetChange(LibraryIngestionBudgetChange? change)
    {
        if (change is null || change.ExpectedRevision is < 0 or > LibraryMaximumIngestionBudgetHistory
            || change.OperationId == Guid.Empty
            || change.MaxSegmentsPerDocument is < 1 or > LibraryMaximumMaxSegmentsPerDocument)
            throw BudgetError("budget_invalid", "La configuración debe contener una operación y un límite entre 1 y 512.");
    }

    private static LibraryIngestionBudgetView IngestionBudgetView(DocumentLibraryState library)
    {
        var revision = IngestionBudgetRevision(library);
        var configured = IngestionBudgetFor(library);
        var published = library.Published is null ? null : EffectiveIngestionBudget(library.Published.Manifest.IngestionBudget);
        var pending = library.Pending is null ? null : EffectiveIngestionBudget(library.Pending.IngestionBudget);
        var dimensions = library.Published?.Manifest.Space.Dimensions;
        int? maxSegments = dimensions is > 0 ? Math.Min(HybridMaxSegments, HybridMaxComponents / dimensions.Value) : null;
        var requiresReingestion = library.Published is not null && published!.Id != configured.Id
            || library.Pending is not null && pending!.Id != configured.Id;
        return new(library.Id, revision, configured, published, pending, requiresReingestion,
            LibraryCapacity(library), LibraryMaximumBytes, LibraryMaxSegmentBytes, LibraryMaxTotalDerivedBytes,
            HybridMaxSegments, HybridMaxComponents, dimensions, maxSegments);
    }

    private static int IngestionBudgetRevision(DocumentLibraryState library) => library.IngestionBudget?.Revision ?? 0;

    private static LibraryIngestionBudgetPreview IngestionBudgetPreviewFor(DocumentLibraryState library,
        LibraryIngestionBudgetChange change, LibraryIngestionBudgetView current)
    {
        var proposed = IngestionBudgetProfileFor(change.MaxSegmentsPerDocument);
        var publicationId = library.Published?.Manifest.Id;
        var pendingId = library.Pending?.Id;
        var requestSha = Wire.Hash(Wire.Encode(change));
        var id = Wire.Id("library-ingestion-budget-preview/1", library.Id,
            change.ExpectedRevision.ToString(CultureInfo.InvariantCulture), requestSha,
            current.Configured.Id, proposed.Id, publicationId ?? "", pendingId ?? "");
        var published = library.Published is null ? null : EffectiveIngestionBudget(library.Published.Manifest.IngestionBudget);
        var pending = library.Pending is null ? null : EffectiveIngestionBudget(library.Pending.IngestionBudget);
        var requires = library.Published is not null && published!.Id != proposed.Id
            || library.Pending is not null && pending!.Id != proposed.Id;
        var warnings = new List<string>();
        if (current.Configured.Id != proposed.Id)
            warnings.Add("Guardar cambia solo futuras ingestas; no modifica ni publica documentos y requiere una sincronización explícita.");
        if (proposed.MaxSegmentsPerDocument > LibraryDefaultMaxSegmentsPerDocument)
            warnings.Add("El aumento por documento no amplía los límites globales de segmentos y componentes del índice.");
        if (requires)
            warnings.Add("La publicación y los checkpoints actuales se conservan; un nuevo presupuesto no reutiliza extracciones incompatibles.");
        return new(id, current.Revision, publicationId, pendingId, current.Configured, proposed, requires, warnings);
    }

    private static LibraryIngestionBudgetException BudgetError(string code, string message) => new(code, message);
}
