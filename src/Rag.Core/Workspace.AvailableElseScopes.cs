using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblAvailableElseCertificate(string RoutineId,string BufferName,string ProjectedIfId,EvidenceLocation VirtualIfHeader,
    EvidenceLocation VirtualThen,EvidenceLocation VirtualElse,EvidenceLocation VirtualExtent,List<AblProjectedControlOriginSlice> Origins);
public sealed partial class Workspace
{
    public const string ExpandedAvailableElseVersion="abl-expanded-nominal-scopes/7";
    public AblExpandedNominalReport ReadExpandedAvailableElseScopes(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        =>ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation,extended:true,terminalFinally:true,labeledWhile:true,availableElse:true);
    private static List<AblAvailableElseCertificate> CertifyAvailableElse(ReadOnlyMemory<byte> bytes,AnalysisProfile profile,AblStructureDraft structure,AblProjectedControlAnalysis mapper,CancellationToken cancellation)
    {
        var result=new List<AblAvailableElseCertificate>();if(!structure.Complete)return result;
        var control=new AblControlAnalyzer().AnalyzeProjected(bytes,profile.EncodingName,profile,new(MaxFileBytes:1024*1024,MaxTokens:50000),new(MaxNodes:10000,MaxEdges:20000,MaxDepth:128),cancellation);
        if(!control.Complete||control.RemainingTokens!=0)return result;var byId=control.Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
        {
            if(!complete||tokens.Any(t=>t.Kind is "directive" or "{" or "}"))return;
            static bool Is(T t,string value)=>t.Kind=="word"&&t.Value.Equals(value,StringComparison.OrdinalIgnoreCase);
            static bool Name(T t)=>t.Kind=="word"&&t.Value.Length is >0 and <=1024&&(char.IsLetter(t.Value[0])||t.Value[0]=='_')&&t.Value.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-');
            static bool Assignment(T[] s)=>s.Length is >=5 and <=128&&Is(s[0],"ASSIGN")&&s[^1].Kind=="."
                &&s.Select((t,i)=>(t,i)).Any(x=>x.i>1&&x.i<s.Length-2&&x.t.Value=="="&&x.t.Kind!="string")
                &&!s.Skip(1).Any(t=>t.Kind=="."&&t!=s[^1]||new[]{"IF","THEN","ELSE","DEFINE","DO","FOR","REPEAT","END","ASSIGN"}.Any(w=>Is(t,w)));
            T[] In(EvidenceLocation range)=>tokens.Where(t=>ContainsTypedRange(range,locate(t.Start,t.End))).ToArray();
            foreach(var diagnostic in structure.Diagnostics.Where(d=>d.Code=="STRUCT_ELSE_GUARD_UNMODELED"&&d.Location is not null))
            {
                cancellation.ThrowIfCancellationRequested();if(result.Count>=100)return;var dl=diagnostic.Location!;
                var noMatches=control.Nodes.Where(n=>n.Kind=="Statement"&&n.Role=="Else"&&n.Symbol=="ASSIGN"&&n.Header is not null&&n.Extent==n.Header&&ContainsTypedRange(dl,n.Header)).ToList();
                if(noMatches.Count!=1)continue;var no=noMatches[0];if(no.ParentId is null||!byId.TryGetValue(no.ParentId,out var guard)||guard.Kind!="If"||guard.Header is null||guard.Extent is null)continue;
                var yesMatches=control.Nodes.Where(n=>n.ParentId==guard.Id&&n.Role=="Then"&&n.Kind=="Statement"&&n.Symbol=="ASSIGN"&&n.Header is not null&&n.Extent==n.Header).ToList();if(yesMatches.Count!=1)continue;var yes=yesMatches[0];
                var h=In(guard.Header);var yt=In(yes.Header!);var nt=In(no.Header!);var all=In(guard.Extent);
                if(h.Length!=4||!Is(h[0],"IF")||!Is(h[1],"AVAILABLE")||!Name(h[2])||!Is(h[3],"THEN")||!Assignment(yt)||!Assignment(nt)
                    ||all.Length!=h.Length+yt.Length+1+nt.Length||!all.Take(4).SequenceEqual(h)||!all.Skip(4).Take(yt.Length).SequenceEqual(yt)
                    ||!Is(all[4+yt.Length],"ELSE")||!all.Skip(5+yt.Length).SequenceEqual(nt)||locate(all[4+yt.Length].Start,nt[^1].End)!=dl)continue;
                var owners=structure.Routines.Where(r=>r.Kind==AblRoutineKind.Method&&r.Closed&&r.Body is not null&&ContainsTypedRange(r.Body,guard.Extent)).ToList();if(owners.Count!=1)continue;var owner=owners[0];
                if(guard.ParentId is null||!byId.TryGetValue(guard.ParentId,out var parent)||parent.Kind is not ("Method" or "Block" or "Loop"))continue;
                var ancestry=new HashSet<string>(StringComparer.Ordinal);var found=false;
                while(true){if(!ancestry.Add(parent.Id)||ancestry.Count>128||parent.Kind is "Catch" or "Finally")break;if(parent.Kind=="Method"){found=parent.Header==owner.Header&&yes.ScopeId==parent.Id&&no.ScopeId==parent.Id;break;}if(parent.ParentId is null||!byId.TryGetValue(parent.ParentId,out parent!))break;}
                if(!found)continue;var slices=mapper.MapVirtualRange(guard.Extent.ByteOffset,guard.Extent.ByteLength);if(slices.Count==0||slices.Sum(o=>o.VirtualLength)!=guard.Extent.ByteLength)continue;
                result.Add(new(owner.Id,h[2].Value,guard.Id,guard.Header,yes.Header!,dl,guard.Extent,slices));
            }
        });if(!lexical.Complete)result.Clear();return result;
    }
}
