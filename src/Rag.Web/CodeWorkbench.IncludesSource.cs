using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object IncludesSourceUses(string snapshotId, long generation, string mapId, string unitPath, long offset, CodeSourceRevision? configuration)
    {
        IncludesScope(snapshotId, generation, configuration); IncludesMap(snapshotId, generation, mapId);
        Wire.Require(unitPath.Length <= 1024 && offset >= 0, "Consulta inversa de includes inválida.");
        return _workspace!.IncludeProfileSource(mapId, unitPath, offset, maxResults: 200);
    }
}
