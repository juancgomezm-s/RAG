using System.Globalization;
using System.Text;
using Rag.Core;
namespace Rag.Web;

// Server-selected, already frozen source-label proposals. No task, ABL or model is run here.
internal sealed record QueryCodeEvidence(string SourceId,int Configuration,string SnapshotId,long Generation,
    string ProfileId,string DossierId,string PackageId,string Question,string AnswerSha256)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueryRuntimePin? Runtime {get;init;}
}
internal sealed record QueryCodeRelation(QueryCodeEvidence Pin,ObservedHypothesisAnswer Answer);
internal sealed class CodeRelationQueries(ManagedCodeSources sources,Func<string,bool> canRead,QueryRuntimeRelations? runtime=null)
{
    internal static bool Unavailable(Exception e)=>e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or KeyNotFoundException;
    internal SearchResult? Search(string question,CancellationToken ct)
    {
        if(question.Length>240||!Workspace.IsSourceRelationQuestionForm(question))return null;
        if(runtime?.Search(question,sources,canRead,ct) is {} observed)return observed;
        var rows=sources.SpaceList().Where(s=>s.Active&&canRead(s.Id)).ToList();
        if(rows.Count>8)return Closed("El ámbito de relaciones supera el límite de consulta; el administrador debe acotarlo.");
        var matches=new List<QueryCodeRelation>();
        foreach(var row in rows){ct.ThrowIfCancellationRequested();
            try{matches.AddRange(sources.Use(row.Id,row.Revision,(w,c)=>w.QuerySourceRelations(row.Id,question,c,ct)));}
            catch(Exception e)when(Unavailable(e)){
                // A stale known concept must not become an affirmative documentary fallback.
                try{if(canRead(row.Id)&&sources.Use(row.Id,row.Revision,(w,c)=>w.FrozenRelationMention(question)))
                    return Closed("La evidencia de la relación no está vigente o no se puede verificar; no se muestra una respuesta.");}
                catch(Exception retry)when(Unavailable(retry)){/* No source text or error detail leaves this boundary. */}
            }
        }
        if(matches.Count==0)return null;
        // No unrelated document/web/model fallback is permitted for an admitted relation question.
        if(matches.Any(m=>!canRead(m.Pin.SourceId)||!Verify(m.Pin,null,ct)))return Closed("La evidencia cambió o no está autorizada; no se muestra la relación.");
        var supported=matches.Where(m=>m.Answer.State is "Partial" or "Conflict").ToList();
        if(supported.Count!=1||supported[0].Answer.State=="Conflict")return Closed(supported.Count==0
            ?"No hay evidencia para esa regla en las relaciones propuestas. No se ha calculado ningún importe."
            :"Hay propuestas incompatibles o más de una relación posible. Hace falta revisión; no se elige una como regla aprobada.");
        var selected=supported[0];var candidate=selected.Answer.Candidates.Single();
        var effect=candidate.Fields.Single(f=>f.Kind=="Effect").Proposal;
        var condition=candidate.Fields.Single(f=>f.Kind=="Condition").Proposal;
        if(string.IsNullOrWhiteSpace(effect)||string.IsNullOrWhiteSpace(condition)||selected.Answer.Citations.Count is <1 or >12
            ||selected.Answer.Citations.Any(c=>string.IsNullOrWhiteSpace(c.Text)))return Closed("La relación no dispone de evidencia completa verificable.");
        var text=$"Para «{candidate.Concept}», el código propone esta relación: {effect}. Es una propuesta estática pendiente de revisión, no una regla de negocio aprobada ni un cálculo ejecutado sobre datos.";
        var citations=selected.Answer.Citations.Select(c=>new CitationView(selected.Pin.PackageId,c.EvidenceId,selected.Pin.SourceId,c.UnitPath,selected.Pin.SnapshotId,null,c.ByteOffset,c.ByteLength,c.Text!,null){SourceSha256=c.SourceSha256,Code=selected.Pin}).ToList();
        return new("code-relation","ProposedRelation","Explicación determinista de código; sin generación del modelo.",null,citations,Answer:text,Reason:"FrozenSourceRelation");
    }
    static SearchResult Closed(string message)=>new("code-relation","EvidenceOnly",message,null,[],Reason:"CodeRelationUnconfirmed");
    internal bool Verify(QueryCodeEvidence pin,QueryTurnCitation? citation,CancellationToken ct)
    {
        if(!canRead(pin.SourceId))return false;
        if(pin.Runtime is not null)return runtime?.Verify(pin,citation,sources,canRead,ct)==true;
        try{return sources.Use(pin.SourceId,pin.Configuration,(w,c)=>w.VerifyQueryRelation(pin,c,citation,ct))&&canRead(pin.SourceId);}
        catch(Exception e)when(Unavailable(e)){return false;}
    }
    internal bool VerifyRuntimeTurn(QueryTurn turn)=>runtime?.VerifyTurn(turn,sources,canRead,default)==true;
    internal CodeEvidenceView Evidence(QueryTurnCitation citation,CancellationToken ct)
    {
        var pin=citation.Code!;Wire.Require(Verify(pin,citation,ct),"Evidencia no disponible.");
        var value=sources.Use(pin.SourceId,pin.Configuration,(w,c)=>w.Evidence(pin.SnapshotId,citation.Id,ct,c));
        Wire.Require(!value.Stale&&!value.Obsolete&&Verify(pin,citation,ct),"Evidencia no disponible.");return value;
    }
    // Routing only: a mention cannot prove a rule. The existing SourceMeaning selector
    // still decides whether the complete object is supported, unknown or conflicting.
    internal static bool Mentions(string question,string alias)
    {
        static string Normalize(string s)=>" "+string.Join(' ',new string(s.Normalize(NormalizationForm.FormD).Where(c=>CharUnicodeInfo.GetUnicodeCategory(c)!=UnicodeCategory.NonSpacingMark).Select(c=>char.IsLetterOrDigit(c)?char.ToLowerInvariant(c):' ').ToArray()).Split(' ',StringSplitOptions.RemoveEmptyEntries))+" ";
        return alias.Length>0&&Normalize(question).Contains(Normalize(alias),StringComparison.Ordinal);
    }
}
internal sealed partial class CodeWorkbench
{
    internal bool FrozenRelationMention(string question)=>HasState()&&_store!.Read(s=>
    {
        var dossiers=(s.RuleIngestionDossiers?.Values??Enumerable.Empty<RuleIngestionDossier>()).Where(d=>s.Snapshots.TryGetValue(d.SnapshotId,out var snapshot)&&IsScoped(snapshot)).Take(17).ToList();
        if(dossiers.Count>16)return true;
        var ids=dossiers.Where(d=>d.Report is not null).Select(d=>d.Report!.ExploreResultId).ToHashSet();
        var packages=s.HypothesisPackages.Values.Where(p=>ids.Contains(p.ExploreResultId)).Take(129).ToList();
        return packages.Count>128||packages.Any(p=>p.Model.Candidates.Any(c=>c.Aliases.Any(a=>CodeRelationQueries.Mentions(question,a))));
    });
    internal List<QueryCodeRelation> QuerySourceRelations(string source,string question,CodeSourceRevision configuration,CancellationToken ct)
    {
        if(!HasState())return [];
        var snapshot=_store!.Read(s=>s.Latest.GetValueOrDefault(SourceId));if(snapshot is null)return [];
        var inspected=Inspect(snapshot);_=LineageScope(snapshot,inspected.Generation,configuration);
        var dossiers=_workspace!.RuleIngestionDossiers(snapshot);Wire.Require(dossiers.Count<=16,"Acote los expedientes consultables.");
        var rows=new List<QueryCodeRelation>();
        foreach(var d in dossiers){ct.ThrowIfCancellationRequested();
            var view=_workspace.SourceMeaning(d.Id,cancellation:ct);Wire.Require(view.Packages.Count<=8,"Acote las propuestas consultables.");
            foreach(var p in view.Packages){
                if(!p.Model.Candidates.Any(c=>c.Aliases.Any(a=>CodeRelationQueries.Mentions(question,a))))continue;
                var answer=_workspace.SourceMeaning(d.Id,p.Id,question,ct).Answer!;
                rows.Add(new(new(source,configuration.Number,snapshot,d.Generation,d.ProfileId,d.Id,p.Id,question,Wire.Hash(Wire.Encode(answer))),answer));
            }
        }
        _=LineageScope(snapshot,inspected.Generation,configuration);return rows;
    }
    internal bool VerifyQueryRelation(QueryCodeEvidence pin,CodeSourceRevision configuration,QueryTurnCitation? citation,CancellationToken ct)
    {
        _=LineageScope(pin.SnapshotId,pin.Generation,configuration);
        var view=_workspace!.SourceMeaning(pin.DossierId,pin.PackageId,pin.Question,ct);
        var a=view.Answer!;
        if(view.SnapshotId!=pin.SnapshotId||view.Generation!=pin.Generation||view.ProfileId!=pin.ProfileId||Wire.Hash(Wire.Encode(a))!=pin.AnswerSha256)return false;
        if(citation is not null&& (a.State!="Partial"||!a.Citations.Any(c=>c.EvidenceId==citation.Id&&c.UnitPath==citation.UnitPath&&c.SourceSha256==citation.SourceSha256
            &&citation.ContentVersionId==pin.SnapshotId&&citation.ResultId==pin.PackageId&&c.Text is not null&&c.Text.StartsWith(citation.Text,StringComparison.Ordinal))))return false;
        _=LineageScope(pin.SnapshotId,pin.Generation,configuration);return true;
    }
}
internal sealed partial class LocalWorkbench
{
    private CodeRelationQueries? _codeRelations;
    internal void UseCodeRelations(CodeRelationQueries queries)=>_codeRelations=queries;
    internal CodeEvidenceView QueryCodeCitation(QueryTurnCitation citation,CancellationToken ct)=>_codeRelations?.Evidence(citation,ct)??throw new InvalidOperationException("Evidencia no disponible.");
    internal bool QueryCodeContextVisible(QueryCodeEvidence pin)=>_codeRelations?.Verify(pin,null,default)==true;
    internal bool QueryRuntimeTurnVisible(QueryTurn turn)=>_codeRelations?.VerifyRuntimeTurn(turn)==true;
}
