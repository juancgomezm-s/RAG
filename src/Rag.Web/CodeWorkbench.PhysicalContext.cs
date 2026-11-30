using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object PhysicalContext(string snapshotId, long generation, string unitPath, long byteOffset, int byteLength,
        string rangeSha256, int beforeLines, int afterLines, int maxChars, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        IncludesScope(snapshotId, generation, configuration);
        return _workspace!.ReadCodeContext(SourceId, snapshotId, generation, unitPath, byteOffset, byteLength,
            rangeSha256, beforeLines, afterLines, maxChars, cancellation);
    }
}
