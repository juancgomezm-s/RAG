using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rag.Core;
using Rag.Web;

if (args[0] == "revoke-source")
{
    var r = Path.GetFullPath(args[1]); var config = Wire.Decode<Launch>(File.ReadAllText(Path.Combine(r,"launch.json")));
    new ManagedCodeSources(config.State,config.Scope,null,null,"sports",config.Analysis)
        .Change(new("sports","source","Laboratorio construido",false,config.Profile,1,Guid.NewGuid()),default); return;
}
if (args[0] == "edge")
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
    var r = Path.GetFullPath(args[1]); var config = Wire.Decode<Launch>(File.ReadAllText(Path.Combine(r,"launch.json")));
    var store = new ServiceCredentialStore(config.State);
    var (allowed,a) = store.Issue(new("laboratory-allowed",[new("code:sports","reader"),new("library:qa","reader")],1),"synthetic-test",DateTimeOffset.UtcNow);
    var (denied,d) = store.Issue(new("laboratory-denied",[new("code:other","reader"),new("library:qa","reader")],1),"synthetic-test",DateTimeOffset.UtcNow);
    var policy = Path.Combine(r,"policy.json"); File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
    using var node = new Process { StartInfo = new("node") { UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true } };
    node.StartInfo.ArgumentList.Add(Path.GetFullPath("tests/Rag.Laboratory.Run.Tests/edge.cjs"));node.StartInfo.ArgumentList.Add(r);
    if(args.Length>2)node.StartInfo.ArgumentList.Add(args[2]);
    try { node.Start();await node.StandardInput.WriteAsync(Wire.Encode(new{allowed=a,denied=d,policy}));node.StandardInput.Close();await node.WaitForExitAsync();Environment.ExitCode=node.ExitCode; }
    finally { store.Revoke(allowed.Id,DateTimeOffset.UtcNow);store.Revoke(denied.Id,DateTimeOffset.UtcNow); }
    return;
}
if (args[0] != "suite") throw new Exception("suite OUTPUT [NATIVE_LAB] | edge OUTPUT | revoke-source OUTPUT");
var output = Path.GetFullPath(args[1]); if(Directory.Exists(output))throw new Exception("Fresh output required");Directory.CreateDirectory(output);
var checks = new List<object>();
void Save(string name,object v)=>File.WriteAllText(Path.Combine(output,name),Wire.Encode(v));
void Check(string name,bool pass){checks.Add(new{name,pass});Save("checks.json",checks);Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or ArgumentException or JsonException){return true;}}
string Hash(string p)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));
var input = args.Length > 2 ? Path.GetFullPath(args[2]) : Synthetic(Path.Combine(output,"synthetic-native"));
var receiptFile=Path.Combine(input,"receipt.json");using var receipt=JsonDocument.Parse(File.ReadAllText(receiptFile));var jr=receipt.RootElement;
var scope=Path.Combine(output,"scope");var source=Path.Combine(scope,"source");Directory.CreateDirectory(source);
foreach(var f in Directory.GetFiles(Path.Combine(input,"source"),"*",SearchOption.AllDirectories).Where(p=>new[]{".p",".i"}.Contains(Path.GetExtension(p))))
{var dest=Path.Combine(source,Path.GetRelativePath(Path.Combine(input,"source"),f));Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.Copy(f,dest);}
var capture=Path.Combine(output,"dossier","capture");Directory.CreateDirectory(capture);var folder=Path.GetDirectoryName(capture)!;
File.Copy(receiptFile,Path.Combine(folder,"receipt.json"));File.Copy(Path.Combine(input,"hashes.json"),Path.Combine(folder,"hashes.json"));
foreach(var id in new[]{"lines","empty"})foreach(var name in new[]{id+".trace.log","markers-"+id+".txt"})File.Copy(Path.Combine(input,"capture",name),Path.Combine(capture,name));
foreach(var name in new[]{"main.p.debug","main.p.pre"})File.Copy(Path.Combine(input,"capture",name),Path.Combine(capture,name));
var profile=new AnalysisProfile{Name="Read-only constructed laboratory",LanguageVersion="11.7",EncodingName="utf-8",ProPath=[".","inc"],Defines=new()};
var analysis=Path.Combine(output,"analysis");var workspace=new Workspace(analysis);var snapshot=workspace.Scan(source,"sports",profile,[".p",".i"]).Snapshot;var generation=workspace.InspectAblSnapshot("sports",source,snapshot.Id).Generation;
workspace.RunDynamic("sports",maxTasks:1000);workspace.RunIncludesProfile("sports",maxTasks:1000);
var sources=snapshot.Entries.Where(e=>!e.IsDirectory&&e.Sha256 is not null).Select(e=>new AblRuntimeSource(e.Path,e.Sha256!)).ToList();
AblQueryArtifact Art(string relative)=>new(relative,Hash(Path.Combine(folder,relative)));
var runs=new List<AblRuntimeRun>();var sessions=new List<AblLaboratorySession>();
foreach(var id in new[]{"lines","empty"})
{
    var trace=File.ReadAllBytes(Path.Combine(capture,id+".trace.log"));var text=Encoding.UTF8.GetString(trace);var identity=Regex.Match(text,@"P-(\d+) T-(\d+)");
    runs.Add(new(id,int.Parse(identity.Groups[1].Value),"capture/"+id+".trace.log",Hash(Path.Combine(capture,id+".trace.log")),"capture/markers-"+id+".txt",Hash(Path.Combine(capture,"markers-"+id+".txt"))){EntryUnitPath="main.p"});
    var anchors=Regex.Matches(text,@"4GLTRACE\s+Run\s+[^\r\n]+\[Main Block - main.p @ (\d+)\]").Select(m=>int.Parse(m.Groups[1].Value)).Select(n=>
    {
        var debug=File.ReadAllLines(Path.Combine(capture,"main.p.debug")).Single(l=>Regex.IsMatch(l,@"^\s*"+n+@"\s{3}"));var line=Regex.Replace(debug,@"^\s*\d+\s{3}","");
        var original=File.ReadAllLines(Path.Combine(source,"main.p"));return new AblLaboratoryAnchor("main.p",n,Array.IndexOf(original,line)+1,Art("capture/main.p.debug"),Art("capture/main.p.pre"));
    }).ToList();
    sessions.Add(new(id,int.Parse(identity.Groups[2].Value),AblQueryObservations.ExecutionKey(trace),anchors));
}
var effectivePropath=File.ReadAllLines(Path.Combine(capture,"markers-lines.txt")).Single(l=>l.StartsWith("PROPATH=",StringComparison.Ordinal))[8..];
var native=new AblRuntimeManifest(AblLaboratoryRuns.NativeVersion,true,snapshot.Id,generation,profile.Fingerprint,Path.Combine(jr.GetProperty("root").GetString()!,"source"),effectivePropath,"11.7",sources,runs);
File.WriteAllText(Path.Combine(folder,"native.json"),Wire.Encode(native));
var packet=new AblLaboratoryRunPacket(AblLaboratoryRuns.Version,Art("native.json"),Art("receipt.json"),Art("hashes.json"),sessions);
var file=Path.Combine(folder,"packet.json");void Write(AblLaboratoryRunPacket p)=>File.WriteAllText(file,Wire.Encode(p));Write(packet);
AblRuntimeReport Read(string? id="lines")=>AblRuntimeObservations.Read(file,snapshot,generation,id);
// Red evidence: the unmodified v1 contract still refuses this exact connected capture.
var old=native with{Version="abl-runtime-observations/1",Runs=runs.Select(r=>r with{EntryUnitPath=null}).ToList()};
var oldFile=Path.Combine(folder,"legacy.json");File.WriteAllText(oldFile,Wire.Encode(old));
Check("v1-still-rejects-connected-capture",Reject(()=>AblRuntimeObservations.Read(oldFile,snapshot,generation,"lines")));
if(args.Length==2)
{
    // Constructed legacy control only; never relabel a native connected capture as zero-DB.
    var markerPath=Path.Combine(capture,"markers-lines.txt");var savedMarker=File.ReadAllBytes(markerPath);
    File.WriteAllText(markerPath,Encoding.UTF8.GetString(savedMarker).Replace("NUM-DBS=1","NUM-DBS=0"));
    File.WriteAllText(oldFile,Wire.Encode(old with{Runs=[old.Runs[0] with{MarkerSha256=Hash(markerPath)}]}));
    Check("legacy-no-database-import-still-works",AblRuntimeObservations.Read(oldFile,snapshot,generation,"lines").Runs.Single().Calls.Count==2);
    File.WriteAllBytes(markerPath,savedMarker);File.WriteAllText(oldFile,Wire.Encode(old));
}
Check("new-native-contract-cannot-bypass-receipt",Reject(()=>AblRuntimeObservations.Read(Path.Combine(folder,"native.json"),snapshot,generation,"lines")));
var lines=Read();Save("lines-report.json",lines);var empty=Read("empty");Save("empty-report.json",empty);
Check("lines-observes-only-selected-dynamic-target",lines.Runs.Single().Calls.Count==2&&lines.Runs[0].Calls.Any(c=>c.TargetName=="dynamic-lines.p")&&!lines.Runs[0].Calls.Any(c=>c.TargetName=="dynamic-empty.p"));
Check("empty-observes-only-selected-dynamic-target",empty.Runs.Single().Calls.Count==2&&empty.Runs[0].Calls.Any(c=>c.TargetName=="dynamic-empty.p")&&!empty.Runs[0].Calls.Any(c=>c.TargetName=="dynamic-lines.p"));
Check("returns-have-native-proof",lines.Runs[0].Calls.Concat(empty.Runs[0].Calls).All(c=>c.ReturnObserved&&c.ReturnTraceLine>c.TraceLine&&c.ReturnRangeSha256?.Length==64));
Check("expanded-lines-are-not-original-lines",lines.Runs[0].Calls.All(c=>c.CallerLine!=c.OriginalCallerLine&&c.SourceAnchorState=="DebugPreprocessVerified"));
Check("catalog-does-not-merge-session-calls",Read(null).Runs.Count==2&&Read(null).Runs.All(r=>r.Calls.Count==0));
Check("static-unknown-is-not-promoted",workspace.DynamicMaps().Where(m=>m.Current).SelectMany(m=>m.Result.Graph.Resolutions).Any(r=>Wire.Encode(r).Contains("Unknown")));
var serialized=Wire.Encode(lines);Check("report-hides-native-paths-and-row-payloads",!serialized.Contains(jr.GetProperty("root").GetString()!,StringComparison.OrdinalIgnoreCase)&&!serialized.Contains("DATABASE=")&&!serialized.Contains("ORDERS="));
Check("foreign-generation-rejected",Reject(()=>AblRuntimeObservations.Read(file,snapshot,generation+1,"lines")));
Check("foreign-profile-rejected",Reject(()=>AblRuntimeObservations.Read(file,snapshot with{Profile=profile with{Name="different-profile"}},generation,"lines")));
Check("unknown-session-rejected",Reject(()=>Read("other")));
void Bad(string label,AblLaboratoryRunPacket p){Write(p);Check(label,Reject(()=>Read()));Write(packet);}
Bad("wrong-receipt-hash-rejected",packet with{Receipt=packet.Receipt with{Sha256=new string('0',64)}});
var savedReceipt=File.ReadAllBytes(Path.Combine(folder,"receipt.json"));
var changedReceipt=System.Text.Json.Nodes.JsonNode.Parse(savedReceipt)!;changedReceipt["processes"]!.AsArray().Single(p=>p!["label"]!.GetValue<string>()=="lines")!["pid"]=runs[0].ProcessId+1;
File.WriteAllText(Path.Combine(folder,"receipt.json"),changedReceipt.ToJsonString());
Bad("different-receipt-even-with-repinned-hash-rejected",packet with{Receipt=Art("receipt.json")});File.WriteAllBytes(Path.Combine(folder,"receipt.json"),savedReceipt);
Bad("crossed-execution-key-rejected",packet with{Sessions=[sessions[0] with{ExecutionId=sessions[1].ExecutionId},sessions[1]]});
Bad("crossed-thread-rejected",packet with{Sessions=[sessions[0] with{ThreadId=sessions[0].ThreadId+1},sessions[1]]});
Bad("path-escape-rejected",packet with{Receipt=packet.Receipt with{File="../receipt.json"}});
Bad("absolute-artifact-path-rejected",packet with{Receipt=packet.Receipt with{File=receiptFile}});
Bad("wrong-original-line-rejected",packet with{Sessions=[sessions[0] with{Anchors=[sessions[0].Anchors[0] with{OriginalLine=1}]},sessions[1]]});
var tracePath=Path.Combine(capture,"lines.trace.log");var originalTrace=File.ReadAllBytes(tracePath);File.AppendAllText(tracePath,"tamper");Check("modified-artifact-rejected",Reject(()=>Read()));File.WriteAllBytes(tracePath,originalTrace);
var savedNative=File.ReadAllText(Path.Combine(folder,"native.json"));
void BadNative(string label,AblRuntimeManifest n){File.WriteAllText(Path.Combine(folder,"native.json"),Wire.Encode(n));Write(packet with{NativeManifest=Art("native.json")});Check(label,Reject(()=>Read()));File.WriteAllText(Path.Combine(folder,"native.json"),savedNative);Write(packet);}
BadNative("crossed-marker-rejected",native with{Runs=[runs[0] with{MarkerFile=runs[1].MarkerFile,MarkerSha256=runs[1].MarkerSha256},runs[1]]});
BadNative("source-fingerprint-rejected",native with{Sources=sources.Select((s,i)=>i==0?s with{Sha256=new string('0',64)}:s).ToList()});
BadNative("different-propath-rejected",native with{NativePropath=native.NativePropath+",unobserved"});
Write(packet with{Sessions=sessions.Select(s=>s with{Anchors=[]}).ToList()});var missing=Read();
Check("missing-anchor-retains-observed-call-without-original-citation",missing.Runs[0].Calls.Count==2&&missing.Runs[0].Calls.All(c=>c.OriginalCallerLine is null&&c.SourceAnchorState=="NotConfirmed")&&missing.Runs[0].Gaps.Any(g=>g.Contains("sin ancla")));
File.Copy(file,Path.Combine(folder,"missing-anchor.json"));Write(packet);
if(args.Length>2 && File.Exists(Path.Combine(input,"capture","probe.trace.log")))
{
    foreach(var name in new[]{"probe.trace.log","probe.p.debug","probe.r"})File.Copy(Path.Combine(input,"capture",name),Path.Combine(capture,name));
    var qtrace=File.ReadAllBytes(Path.Combine(capture,"probe.trace.log"));var qi=Regex.Match(Encoding.UTF8.GetString(qtrace),@"P-(\d+) T-(\d+)");
    var q=new AblQueryCapture("orders",int.Parse(qi.Groups[1].Value),int.Parse(qi.Groups[2].Value),AblQueryObservations.ExecutionKey(qtrace),"probe.r","Recorded",Art("capture/probe.trace.log"),Art("capture/probe.p.debug"),Art("capture/probe.r"),new("probe.p",8,8),new("probe.p",12,12));
    var qfile=Path.Combine(folder,"query.json");File.WriteAllText(qfile,Wire.Encode(new AblQueryManifest(AblQueryObservations.Version,true,snapshot.Id,generation,profile.Fingerprint,"11.7",sources,[q])));
    var qr=AblQueryObservations.Read(qfile,snapshot,generation,workspace:workspace);Save("query-report.json",qr);
    Check("native-QryInfo-counter-remains-separate",qr.Captures.Single().StatisticsComplete&&qr.Captures.Single().AblRecords==19&&qr.Captures.Single().RecordsFromServer==19);
}
var state=Path.Combine(output,"state");new WorkspaceStore(state).Update(_=>true);
var managed=new ManagedCodeSources(state,scope,null,null,"sports",analysis);managed.Change(new("sports","source","Laboratorio construido",true,profile,0,Guid.NewGuid()),default);
Save("launch.json",new Launch(state,scope,analysis,snapshot.Id,generation,file,profile));
Save("result.json",new{passed=checks.Count,nativeCapture=args.Length>2,newAvmExecution=false,production=false,acceptsF2=false,receiptSha256=packet.Receipt.Sha256});

static string Synthetic(string root)
{
    Directory.CreateDirectory(Path.Combine(root,"source","inc"));Directory.CreateDirectory(Path.Combine(root,"capture"));
    var source=Path.Combine(root,"source");var capture=Path.Combine(root,"capture");
    File.WriteAllText(Path.Combine(source,"main.p"),"DEFINE VARIABLE cTarget AS CHARACTER NO-UNDO.\n{selection.i}\nRUN static-orders.p.\nRUN VALUE(cTarget).\n");
    var include="IF SESSION:PARAMETER = \"lines\" THEN cTarget = \"dynamic-lines.p\".\nELSE cTarget = \"dynamic-empty.p\".";File.WriteAllText(Path.Combine(source,"inc","selection.i"),include);
    foreach(var name in new[]{"static-orders.p","dynamic-lines.p","dynamic-empty.p"})File.WriteAllText(Path.Combine(source,name),"/* constructed fixture */\nRETURN.\n");
    var expanded=new[]{"DEFINE VARIABLE cTarget AS CHARACTER NO-UNDO.","",include.Split('\n')[0],include.Split('\n')[1],"", "RUN static-orders.p.","RUN VALUE(cTarget)."};
    File.WriteAllText(Path.Combine(capture,"main.p.debug"),string.Join('\n',expanded.Select((l,i)=>$"{i+1}   {l}"))+"\n");File.WriteAllText(Path.Combine(capture,"main.p.pre"),string.Join('\n',expanded)+"\n");
    var propath=string.Join(',',source,Path.Combine(source,"inc"),capture,Path.Combine(root,"installation","tty"),Path.Combine(root,"installation","tty","netlib.pl"));var processes=new List<object>();
    foreach(var (id,pid) in new[]{("lines",41001),("empty",41002)})
    {
        var prefix=$"[26/12/04@01:00:00.000+0000] P-{pid} T-12 2 4GL ";var target=id=="lines"?"dynamic-lines.p":"dynamic-empty.p";
        File.WriteAllText(Path.Combine(capture,id+".trace.log"),string.Join('\n',new[]{prefix+"LOG-MANAGER Logging level set to = 3",prefix+"4GLTRACE Run static-orders.p [Main Block - main.p @ 6]",prefix+"4GLTRACE Return from Main Block [static-orders.p]",prefix+$"4GLTRACE Run {target} [Main Block - main.p @ 7]",prefix+$"4GLTRACE Return from Main Block [{target}]"})+"\n");
        File.WriteAllText(Path.Combine(capture,"markers-"+id+".txt"),"PROVERSION=11.7\nPROPATH="+propath+"\nNUM-DBS=1\nDATABASE=sports2000\nEND-NUM-DBS=1\nCOMPLETE=YES\n");
        processes.Add(new{label=id,pid,exit=0,closed=true,arguments=new[]{"-b","-basekey","INI","-ininame",Path.Combine(capture,"isolated.ini"),"-pf",Path.Combine(capture,"isolated.pf"),"-T",Path.Combine(capture,"temp"),"-db",Path.Combine(root,"db","sports2000"),"-ld","sports2000","-RO","-1","-p","main.p","-param",id,"-clientlog",Path.Combine(capture,id+".trace.log"),"-logginglevel","3","-logentrytypes","4GLTrace:3,QryInfo:4,4GLMessages"}});
    }
    File.WriteAllText(Path.Combine(root,"hashes.json"),Wire.Encode(Directory.GetFiles(root,"*",SearchOption.AllDirectories).Select(p=>new{file=Path.GetRelativePath(root,p),sha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)))}).ToList()));
    File.WriteAllText(Path.Combine(root,"receipt.json"),Wire.Encode(new{version="sports-examples-lab/1",root,source="installed Sports2000",programs="constructed read-only adaptations; no copied business code",exeSha256=AblLaboratoryRuns.CompilerSha256,fileVersion="11.7.0.1388",nativePropath=propath,processes,live5079Touched=false,acceptsF2=false,status="Passed",directOracleComparison="Passed",emptyControl="Passed"}));return root;
}
record Launch(string State,string Scope,string Analysis,string SnapshotId,long Generation,string Packet,AnalysisProfile Profile);
