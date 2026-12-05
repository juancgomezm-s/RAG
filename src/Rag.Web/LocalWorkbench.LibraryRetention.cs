namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    internal object LibraryCompactionPreview(string id, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.PreviewDocumentLibraryCompaction(id, ct); }
    internal object LibraryGenerationPlan(string id, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.PlanDocumentLibraryGeneration(id, ct); }
    internal object LibraryGenerationReview(string id, string? reviewId, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.ReviewDocumentLibraryGenerations(id, reviewId, ct); }
    internal object LibraryGenerationReferences(string id, string? reviewId, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.ReviewDocumentLibraryGenerationReferences(id, reviewId, ct); }
    internal object LibraryGenerationBatchPlan(string id, string? expectedId, CancellationToken ct)
    { RequireMigrationLibrary(id); var plan=_workspace.PlanDocumentLibraryRetirementBatch(id,ct);Rag.Core.Wire.Require(expectedId is null||plan.Id==expectedId,"Plan de lote obsoleto.");return plan; }
    internal object LibraryGenerationApply(string id, string plan, bool confirm, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.ApplyDocumentLibraryGeneration(id, plan, confirm, ct); }
    internal object LibraryGenerationRollback(string id, string operation, string plan, bool confirm, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.RollbackDocumentLibraryGeneration(id, operation, plan, confirm, ct); }
    internal object LibraryRetentionPreview(string id, int keep, CancellationToken cancellation)
    {
        RequireMigrationLibrary(id);
        return _workspace.PreviewDocumentLibraryRetention(id, keep, cancellation);
    }
    internal object LibraryRetentionPlan(string id, int keep, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.PlanDocumentLibraryRetention(id, keep, ct); }
    internal object LibraryRetentionApply(string id, string plan, int keep, bool confirm, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.ApplyDocumentLibraryRetention(id, plan, keep, confirm, ct); }
    internal object LibraryRetentionRollback(string id, string operation, string plan, bool confirm, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.RollbackDocumentLibraryRetention(id, operation, plan, confirm, ct); }
}
