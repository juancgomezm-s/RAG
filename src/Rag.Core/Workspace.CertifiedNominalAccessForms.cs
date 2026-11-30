using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed partial class Workspace
{
    private sealed record CertifiedNominalAccessForm(string SourcePath,string SourceSha256,string Name,EvidenceLocation NameLocation,EvidenceLocation StatementLocation,string Operation,string Role,string Reason);
    // Certificates describe token positions only. Control supplies boundaries, not execution or valid handle values.
    private static List<CertifiedNominalAccessForm> CertifyNominalAccessForms(AblExpandedNominalReport report,ReadOnlyMemory<byte> bytes,AnalysisProfile profile,AblProjectedControlAnalysis mapper,List<string> blocks,CancellationToken cancellation)
    {
        var forms=new List<CertifiedNominalAccessForm>();
        var control=new AblControlAnalyzer().AnalyzeProjected(bytes,profile.EncodingName,profile,new(MaxFileBytes:1024*1024,MaxTokens:50000),new(MaxNodes:10000,MaxEdges:20000,MaxDepth:128),cancellation);
        if(!control.Complete||control.RemainingTokens!=0){blocks.Add("CERTIFIED_FORM_CONTROL_INCOMPLETE");return forms;}
        var nodes=control.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
        {
            if(!complete||tokens.Any(t=>t.Kind is "directive" or "{" or "}"))return;
            static bool Word(T t,string w)=>t.Kind=="word"&&t.Value.Equals(w,StringComparison.OrdinalIgnoreCase);
            static bool Name(T t)=>t.Kind=="word"&&AblDynamicAnalyzer.Simple(t.Value)&&!t.Value.Contains('.');
            foreach(var node in control.Nodes.Where(n=>!n.Synthetic&&n.Header is not null&&n.Extent is not null))
            {
                cancellation.ThrowIfCancellationRequested();
                var h=node.Header!;var ts=tokens.Where(t=>ContainsTypedRange(h,locate(t.Start,t.End))).ToArray();
                int nameIndex;string operation,role,reason;
                if(node.Kind=="Statement"&&node.Symbol=="ASSIGN"&&node.Extent==h&&ts.Length==14
                    &&Word(ts[0],"ASSIGN")&&Name(ts[1])&&ts[2].Kind=="="&&Name(ts[3])&&ts[4].Kind==":"
                    &&Word(ts[5],"BUFFER-FIELD")&&ts[6].Kind=="("&&ts[7].Kind=="string"&&ts[8].Kind==")"&&ts[9].Kind==":"
                    &&Word(ts[10],"BUFFER-VALUE")&&ts[11].Kind=="("&&ts[12].Kind==")"&&ts[13].Kind==".")
                {nameIndex=1;operation="AssignTarget";role="WriteName";reason="CERTIFIED_ASSIGN_TARGET_ONLY_RHS_HANDLE_AND_EXECUTION_UNKNOWN";}
                else if(node.Kind=="Loop"&&node.Symbol=="FOR"&&ts.Length==9&&Word(ts[0],"FOR")&&Word(ts[1],"EACH")&&Name(ts[2])
                    &&new[]{"NO-LOCK","SHARE-LOCK","EXCLUSIVE-LOCK"}.Any(w=>Word(ts[3],w))&&Word(ts[4],"WHERE")
                    &&ts[5].Kind=="word"&&ts[5].Value.Split('.') is {Length:2} parts&&parts.All(AblDynamicAnalyzer.Simple)
                    &&parts[0].Equals(ts[2].Value,StringComparison.OrdinalIgnoreCase)&&Word(ts[6],"EQ")&&Name(ts[7])&&ts[8].Kind==":")
                {nameIndex=7;operation="For";role="ReadName";reason="CERTIFIED_FOR_PREDICATE_NAME_TERMINAL_COLON_NOT_MEMBER_ACCESS";}
                else continue;
                var owners=report.Scopes.Where(s=>s.Kind=="Method"&&ContainsTypedRange(s.VirtualExtent,node.Extent!)).ToList();if(owners.Count!=1)continue;
                var parent=node;var visited=new HashSet<string>();var owned=false;
                while(parent.ParentId is {} id&&nodes.TryGetValue(id,out parent!))
                {if(!visited.Add(id)||visited.Count>128||parent.Kind is "Catch" or "Finally")break;if(parent.Kind=="Method"){owned=parent.Header==owners[0].VirtualHeader&&node.ScopeId==parent.Id;break;}}
                if(!owned)continue;
                var origins=mapper.MapVirtualRange(h.ByteOffset,h.ByteLength);
                if(origins.Count!=1||origins[0].SourceUnitPath!=report.RootPath||origins[0].SourceEvidenceId is null||origins[0].VirtualLength!=h.ByteLength)continue;
                var o=origins[0];if(o.SourceByteOffset is null||o.SourceSha256 is null)continue;var name=locate(ts[nameIndex].Start,ts[nameIndex].End);var statement=locate(ts[0].Start,ts[^2].End);
                if(forms.Count>=100){forms.Clear();blocks.Add("CERTIFIED_FORM_BUDGET_EXCEEDED");return;}
                forms.Add(new(o.SourceUnitPath!,o.SourceSha256!,ts[nameIndex].Value,
                    new(o.SourceByteOffset.Value+name.ByteOffset-h.ByteOffset,name.ByteLength,null),new(o.SourceByteOffset.Value,statement.ByteLength,null),operation,role,reason));
            }
        });
        if(!lexical.Complete){forms.Clear();blocks.Add("CERTIFIED_FORM_LEXICAL_INCOMPLETE");}return forms;
    }
}
