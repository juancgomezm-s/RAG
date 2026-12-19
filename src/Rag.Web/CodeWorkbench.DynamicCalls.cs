using Rag.Core;
namespace Rag.Web;
internal sealed record CodeDynamicBuild(long ExpectedGeneration, int MaxTasks = 50);
internal sealed partial class CodeWorkbench
{
    private AblDynamicMap DynamicMap(string snapshotId, long generation, string mapId)
    {
        var map = _workspace!.DynamicMaps().SingleOrDefault(v => v.Result.Id == mapId && v.Result.SnapshotId == snapshotId && v.Result.Generation == generation);
        Wire.Require(map is not null,"Mapa dinamico ajeno u obsoleto."); return map.Result;
    }
    public object DynamicCatalog(string snapshotId, long generation, CodeSourceRevision? configuration)
    {
        var selected = LineageScope(snapshotId,generation,configuration);
        var maps = _workspace!.DynamicMaps().Where(v => v.Result.SnapshotId==snapshotId && v.Result.Generation==generation).Select(v=>v.Result).ToList();
        return new {snapshotId,generation,profileId=selected.Snapshot.Profile.Fingerprint,readOnly=_readOnlyAnalysis||selected.Snapshot.IsPartial,total=maps.Count,
            maps=maps.TakeLast(100).Select(m=>new {m.Id,m.ModuleMapId,m.AdapterVersion,m.Graph.Complete,calls=m.Graph.Resolutions.Count}),
            includeMaps=_workspace.ProfileIncludeMaps().Where(m=>m.Result.SnapshotId==snapshotId&&m.Result.Generation==generation)
                .TakeLast(20).Select(m=>new{m.Result.Id,roots=m.Result.Projection.Roots.Take(32).Select(r=>r.UnitPath),totalRoots=m.Result.Projection.Roots.Count}),
            scopeStatement="Destinos candidatos por nombres y dependencias textuales. No se evalua ni ejecuta la llamada."};
    }
    public object IncludedDynamicNames(string snapshotId,long generation,string includeMapId,string rootPath,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        IncludesScope(snapshotId,generation,configuration);IncludesMap(snapshotId,generation,includeMapId);
        Wire.Require(rootPath.Length<=512&&Paths.SafeRelative(rootPath),"Raíz de includes no válida.");
        return _workspace!.ReadIncludedRunCandidates(includeMapId,rootPath,cancellation);
    }
    public object PersistentDynamicOrigins(string snapshotId,long generation,string includeMapId,string rootPath,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        IncludesScope(snapshotId,generation,configuration);IncludesMap(snapshotId,generation,includeMapId);
        Wire.Require(rootPath.Length<=512&&Paths.SafeRelative(rootPath),"Raiz de includes no valida.");
        var result=_workspace!.ReadPersistentRunCandidates(includeMapId,rootPath,cancellation);
        IncludesScope(snapshotId,generation,configuration);IncludesMap(snapshotId,generation,includeMapId);
        return result;
    }
    public object BuildDynamic(string snapshotId, CodeDynamicBuild input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
        Wire.Require(input.MaxTasks is >=1 and <=200,"Presupuesto de 1-200 tareas requerido.");
        var run=_workspace!.RunDynamic(SourceId,input.MaxTasks,owner:"dynamic-web",cancellation:cancellation,
            expectedSnapshotId:snapshotId,expectedGeneration:input.ExpectedGeneration);
        LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
        var map=_workspace.DynamicMaps().SingleOrDefault(v=>v.Result.TaskId==run.Plan.MapTaskId)?.Result;
        return new {snapshotId,generation=input.ExpectedGeneration,run.Processed,run.RemainingUnits,run.MapState,run.Cancelled,run.BudgetExhausted,mapId=map?.Id,run.ScopeStatement};
    }
    public object DynamicCallsPage(string snapshotId,long generation,string mapId,string? q,int offset,int take,CodeSourceRevision? configuration)
    {
        LineageScope(snapshotId,generation,configuration);var map=DynamicMap(snapshotId,generation,mapId);
        Wire.Require(offset is >=0 and <=100000 && take is >=1 and <=100 && (q?.Length??0)<=120,"Filtro o pagina fuera de rango.");
        var units=_workspace!.DynamicUnits().Where(v=>map.UnitResultIds.Contains(v.Result.Id)).ToDictionary(v=>v.Result.Id,v=>v.Result.UnitPath);
        var calls=map.Graph.Resolutions.Where(r=>string.IsNullOrEmpty(q)||r.State.Contains(q,StringComparison.OrdinalIgnoreCase)
            || units[r.UnitResultId].Contains(q,StringComparison.OrdinalIgnoreCase)
            ||r.Candidates.Any(c=>c.ReferenceName.Contains(q,StringComparison.OrdinalIgnoreCase))).ToList();
        return new {snapshotId,generation,mapId,total=calls.Count,globalTotal=map.Graph.Resolutions.Count,offset,take,hasMore=offset+take<calls.Count,map.Graph.Complete,
            items=calls.Skip(offset).Take(take).Select(r=>new {r.Id,unitPath=units[r.UnitResultId],r.Kind,r.State,r.Truncated,r.UnresolvedReasons,
                r.CallEvidenceId,r.EvidenceId,hasReceiver=r.ReceiverNodeId is not null,candidates=r.Candidates.Take(50),candidateCount=r.Candidates.Count,
                targetOrigins=r.TargetOrigins.Take(50),targetOriginCount=r.TargetOrigins.Count,receiverOrigins=r.ReceiverOrigins.Take(50),receiverOriginCount=r.ReceiverOrigins.Count})};
    }
    public object DynamicTrace(string snapshotId,long generation,string mapId,string callId,string role,int maxDepth,CodeSourceRevision? configuration)
    {
        LineageScope(snapshotId,generation,configuration);DynamicMap(snapshotId,generation,mapId);
        Wire.Require(maxDepth is >=0 and <=64,"Profundidad Web de 0-64 requerida.");
        var trace=_workspace!.TraceDynamic(mapId,callId,role,maxDepth,200);
        return new {snapshotId,generation,mapId,callId,trace};
    }
}
