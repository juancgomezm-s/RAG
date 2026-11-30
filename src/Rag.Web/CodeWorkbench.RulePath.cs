using System.Text;
using System.Security.Cryptography;
using Rag.Core;
namespace Rag.Web;

internal sealed partial class CodeWorkbench
{
    internal CodeRulePathReport BusinessRulePath(CodeRulePathSelection link,CodeSourceRevision configuration,string? nativeManifest,CancellationToken token)
    {
        var selected=LineageScope(link.SnapshotId,link.Generation,configuration);
        Wire.Require(selected.Snapshot.Profile.Fingerprint==link.ProfileId&&!selected.Snapshot.IsPartial,"Perfil o inventario de la regla incompleto.");
        var stages=new List<CodeRuleStage>();var gaps=new List<string>();var alternatives=new List<string>();string? resolvedMenuName=null;
        CodeRuleCitation Cite(string id){var c=Evidence(link.SnapshotId,id,token,configuration);Wire.Require(!c.Obsolete&&!c.Stale,"Cita de regla obsoleta.");return new(c.UnitPath,c.Text??"",c.SourceSha256,c.ByteOffset,c.ByteLength,c.RangeSha256,
            $"/api/managed-code/{Uri.EscapeDataString(link.SourceId)}/evidence/{link.SnapshotId}/{id}?configuration={link.Configuration}");}
        CodeRuleCitation MenuCite(MenuCitation c){
            var path=Path.Combine(selected.Snapshot.Root,c.UnitPath);Paths.NoLinks(path);Wire.Require(new FileInfo(path).Length<=65536,"Unidad de menú fuera de presupuesto.");
            var bytes=File.ReadAllBytes(path);Wire.Require(Convert.ToHexStringLower(SHA256.HashData(bytes))==c.SourceSha256&&c.Location.ByteOffset>=0&&c.Location.ByteLength>0&&c.Location.ByteOffset<=bytes.Length-c.Location.ByteLength,"El menú cambió durante su lectura.");
            var range=bytes.AsSpan((int)c.Location.ByteOffset,(int)c.Location.ByteLength).ToArray();
            Wire.Require(selected.Snapshot.Profile.EncodingName is not null,"La codificación del menú no está declarada.");
            return new(c.UnitPath,Encoding.GetEncoding(selected.Snapshot.Profile.EncodingName!).GetString(range),c.SourceSha256,c.Location.ByteOffset,c.Location.ByteLength,Convert.ToHexStringLower(SHA256.HashData(range)));
        }
        var menu=_workspace!.InspectMenuEntrypoints(SourceId,link.SnapshotId,link.Generation,[link.MenuUnit],new(MaxUnits:1,MaxFileBytes:65536,MaxTotalBytes:65536),token);
        Wire.Require(menu.CurrentAtCompletion,"El menú ya no corresponde a la revisión vigente.");
        if(menu.Gaps.Count>0)gaps.Add("El análisis local del menú tiene fronteras: "+string.Join(", ",menu.Gaps.Select(g=>g.Code).Distinct()));
        var items=menu.Declarations.Where(n=>n.Kind=="MenuItem"&&n.Name==link.MenuItem
            &&(link.MenuName is null||menu.Edges.Where(e=>e.Kind=="Contains"&&e.To==n.Id)
                .Any(e=>menu.Declarations.Any(p=>p.Id==e.From&&p.Kind=="Menu"&&p.Name==link.MenuName)))).ToList();string? facade=null;
        if(items.Count==1){
            var item=items[0];var handles=menu.Edges.Where(e=>e.Kind=="Handles"&&e.From==item.Id&&e.State=="TextualCandidate").ToList();
            var parents=menu.Edges.Where(e=>e.Kind=="Contains"&&e.To==item.Id).ToList();
            if(parents.Count==1){stages.Add(new("Menú → "+(item.Label??item.Name),"Posibilidad estática",parents[0].Citations.Select(MenuCite).ToList()));resolvedMenuName=menu.Declarations.Single(p=>p.Id==parents[0].From).Name;}
            else gaps.Add("No hay un menú padre inequívoco.");
            if(handles.Count==1){
                stages.Add(new("Opción → handler CHOOSE","Posibilidad estática",handles[0].Citations.Select(MenuCite).ToList()));
                var runs=menu.Edges.Where(e=>e.Kind=="RunsLiteral"&&e.From==handles[0].To).ToList();
                if(runs.Count==1&&runs[0].Candidates.Count==1){facade=runs[0].Candidates[0];stages.Add(new("Handler → "+facade,"Posibilidad estática; no clic observado",runs[0].Citations.Select(MenuCite).ToList()));}
                else gaps.Add("Handler → fachada sin destino literal único; no se completa por conjetura.");
            }else gaps.Add("No hay handler inequívoco para la opción.");
        }else gaps.Add("Opción del menú ausente o ambigua.");
        // Consume a completed unit, not a global map blocked by unsupported menu
        // structure. This does not turn nominal field text into an effective schema.
        var unit=_workspace.DataUnits().SingleOrDefault(v=>v.Current&&v.Result.Id==link.DataUnitId&&v.Result.SnapshotId==link.SnapshotId&&v.Result.Generation==link.Generation&&v.Result.ProfileId==link.ProfileId)?.Result;
        Wire.Require(unit is not null&&unit.Analysis.Complete&&unit.UnitPath==link.ProcedureUnit,"Extracción de regla incompleta, ajena u obsoleta.");
        var access=unit!.Analysis.Accesses.SingleOrDefault(a=>a.Id==link.DataAccessId);
        Wire.Require(access is not null&&access.Role=="WriteField","No hay una escritura textual de campo seleccionada.");
        var statement=unit.Analysis.Statements.Single(s=>s.Id==access!.StatementId);
        var dataIds=new List<string>{unit.EvidenceByItem[access!.Id],unit.EvidenceByItem[statement.Id]};
        var control=_workspace.ControlUnits().SingleOrDefault(c=>c.Current&&c.Result.UnitPath==unit.UnitPath&&c.Result.SnapshotId==link.SnapshotId&&c.Result.ProfileId==link.ProfileId&&c.Result.Generation==link.Generation)?.Result;
        Wire.Require(control is not null&&control.Analysis.Complete,"Control local incompleto u obsoleto.");
        var nodes=control!.Analysis.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        var local=nodes.Values.Where(n=>n.Kind=="Statement"&&n.Extent?.ByteOffset==statement.Location.ByteOffset&&n.Extent.ByteLength>=statement.Location.ByteLength).ToList();
        if(local.Count!=1)gaps.Add("No hay una asociación única entre acceso y contexto local de control.");
        else{
            var node=local[0];int parents=0;
            while(node.ParentId is {} parent&&parents++<128){
                var owner=nodes[parent];
                if(owner.Kind=="If"&&node.Role is "Then" or "Else"){
                    if(control.EvidenceByItem.TryGetValue("guard:"+owner.Id,out var guard))dataIds.Add(guard);
                    else gaps.Add("Guarda local sin cita disponible.");
                }
                node=owner;
            }
            if(node.ParentId is not null)gaps.Add("Contexto local truncado por presupuesto.");
        }
        Wire.Require(dataIds.Distinct().Count()<=16,"Citas de contexto fuera de presupuesto.");
        var dataCitations=dataIds.Distinct().Select(Cite).ToList();
        var graph=_workspace.AblGraphs().Single(v=>v.Current&&v.Result.SnapshotId==link.SnapshotId&&v.Result.Generation==link.Generation&&v.Result.ProfileId==link.ProfileId).Result;
        AblRuntimeReport? runtime=null;string runtimeState="Sin observación nativa configurada";
        if(nativeManifest is not null&&link.RunId is not null){
            try{runtime=(AblRuntimeReport)RuntimeObservations(link.SnapshotId,link.Generation,nativeManifest,link.RunId,configuration);runtimeState=runtime.Runs.Single().State;}
            catch(InvalidOperationException){runtimeState="Observación incompatible; no consumida";gaps.Add("No hay una traza compatible con esta revisión, perfil y sesión.");}
        }
        var paths=new List<List<AblEdge>>();
        if(facade is not null){
            var queue=new Queue<(string Unit,List<AblEdge> Path,HashSet<string> Seen)>();queue.Enqueue((facade,[],new(StringComparer.Ordinal){facade}));int visits=0;
            while(queue.Count>0&&paths.Count<2&&visits++<1000){
                token.ThrowIfCancellationRequested();var current=queue.Dequeue();if(current.Unit==link.ProcedureUnit){paths.Add(current.Path);continue;}
                if(current.Path.Count>=8){gaps.Add("Presupuesto de profundidad alcanzado; no se afirma ausencia.");continue;}
                foreach(var edge in graph.Edges.Where(e=>e.From==current.Unit)){
                    if(edge.Kind==AblReferenceKind.RunExternal&&edge.To is not null&&edge.Binding==AblBinding.CandidateInInventory){
                        if(!current.Seen.Contains(edge.To))queue.Enqueue((edge.To,current.Path.Append(edge).ToList(),new(current.Seen,StringComparer.Ordinal){edge.To}));
                    }else if(edge.Kind is AblReferenceKind.Dynamic or AblReferenceKind.RunUnbound)gaps.Add("Llamada sin resolver en "+current.Unit+"; no se infiere su destino.");
                }
            }
            if(queue.Count>0&&visits>=1000)gaps.Add("Presupuesto de visitas alcanzado.");
            if(paths.Count==1){
                AblObservedCall? previous=null;bool first=true;
                foreach(var edge in paths[0]){
                    var observed=runtime?.Runs.Single().Calls.Where(c=>c.Caller==edge.From&&c.TargetUnitPath==edge.To&&c.StaticCallEvidenceId==edge.EvidenceId&&c.Depth is not null
                        &&(first||previous is not null&&c.ParentTraceLine==previous.TraceLine)).ToList();
                    var call=observed is {Count:1}?observed[0]:null;
                    stages.Add(new(edge.From+" → "+edge.To,call is null?"Posibilidad estática":"Llamada observada solo en esta sesión",[Cite(edge.EvidenceId)],call));previous=call;first=false;
                }
                alternatives=graph.Edges.Where(e=>e.Kind==AblReferenceKind.RunExternal&&paths[0].Any(p=>p.From==e.From)&&!paths[0].Contains(e)).Select(e=>e.From+" → "+(e.To??e.Target??"sin resolver")).Distinct().Take(16).ToList();
                stages.Add(new(link.ProcedureUnit+" → "+access.Name+" ("+access.Role+")","Acceso textual; esquema efectivo, escritura y guarda no verificados en runtime",dataCitations));
            }else gaps.Add(paths.Count==0?"Fachada → procedimiento sin camino literal demostrado.":"Más de un camino; no se elige una ruta por orden.");
        }
        if(control.Analysis.ContextUnknown)gaps.Add("El contexto local de control conserva desconocidos.");
        LineageScope(link.SnapshotId,link.Generation,configuration);token.ThrowIfCancellationRequested();
        return new(gaps.Count==0?"SupportedStaticPath":"Partial",link.SourceId,link.SnapshotId,link.Generation,link.ProfileId,stages,gaps.Distinct().ToList(),alternatives,runtimeState,link.RunId){ResolvedMenuName=resolvedMenuName};
    }
}
