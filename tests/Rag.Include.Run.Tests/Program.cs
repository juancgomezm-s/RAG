using Rag.Core;
using Rag.Web;
using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Security.Principal;

if(args[0] is "change-profile" or "revoke-source")
{
    var root=Path.GetFullPath(args[1]);var launch=Wire.Decode<Launch>(File.ReadAllText(Path.Combine(root,"launch.json")));
    var changed=args[0]=="change-profile";var manager=new ManagedCodeSources(launch.State,launch.Scope,null,null,"sports",launch.Analysis);
    manager.Change(new("sports","source","Synthetic includes",changed,launch.Profile with{Name="changed-profile"},changed?1:2,Guid.NewGuid()),default);return;
}
if(args[0]=="edge")
{
    if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
    var root=Path.GetFullPath(args[1]);var launch=Wire.Decode<Launch>(File.ReadAllText(Path.Combine(root,"launch.json")));var store=new ServiceCredentialStore(launch.State);
    var (allow,a)=store.Issue(new("include-reader",[new("code:sports","reader"),new("library:qa","reader")],1),"synthetic-owner",DateTimeOffset.UtcNow);
    var (deny,d)=store.Issue(new("other-reader",[new("code:other","reader"),new("library:qa","reader")],1),"synthetic-owner",DateTimeOffset.UtcNow);
    var policy=Path.Combine(root,"policy.json");File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
    using var node=new Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};
    node.StartInfo.ArgumentList.Add(Path.GetFullPath("tests/Rag.Include.Run.Tests/edge.cjs"));node.StartInfo.ArgumentList.Add(root);
    try{node.Start();await node.StandardInput.WriteAsync(Wire.Encode(new{allowed=a,denied=d,policy}));node.StandardInput.Close();await node.WaitForExitAsync();Environment.ExitCode=node.ExitCode;}
    finally{store.Revoke(allow.Id,DateTimeOffset.UtcNow);store.Revoke(deny.Id,DateTimeOffset.UtcNow);}return;
}

var output=Path.GetFullPath(args[0]);if(Directory.Exists(output))throw new Exception("Fresh output required");Directory.CreateDirectory(output);
var source=Path.Combine(output,"scope","source");Directory.CreateDirectory(Path.Combine(source,"inc"));
File.WriteAllText(Path.Combine(source,"main.p"),"DEFINE VARIABLE cTarget AS CHARACTER NO-UNDO.\n{selection.i}\nRUN VALUE(cTarget).\n");
File.WriteAllText(Path.Combine(source,"inc","selection.i"),"IF SESSION:PARAMETER = \"lines\" THEN cTarget = \"alpha.p\".\nELSE cTarget = \"beta.p\".\n");
foreach(var name in new[]{"alpha.p","beta.p"})File.WriteAllText(Path.Combine(source,name),"RETURN.\n");
var profile=new AnalysisProfile{Name="Synthetic include RUN",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion="synthetic-no-schema-claims",ProPath=[".","inc"],Defines=new()};
var analysis=Path.Combine(output,"analysis");var w=new Workspace(analysis);var snapshot=w.Scan(source,"sports",profile,[".p",".i"]).Snapshot;
w.RunDynamic("sports",1000);w.RunIncludesProfile("sports",1000);var map=w.ProfileIncludeMaps().Single().Result;
var baseline=w.DynamicMaps().Single().Result.Graph.Resolutions;File.WriteAllText(Path.Combine(output,"baseline.json"),Wire.Encode(baseline));
var method=typeof(Workspace).GetMethod("ReadIncludedRunCandidates");
if(method is null){File.WriteAllText(Path.Combine(output,"red.json"),Wire.Encode(new{failure="No read-only bridge from profile include projection to RUN VALUE origins",baselineStates=baseline.Select(r=>r.State),baselineCandidates=baseline.Sum(r=>r.Candidates.Count)}));throw new Exception("RED: include origins are not consumed by RUN VALUE");}
var value=method.Invoke(w,[map.Id,"main.p",CancellationToken.None]);File.WriteAllText(Path.Combine(output,"report.json"),Wire.Encode(value));
var json=JsonSerializer.SerializeToElement(value,Wire.Json);var names=json.GetProperty("calls")[0].GetProperty("candidates").EnumerateArray().Select(c=>c.GetProperty("referenceName").GetString()).ToList();
if(!names.Order().SequenceEqual(new[]{"alpha.p","beta.p"}))throw new Exception("Expected both conditional names");Console.WriteLine("PASS conditional candidates, no selected target");
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(output,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
JsonElement Read(Workspace workspace,string id,string root="main.p")=>JsonSerializer.SerializeToElement(method.Invoke(workspace,[id,root,CancellationToken.None]),Wire.Json);
List<JsonElement> Candidates(JsonElement report)=>report.GetProperty("calls").EnumerateArray().SelectMany(c=>c.GetProperty("candidates").EnumerateArray()).ToList();
bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or ArgumentException or System.Reflection.TargetInvocationException){return true;}}
Check("both-conditional-names-without-selection",names.Count==2&&json.GetProperty("calls")[0].GetProperty("state").GetString()=="Unknown"&&!json.GetProperty("runtimeVerified").GetBoolean());
Check("guards-preserve-session-parameter",Candidates(json).All(c=>c.GetProperty("guards").EnumerateArray().Any(g=>g.GetProperty("predicate").GetString()!.Contains("SESSION:PARAMETER"))));
Check("include-original-line-and-source-hash",Candidates(json).All(c=>c.GetProperty("origins").EnumerateArray().Any(o=>o.GetProperty("unitPath").GetString()=="inc/selection.i"&&o.GetProperty("originalLine").GetInt32()>0&&o.GetProperty("sourceSha256").GetString()!.Length==64)));
Check("historical-graph-stays-unknown",w.DynamicMaps().Single().Result.Graph.Resolutions.All(r=>r.State=="Unknown"&&r.Candidates.Count==0));

var cases=Path.Combine(output,"cases");
(Workspace W,AblProfileIncludeMap Map,Snapshot Snapshot) Build(string name,Dictionary<string,string> files,AnalysisProfile p)
{
    var folder=Path.Combine(cases,name,"source");Directory.CreateDirectory(folder);Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    Encoding enc=Encoding.GetEncoding(p.EncodingName!,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    foreach(var f in files){var dest=Path.Combine(folder,f.Key);Directory.CreateDirectory(Path.GetDirectoryName(dest)!);File.WriteAllBytes(dest,enc.GetBytes(f.Value));}
    var workspace=new Workspace(Path.Combine(cases,name,"state"));var snap=workspace.Scan(folder,"sports",p,[".p",".i"]).Snapshot;workspace.RunIncludesProfile("sports",1000);
    return(workspace,workspace.ProfileIncludeMaps().Single().Result,snap);
}
Dictionary<string,string> Files(string include,string? main=null)=>new(){["main.p"]=main??"DEFINE VARIABLE cTarget AS CHARACTER NO-UNDO.\n{choice.i}\nRUN VALUE(cTarget).\n",["inc/choice.i"]=include,["alpha.p"]="RETURN.\n",["beta.p"]="RETURN.\n"};
var homonyms=Files("cTarget = \"alpha.p\".\n");homonyms["a/choice.i"]="cTarget = \"alpha.p\".\n";homonyms["b/choice.i"]="cTarget = \"beta.p\".\n";homonyms.Remove("inc/choice.i");
var ab=Build("ab",homonyms,profile with{ProPath=[".","a","b"]});var ba=Build("ba",homonyms,profile with{ProPath=[".","b","a"]});
Check("homonymous-include-AB-order",Candidates(Read(ab.W,ab.Map.Id)).Single().GetProperty("referenceName").GetString()=="alpha.p");
Check("homonymous-include-BA-order",Candidates(Read(ba.W,ba.Map.Id)).Single().GetProperty("referenceName").GetString()=="beta.p");
Check("profile-fingerprint-not-mixed",ab.Map.ProfileId!=ba.Map.ProfileId&&Reject(()=>Read(ab.W,ba.Map.Id)));
var macro=Build("macro",Files("cTarget = \"{&DEST}.p\".\n"),profile with{Defines=new(){{"DEST","alpha"}}});
var macroRead=Read(macro.W,macro.Map.Id);Check("profile-define-resolves-safe-name",Candidates(macroRead).Single().GetProperty("referenceName").GetString()=="alpha.p");
Check("define-has-marker-without-fictional-line",Candidates(macroRead).Single().GetProperty("origins").EnumerateArray().Any(o=>o.GetProperty("kind").GetString()=="ProfileSubstitution"&&o.GetProperty("unitPath").ValueKind==JsonValueKind.Null&&o.GetProperty("originalLine").ValueKind==JsonValueKind.Null));
var beta=Build("macro-beta",Files("cTarget = \"{&DEST}.p\".\n"),profile with{Defines=new(){{"DEST","beta"}}});
Check("define-change-selects-other-static-name",Candidates(Read(beta.W,beta.Map.Id)).Single().GetProperty("referenceName").GetString()=="beta.p");
var unknown=Build("missing-define",Files("cTarget = \"{&DEST}.p\".\n"),profile);
Check("missing-define-blocks-projection",!Read(unknown.W,unknown.Map.Id).GetProperty("scanComplete").GetBoolean()&&Candidates(Read(unknown.W,unknown.Map.Id)).Count==0);
var incomplete=Build("missing-context",Files("cTarget = \"alpha.p\".\n"),profile with{SchemaVersion=null});
Check("incomplete-profile-does-not-produce-candidates",!Read(incomplete.W,incomplete.Map.Id).GetProperty("scanComplete").GetBoolean()&&Candidates(Read(incomplete.W,incomplete.Map.Id)).Count==0);
var argument=Build("include-argument",Files("cTarget = \"{&DEST}.p\".\n","DEFINE VARIABLE cTarget AS CHARACTER.\n{inc/choice.i &DEST=\"alpha\"}\nRUN VALUE(cTarget).\n"),profile);
Check("include-argument-is-root-specific",Candidates(Read(argument.W,argument.Map.Id)).Single().GetProperty("referenceName").GetString()=="alpha.p");
var opaqueArgument=Build("opaque-argument",Files("cTarget = \"{&DEST}.p\".\n","DEFINE VARIABLE cTarget AS CHARACTER.\n{inc/choice.i &DEST=alpha}\nRUN VALUE(cTarget).\n"),profile);
Check("unsupported-argument-remains-unknown",Candidates(Read(opaqueArgument.W,opaqueArgument.Map.Id)).Count==0);
var missing=Build("missing-include",Files("RETURN.\n","DEFINE VARIABLE cTarget AS CHARACTER.\n{absent.i}\nRUN VALUE(cTarget).\n"),profile);
Check("missing-include-keeps-unknown",!Read(missing.W,missing.Map.Id).GetProperty("scanComplete").GetBoolean());
var directive=Build("directive",Files("&IF TRUE &THEN\ncTarget = \"alpha.p\".\n&ENDIF\n"),profile);
Check("unevaluated-directive-is-not-accepted",Candidates(Read(directive.W,directive.Map.Id)).Count==0);
var external=Build("external-value",Files("cTarget = SESSION:PARAMETER.\n"),profile);
Check("external-value-is-not-a-literal-name",Candidates(Read(external.W,external.Map.Id)).Count==0);
var nonPrior=Build("after-call",Files("cTarget = \"alpha.p\".\n","DEFINE VARIABLE cTarget AS CHARACTER.\nRUN VALUE(cTarget).\n{choice.i}\n"),profile);
Check("later-assignment-does-not-feed-earlier-call",Candidates(Read(nonPrior.W,nonPrior.Map.Id)).Count==0);
var shadow=Build("shadow",Files("cTarget = \"alpha.p\".\n","DEFINE VARIABLE cTarget AS CHARACTER.\nPROCEDURE helper:\nDEFINE VARIABLE cTarget AS CHARACTER.\n{choice.i}\nEND PROCEDURE.\nRUN VALUE(cTarget).\n"),profile);
Check("another-routine-does-not-feed-module-call",Candidates(Read(shadow.W,shadow.Map.Id)).Count==0);
var cpFiles=Files("/* café € año */\ncTarget = \"alpha.p\".\n");var cp=Build("cp1252",cpFiles,profile with{EncodingName="windows-1252"});
Check("real-single-byte-encoding-original-line",Candidates(Read(cp.W,cp.Map.Id)).Single().GetProperty("origins")[0].GetProperty("originalLine").GetInt32()==2);
var explicitPath=Build("path",Files("cTarget = \"alpha.p\".\n","DEFINE VARIABLE cTarget AS CHARACTER.\n{inc/choice.i}\nRUN VALUE(cTarget).\n"),profile);
Check("explicit-include-path-preserves-origin",Candidates(Read(explicitPath.W,explicitPath.Map.Id)).Single().GetProperty("origins")[0].GetProperty("unitPath").GetString()=="inc/choice.i");
var original=File.ReadAllBytes(Path.Combine(ab.Snapshot.Root,"a/choice.i"));File.AppendAllText(Path.Combine(ab.Snapshot.Root,"a/choice.i"),"/* changed */");
Check("changed-source-hash-is-not-consumed",!Read(ab.W,ab.Map.Id).GetProperty("scanComplete").GetBoolean());File.WriteAllBytes(Path.Combine(ab.Snapshot.Root,"a/choice.i"),original);
ab.W.Scan(ab.Snapshot.Root,"sports",profile with{ProPath=[".","b","a"]},[".p",".i"]);
Check("old-map-rejected-after-profile-activation",Reject(()=>Read(ab.W,ab.Map.Id)));
File.WriteAllText(Path.Combine(explicitPath.Snapshot.Root,"inc/choice.i"),"cTarget = \"beta.p\".\n");explicitPath.W.Scan(explicitPath.Snapshot.Root,"sports",profile,[".p",".i"]);
Check("old-map-rejected-after-source-version-change",Reject(()=>Read(explicitPath.W,explicitPath.Map.Id)));
Check("foreign-root-rejected",Reject(()=>Read(w,map.Id,"absent.p")));
if(args.Length>1)
{
    var lab=Path.GetFullPath(args[1]);var inventory=JsonDocument.Parse(File.ReadAllText(Path.Combine(lab,"hashes.json"))).RootElement.Clone();var nativeFiles=new Dictionary<string,string>();
    foreach(var relative in new[]{"capture/main.p.pre","capture/main.p.debug","capture/lines.trace.log","capture/empty.trace.log","capture/reference.txt"})
    {var hash=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(lab,relative))));Check("pinned-native-artifact-"+Path.GetFileName(relative),inventory.EnumerateArray().Any(x=>x.GetProperty("file").GetString()!.Replace('\\','/')==relative&&x.GetProperty("sha256").GetString()==hash));}
    foreach(var f in Directory.GetFiles(Path.Combine(lab,"source"),"*",SearchOption.AllDirectories).Where(p=>new[]{".p",".i"}.Contains(Path.GetExtension(p))))
    {var relative=Path.GetRelativePath(Path.Combine(lab,"source"),f).Replace('\\','/');var hash=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f)));Check("pinned-native-source-"+relative,inventory.EnumerateArray().Any(x=>x.GetProperty("file").GetString()!.Replace('\\','/')=="source/"+relative&&x.GetProperty("sha256").GetString()==hash));nativeFiles[relative]=File.ReadAllText(f);}
    var native=Build("native",nativeFiles,profile with{Name="Static native-source contrast",EncodingName="iso-8859-1",SchemaVersion=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(lab,"capture/reference.txt"))))});
    var r=Read(native.W,native.Map.Id);var n=Candidates(r).Select(c=>c.GetProperty("referenceName").GetString()).Order().ToList();
    Check("native-include-yields-two-guarded-names",n.SequenceEqual(new[]{"dynamic-empty.p","dynamic-lines.p"})&&Candidates(r).All(c=>c.GetProperty("guards").GetArrayLength()>0));
    var debug=File.ReadAllText(Path.Combine(lab,"capture/main.p.debug"));var pre=File.ReadAllText(Path.Combine(lab,"capture/main.p.pre"));
    Check("native-PREPROCESS-DEBUG-contrast",pre.Contains("RUN VALUE(cTarget).")&&debug.Contains("12   RUN VALUE(cTarget).")&&r.GetProperty("calls")[0].GetProperty("origins")[0].GetProperty("originalLine").GetInt32()==7);
    var traceLines=File.ReadAllText(Path.Combine(lab,"capture/lines.trace.log"));var traceEmpty=File.ReadAllText(Path.Combine(lab,"capture/empty.trace.log"));
    Check("native-branches-contrast-without-static-selection",traceLines.Contains("Run dynamic-lines.p [")&&!traceLines.Contains("Run dynamic-empty.p [")&&traceEmpty.Contains("Run dynamic-empty.p [")&&!traceEmpty.Contains("Run dynamic-lines.p [")&&r.GetProperty("calls")[0].GetProperty("state").GetString()=="Unknown");
    File.WriteAllText(Path.Combine(output,"native-contrast.json"),Wire.Encode(new{staticProfile=native.Map.ProfileId,observedProfileNotRebound=true,runtimeVerified=false,report=r}));
}
var state=Path.Combine(output,"state");new WorkspaceStore(state).Update(_=>true);new ManagedCodeSources(state,Path.GetDirectoryName(source)!,null,null,"sports",analysis).Change(new("sports","source","Synthetic includes",true,profile,0,Guid.NewGuid()),default);
File.WriteAllText(Path.Combine(output,"launch.json"),Wire.Encode(new Launch(state,Path.GetDirectoryName(source)!,analysis,snapshot.Id,map.Generation,profile)));
File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=checks.Count,nativeContrast=args.Length>1,newAvmExecution=false,acceptsF2=false}));

record Launch(string State,string Scope,string Analysis,string SnapshotId,long Generation,AnalysisProfile Profile);
