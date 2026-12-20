using System.Globalization;
using System.Security.Cryptography;
using System.Text;
namespace Rag.Core;

public sealed partial class Workspace
{
    internal Action? ObservedRulesBeforePublish {get;set;}
    sealed record ObservedRuleDraft(string PacketSha,string ReceiptSha,RuleIngestionDossier Dossier,string DossierSeal,
        List<(AblAccumulatorForm Form,List<ObservedRuleActivation> Activations)> Candidates,string Fingerprint,List<(string Path,string Sha)> Pins);
    static string ObservedSha(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));
    static byte[] ObservedFile(string path,int limit,bool allowEmpty=false){Paths.NoLinks(path);Wire.Require((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))==0,"Evidencia enlazada/no regular.");using var s=File.OpenRead(path);Wire.Require((allowEmpty||s.Length>0)&&s.Length<=limit,"Archivo de evidencia fuera de límite.");var bytes=new byte[s.Length];s.ReadExactly(bytes);Wire.Require(s.Position==s.Length,"Archivo cambió durante lectura.");return bytes;}
    sealed record ObservedPin(string File,string Sha256);
    static string ObservedChild(string root,string relative){Wire.Require(Paths.SafeRelative(relative),"Referencia de evidencia no relativa.");var path=Paths.Full(Path.Combine(root,relative));Wire.Require(Paths.Within(path,root)&&path!=Paths.Full(root),"Referencia fuera del paquete.");return path;}
    static void CheckObservedInputs(ObservedRuleDraft draft,CancellationToken cancellation){long total=0;foreach(var p in draft.Pins){cancellation.ThrowIfCancellationRequested();var bytes=ObservedFile(p.Path,524288,allowEmpty:true);total+=bytes.Length;Wire.Require(total<=8*1024*1024&&ObservedSha(bytes)==p.Sha,"Evidencia cambió o excedió presupuesto antes de registrar.");}}
    ObservedRuleDraft BuildObservedRules(string snapshotId,long generation,string packetFile,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();var snapshot=GetSnapshot(snapshotId);
        var bytes=ObservedFile(Paths.Full(packetFile),65536);var packet=Wire.Decode<AblInstancePacket>(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
        Wire.Require(packet.Version==AblInstanceObservations.CallbackVersion&&packet.SnapshotId==snapshotId&&packet.Generation==generation
            &&packet.DossierId is not null&&packet.Sessions is {Count:>0 and <=8},"Se requiere paquete /3 del expediente, revisión y generación exactos.");
        var dossier=ReadRuleIngestion(packet.DossierId!);var seal=Wire.Hash(Wire.Encode(dossier));
        Wire.Require(packet.DossierSealSha256==seal,"Sello de expediente no coincide.");
        var groups=new Dictionary<string,(AblAccumulatorForm Form,List<ObservedRuleActivation> Activations)>();string? receipt=null;
        var report=AblInstanceObservations.Read(packetFile,bytes,snapshot,generation,null,this,retainAllCalls:true);
        foreach(var session in report.Runs){cancellation.ThrowIfCancellationRequested();
            Wire.Require(report.Dossier?.DossierId==dossier.Id&&report.Dossier.DossierSealSha256==seal&&report.LaboratoryReceiptSha256 is not null,"Observación sin expediente admitido.");
            receipt??=report.LaboratoryReceiptSha256;Wire.Require(receipt==report.LaboratoryReceiptSha256,"Recibos mezclados.");
            foreach(var call in session.Calls)foreach(var callback in call.Instance?.Callbacks??[]){
                var path=callback.Body.UnitPath;var source=ObservedFile(ObservedChild(snapshot.Root,path),65536);
                Wire.Require(ObservedSha(source)==callback.Body.SourceSha256,"Fuente cambió durante admisión.");
                var form=AblAccumulatorSource.Read(source,path);Wire.Require(form is not null&&form.Routine==callback.Routine&&form.Body.Citation==callback.Body
                    &&callback.Explanation is {Claims.Count:4},"Sin forma fuente verificable para el candidato.");
                var clauses=new[]{form!.Selection,form.Addition,form.Effect};
                Wire.Require(clauses.Select(c=>c.Citation).SequenceEqual(callback.Explanation!.Claims.Take(3).Select(c=>c.Source)),"Cláusulas de otra observación.");
                var key=Wire.Id("source-accumulator/1",snapshotId,snapshot.Profile.Fingerprint,generation.ToString(CultureInfo.InvariantCulture),path,form.Body.Citation.RangeSha256);
                if(!groups.TryGetValue(key,out var group)){Wire.Require(groups.Count<32,"Límite de candidatos condicionados.");groups.Add(key,group=(form,[]));}
                Wire.Require(group.Activations.Count<64,"Límite de activaciones del candidato.");
                group.Activations.Add(new(session.Id,call.Instance!.ExecutionId,call.Instance.ReceiverInstance,call.Instance.DatasetInstance!,callback.ParentDispatchTraceLine,
                    callback.NativeEntryTraceLine,callback.NativeReturnTraceLine,callback.Terms,call.TraceSha256,callback.Stages));
            }
        }
        Wire.Require(ObservedSha(ObservedFile(packetFile,65536))==ObservedSha(bytes),"Paquete cambió antes de registrar.");
        _=ReadRuleIngestion(dossier.Id);
        var candidates=groups.OrderBy(g=>g.Key,StringComparer.Ordinal).Select(g=>g.Value).ToList();
        var fingerprint=Wire.Hash(Wire.Encode(candidates.Select(c=>new{c.Form.Routine,c.Form.Dataset,c.Form.Rows,c.Form.RowKey,c.Form.ParentKey,c.Form.Value,c.Form.Destination,c.Form.Sum,c.Form.Selection,c.Form.Addition,c.Form.Effect,c.Form.Body,c.Activations})));
        var folder=Path.GetDirectoryName(Paths.Full(packetFile))!;
        var pins=new List<(string Path,string Sha)>{(Paths.Full(packetFile),ObservedSha(bytes)),(ObservedChild(folder,packet.Receipt.File),packet.Receipt.Sha256),(ObservedChild(folder,packet.Hashes.File),packet.Hashes.Sha256)};
        var artifactPins=Wire.Decode<List<ObservedPin>>(Encoding.UTF8.GetString(ObservedFile(ObservedChild(folder,packet.Hashes.File),65536)).TrimStart('\ufeff'));
        Wire.Require(artifactPins.Count<=512,"Demasiados artefactos para candidato condicionado.");
        pins.AddRange(artifactPins.Select(p=>(ObservedChild(folder,p.File.Replace('\\','/')),p.Sha256)));
        pins.AddRange(snapshot.Entries.Where(e=>!e.IsDirectory&&e.State==EntryState.Incluida).Select(e=>(ObservedChild(snapshot.Root,e.Path),e.Sha256!)));
        return new(ObservedSha(bytes),receipt!,dossier,seal,candidates,fingerprint,pins);
    }
    public ObservedRuleAdmission RegisterObservedRuleCandidates(string snapshotId,long generation,string packetFile,CancellationToken cancellation=default)
    {
        var draft=BuildObservedRules(snapshotId,generation,packetFile,cancellation);ObservedRulesBeforePublish?.Invoke();
        var save=false;return _store.Update(s=>{
            cancellation.ThrowIfCancellationRequested();var d=s.RuleIngestionDossiers![draft.Dossier.Id];RequireCurrentRuleIngestion(s,d);
            Wire.Require(d.Generation==generation&&Wire.Hash(Wire.Encode(d))==draft.DossierSeal,"Productor condicionado obsoleto.");
            CheckObservedInputs(draft,cancellation);
            var id=ObservedRuleContract.Id(d.Id,draft.DossierSeal,draft.PacketSha);
            s.ObservedRuleAdmissions??=new(StringComparer.Ordinal);if(s.ObservedRuleAdmissions.TryGetValue(id,out var prior))return prior;
            var candidates=new List<ConditionedRuleCandidate>();
            foreach(var (form,activations) in draft.Candidates){
                RuleCandidateCitation Cite(AblAccumulatorClause clause){var c=clause.Citation;var e=AddEvidenceInState(s,snapshotId,c.UnitPath,new(clause.Offset,clause.Length,null),Support.Extraido,"Cláusula de candidato condicionado; no regla general",null,ObservedRuleContract.Version);return new(e.Id,c.UnitPath,c.SourceSha256,clause.Offset,clause.Length,c.RangeSha256,c.Quote);}
                candidates.Add(new(Wire.Id("source-accumulator/1",snapshotId,d.ProfileId,generation.ToString(CultureInfo.InvariantCulture),form.Body.Citation.UnitPath,form.Body.Citation.RangeSha256),
                    "ParentKeyFieldAccumulator","CandidatoCondicionado","Desconocido",
                    new("Extraido",form.Selection.Citation.Quote,[Cite(form.Selection)]),
                    new("Extraido",form.Addition.Citation.Quote+" "+form.Effect.Citation.Quote,[Cite(form.Addition),Cite(form.Effect)]),
                    new("Extraido","Sólo cuerpo "+form.Routine+" de "+form.Body.Citation.UnitPath+"; perfil "+d.ProfileId+". No se acredita orden/activación general.",[Cite(form.Body)]),
                    new("Desconocido","Validez de negocio, excepciones y otros caminos no acreditados.",[]),activations,
                    ["BusinessConceptUnknown","GeneralActivationUnknown","ExceptionsUnknown","KnownDevelopmentCaseNotHeldOut"]));
            }
            var a=new ObservedRuleAdmission(id,ObservedRuleContract.Version,d.Id,draft.DossierSeal,snapshotId,d.ProfileId,generation,draft.PacketSha,draft.ReceiptSha,draft.Fingerprint,
                "Partial",candidates,["ConditionalObservedCandidateOnly","StaticDossierUnchanged",candidates.Count==0?"NoObservedActivationInCapturedScope":"BusinessConceptUnknown"],s.Revision+1);
            cancellation.ThrowIfCancellationRequested();a=a with{SealSha256=ObservedRuleContract.Content(a)};s.ObservedRuleAdmissions.Add(id,a);save=true;return a;
        },_=>save);
    }
    public List<ObservedRuleAdmission> ObservedRules(string dossierId)=>_store.Read(s=>{
        var d=s.RuleIngestionDossiers?.GetValueOrDefault(dossierId);Wire.Require(d is not null,"Expediente inexistente.");RequireCurrentRuleIngestion(s,d!);
        return (s.ObservedRuleAdmissions?.Values??Enumerable.Empty<ObservedRuleAdmission>()).Where(a=>a.DossierId==dossierId).OrderBy(a=>a.CreatedRevision).ToList();
    });
    public ObservedRuleAdmission ReadObservedRules(string id,string packetFile,CancellationToken cancellation=default)
    {
        var a=_store.Read(s=>{var value=s.ObservedRuleAdmissions?.GetValueOrDefault(id);Wire.Require(value is not null,"Registro condicionado inexistente.");RequireCurrentRuleIngestion(s,s.RuleIngestionDossiers![value!.DossierId]);return value;});
        var draft=BuildObservedRules(a.SnapshotId,a.Generation,packetFile,cancellation);
        CheckObservedInputs(draft,cancellation);
        Wire.Require(a.PacketSha256==draft.PacketSha&&a.ReceiptSha256==draft.ReceiptSha&&a.DossierSealSha256==draft.DossierSeal&&a.ProofSha256==draft.Fingerprint,"Registro no coincide con evidencia vigente.");
        Wire.Require(a.Candidates.Count==draft.Candidates.Count&&a.Candidates.All(c=>draft.Candidates.Any(x=>x.Form.Body.Citation.UnitPath==c.Scope.Citations[0].UnitPath
            &&x.Form.Body.Citation.RangeSha256==c.Scope.Citations[0].RangeSha256&&Wire.Encode(x.Activations)==Wire.Encode(c.Activations))),"Activaciones guardadas ajenas a la evidencia admitida.");
        var ids=a.Candidates.SelectMany(ObservedRuleContract.Citations).Select(c=>c.EvidenceId).Distinct().ToList();
        if(ids.Count>0){var snapshot=GetSnapshot(a.SnapshotId);var read=ReadAblEvidenceBatch(snapshot.SourceId,snapshot.Root,snapshot.Id,ids,cancellation).ToDictionary(x=>x.Evidence.Id);
            Wire.Require(a.Candidates.SelectMany(ObservedRuleContract.Citations).All(c=>read.TryGetValue(c.EvidenceId,out var e)&&e.Text==c.Text&&e.RangeSha256==c.RangeSha256),"Citas de candidato no disponibles.");}
        return _store.Read(s=>{RequireCurrentRuleIngestion(s,s.RuleIngestionDossiers![a.DossierId]);return s.ObservedRuleAdmissions![id];});
    }
}
