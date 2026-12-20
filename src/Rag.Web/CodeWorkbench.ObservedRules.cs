using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object SourceMeaning(string snapshotId,long generation,string dossierId,string profileId,string? packageId,string? question,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var selected=LineageScope(snapshotId,generation,configuration);Wire.Require(profileId==selected.Snapshot.Profile.Fingerprint,"Perfil cambiado.");
        var d=_workspace!.ReadRuleIngestion(dossierId);Wire.Require(d.SnapshotId==snapshotId&&d.Generation==generation&&d.ProfileId==profileId,"Expediente de otro ámbito.");
        var result=_workspace.SourceMeaning(dossierId,packageId,question,cancellation);_=LineageScope(snapshotId,generation,configuration);return result;
    }
    public object ObservedHypotheses(string snapshotId,long generation,string dossierId,string profileId,string admissionId,string? packageId,string? question,string? packetFile,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        _=ObservedRules(snapshotId,generation,dossierId,profileId,admissionId,packetFile,configuration,cancellation);
        var packages=_workspace!.ObservedHypotheses(admissionId);
        object result;
        if(packageId is null){Wire.Require(question is null,"La pregunta requiere un expediente congelado.");result=new{packages};}
        else{Wire.Require(packages.Any(p=>p.Id==packageId)&&question is not null,"Paquete de otro registro o pregunta ausente.");result=_workspace.RetrieveObservedHypothesis(packageId,packetFile!,question!,cancellation);}
        _=LineageScope(snapshotId,generation,configuration);return result;
    }
    public object ObservedRules(string snapshotId,long generation,string dossierId,string profileId,string? admissionId,string? packetFile,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var selected=LineageScope(snapshotId,generation,configuration);
        Wire.Require(profileId==selected.Snapshot.Profile.Fingerprint,"Perfil del registro condicionado cambiado.");
        var d=_workspace!.ReadRuleIngestion(dossierId);
        Wire.Require(d.SnapshotId==snapshotId&&d.Generation==generation&&d.ProfileId==profileId,"Registro de otro expediente.");
        object result;
        if(admissionId is null){var rows=_workspace.ObservedRules(dossierId);result=new{snapshotId,generation,profileId,dossierId,readOnly=true,total=rows.Count,
            items=rows.Take(32).Select(a=>new{a.Id,a.State,candidates=a.Candidates.Count,a.CreatedRevision}),truncated=rows.Count>32};}
        else {Wire.Require(packetFile is not null,"Falta evidencia runtime configurada por el operador; no se entrega el candidato guardado sin revalidar.");
            var admission=_workspace.ReadObservedRules(admissionId,packetFile!,cancellation);
            Wire.Require(admission.DossierId==dossierId&&admission.SnapshotId==snapshotId&&admission.ProfileId==profileId&&admission.Generation==generation,"Registro de otro ámbito.");result=admission;}
        _=LineageScope(snapshotId,generation,configuration);return result;
    }
}
