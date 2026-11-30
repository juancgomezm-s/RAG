using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object ReverseImpactCatalog(string snapshotId, long generation, string schemaMapId, CodeSourceRevision? configuration)
    {
        var selected = LineageScope(snapshotId, generation, configuration);
        CurrentUsageSchema(snapshotId, generation, schemaMapId);
        var maps = _workspace!.DataMaps().Where(v => v.Result.SnapshotId == snapshotId && v.Result.Generation == generation
            && v.Result.SchemaMapId == schemaMapId).Select(v => v.Result).ToList();
        var graphs = _workspace.AblGraphs().ToDictionary(v => v.Result.Id, v => v.Result);
        var controls = _workspace.ControlMaps().ToDictionary(v => v.Result.Id, v => v.Result);
        return new { snapshotId, generation, schemaMapId, profileId = selected.Snapshot.Profile.Fingerprint,
            maps = maps.Select(m => new { m.Id, graphId = controls[m.ControlMapId].LexicalMapId,
                entries = graphs[controls[m.ControlMapId].LexicalMapId].Nodes.Order(StringComparer.Ordinal).Take(1000),
                entryTotal = graphs[controls[m.ControlMapId].LexicalMapId].Nodes.Count }),
            scopeStatement = "Seleccione entradas explícitas. Catálogo limitado a 1000 unidades por mapa; sin inferir operaciones ejecutadas." };
    }
    public ReverseDataImpactReport ReverseImpact(string snapshotId, long generation, string schemaMapId, string dataMapId,
        string profileId, string targetId, string entries, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var selected = LineageScope(snapshotId, generation, configuration);
        Wire.Require(profileId == selected.Snapshot.Profile.Fingerprint, "Perfil del recorrido cambiado.");
        var map = _workspace!.DataMaps().SingleOrDefault(v => v.Result.Id == dataMapId && v.Result.SnapshotId == snapshotId
            && v.Result.Generation == generation && v.Result.SchemaMapId == schemaMapId);
        Wire.Require(map is not null && entries.Length <= 16000, "Mapa de datos ajeno u obsoleto o entradas fuera de límite.");
        var result = _workspace.ReverseDataImpact(dataMapId, targetId, entries.Split('\n', StringSplitOptions.RemoveEmptyEntries),
            maxDepth: 20, maxVisits: 10000, maxPaths: 100, cancellation: cancellation);
        LineageScope(snapshotId, generation, configuration);
        return result;
    }
}
