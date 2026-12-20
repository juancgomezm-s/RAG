using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object RuntimeObservations(string snapshotId,long generation,string? manifestFile,string? runId,CodeSourceRevision? configuration)
    {
        var selected=LineageScope(snapshotId,generation,configuration);
        var report=AblRuntimeObservations.Read(manifestFile,selected.Snapshot,generation,runId,_workspace);
        var ids=_workspace!.DynamicMaps().Where(m=>m.Current&&m.Result.SnapshotId==snapshotId&&m.Result.Generation==generation&&m.Result.ProfileId==report.ProfileId)
            .SelectMany(m=>m.Result.Graph.Resolutions).Select(r=>r.CallEvidenceId).ToHashSet(StringComparer.Ordinal);
        ids.UnionWith(_workspace.AblGraphs().Where(m=>m.Current&&m.Result.SnapshotId==snapshotId&&m.Result.Generation==generation&&m.Result.ProfileId==report.ProfileId)
            .SelectMany(m=>m.Result.Edges).Where(e=>e.Kind==AblReferenceKind.RunExternal).Select(e=>e.EvidenceId));
        var evidence=_workspace.Evidence().Where(e=>ids.Contains(e.Id)&&!e.Obsolete&&e.ProfileId==report.ProfileId&&e.Generation==generation).ToList();
        var result=report with{Runs=report.Runs.Select(run=>run with{Calls=run.Calls.Select(call=>
        {
            if(call.SourceAnchorState is not null && call.OriginalCallerLine is null)return call with{StaticCallEvidenceId=null};
            var originalLine=call.SourceAnchorState is null?call.CallerLine:call.OriginalCallerLine;
            var source=System.IO.File.ReadAllBytes(System.IO.Path.Combine(selected.Snapshot.Root,call.Caller));
            var matches=evidence.Where(e=>e.UnitPath==call.Caller&&e.SnapshotId==snapshotId&&e.Location.ByteOffset>=0&&e.Location.ByteOffset<=source.Length
                &&source.Take((int)e.Location.ByteOffset).Count(b=>b==10)+1==originalLine).Select(e=>e.Id).Distinct().Take(2).ToList();
            return call with{StaticCallEvidenceId=matches.Count==1?matches[0]:null};
        }).ToList()}).ToList()};
        _=LineageScope(snapshotId,generation,configuration);
        return result;
    }
}
