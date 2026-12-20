using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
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
