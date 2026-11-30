using Rag.Core;
namespace Rag.Web;
internal sealed record CodeErrorFlowBuild(long ExpectedGeneration,int MaxTasks=50);
internal sealed partial class CodeWorkbench
{
    private AblControlMap ErrorFlowMap(string snapshotId,long generation,string mapId)
    {
        var map=_workspace!.ControlMaps().SingleOrDefault(v=>v.Result.Id==mapId&&v.Result.SnapshotId==snapshotId&&v.Result.Generation==generation)?.Result;
        Wire.Require(map is not null,"Mapa de control ajeno u obsoleto.");return map;
    }
    public object ErrorFlowCatalog(string snapshotId,long generation,CodeSourceRevision? configuration)
    {
        var scope=IncludesScope(snapshotId,generation,configuration);var maps=_workspace!.ControlMaps().Where(v=>v.Result.SnapshotId==snapshotId&&v.Result.Generation==generation).Select(v=>v.Result).ToList();
        return new{snapshotId,generation,readOnly=_readOnlyAnalysis||scope.Snapshot.IsPartial,total=maps.Count,maps=maps.TakeLast(100).Select(m=>new{m.Id,units=m.UnitResultIds.Count}),
            scopeStatement="Transferencias y manejadores declarados, no captura efectiva ni rollback observado."};
    }
    public object BuildErrorFlow(string snapshotId,CodeErrorFlowBuild input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        IncludesScope(snapshotId,input.ExpectedGeneration,configuration,true);Wire.Require(input.MaxTasks is >=1 and <=200,"Presupuesto de 1-200 tareas requerido.");
        var run=_workspace!.RunControl(SourceId,input.MaxTasks,owner:"error-flow-web",cancellation:cancellation,expectedSnapshotId:snapshotId,expectedGeneration:input.ExpectedGeneration);
        IncludesScope(snapshotId,input.ExpectedGeneration,configuration,true);var map=_workspace.ControlMaps().FirstOrDefault(v=>v.Result.TaskId==run.Plan.MapTaskId)?.Result;
        return new{snapshotId,generation=input.ExpectedGeneration,run.Processed,run.RemainingUnits,run.MapState,run.Cancelled,run.BudgetExhausted,mapId=map?.Id,run.ScopeStatement};
    }
    public object ErrorFlowUnits(string snapshotId,long generation,string mapId,int offset,string? q,CodeSourceRevision? configuration)
    {
        IncludesScope(snapshotId,generation,configuration);var map=ErrorFlowMap(snapshotId,generation,mapId);
        Wire.Require(offset is >=0 and <=100000&&(q?.Length??0)<=160,"Filtro/página inválidos.");
        var all=_workspace!.ControlUnits().Where(v=>map.UnitResultIds.Contains(v.Result.Id)).Select(v=>v.Result).ToList();
        var units=all.Where(u=>string.IsNullOrEmpty(q)||u.UnitPath.Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
        return new{snapshotId,generation,mapId,offset,total=units.Count,globalTotal=all.Count,hasMore=offset+50<units.Count,
            units=units.Skip(offset).Take(50).Select(u=>new{u.UnitPath,u.Analysis.Complete,u.Analysis.ContextUnknown})};
    }
    public object ErrorFlowPage(string snapshotId,long generation,string mapId,string unitPath,int offset,int take,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        IncludesScope(snapshotId,generation,configuration);ErrorFlowMap(snapshotId,generation,mapId);
        var result=_workspace!.ControlErrorFlow(mapId,unitPath,offset,take,cancellation);IncludesScope(snapshotId,generation,configuration);return result;
    }
}
