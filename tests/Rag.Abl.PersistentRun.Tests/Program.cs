using System.Text;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Diagnostics;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

var mode=args[0];var root=Path.GetFullPath(args[1]);
if(mode=="edge"){
 if(!OperatingSystem.IsWindows())throw new Exception("Own Windows Edge QA required");
 var cfg=Wire.Decode<Launch>(File.ReadAllText(Path.Combine(root,"launch.json")));var store=new ServiceCredentialStore(cfg.State);
 var (allow,a)=store.Issue(new("own-reader",[new("code:sports","reader"),new("library:qa","reader")],1),"own-qa",DateTimeOffset.UtcNow);
 var (deny,d)=store.Issue(new("other-reader",[new("code:other","reader"),new("library:qa","reader")],1),"own-qa",DateTimeOffset.UtcNow);
 var policy=Path.Combine(root,"policy.json");File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
 using var node=new Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};node.StartInfo.ArgumentList.Add("tests/Rag.Abl.PersistentRun.Tests/edge.cjs");node.StartInfo.ArgumentList.Add(root);
 try{node.Start();await node.StandardInput.WriteAsync(Wire.Encode(new{allowed=a,denied=d,policy}));node.StandardInput.Close();await node.WaitForExitAsync();Environment.ExitCode=node.ExitCode;}finally{store.Revoke(allow.Id,DateTimeOffset.UtcNow);store.Revoke(deny.Id,DateTimeOffset.UtcNow);}return;
}
if(mode=="retire") {var c=Wire.Decode<Launch>(File.ReadAllText(Path.Combine(root,"launch.json")));new ManagedCodeSources(c.State,c.Scope,null,null,"sports",c.Analysis).Change(new("sports","source","Own persistent handle QA",false,c.Profile,1,Guid.NewGuid()),default);return;}
if(mode=="public"){
 var prepare=new Workspace(Path.Combine(root,"state"));var originalSnapshot=prepare.Snapshots().Single().Id;var priorDossiers=Wire.Encode(prepare.RuleIngestionDossiers(originalSnapshot));
 var prep=prepare.RunIncludesProfile("own",1000);File.WriteAllText(Path.Combine(root,"profile-include-preparation.json"),Wire.Encode(prep));
 if(priorDossiers!=Wire.Encode(prepare.RuleIngestionDossiers(originalSnapshot)))throw new Exception("Preparing profile includes changed old dossier");
 var w=new Workspace(Path.Combine(root,"state"));var m=w.ProfileIncludeMaps().Single().Result;var before=SHA256.HashData(File.ReadAllBytes(Path.Combine(root,"state","workspace.json")));var report=w.ReadPersistentRunCandidates(m.Id,"entry.p");File.WriteAllText(Path.Combine(root,"persistent-origins.json"),Wire.Encode(report));
 File.WriteAllText(Path.Combine(root,"persistent-all-roots.json"),Wire.Encode(m.Projection.Roots.Where(x=>x.UnitPath.EndsWith(".p",StringComparison.Ordinal)).Select(x=>w.ReadPersistentRunCandidates(m.Id,x.UnitPath)).ToList()));
 if(report.Calls.Single().Candidates.Single().TargetUnitPath!="OrderEntity.p"||report.Calls.Single().State!="Unknown"||report.Calls.Single().ArgumentsState!="NotAnalyzed"||report.RuntimeVerified||!before.SequenceEqual(SHA256.HashData(File.ReadAllBytes(Path.Combine(root,"state","workspace.json")))))throw new Exception("Public origin read-only contract failed");
 var launchFile=Path.Combine(root,"launch.json");var launch=System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(launchFile))!;launch["persistentRoot"]="entry.p";launch["persistentTarget"]="OrderEntity.p";File.WriteAllText(launchFile,launch.ToJsonString());return;
}
if(mode!="core"||Directory.Exists(root))throw new Exception("core NEW_OUTPUT NATIVE_RECEIPT_ROOT required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string n,bool pass){checks.Add(new{name=n,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(n);}
string Sha(string path)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
var native=Path.GetFullPath(args[2]);using var receipt=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(native,"receipt.json")));var proof=receipt.RootElement;
Check("native-real-11-7-no-database-four-processes-closed",proof.GetProperty("status").GetString()=="Passed"&&proof.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&proof.GetProperty("noDatabase").GetBoolean()&&proof.GetProperty("runs").GetArrayLength()==4&&proof.GetProperty("runs").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
using var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(native,"hashes.json")));Check("native-reference-hashes-fixed-before-product",hashes.RootElement.EnumerateArray().All(h=>Sha(Path.Combine(native,h.GetProperty("file").GetString()!))==h.GetProperty("sha256").GetString()));
Check("native-identity-not-deduced-from-output-marker",File.ReadAllLines(Path.Combine(native,"positive.txt")).Contains("SAME-DURING-CALL=yes")&&File.ReadAllLines(Path.Combine(native,"reassigned.txt")).Contains("MARKER=beta")&&File.ReadAllLines(Path.Combine(native,"escaped.txt")).Contains("MARKER=beta"));
Check("native-dataset-copy-rows-not-instance-identity",File.ReadAllLines(Path.Combine(native,"dataset.txt")).Contains("SAME-DATA-DURING-CALL=no")&&File.ReadAllLines(Path.Combine(native,"dataset.txt")).Contains("ROWS=1")&&File.ReadAllLines(Path.Combine(native,"dataset.txt")).Contains("ID=17"));
const string decl="DEFINE VARIABLE h AS HANDLE NO-UNDO.\n";const string create="RUN \"alpha.p\" PERSISTENT SET h.\n";const string call="RUN identify IN h.\n";
var profile=new AnalysisProfile{Name="Own literal persistent origins",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion="own-no-database-syntax-fixture",ProPath=["."],Defines=new()};
Dictionary<string,string> Files(string main)=>new(){["main.p"]=main,["alpha.p"]="PROCEDURE identify:\nEND PROCEDURE.\n",["beta.p"]="PROCEDURE identify:\nEND PROCEDURE.\n"};
(Workspace W,Snapshot Snapshot,AblProfileIncludeMap Map,string Source,string Analysis) Build(string name,Dictionary<string,string> files,AnalysisProfile? p=null){var dir=Path.Combine(root,"cases",name);var source=Path.Combine(dir,"scope","source");Directory.CreateDirectory(source);foreach(var f in files){var path=Path.Combine(source,f.Key);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,f.Value,new UTF8Encoding(false));}var analysis=Path.Combine(dir,"analysis");var w=new Workspace(analysis);var snapshot=w.Scan(source,"sports",p??profile,[".p",".i"]).Snapshot;w.RunIncludesProfile("sports",1000);return(w,snapshot,w.ProfileIncludeMaps().Single().Result,source,analysis);}
AblPersistentRunReport Read((Workspace W,Snapshot Snapshot,AblProfileIncludeMap Map,string Source,string Analysis) x,string path="main.p")=>x.W.ReadPersistentRunCandidates(x.Map.Id,path);
var positive=Build("positive",Files(decl+create+call));positive.W.RunDynamic("sports",1000);var graphBefore=Wire.Encode(positive.W.DynamicMaps().Single().Result);var r=Read(positive);File.WriteAllText(Path.Combine(root,"report.json"),Wire.Encode(r));File.WriteAllText(Path.Combine(root,"baseline-dynamic.json"),graphBefore);
Check("adjacent-literal-creation-one-candidate-not-runtime-binding",r.ScanComplete&&r.Calls.Single().Candidates.Single().TargetUnitPath=="alpha.p"&&r.Calls.Single().State=="Unknown"&&!r.RuntimeVerified&&r.Calls.Single().ArgumentsState=="NotAnalyzed");
Check("declaration-creation-call-have-original-origins",r.Calls.Single().Origins.Single().OriginalLine==3&&r.Calls.Single().Candidates.Single().Origins.Single().OriginalLine==2&&r.Calls.Single().DeclarationOrigins.Single().OriginalLine==1);
Check("dynamic-history-not-reinterpreted",graphBefore==Wire.Encode(positive.W.DynamicMaps().Single().Result));
var tests=new Dictionary<string,string>{["reassigned"]=decl+create+"h = ?.\n"+call,["two-creations"]=decl+create+"RUN \"beta.p\" PERSISTENT SET h.\n"+call,["escaped"]=decl+create+"RUN mutate (INPUT-OUTPUT h).\n"+call,["alias"]=decl+create+"a = h.\n"+call,["conditional-create"]=decl+"IF TRUE THEN DO:\n"+create+"END.\n"+call,["conditional-call"]=decl+create+"IF TRUE THEN DO:\n"+call+"END.\n",["shared"]=decl.Replace("VARIABLE","SHARED VARIABLE")+create+call,["other-call-between"]=decl+create+"RUN something.\n"+call,["no-error"]=decl+create.Replace("h.","h NO-ERROR.")+call,["event-prefix"]=decl+"ON CLOSE OF THIS-PROCEDURE DO:\nEND.\n"+create+call,["duplicate-decl"]=decl+decl+create+call,["missing-file"]=decl+create.Replace("alpha.p","missing.p")+call};
foreach(var (name,text) in tests){var x=Build(name,Files(text));var value=Read(x);File.WriteAllText(Path.Combine(root,name+".json"),Wire.Encode(value));Check(name+"-no-candidate",value.Calls.Sum(c=>c.Candidates.Count)==0);}
var files=Files(decl+"{selection.i}\n"+call);files["a/selection.i"]=create;files["b/selection.i"]=create.Replace("alpha.p","beta.p");var ab=Build("AB",files,profile with{ProPath=[".","a","b"]});var ba=Build("BA",files,profile with{ProPath=[".","b","a"]});
Check("ordered-physical-include-AB",Read(ab).Calls.Single().Candidates.Single().TargetUnitPath=="alpha.p");Check("ordered-physical-include-BA",Read(ba).Calls.Single().Candidates.Single().TargetUnitPath=="beta.p");Check("include-source-line-preserved",Read(ab).Calls.Single().Candidates.Single().Origins.Single().UnitPath=="a/selection.i");
var missing=Build("missing-include",Files(decl+"{missing.i}\n"+create+call));Check("incomplete-projection-no-coverage-claim",!Read(missing).ScanComplete&&Read(missing).Calls.Count==0);
var noSchema=Build("no-schema-context",Files(decl+create+call),profile with{SchemaVersion=null});Check("missing-profile-context-not-guessed",!Read(noSchema).ScanComplete&&Read(noSchema).Calls.Count==0);
var many=Build("call-budget",Files(decl+create+string.Concat(Enumerable.Repeat(call,65))));Check("call-budget-no-partial-candidates",!Read(many).ScanComplete&&Read(many).Calls.Count==0);
var datasetFiles=Files(decl+create+"RUN fetch IN h (OUTPUT DATASET ownSet).\n");var argsOnly=Build("dataset-arguments",datasetFiles);Check("origin-does-not-bind-dataset-arguments",Read(argsOnly).Calls.Single().Candidates.Count==1&&Read(argsOnly).Calls.Single().ArgumentsState=="NotAnalyzed");
var nativeData=Build("dataset-literal",new(){["main.p"]=File.ReadAllText(Path.Combine(native,"dataset.p")),["dataset-fetch.p"]=File.ReadAllText(Path.Combine(native,"dataset-fetch.p")),["shape.i"]=File.ReadAllText(Path.Combine(native,"shape.i"))});nativeData.W.RunContracts("sports",1000);var contracts=nativeData.W.ContractMaps().Single().Result;File.WriteAllText(Path.Combine(root,"dataset-contracts.json"),Wire.Encode(nativeData.W.CallContracts()));Check("separate-literal-dataset-contract-still-pending",contracts.ChecksByStatus.GetValueOrDefault(AblCallStatus.Pending)>0&&Read(nativeData).Calls.Count==0);
bool Reject(Action action){try{action();return false;}catch(Exception e)when(e is InvalidOperationException or IOException){return true;}}
Check("foreign-map-denied",Reject(()=>positive.W.ReadPersistentRunCandidates(ab.Map.Id,"main.p")));
var changed=Build("changed",Files(decl+create+call));File.AppendAllText(Path.Combine(changed.Source,"alpha.p"),"/*changed*/");Check("target-hash-change-rejected",Reject(()=>Read(changed)));
var gone=Build("missing-target",Files(decl+create+call));File.Move(Path.Combine(gone.Source,"alpha.p"),Path.Combine(gone.Source,"alpha-withheld.fixture"));var privateError=false;try{_=Read(gone);}catch(InvalidOperationException e){privateError=!e.Message.Contains(gone.Source,StringComparison.OrdinalIgnoreCase);}Check("missing-target-rejected-without-host-path",privateError);
var stale=Build("stale",Files(decl+create+call));stale.W.Scan(stale.Source,"sports",profile with{Name="Changed profile"},[".p",".i"]);Check("stale-profile-denied",Reject(()=>Read(stale)));
using(var cancel=new CancellationTokenSource()){cancel.Cancel();var failed=false;try{_=positive.W.ReadPersistentRunCandidates(positive.Map.Id,"main.p",cancel.Token);}catch(OperationCanceledException){failed=true;}Check("cancellation-no-result",failed);}
var state=Path.Combine(root,"web-state");new WorkspaceStore(state).Update(_=>true);new ManagedCodeSources(state,Path.GetDirectoryName(positive.Source)!,null,null,"sports",positive.Analysis).Change(new("sports","source","Own persistent handle QA",true,profile,0,Guid.NewGuid()),default);
File.WriteAllText(Path.Combine(root,"launch.json"),Wire.Encode(new Launch(state,Path.GetDirectoryName(positive.Source)!,positive.Analysis,positive.Snapshot.Id,positive.Map.Generation,profile)));
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,nativeReference=native,acceptsF2=false,datasetInstanceBinding=false}));
record Launch(string State,string Scope,string Analysis,string SnapshotId,long Generation,AnalysisProfile Profile);
