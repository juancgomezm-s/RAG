using System.Security.Cryptography;
using T = Rag.Core.AblAnalyzer.Token;
namespace Rag.Core;

public sealed record AblPersistentCreationCandidate(string ReferenceName,string TargetUnitPath,string SourceSha256,
    string Binding,List<AblIncludeRunOrigin> Origins);
public sealed record AblPersistentRunCall(string Id,string RoutineName,string Receiver,string State,string ArgumentsState,
    List<AblIncludeRunOrigin> Origins,List<AblIncludeRunOrigin> DeclarationOrigins,
    List<AblPersistentCreationCandidate> Candidates,List<string> UnknownReasons);
public sealed record AblPersistentRunReport(string Version,string SnapshotId,long Generation,string ProfileId,string IncludeMapId,
    string RootPath,bool ScanComplete,List<AblPersistentRunCall> Calls,List<string> BlockReasons,bool RuntimeVerified,string ScopeStatement);

public sealed partial class Workspace
{
    // Read-only overlay. It never resolves a dispatch, rewrites a historic graph, or binds DATASET instances.
    public AblPersistentRunReport ReadPersistentRunCandidates(string includeMapId,string rootPath,CancellationToken cancellation=default)
    {
        cancellation.ThrowIfCancellationRequested();
        var context=_store.Read(s=>{var m=RequireProfileIncludeMap(s,includeMapId);return(Map:m,Snapshot:s.Snapshots[m.SnapshotId]);});
        byte[]? bytes=null;IReadOnlyDictionary<string,byte[]> sources=new Dictionary<string,byte[]>();
        var limits=new AblLimits(MaxFileBytes:1024*1024,MaxTokens:25000);
        var control=AnalyzeProfileIncludeControlCore(includeMapId,rootPath,limits,new(MaxNodes:5000,MaxEdges:10000),cancellation,(b,s)=>{bytes=b;sources=s;});
        var calls=new List<AblPersistentRunCall>();var blocks=new List<string>();
        const string scope="Origen candidato de RUN literal IN handle: declaracion local HANDLE NO-UNDO y creacion literal PERSISTENT SET adyacente en el cuerpo principal. " +
            "No prueba identidad runtime, validez del handle, destino ejecutado ni reaching definitions generales. No enlaza argumentos, firmas ni instancias DATASET. " +
            "Reasignacion, alias/escape anterior, otras llamadas, condiciones o contexto fuera del subconjunto conservan Unknown sin destino. El grafo historico no cambia.";
        AblPersistentRunReport Result(){cancellation.ThrowIfCancellationRequested();return new("abl-persistent-run-candidates/1",context.Map.SnapshotId,context.Map.Generation,context.Map.ProfileId,includeMapId,rootPath,blocks.Count==0,calls,blocks,false,scope);}
        if(!control.Complete||bytes is null){blocks.Add("INCLUDE_PROJECTION_OR_CONTROL_INCOMPLETE");return Result();}
        var encoding=AblIncludePreprocessingAnalyzer.EncodingFor(context.Snapshot.Profile.EncodingName);Wire.Require(encoding is not null,"Codificacion no verificable.");
        List<T> tokens=[];List<EvidenceLocation> locations=[];
        var lex=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,context.Snapshot.Profile.EncodingName,limits,cancellation,(t,l,complete)=>{if(complete){tokens=t.ToList();locations=t.Select(x=>l(x.Start,x.End)).ToList();}});
        if(!lex.Complete){blocks.Add("PROJECTED_TOKEN_SCAN_INCOMPLETE");return Result();}
        var starts=locations.Select((l,i)=>(l.ByteOffset,i)).ToDictionary(x=>x.ByteOffset,x=>x.i);
        var nodes=control.VirtualControl.Nodes.ToDictionary(n=>n.Id);
        var statements=nodes.Values.Where(n=>n.Kind=="Statement"&&n.Header is not null).OrderBy(n=>n.Header!.ByteOffset).ToList();
        bool Is(int i,string word)=>tokens[i].Kind=="word"&&tokens[i].Value.Equals(word,StringComparison.OrdinalIgnoreCase);
        bool Name(int i)=>tokens[i].Kind=="word"&&tokens[i].Value.All(char.IsAscii)&&AblDynamicAnalyzer.Simple(tokens[i].Value)&&!tokens[i].Value.Contains('.');
        List<int> Parts(AblControlNode n){if(!starts.TryGetValue(n.Header!.ByteOffset,out var start))return [];var p=new List<int>();for(var i=start;i<tokens.Count&&locations[i].ByteOffset<n.Header.ByteOffset+n.Header.ByteLength;i++){if(p.Count>=256)return [];p.Add(i);}return p;}
        var parts=statements.ToDictionary(n=>n.Id,Parts);var originCount=0;
        List<AblIncludeRunOrigin> Origins(EvidenceLocation range){var slices=control.MapVirtualRange(range.ByteOffset,range.ByteLength);originCount+=slices.Count;if(originCount>2048){blocks.Add("ORIGIN_BUDGET");return [];}
            return slices.Select(s=>{int? line=null;if(s.SourceUnitPath is {} path&&s.SourceByteOffset is {} offset&&sources.TryGetValue(path,out var physical))line=encoding.GetString(physical,0,checked((int)offset)).Count(c=>c=='\n')+1;return new AblIncludeRunOrigin(s.Kind,s.SourceUnitPath,s.SourceSha256,s.SourceByteOffset,s.VirtualLength,line,s.AnchorUnitPath,s.SourceEvidenceId??s.EvidenceId);}).ToList();}
        static bool Physical(List<AblIncludeRunOrigin> origins)=>origins.Count==1&&origins[0].UnitPath is not null&&origins[0].ByteOffset is not null&&origins[0].SourceSha256 is not null&&origins[0].EvidenceId is not null;
        var targets=new Dictionary<string,InventoryEntry>(StringComparer.Ordinal);long targetBytes=0;
        bool TargetIntact(InventoryEntry entry)
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                var path=Path.Combine(context.Snapshot.Root,entry.Path);Paths.NoLinks(path);var info=new FileInfo(path);
                if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0)return false;
                using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                return file.Length==entry.Bytes&&Convert.ToHexStringLower(SHA256.HashData(file))==entry.Sha256;
            }
            catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        foreach(var call in statements.Where(n=>n.Symbol=="RUN"))
        {
            cancellation.ThrowIfCancellationRequested();var p=parts[call.Id];
            if(p.Count<5||!Is(p[0],"RUN")||!Name(p[1])||!Is(p[2],"IN")||!Name(p[3])||tokens[p[^1]].Kind!=".")continue;
            if(calls.Count>=64){blocks.Add("CALL_BUDGET");break;}
            var receiver=tokens[p[3]].Value;var reasons=new List<string>{"HANDLE_RUNTIME_IDENTITY_UNKNOWN","RUN_ARGUMENTS_NOT_ANALYZED"};
            var origins=Origins(call.Header!);var declarations=new List<AblIncludeRunOrigin>();var candidates=new List<AblPersistentCreationCandidate>();
            var module=call.ScopeId is {} id?nodes.GetValueOrDefault(id):null;
            if(module?.Kind!="Module"||call.ParentId!=module.Id||!Physical(origins))reasons.Add("MAIN_CALL_OR_PHYSICAL_ORIGIN_UNVERIFIED");
            else if(nodes.Values.Any(n=>n.Header!.ByteOffset<call.Header!.ByteOffset&&n.Kind is "EventRegion" or "Policy" or "Catch" or "Finally" or "OpaqueDeclaration" or "OpaqueInclude"))reasons.Add("PREFIX_CONTEXT_UNVERIFIED");
            else
            {
                var decls=statements.Where(n=>{var q=parts[n.Id];return q.Count>=3&&Is(q[0],"DEFINE")&&Is(q[1],"VARIABLE")&&Is(q[2],receiver);}).ToList();
                var initializers=statements.Where(n=>{var q=parts[n.Id];return n.Header!.ByteOffset<call.Header!.ByteOffset&&q.Count==6&&Is(q[0],"RUN")&&Is(q[2],"PERSISTENT")&&Is(q[3],"SET")&&Is(q[4],receiver)&&tokens[q[5]].Kind==".";}).ToList();
                var d=decls.Count==1?parts[decls[0].Id]:[];
                if(decls.Count!=1||d.Count!=7||!Is(d[3],"AS")||!Is(d[4],"HANDLE")||!Is(d[5],"NO-UNDO")||tokens[d[6]].Kind!="."||decls[0].ParentId!=module.Id||decls[0].Header!.ByteOffset>=call.Header!.ByteOffset)reasons.Add("LOCAL_HANDLE_DECLARATION_UNVERIFIED");
                else if(initializers.Count!=1)reasons.Add("PERSISTENT_CREATION_NOT_UNIQUE");
                else
                {
                    var init=initializers[0];var q=parts[init.Id];var original=Origins(init.Header!);declarations=Origins(decls[0].Header!);
                    var otherUse=tokens.Select((t,i)=>(t,i)).Any(x=>Is(x.i,receiver)&&locations[x.i].ByteOffset<call.Header!.ByteOffset&&x.i!=d[2]&&x.i!=q[4]);
                    var previous=statements.LastOrDefault(n=>n.Header!.ByteOffset<call.Header!.ByteOffset);
                    if(otherUse)reasons.Add("HANDLE_OTHER_USE_ALIAS_WRITE_OR_ESCAPE");
                    else if(init.ParentId!=module.Id||init.Header!.ByteOffset<=decls[0].Header!.ByteOffset||previous?.Id!=init.Id)reasons.Add("CREATION_NOT_ADJACENT_IN_MAIN");
                    else if(!Physical(original)||!Physical(declarations)||tokens[q[1]].Kind is not("word" or "string")||tokens[q[1]].Kind=="string"&&!tokens[q[1]].Literal)reasons.Add("CREATION_OR_DECLARATION_NOT_LITERAL_PHYSICAL");
                    else
                    {
                        var name=tokens[q[1]].Value;var reference=AblDynamicAnalyzer.Reference(context.Snapshot,new HashSet<string>(),name);
                        var bound=reference.Kind=="File"?Bind(context.Snapshot,new(AblReferenceKind.RunExternal,reference.Name,locations[q[1]],false),context.Snapshot.Entries.Where(e=>e.State==EntryState.Incluida&&!e.IsDirectory).Select(e=>e.Path)):(null,AblBinding.Unsupported);
                        var entry=bound.Item1 is {} target?context.Snapshot.Entries.SingleOrDefault(e=>e.Path==target):null;
                        if(entry is null||bound.Item2!=AblBinding.CandidateInInventory||entry.Bytes is not(>0 and <=1024*1024)||entry.Sha256 is null)reasons.Add("TARGET_OUTSIDE_VERIFIABLE_INVENTORY");
                        else
                        {
                            if(!targets.ContainsKey(entry.Path)){targetBytes+=entry.Bytes.Value;if(targets.Count>=16||targetBytes>8*1024*1024){blocks.Add("TARGET_BYTE_OR_COUNT_BUDGET");break;}targets.Add(entry.Path,entry);}
                            if(!TargetIntact(entry))throw new InvalidOperationException("Cambio la fuente del candidato persistente.");
                            candidates.Add(new(name,entry.Path,entry.Sha256,"PersistentCreationCandidate",original));
                        }
                    }
                }
            }
            calls.Add(new(Wire.Id(includeMapId,rootPath,call.Id),tokens[p[1]].Value,receiver,"Unknown","NotAnalyzed",origins,declarations,candidates,reasons));
        }
        var refreshed=AnalyzeProfileIncludeControl(includeMapId,rootPath,limits,new(MaxNodes:5000,MaxEdges:10000),cancellation);
        Wire.Require(Wire.Encode(refreshed)==Wire.Encode(control),"Cambio fuente/perfil al leer origen persistente.");
        foreach(var entry in targets.Values)Wire.Require(TargetIntact(entry),"Cambio el candidato persistente al confirmar lectura.");
        if(blocks.Count>0)calls.Clear();return Result();
    }
}
