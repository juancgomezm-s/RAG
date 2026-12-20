namespace Rag.Core;

public sealed record ObservedRuleActivation(string SessionId,string ExecutionId,string ReceiverInstance,
    string DatasetInstance,int ParentTraceLine,int EntryTraceLine,int ReturnTraceLine,int Terms,
    string TraceSha256,List<AblInstanceStage> Stages);
public sealed record ConditionedRuleCandidate(string Key,string Form,string State,string ConceptState,
    RuleCandidateFact Condition,RuleCandidateFact Effect,RuleCandidateFact Scope,RuleCandidateFact Validity,
    List<ObservedRuleActivation> Activations,List<string> Unknowns);
public sealed record ObservedRuleAdmission(string Id,string Version,string DossierId,string DossierSealSha256,
    string SnapshotId,string ProfileId,long Generation,string PacketSha256,string ReceiptSha256,string ProofSha256,
    string State,List<ConditionedRuleCandidate> Candidates,List<string> Reasons,long CreatedRevision)
{
    public string SealSha256 {get;init;}="";
}

internal static class ObservedRuleContract
{
    internal const string Version="conditioned-rule-admission/1";
    internal static string Id(string dossier,string seal,string packet)=>Wire.Id(Version,dossier,seal,packet);
    internal static string Content(ObservedRuleAdmission a)=>Wire.Hash(Wire.Encode(a with{SealSha256="",CreatedRevision=0}));
    internal static IEnumerable<RuleCandidateCitation> Citations(ConditionedRuleCandidate c)=>c.Condition.Citations.Concat(c.Effect.Citations).Concat(c.Scope.Citations).Concat(c.Validity.Citations);
    internal static void Validate(WorkspaceState s,ObservedRuleAdmission a)
    {
        Wire.Require(a.Version==Version&&a.Id==Id(a.DossierId,a.DossierSealSha256,a.PacketSha256)&&a.SealSha256==Content(a)
            &&a.State=="Partial"&&a.Candidates is {Count:<=32}&&a.Reasons is {Count:>0},"Registro condicionado alterado o sin límites.");
        Wire.Require(s.RuleIngestionDossiers is not null&&s.RuleIngestionDossiers.TryGetValue(a.DossierId,out var dossier),"Falta expediente estático del registro condicionado.");
        var d=s.RuleIngestionDossiers![a.DossierId];
        Wire.Require(a.SnapshotId==d.SnapshotId&&a.ProfileId==d.ProfileId&&a.Generation==d.Generation
            &&Wire.Hash(Wire.Encode(d))==a.DossierSealSha256&&a.CreatedRevision>d.CreatedRevision&&a.CreatedRevision<=s.Revision,
            "Registro de otro expediente/perfil/revisión.");
        Wire.Require(a.Candidates.Select(c=>c.Key).Distinct(StringComparer.Ordinal).Count()==a.Candidates.Count,"Candidatos duplicados.");
        foreach(var c in a.Candidates){
            Wire.Require(c.Form=="ParentKeyFieldAccumulator"&&c.State=="CandidatoCondicionado"&&c.ConceptState=="Desconocido"
                &&c.Condition.State=="Extraido"&&c.Effect.State=="Extraido"&&c.Scope.State=="Extraido"&&c.Validity.State=="Desconocido"
                &&c.Condition.Citations.Count==1&&c.Effect.Citations.Count==2&&c.Scope.Citations.Count==1&&c.Validity.Citations.Count==0
                &&c.Activations is {Count:>0 and <=64}&&c.Unknowns is {Count:>0},"Candidato sin forma/activación o promovido indebidamente.");
            Wire.Require(c.Key==Wire.Id("source-accumulator/1",a.SnapshotId,a.ProfileId,a.Generation.ToString(System.Globalization.CultureInfo.InvariantCulture),c.Scope.Citations[0].UnitPath,c.Scope.Citations[0].RangeSha256),"Identidad de candidato ajena a la fuente.");
            foreach(var citation in Citations(c)){
                Wire.Require(s.Evidence.TryGetValue(citation.EvidenceId,out var e)&&e.SourceId==s.Snapshots[a.SnapshotId].SourceId
                    &&e.SnapshotId==a.SnapshotId&&e.ProfileId==a.ProfileId&&e.Generation==a.Generation&&e.UnitPath==citation.UnitPath
                    &&e.SourceSha256==citation.SourceSha256&&e.Location.ByteOffset==citation.ByteOffset&&e.Location.ByteLength==citation.ByteLength
                    &&e.Support==Support.Extraido&&e.Origin==Version&&citation.Text is not null
                    &&citation.RangeSha256==Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.Latin1.GetBytes(citation.Text))),"Cita condicionada inválida.");
            }
            var body=c.Scope.Citations.Single();var form=AblAccumulatorSource.Read(System.Text.Encoding.Latin1.GetBytes(body.Text!),body.UnitPath);
            Wire.Require(form is not null&&c.Condition.Summary==c.Condition.Citations[0].Text
                &&c.Effect.Summary==c.Effect.Citations[0].Text+" "+c.Effect.Citations[1].Text
                &&c.Scope.Summary=="Sólo cuerpo "+form!.Routine+" de "+body.UnitPath+"; perfil "+a.ProfileId+". No se acredita orden/activación general.","Resumen no ligado a las cláusulas fuente.");
            var actual=new[]{c.Condition.Citations[0],c.Effect.Citations[0],c.Effect.Citations[1]};var expected=new[]{form!.Selection,form.Addition,form.Effect};
            Wire.Require(actual.Zip(expected).All(p=>p.First.ByteOffset==body.ByteOffset+p.Second.Offset&&p.First.ByteLength==p.Second.Length
                &&p.First.RangeSha256==p.Second.Citation.RangeSha256&&p.First.Text==p.Second.Citation.Quote),"Cláusulas de otro cuerpo.");
            Wire.Require(c.Activations.All(x=>x.ParentTraceLine>0&&x.EntryTraceLine>x.ParentTraceLine&&x.ReturnTraceLine>x.EntryTraceLine
                &&x.Terms is >=0 and <=256&&x.Stages.Count==x.Terms+4&&x.Stages.All(t=>t.TraceLine>=x.EntryTraceLine&&t.TraceLine<=x.ReturnTraceLine)),"Activación incompleta del candidato.");
        }
    }
}
