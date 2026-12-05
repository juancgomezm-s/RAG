namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    internal object LibraryRetentionPreview(string id, int keep, CancellationToken cancellation)
    {
        RequireMigrationLibrary(id);
        return _workspace.PreviewDocumentLibraryRetention(id, keep, cancellation);
    }
}
