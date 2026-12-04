using System.Text;
using T = Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblIncludeRunOrigin(string Kind, string? UnitPath, string? SourceSha256, long? ByteOffset,
    long ByteLength, int? OriginalLine, string AnchorUnitPath, string? EvidenceId);
public sealed record AblIncludeRunGuard(string Branch, string Predicate, List<AblIncludeRunOrigin> Origins);
public sealed record AblIncludeRunName(string ReferenceName, string? TargetUnitPath, string Binding,
    List<AblIncludeRunOrigin> Origins, List<AblIncludeRunGuard> Guards);
public sealed record AblIncludeRunCall(string Id, string Variable, string State, List<AblIncludeRunOrigin> Origins,
    List<AblIncludeRunName> Candidates, List<string> UnknownReasons);
public sealed record AblIncludedRunCandidatesReport(string Version, string SnapshotId, long Generation, string ProfileId,
    string IncludeMapId, string RootPath, bool ScanComplete, List<AblIncludeRunCall> Calls, List<string> BlockReasons,
    bool RuntimeVerified, string ScopeStatement);

public sealed partial class Workspace
{
    // Read-only overlay: deliberately leaves the historical dynamic graph and trace contracts intact.
    public AblIncludedRunCandidatesReport ReadIncludedRunCandidates(string includeMapId, string rootPath, CancellationToken cancellation = default)
    {
        var context = _store.Read(s => { var m = RequireProfileIncludeMap(s,includeMapId); return (Map:m,Snapshot:s.Snapshots[m.SnapshotId]); });
        byte[]? projected = null; IReadOnlyDictionary<string,byte[]> physical = new Dictionary<string,byte[]>();
        var limits = new AblLimits(MaxFileBytes:1024*1024,MaxTokens:25000);
        var control = AnalyzeProfileIncludeControlCore(includeMapId,rootPath,limits,new(MaxNodes:5000,MaxEdges:10000),cancellation,
            (bytes,sources) => { projected=bytes; physical=sources; });
        var calls = new List<AblIncludeRunCall>(); var blocks = new List<string>();
        const string scope = "Nombres literales mencionados en asignaciones anteriores de la misma variable local dentro de una proyección de includes del perfil. " +
            "Candidatos textuales con procedencia; no reaching definitions, valor efectivo, cobertura exhaustiva, camino alcanzable ni selección ejecutada. " +
            "No evalúa IF, SESSION:PARAMETER, orden, llamadas, handles ni efectos. Una ejecución de otra sesión/perfil no resuelve esta incógnita. " +
            "Macros del perfil conservan su marcador, sin inventar líneas originales. El grafo histórico permanece separado; no equivale a PREPROCESS/AVM.";
        AblIncludedRunCandidatesReport Result() => new("abl-include-run-candidates/1",context.Map.SnapshotId,context.Map.Generation,context.Map.ProfileId,
            includeMapId,rootPath,blocks.Count==0,calls,blocks,false,scope);
        if(!control.Complete || projected is null) { blocks.Add("INCLUDE_PROJECTION_OR_CONTROL_INCOMPLETE"); return Result(); }
        if(control.VirtualControl.Nodes.Any(n=>n.Kind is "OpaqueDeclaration" or "Policy" or "Catch" or "Finally"))
        {blocks.Add("POLICY_OR_METADATA_CONTEXT_UNVERIFIED");return Result();}
        var encoding = AblIncludePreprocessingAnalyzer.EncodingFor(context.Snapshot.Profile.EncodingName);
        Wire.Require(encoding is not null,"Codificación no verificable.");
        List<T> tokens=[];List<EvidenceLocation> locations=[];
        var lexical = new AblAnalyzer().AnalyzeProjectedWithTokens(projected,context.Snapshot.Profile.EncodingName,limits,cancellation,
            (t,locate,complete) => { if(complete){tokens=t.ToList();locations=t.Select(x=>locate(x.Start,x.End)).ToList();} });
        if(!lexical.Complete){blocks.Add("PROJECTED_TOKEN_SCAN_INCOMPLETE");return Result();}
        var starts=locations.Select((l,i)=>(l.ByteOffset,i)).ToDictionary(x=>x.ByteOffset,x=>x.i);
        var nodes=control.VirtualControl.Nodes.ToDictionary(n=>n.Id);
        var statements=nodes.Values.Where(n=>n.Kind=="Statement"&&n.Header is not null).OrderBy(n=>n.Header!.ByteOffset).ToList();
        List<int> Parts(AblControlNode n)
        {
            var header=n.Header!; if(!starts.TryGetValue(header.ByteOffset,out var start))return [];
            var result=new List<int>();for(var p=start;p<tokens.Count&&locations[p].ByteOffset<header.ByteOffset+header.ByteLength;p++)
            {if(result.Count>=128)return [];result.Add(p);}return result;
        }
        bool Is(int index,string word)=>tokens[index].Value.Equals(word,StringComparison.OrdinalIgnoreCase);
        bool Name(int index)=>tokens[index].Kind=="word"&&AblDynamicAnalyzer.Simple(tokens[index].Value);
        var originCount=0;var candidateCount=0;
        List<AblIncludeRunOrigin> Origins(EvidenceLocation location)
        {
            var slices=control.MapVirtualRange(location.ByteOffset,location.ByteLength);originCount+=slices.Count;
            if(originCount>2048){blocks.Add("ORIGIN_BUDGET");return [];}
            return slices.Select(s =>
            {
                int? line=null;
                if(s.SourceUnitPath is {} path&&s.SourceByteOffset is {} offset&&physical.TryGetValue(path,out var bytes))
                    line=encoding.GetString(bytes,0,checked((int)offset)).Count(c=>c=='\n')+1;
                return new AblIncludeRunOrigin(s.Kind,s.SourceUnitPath,s.SourceSha256,s.SourceByteOffset,s.VirtualLength,line,
                    s.AnchorUnitPath,s.SourceEvidenceId??s.EvidenceId);
            }).ToList();
        }
        bool Guards(AblControlNode node,out List<AblIncludeRunGuard> guards)
        {
            guards=[];var child=node;var seen=new HashSet<string>();
            while(child.ParentId is {} id)
            {
                if(!seen.Add(id)||!nodes.TryGetValue(id,out var parent)||parent.TransactionDeclared||parent.BlockLabel is not null
                    ||parent.Kind is not("If" or "Block" or "Module"))return false;
                if(parent.Kind=="If")
                {
                    if(parent.Predicate is not {} predicate||child.Role is not("Then" or "Else")||predicate.ByteLength>512)return false;
                    guards.Add(new(child.Role,encoding.GetString(projected,checked((int)predicate.ByteOffset),checked((int)predicate.ByteLength)),Origins(predicate)));
                }
                child=parent;
            }
            return true;
        }
        var parts=statements.ToDictionary(n=>n.Id,Parts);
        foreach(var call in statements.Where(n=>n.Symbol=="RUN"))
        {
            cancellation.ThrowIfCancellationRequested();if(calls.Count>=64){blocks.Add("CALL_BUDGET");break;}
            if(blocks.Count>0)break;
            var p=parts[call.Id];
            if(p.Count is not(6 or 7)||!Is(p[1],"VALUE")||tokens[p[2]].Kind!="("||!Name(p[3])||tokens[p[4]].Kind!=")"
                ||tokens[p[^1]].Kind!="."||p.Count==7&&!Is(p[5],"NO-ERROR"))continue;
            var variable=tokens[p[3]].Value;var candidates=new List<AblIncludeRunName>();var reasons=new List<string>{"STATIC_SELECTION_UNKNOWN","LITERAL_ASSIGNMENTS_NOT_REACHING_DEFINITIONS"};
            var declarations=statements.Where(n=>n.ScopeId==call.ScopeId&&n.Header!.ByteOffset<call.Header!.ByteOffset).Where(n=>
            {var d=parts[n.Id];return d.Count>=3&&Is(d[0],"DEFINE")&&Is(d[1],"VARIABLE")&&Is(d[2],variable);}).ToList();
            bool SupportedDeclaration(){if(declarations.Count!=1)return false;var d=parts[declarations[0].Id];return d.Count is 6 or 7&&Is(d[3],"AS")&&Is(d[4],"CHARACTER")&&tokens[d[^1]].Kind=="."&&(d.Count==6||Is(d[5],"NO-UNDO"));}
            if(call.ScopeId is null||nodes.GetValueOrDefault(call.ScopeId)?.Kind!="Module"||!SupportedDeclaration()||!Guards(call,out _))
                reasons.Add("LOCAL_DECLARATION_OR_CONTEXT_UNVERIFIED");
            else
            {
                var count=0;
                foreach(var a in statements.Where(n=>n.ScopeId==call.ScopeId&&n.Header!.ByteOffset>declarations[0].Header!.ByteOffset&&n.Header.ByteOffset<call.Header!.ByteOffset))
                {
                    if(++count>256){blocks.Add("ASSIGNMENT_SCAN_BUDGET");break;}
                    var x=parts[a.Id];var start=x.Count>0&&Is(x[0],"ASSIGN")?1:0;
                    if(x.Count<start+3||!Is(x[start],variable)||tokens[x[start+1]].Value!="=")continue;
                    if(x.Count!=start+4||tokens[x[^1]].Kind!="."||tokens[x[start+2]].Kind!="string"||!tokens[x[start+2]].Literal||!Guards(a,out var guards))
                    {reasons.Add("OTHER_WRITE_OR_CONTEXT_NOT_EVALUATED");continue;}
                    var value=tokens[x[start+2]].Value;
                    var reference=AblDynamicAnalyzer.Reference(context.Snapshot,new HashSet<string>(),value);
                    if(reference.Kind!="File"){reasons.Add("NAME_OUTSIDE_INVENTORY_SUBSET");continue;}
                    if(++candidateCount>256){blocks.Add("CANDIDATE_BUDGET");break;}
                    var bound=Bind(context.Snapshot,new(AblReferenceKind.RunExternal,reference.Name,locations[x[start+2]],true),
                        context.Snapshot.Entries.Where(e=>!e.IsDirectory&&e.State==EntryState.Incluida).Select(e=>e.Path));
                    candidates.Add(new(value,bound.Target,bound.Binding.ToString(),Origins(locations[x[start+2]]),guards));
                    if(guards.Count>0)reasons.Add("GUARDS_NOT_EVALUATED");
                }
            }
            calls.Add(new(Wire.Id(includeMapId,rootPath,call.Id),variable,"Unknown",Origins(call.Header!),candidates,reasons.Distinct().ToList()));
        }
        // No persistence; re-check activation and bytes before returning citations.
        var refreshed=AnalyzeProfileIncludeControl(includeMapId,rootPath,limits,new(MaxNodes:5000,MaxEdges:10000),cancellation);
        Wire.Require(Wire.Encode(refreshed)==Wire.Encode(control),"Cambiaron fuentes o perfil al leer destinos de includes.");
        if(blocks.Count>0)calls.Clear();return Result();
    }
}
