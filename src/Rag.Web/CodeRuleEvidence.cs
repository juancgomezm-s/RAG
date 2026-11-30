using System.Security.Cryptography;
using Rag.Core;
namespace Rag.Web;
internal sealed record CodeScreenSelection(string SourceId,int Configuration,string SnapshotId,long Generation,
    string ProfileId,string UnitPath,string ScreenId,string ApplicationId,string ApplicationVersion)
{
    internal bool Valid()=>SourceId is {Length:>0 and <=64}&&Configuration>0&&Generation>0
        &&SnapshotId is {Length:64}&&SnapshotId.All(char.IsAsciiHexDigit)&&ProfileId is {Length:64}&&ProfileId.All(char.IsAsciiHexDigit)
        &&UnitPath is not null&&Paths.SafeRelative(UnitPath)&&UnitPath.EndsWith(".json",StringComparison.OrdinalIgnoreCase)
        &&new[]{ScreenId,ApplicationId,ApplicationVersion}.All(s=>s is {Length:>0 and <=120}&&!s.Any(char.IsControl));
}
internal sealed record CodeScreenEvidence(string Id,string SourceId,string SnapshotId,long Generation,string ProfileId,
    string UnitPath,string ApplicationId,string ApplicationVersion,string ScreenId,string ScreenName,string MenuName,
    string Quote,string SourceSha256,int ByteLength);


internal sealed record CodeRuleCitation(string UnitPath,string Quote,string SourceSha256,long ByteOffset,long ByteLength,string RangeSha256,string? EvidenceUrl=null);
internal sealed record CodeRuleStage(string Relation,string Support,List<CodeRuleCitation> Citations,AblObservedCall? Observation=null);
internal sealed record CodeRulePathReport(string State,string SourceId,string SnapshotId,long Generation,string ProfileId,List<CodeRuleStage> Stages,List<string> Gaps,List<string> StaticAlternatives,string RuntimeState,string? RunId){
 public string Coverage {get;init;}="Complete local extracts only; no complete global data/control map is claimed.";
 public string? ResolvedMenuName {get;init;}
}
internal sealed partial class CodeWorkbench {
    private byte[] ReadPinnedBusinessSource(Snapshot snapshot,string unit,CancellationToken token,int maxBytes=16384)
    {
        token.ThrowIfCancellationRequested();
        var entry=snapshot.Entries.SingleOrDefault(e=>e.Path==unit&&e.State==EntryState.Incluida&&!e.IsDirectory);
        Wire.Require(entry is {Sha256:not null,Bytes:>0}&&entry.Bytes<=maxBytes,"Evidencia no disponible.");
        var file=Path.Combine(snapshot.Root,unit);Paths.NoLinks(file);
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        Wire.Require(input.Length==entry!.Bytes,"Evidencia no disponible.");
        var bytes=new byte[checked((int)input.Length)];input.ReadExactly(bytes);
        Wire.Require(Convert.ToHexStringLower(SHA256.HashData(bytes))==entry.Sha256,"Evidencia no disponible.");
        token.ThrowIfCancellationRequested();return bytes;
    }
}
