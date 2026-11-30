using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object SchemaUsageObjects(string snapshotId,long generation,string mapId,string? q,string? kind,int offset,CodeSourceRevision? configuration)
    {
        LineageScope(snapshotId,generation,configuration);
        var map=CurrentUsageSchema(snapshotId,generation,mapId);
        Wire.Require(offset is >=0 and <=100000&&(q?.Length??0)<=120&&kind is null or "Database" or "Table" or "Field" or "Index","Filtro de objetos fuera de rango.");
        var units=_workspace!.SchemaUnits().Where(v=>map.SchemaResultIds.Contains(v.Result.Id)).ToDictionary(v=>v.Result.Id,v=>v.Result.UnitPath);
        var rows=map.Objects.Where(o=>(kind is null||o.Definition.Kind==kind)&&(string.IsNullOrEmpty(q)||o.Definition.Name.Contains(q,StringComparison.OrdinalIgnoreCase)
            ||(o.Definition.Database?.Contains(q,StringComparison.OrdinalIgnoreCase)??false))).OrderBy(o=>o.Definition.Kind,StringComparer.Ordinal).ThenBy(o=>o.Definition.Name,StringComparer.Ordinal).ThenBy(o=>o.Id,StringComparer.Ordinal).ToList();
        return new {snapshotId,generation,mapId,total=rows.Count,globalTotal=map.Objects.Count,offset,take=50,hasMore=offset+50<rows.Count,
            bindingCount=map.Bindings.Count,unmatchedBindings=map.Bindings.Count(b=>b.CandidateIds.Count==0),
            items=rows.Skip(offset).Take(50).Select(o=>new {o.Id,o.Definition.Kind,o.Definition.Name,o.Definition.Database,o.Definition.TypeName,o.EvidenceId,unitPath=units[o.UnitResultId],
                parentName=o.Definition.ParentId is null?null:map.Objects.Single(p=>p.UnitResultId==o.UnitResultId&&p.LocalId==o.Definition.ParentId).Definition.Name,
                directUses=map.Bindings.Count(b=>b.CandidateIds.Contains(o.Id))})};
    }
    private AblSchemaMap CurrentUsageSchema(string snapshotId,long generation,string mapId)
    {
        var map=_workspace!.SchemaMaps().SingleOrDefault(v=>v.Result.Id==mapId&&v.Result.SnapshotId==snapshotId&&v.Result.Generation==generation);
        Wire.Require(map is not null,"Mapa de esquema ajeno u obsoleto.");return map.Result;
    }
    public object SchemaUsageReferences(string snapshotId,long generation,string mapId,string? objectId,bool includeFields,bool unmatchedOnly,int offset,CodeSourceRevision? configuration)
    {
        LineageScope(snapshotId,generation,configuration);var map=CurrentUsageSchema(snapshotId,generation,mapId);
        Wire.Require(offset is >=0 and <=100000 && (unmatchedOnly?objectId is null:objectId is not null),"Seleccione objeto o cola sin candidato, no ambos.");
        var selected=objectId is null?null:map.Objects.SingleOrDefault(o=>o.Id==objectId);
        Wire.Require(unmatchedOnly||selected is not null,"Objeto ajeno al mapa seleccionado.");
        var ids=new HashSet<string>(StringComparer.Ordinal);if(selected is not null)ids.Add(selected.Id);
        if(includeFields&&selected?.Definition.Kind=="Table")foreach(var field in map.Objects.Where(o=>o.UnitResultId==selected.UnitResultId&&o.Definition.ParentId==selected.LocalId&&o.Definition.Kind=="Field"))ids.Add(field.Id);
        var rows=map.Bindings.Where(b=>unmatchedOnly?b.CandidateIds.Count==0:b.CandidateIds.Any(ids.Contains)).OrderBy(b=>b.StructureResultId,StringComparer.Ordinal).ThenBy(b=>b.Id,StringComparer.Ordinal).ToList();
        var units=_workspace!.StructureUnits().ToDictionary(v=>v.Result.Id,v=>v.Result.UnitPath);
        var objects=map.Objects.ToDictionary(o=>o.Id,StringComparer.Ordinal);
        return new {snapshotId,generation,mapId,objectId,includeFields,unmatchedOnly,coveredObjects=ids.Count,total=rows.Count,globalTotal=map.Bindings.Count,offset,take=25,hasMore=offset+25<rows.Count,
            statuses=rows.GroupBy(b=>b.Status).ToDictionary(g=>g.Key,g=>g.Count()),
            items=rows.Skip(offset).Take(25).Select(b=>new {b.Id,b.Operation,b.TargetName,b.Status,b.Reason,b.SourceEvidenceId,unitPath=units[b.StructureResultId],candidateCount=b.CandidateIds.Count,
                candidates=b.CandidateIds.Take(20).Select(id=>new{id,objects[id].Definition.Name,objects[id].Definition.Kind,objects[id].EvidenceId})}),
            scopeStatement="Usos nominales candidatos del subconjunto analizado; no demuestra lectura/escritura efectiva, impacto ejecutado ni ausencia de otros usos. La cola sin candidato incluye nombres locales, desconocidos y no soportados, no solo defectos."};
    }
}
