namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    internal object LibraryCompactionPreview(string id, CancellationToken ct)
    { RequireMigrationLibrary(id); return _workspace.PreviewDocumentLibraryCompaction(id, ct); }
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
