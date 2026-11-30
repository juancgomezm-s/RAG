using System.Text;
namespace Rag.Core;

public sealed partial class Workspace
{
    /// <summary>Respuesta determinista con evidencia existente; no infiere ni ejecuta reglas de negocio.</summary>
    public MenuBusinessAnswer AnswerMenuBusinessQuestion(string sourceId,string expectedSnapshotId,long expectedGeneration,
        string question,IEnumerable<string> unitPaths,int maxItems=100,CancellationToken cancellation=default)
    {
        Wire.Require(question.Length is >0 and <=4000 && maxItems is >=1 and <=500,"Pregunta o presupuesto fuera de rango.");
        var menu=InspectMenuEntrypoints(sourceId,expectedSnapshotId,expectedGeneration,unitPaths,cancellation:cancellation);
        var gaps=new List<string>();var selected=new List<MenuCandidateEdge>();var direct=new List<MenuDataEvidence>();
        var triggers=new List<MenuTriggerEvidence>();var conditional=new List<MenuDataEvidence>();
        IReadOnlyList<AblEvidenceExcerpt> verified=[];string? chosen=null;
        string Normalize(string text)=>string.Join(" ",text.Normalize(NormalizationForm.FormKC).ToLowerInvariant()
            .Replace("&", "").Split(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace("&", "")
                .Where(c=>!char.IsLetterOrDigit(c)).Distinct().ToArray(),StringSplitOptions.RemoveEmptyEntries));
        var normalized=" "+Normalize(question)+" ";
        var matches=menu.Declarations.Where(n=>n.Kind=="MenuItem" && !string.IsNullOrWhiteSpace(n.Label)
            && Normalize(n.Label!).Length>0 && normalized.Contains(" "+Normalize(n.Label!)+" ",StringComparison.Ordinal)).ToList();
        if(matches.Count>0){var length=matches.Max(n=>Normalize(n.Label!).Length);matches=matches.Where(n=>Normalize(n.Label!).Length==length).ToList();}
        MenuBusinessAnswer Answer(string status,string text)=>new(question,menu.SnapshotId,menu.ProfileId,menu.Generation,status,text,chosen,
            menu,selected,direct,triggers,conditional,verified,gaps.Distinct().ToList(),"LiteralMenuLabelInNaturalQuestion; no inferencia semántica ni modelo");
        if(!menu.CurrentAtCompletion)return Answer("Abstained","La revisión cambió durante la inspección; vuelva a seleccionar una revisión vigente.");
        if(matches.Count!=1){gaps.Add(matches.Count==0?"MENU_LABEL_NOT_FOUND":"MENU_LABEL_AMBIGUOUS");return Answer("Abstained","No puedo vincular la pregunta a un único item declarado de menú con evidencia.");}
        var item=matches[0];chosen=item.Id;
        selected.AddRange(menu.Edges.Where(e=>e.Kind=="Contains" && e.To==item.Id));
        var handlers=menu.Edges.Where(e=>e.Kind=="Handles" && e.From==item.Id).ToList();selected.AddRange(handlers);
        if(handlers.Count!=1||handlers.Any(e=>e.State!="TextualCandidate"))
        {gaps.Add("HANDLER_MISSING_OR_AMBIGUOUS");return Answer("PartialEvidence","Reconozco el item de menú, pero falta un handler único para atribuir sus llamadas.");}
        var runs=menu.Edges.Where(e=>e.Kind=="RunsLiteral" && e.From==handlers[0].To).ToList();selected.AddRange(runs);
        if(menu.Coverage!="CompleteLocalSubset")gaps.Add("FULL_MENU_ROUTE_NOT_ESTABLISHED");
        if(runs.Count==0)gaps.Add("HANDLER_LITERAL_RUN_NOT_FOUND");
        foreach(var run in runs.Where(r=>r.Candidates.Count!=1))gaps.Add("RUN_TARGET_UNRESOLVED:"+run.Target);
        // No assignment in another handler/unit is attributed to this event as execution.
        // Only complete, current unit-level candidates are consumed, preserving this distinction.
        var snapshot=_store.Read(s=>{RequireSourceActivation(s,sourceId,expectedSnapshotId,expectedGeneration);return s.Snapshots[expectedSnapshotId];});
        var input=_store.Read(s=>new {
            Data=s.DataUnits.Values.Where(d=>d.SnapshotId==expectedSnapshotId&&d.ProfileId==menu.ProfileId&&d.Generation==expectedGeneration&&CurrentData(s,d)).ToList(),
            Schemas=s.Schemas.Values.Where(d=>d.SnapshotId==expectedSnapshotId&&d.ProfileId==menu.ProfileId&&d.Generation==expectedGeneration&&CurrentSchema(s,d)&&d.Analysis.Complete).ToList()
        });
        List<MenuDataEvidence> Writes(string path,string category,string? trigger=null)
        {
            var units=input.Data.Where(d=>d.UnitPath==path&&d.Analysis.Complete).ToList();
            if(units.Count!=1){gaps.Add("DATA_UNIT_UNAVAILABLE_OR_AMBIGUOUS:"+path);return [];}
            var unit=units[0];var result=new List<MenuDataEvidence>();
            foreach(var access in unit.Analysis.Accesses.Where(a=>a.Role is "WriteField" or "DeleteRecord" or "CreateRecord").Take(maxItems+1))
            {
                if(direct.Count+conditional.Count+result.Count>=maxItems){gaps.Add("DATA_EVIDENCE_BUDGET");break;}
                var statement=unit.Analysis.Statements.Single(s=>s.Id==access.StatementId);
                if(statement.FormUnknown){gaps.Add("DATA_FORM_UNKNOWN:"+path);continue;}
                result.Add(new(category,path,statement.Operation,access.Name,unit.EvidenceByItem[statement.Id],
                    category=="DirectUnitWriteCandidate"?"Escritura textual en la unidad llamada; no atribuye ejecución al handler ni evalúa guardas."
                    :"Efecto candidato únicamente si se despacha el trigger declarado y sus guardas lo permiten; despacho, disponibilidad y valores no verificados.",trigger));
            }
            return result;
        }
        foreach(var path in runs.Where(r=>r.Candidates.Count==1).Select(r=>r.Candidates[0]).Distinct().Take(maxItems))
        {cancellation.ThrowIfCancellationRequested();direct.AddRange(Writes(path,"DirectUnitWriteCandidate"));}
        var deletions=direct.Where(d=>d.Operation=="Delete"&&d.Name is not null).ToList();
        foreach(var deletion in deletions)
        {
            var tableName=deletion.Name!.Split('.').Last();
            var owners=input.Schemas.SelectMany(s=>s.Analysis.Objects.Where(o=>o.Kind=="Table"&&o.Name.Equals(tableName,StringComparison.OrdinalIgnoreCase)).Select(o=>(Schema:s,Owner:o))).ToList();
            if(owners.Count!=1){gaps.Add("SCHEMA_TABLE_UNAVAILABLE_OR_AMBIGUOUS:"+tableName);continue;}
            var (schema,owner)=owners[0];
            foreach(var trigger in (schema.Analysis.TriggerDeclarations??[]).Where(t=>t.OwnerId==owner.Id&&t.Event==SchemaTriggerEvent.Delete))
            {
                if(triggers.Count>=maxItems){gaps.Add("TRIGGER_EVIDENCE_BUDGET");break;}
                var evidence=schema.EvidenceByItem[trigger.Id];
                if(triggers.Any(t=>t.EvidenceId==evidence))continue;
                triggers.Add(new(owner.Name,"Delete",trigger.Procedure,evidence,"DeclaredOnly; table-name candidate; alias and dispatch unverified"));
                var normalizedPath=trigger.Procedure?.Replace('\\','/');
                var paths=normalizedPath is not null && Paths.SafeRelative(normalizedPath)?snapshot.Entries.Where(e=>!e.IsDirectory&&e.State==EntryState.Incluida
                    &&(e.Path.Equals(normalizedPath,StringComparison.OrdinalIgnoreCase)||e.Path.EndsWith("/"+normalizedPath,StringComparison.OrdinalIgnoreCase))).Select(e=>e.Path).Distinct().ToList():[];
                if(paths.Count!=1){gaps.Add("TRIGGER_TARGET_UNRESOLVED:"+trigger.Procedure);continue;}
                conditional.AddRange(Writes(paths[0],"ConditionalTriggerUnitWriteCandidate",evidence));
            }
        }
        if(deletions.Count==0)gaps.Add("DELETE_TO_TRIGGER_ASSOCIATION_NOT_ESTABLISHED");
        var ids=direct.Select(d=>d.EvidenceId).Concat(triggers.Select(t=>t.EvidenceId)).Concat(conditional.Select(d=>d.EvidenceId)).Distinct().ToList();
        try{verified=ReadAblEvidenceBatch(sourceId,snapshot.Root,expectedSnapshotId,ids,cancellation);}
        catch(Exception ex) when(ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {direct.Clear();triggers.Clear();conditional.Clear();gaps.Add("DATA_EVIDENCE_NOT_VERIFIABLE:"+ex.GetType().Name);}
        cancellation.ThrowIfCancellationRequested();
        _store.Read(s=>{RequireSourceActivation(s,sourceId,expectedSnapshotId,expectedGeneration);return true;});
        gaps.Add("HANDLER_EXECUTION_AND_GUARDS_NOT_PROVEN");
        var text=$"El item «{item.Label}» tiene evidencia de handler y {runs.Count} RUN literales. ";
        text+=direct.Count==0?"Me abstengo de afirmar qué registros o campos modifica: falta evidencia vigente y verificable de datos en las unidades llamadas. "
            :$"Hay {direct.Count} escrituras candidatas en las unidades llamadas, separadas de {conditional.Count} escrituras candidatas en procedimientos de trigger. ";
        text+=triggers.Count==0?"No atribuyo efectos de trigger a esta operación sin un vínculo de borrado y esquema. "
            :"Los triggers son declaraciones: sus efectos están condicionados al despacho y sus guardas, no comprobados como ejecución. ";
        text+="No se acredita la ruta completa del menú, permisos, alias efectivos ni evaluación de condiciones o salida anticipada.";
        return Answer("PartialEvidence",text);
    }
}
