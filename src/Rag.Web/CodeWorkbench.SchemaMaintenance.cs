using Rag.Core;
namespace Rag.Web;
internal sealed record CodeSchemaBuild(long ExpectedGeneration,List<string> Paths,int MaxTasks=50);
internal sealed partial class CodeWorkbench
{
    private List<AblResultView<AblSchemaMap>> SchemaHistory()
    {
        var tasks=_workspace!.Tasks().Where(t=>t.Task.SourceId==SourceId).Select(t=>t.Task.Id).ToHashSet(StringComparer.Ordinal);
        return _workspace.SchemaMaps(all:true).Where(v=>tasks.Contains(v.Result.TaskId)).OrderByDescending(v=>v.Result.Generation).ThenBy(v=>v.Result.Id).ToList();
    }
    public object SchemaCatalog(string snapshotId,long generation,int offset,int historyOffset,CodeSourceRevision? configuration)
    {
        var selected=LineageScope(snapshotId,generation,configuration);
        Wire.Require(offset is >=0 and <=100000 && historyOffset is >=0 and <=100000,"Pagina de esquemas fuera de rango.");
        var paths=selected.Snapshot.Entries.Where(e=>e.State==EntryState.Incluida&&!e.IsDirectory&&Path.GetExtension(e.Path).Equals(".df",StringComparison.OrdinalIgnoreCase)).Select(e=>e.Path).Order(StringComparer.Ordinal).ToList();
        var maps=SchemaHistory();
        return new {snapshotId,generation,readOnly=_readOnlyAnalysis||selected.Snapshot.IsPartial,offset,historyOffset,
            paths=paths.Skip(offset).Take(100),pathCount=paths.Count,hasMorePaths=offset+100<paths.Count,
            maps=maps.Skip(historyOffset).Take(50).Select(v=>new {v.Result.Id,v.Result.SnapshotId,v.Result.Generation,v.Result.ProfileId,v.Result.SchemaUnitPaths,
                canBeAfter=v.Current&&v.Result.SnapshotId==snapshotId&&v.Result.Generation==generation,objects=v.Result.Objects.Count}),
            mapCount=maps.Count,hasMoreMaps=historyOffset+50<maps.Count};
    }
    public object BuildSchema(string snapshotId,CodeSchemaBuild input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
        Wire.Require(input.Paths is {Count:>=1 and <=32} && input.MaxTasks is >=1 and <=200,"Seleccione 1-32 esquemas y 1-200 tareas.");
        var run=_workspace!.RunSchema(SourceId,input.Paths,input.MaxTasks,owner:"schema-web",cancellation:cancellation,
            expectedSnapshotId:snapshotId,expectedGeneration:input.ExpectedGeneration);
        LineageScope(snapshotId,input.ExpectedGeneration,configuration,true);
        var map=_workspace.SchemaMaps().SingleOrDefault(v=>v.Result.TaskId==run.Plan.MapTaskId)?.Result;
        return new {snapshotId,generation=input.ExpectedGeneration,run.Processed,run.RemainingSchemaUnits,run.MapState,run.Cancelled,run.BudgetExhausted,mapId=map?.Id,run.ScopeStatement};
    }
    public object CompareSchemas(string snapshotId,long generation,string beforeId,string afterId,string? kind,int offset,bool allowProfileChange,bool allowSelectionChange,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        LineageScope(snapshotId,generation,configuration);var maps=SchemaHistory();
        var before=maps.SingleOrDefault(v=>v.Result.Id==beforeId);var after=maps.SingleOrDefault(v=>v.Result.Id==afterId&&v.Current&&v.Result.SnapshotId==snapshotId&&v.Result.Generation==generation);
        Wire.Require(before is not null&&after is not null,"Seleccione mapas propios, con extremo posterior vigente.");
        var report=_workspace!.CompareSchemaRevisions(beforeId,afterId,new(kind,offset,50,20,allowProfileChange,allowSelectionChange),cancellation);
        LineageScope(snapshotId,generation,configuration);
        return new {snapshotId,generation,report};
    }
}
