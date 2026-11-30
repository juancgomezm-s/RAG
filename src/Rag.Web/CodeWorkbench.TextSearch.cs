using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object SearchText(string snapshotId, long generation, string query, string? pathFilter, bool caseSensitive,
        int? unitIndex, int? matchOffset, string? queryId, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        IncludesScope(snapshotId, generation, configuration);
        Wire.Require(unitIndex.HasValue == matchOffset.HasValue && unitIndex.HasValue == (queryId is not null), "Cursor incompleto.");
        var cursor = unitIndex.HasValue ? new CodeTextCursor(unitIndex.Value, matchOffset!.Value, queryId!) : null;
        return _workspace!.SearchCodeText(SourceId, snapshotId, generation, query, pathFilter, caseSensitive, cursor, cancellation);
    }
}
