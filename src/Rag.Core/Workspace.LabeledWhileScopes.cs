using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblLabeledWhileCertificate(string RoutineId,string Label,string ControlNodeId,EvidenceLocation VirtualLabel,
    EvidenceLocation VirtualHeader,EvidenceLocation VirtualExtent,List<AblProjectedControlOriginSlice> Origins);
public sealed partial class Workspace
{
    public const string ExpandedLabeledWhileVersion="abl-expanded-nominal-scopes/6";
    public AblExpandedNominalReport ReadExpandedLabeledWhileScopes(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        =>ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation,extended:true,terminalFinally:true,labeledWhile:true);
    private static List<AblLabeledWhileCertificate> CertifyLabeledWhile(ReadOnlyMemory<byte> bytes,AnalysisProfile profile,AblStructureDraft structure,AblProjectedControlAnalysis mapper,CancellationToken cancellation)
    {
        var result=new List<AblLabeledWhileCertificate>();if(!structure.Complete)return result;
        var control=new AblControlAnalyzer().AnalyzeProjected(bytes,profile.EncodingName,profile,new(MaxFileBytes:1024*1024,MaxTokens:50000),new(MaxNodes:10000,MaxEdges:20000,MaxDepth:128),cancellation);
        if(!control.Complete||control.RemainingTokens!=0)return result;
        var byId=control.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
        {
            if(!complete||tokens.Any(t=>t.Kind is "directive" or "{" or "}"))return;static bool Is(T t,string w)=>t.Kind=="word"&&t.Value.Equals(w,StringComparison.OrdinalIgnoreCase);
            static bool Name(T t)=>t.Kind=="word"&&t.Value.Length is >0 and <=1024&&(char.IsLetter(t.Value[0])||t.Value[0]=='_')&&t.Value.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-');
            foreach(var diagnostic in structure.Diagnostics.Where(d=>d.Code=="STRUCT_LABEL"&&d.Location is not null))
            {
                cancellation.ThrowIfCancellationRequested();if(result.Count>=100)return;var label=diagnostic.Location!;
                var matches=control.Nodes.Where(n=>n.Kind=="Loop"&&n.Symbol=="DO"&&!n.Synthetic&&n.BlockLabel is not null&&n.Header is not null&&n.Extent is not null&&n.Header.ByteOffset==label.ByteOffset).ToList();
                if(matches.Count!=1)continue;var node=matches[0];var h=node.Header!;var extent=node.Extent!;
                var ht=tokens.Where(t=>ContainsTypedRange(h,locate(t.Start,t.End))).ToArray();
                if(ht.Length!=6||!Name(ht[0])||ht[1].Kind!=":"||!Is(ht[2],"DO")||!Is(ht[3],"WHILE")||!Name(ht[4])||ht[5].Kind!=":"||locate(ht[0].Start,ht[1].End)!=label||ht[0].Value!=node.BlockLabel)continue;
                var owners=structure.Routines.Where(r=>r.Kind==AblRoutineKind.Method&&r.Closed&&r.Body is not null&&ContainsTypedRange(r.Body,extent)).ToList();if(owners.Count!=1)continue;var owner=owners[0];
                var ancestry=new HashSet<string>(StringComparer.Ordinal);var parent=node;var found=false;
                while(parent.ParentId is {} id&&byId.TryGetValue(id,out parent!))
                {if(!ancestry.Add(id)||ancestry.Count>128)break;if(parent.Kind=="Method"){found=parent.Header==owner.Header;break;}}
                if(!found||control.Nodes.Count(n=>n.BlockLabel is not null&&n.ScopeId==node.ScopeId&&n.BlockLabel.Equals(node.BlockLabel,StringComparison.OrdinalIgnoreCase))!=1)continue;
                var slices=mapper.MapVirtualRange(extent.ByteOffset,extent.ByteLength);if(slices.Count==0||slices.Sum(o=>o.VirtualLength)!=extent.ByteLength)continue;
                result.Add(new(owner.Id,node.BlockLabel!,node.Id,label,h,extent,slices));
            }
        });
        if(!lexical.Complete)result.Clear();return result;
    }
}

