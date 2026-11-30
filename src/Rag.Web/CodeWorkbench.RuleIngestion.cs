using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object IngestionDossiers(string snapshotId,long generation,CodeSourceRevision? configuration)
    {
        var selected=LineageScope(snapshotId,generation,configuration);
        var rows=_workspace!.RuleIngestionDossiers(snapshotId);
        return new {snapshotId,generation,profileId=selected.Snapshot.Profile.Fingerprint,total=rows.Count,
            items=rows.Take(100).Select(d=>new{d.Id,d.Version,d.State,d.CreatedRevision,candidates=d.Report?.Candidates.Count}),
            truncated=rows.Count>100,readOnly=true};
    }
    public RuleIngestionDossier IngestionDossier(string snapshotId,long generation,string dossierId,string profileId,CodeSourceRevision? configuration)
    {
        var selected=LineageScope(snapshotId,generation,configuration);
        Wire.Require(profileId==selected.Snapshot.Profile.Fingerprint,"Perfil del expediente cambiado.");
        var d=_workspace!.ReadRuleIngestion(dossierId);
        Wire.Require(d.SnapshotId==snapshotId&&d.ProfileId==profileId&&d.Generation==generation,"Expediente ajeno a la revisión.");
        return d;
    }
}
