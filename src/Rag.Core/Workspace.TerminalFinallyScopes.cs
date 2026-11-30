using T=Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;
public sealed record AblTerminalFinallyCertificate(string RoutineId,EvidenceLocation VirtualHeader,EvidenceLocation VirtualExtent,
    EvidenceLocation VirtualRoutineEnd,int CleanupStatements,List<AblProjectedControlOriginSlice> Origins);
public sealed partial class Workspace
{
    public const string ExpandedTerminalFinallyVersion="abl-expanded-nominal-scopes/5";
    public AblExpandedNominalReport ReadExpandedTerminalFinallyScopes(string structureResultId,string dataResultId,string includeMapId,CancellationToken cancellation=default)
        =>ReadExpandedNominalScopesCore(structureResultId,dataResultId,includeMapId,true,cancellation,extended:true,terminalFinally:true);
    private static List<AblTerminalFinallyCertificate> CertifyTerminalFinally(ReadOnlyMemory<byte> bytes,AnalysisProfile profile,
        AblStructureDraft structure,AblProjectedControlAnalysis mapper,CancellationToken cancellation)
    {
        var result=new List<AblTerminalFinallyCertificate>();
        if(!structure.Complete)return result;
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,new(MaxFileBytes:1024*1024,MaxTokens:50000),cancellation,(tokens,locate,complete)=>
        {
            if(!complete)return;
            static bool Is(T t,string value)=>t.Kind=="word"&&t.Value.Equals(value,StringComparison.OrdinalIgnoreCase);
            static bool Name(T t)=>t.Kind=="word"&&t.Value.Length is >0 and <=1024&&(char.IsLetter(t.Value[0])||t.Value[0]=='_')&&t.Value.All(c=>char.IsLetterOrDigit(c)||c is '_' or '-');
            foreach(var diagnostic in structure.Diagnostics.Where(d=>d.Code=="STRUCT_FINALLY"&&d.Location is not null))
            {
                cancellation.ThrowIfCancellationRequested();if(result.Count>=100)return;
                var header=diagnostic.Location!;
                var owners=structure.Routines.Where(r=>r.Kind==AblRoutineKind.Method&&r.Closed&&r.Body is not null&&ContainsTypedRange(r.Body,header)).ToList();
                if(owners.Count!=1)continue;var routine=owners[0];var body=routine.Body!;
                var bodyTokens=tokens.Where(t=>ContainsTypedRange(body,locate(t.Start,t.End))).ToArray();
                if(bodyTokens.Count(t=>Is(t,"FINALLY"))!=2||bodyTokens.Any(t=>Is(t,"CATCH")))continue;
                var start=Array.FindIndex(bodyTokens,t=>locate(t.Start,t.End).ByteOffset==header.ByteOffset);
                if(start<0||start+1>=bodyTokens.Length||!Is(bodyTokens[start],"FINALLY")||bodyTokens[start+1].Kind!=":"
                    ||locate(bodyTokens[start].Start,bodyTokens[start+1].End)!=header)continue;
                var p=start+2;var cleanup=0;
                while(p<bodyTokens.Length&&!Is(bodyTokens[p],"END"))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(p+4<bodyTokens.Length&&Is(bodyTokens[p],"DELETE")&&Is(bodyTokens[p+1],"OBJECT")&&Name(bodyTokens[p+2])&&Is(bodyTokens[p+3],"NO-ERROR")&&bodyTokens[p+4].Kind==".")p+=5;
                    else if(p+6<bodyTokens.Length&&Name(bodyTokens[p])&&bodyTokens[p+1].Kind==":"&&Is(bodyTokens[p+2],"QUERY-CLOSE")&&bodyTokens[p+3].Kind=="("&&bodyTokens[p+4].Kind==")"&&Is(bodyTokens[p+5],"NO-ERROR")&&bodyTokens[p+6].Kind==".")p+=7;
                    else break;
                    if(++cleanup>100){cleanup=0;break;}
                }
                if(cleanup==0||p+6!=bodyTokens.Length||!Is(bodyTokens[p],"END")||!Is(bodyTokens[p+1],"FINALLY")||bodyTokens[p+2].Kind!="."
                    ||!Is(bodyTokens[p+3],"END")||!Is(bodyTokens[p+4],"METHOD")||bodyTokens[p+5].Kind!=".")continue;
                var extent=locate(bodyTokens[start].Start,bodyTokens[p+2].End);var end=locate(bodyTokens[p+3].Start,bodyTokens[p+5].End);
                if(end.ByteOffset+end.ByteLength!=body.ByteOffset+body.ByteLength)continue;
                var origins=mapper.MapVirtualRange(extent.ByteOffset,extent.ByteLength);
                if(origins.Count==0||origins.Sum(o=>o.VirtualLength)!=extent.ByteLength)continue;
                result.Add(new(routine.Id,header,extent,end,cleanup,origins));
            }
        });
        if(!lexical.Complete)result.Clear();return result;
    }
}
