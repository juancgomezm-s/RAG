using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object QueryObservations(string snapshotId, long generation, string? manifest, string? captureId, CodeSourceRevision? configuration)
    {
        var selected = LineageScope(snapshotId, generation, configuration);
        return AblQueryObservations.Read(manifest, selected.Snapshot, generation, captureId,_workspace);
    }
    public object QueryObservationEvidence(string snapshotId, long generation, string? manifest, string captureId, string kind, string expectedCaptureKey, CodeSourceRevision? configuration)
    {
        var selected = LineageScope(snapshotId, generation, configuration);
        Wire.Require(manifest is not null, "No hay expediente QryInfo configurado.");
        var capture=AblQueryObservations.Read(manifest,selected.Snapshot,generation,captureId,_workspace).Captures.Single();
        var q = AblQueryObservations.Evidence(manifest, selected.Snapshot, generation, captureId, kind, expectedCaptureKey,_workspace);
        var text=kind=="trace"?System.Text.RegularExpressions.Regex.Replace(q.Text,@"(?:[A-Za-z]:\\|\\\\)[^\s\r\n]+","[ruta local omitida]",System.Text.RegularExpressions.RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)):q.Text;
        var redacted=text!=q.Text;
        return new CodeEvidenceView(Wire.Id(snapshotId, captureId, kind), SourceId, snapshotId, q.UnitPath,
            q.ByteOffset, q.ByteLength, text, q.RangeSha256, q.SourceSha256, false,
            selected.Snapshot.Profile.Fingerprint, configuration!.Profile.Fingerprint, true, true){QueryNativeProfileState=capture.EffectiveProfile?.State??"NotCaptured",QueryNativeProfileId=capture.EffectiveProfile?.Id,DisplayRedacted=redacted?true:null,DisplaySha256=redacted?Wire.Hash(text):null};
    }
}
