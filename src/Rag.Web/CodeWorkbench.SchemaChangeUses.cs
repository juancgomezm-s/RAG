using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object SchemaChangeUses(string snapshotId,long generation,string beforeId,string afterId,string side,string objectId,
        bool includeFields,int offset,bool allowProfileChange,bool allowSelectionChange,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        LineageScope(snapshotId,generation,configuration);
        Wire.Require(side is "before" or "after" && offset is >=0 and <=100000,"Extremo o página inválidos.");
        var maps=SchemaHistory();var before=maps.SingleOrDefault(v=>v.Result.Id==beforeId);
        var after=maps.SingleOrDefault(v=>v.Result.Id==afterId&&v.Current&&v.Result.SnapshotId==snapshotId&&v.Result.Generation==generation);
        Wire.Require(before is not null&&after is not null,"Seleccione historia propia y extremo posterior vigente.");
        // Apply the same provenance/profile/selection gates as the comparison itself.
        _workspace!.CompareSchemaRevisions(beforeId,afterId,new(MaxItems:1,AllowProfileChange:allowProfileChange,AllowSelectionChange:allowSelectionChange),cancellation);
        var map=side=="before"?before.Result:after.Result;
        var selected=map.Objects.SingleOrDefault(o=>o.Id==objectId);Wire.Require(selected is not null,"Objeto ajeno al extremo seleccionado.");
        var ids=new HashSet<string>(StringComparer.Ordinal){objectId};
        if(includeFields&&selected.Definition.Kind=="Table")foreach(var field in map.Objects.Where(o=>o.UnitResultId==selected.UnitResultId&&o.Definition.ParentId==selected.LocalId&&o.Definition.Kind=="Field"))ids.Add(field.Id);
        var units=_workspace.StructureUnits(all:true).ToDictionary(v=>v.Result.Id,v=>v.Result.UnitPath);
        var rows=map.Bindings.Where(b=>b.CandidateIds.Any(ids.Contains)).OrderBy(b=>units[b.StructureResultId],StringComparer.Ordinal).ThenBy(b=>b.Id,StringComparer.Ordinal).ToList();
        cancellation.ThrowIfCancellationRequested();LineageScope(snapshotId,generation,configuration);
        return new{snapshotId,generation,beforeId,afterId,side,objectId,mapId=map.Id,evidenceSnapshotId=map.SnapshotId,evidenceGeneration=map.Generation,
            includeFields,coveredObjects=ids.Count,total=rows.Count,offset,take=25,hasMore=offset+25<rows.Count,
            statuses=rows.GroupBy(b=>b.Status).ToDictionary(g=>g.Key,g=>g.Count()),
            items=rows.Skip(offset).Take(25).Select(b=>new{b.Id,b.Operation,b.TargetName,b.Status,b.Reason,b.SourceEvidenceId,unitPath=units[b.StructureResultId],candidateCount=b.CandidateIds.Count,
                selectedCandidateIds=b.CandidateIds.Where(ids.Contains)}),
            scopeStatement="Usos nominales candidatos del extremo elegido, conservando su revisión. Sirven para orientar revisión de un cambio, no prueban impacto ejecutado, equivalencia entre usos ni ausencia de dependencias. Las citas históricas pueden no estar disponibles si cambió el original."};
    }
}
