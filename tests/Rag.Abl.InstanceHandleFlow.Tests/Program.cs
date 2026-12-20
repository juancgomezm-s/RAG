using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

var mode=args[0]; var root=Path.GetFullPath(args[1]);
if(mode=="edge") {
 if(!OperatingSystem.IsWindows())throw new Exception("Windows Edge required");
 var cfg=Wire.Decode<Launch>(File.ReadAllText(Path.Combine(root,"launch.json")));var store=new ServiceCredentialStore(cfg.State);
 var(a,allow)=store.Issue(new("own-reader",[new("code:sports","reader"),new("library:qa","reader")],1),"own-qa",DateTimeOffset.UtcNow);
 var(d,deny)=store.Issue(new("other-reader",[new("code:other","reader"),new("library:qa","reader")],1),"own-qa",DateTimeOffset.UtcNow);
 var policy=Path.Combine(root,"policy.json");File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
 using var p=new System.Diagnostics.Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};
 p.StartInfo.ArgumentList.Add("tests/Rag.Abl.InstanceHandleFlow.Tests/edge.cjs");p.StartInfo.ArgumentList.Add(root);
 try{p.Start();await p.StandardInput.WriteAsync(Wire.Encode(new{allowed=allow,denied=deny,policy}));p.StandardInput.Close();await p.WaitForExitAsync();Environment.ExitCode=p.ExitCode;}finally{store.Revoke(a.Id,DateTimeOffset.UtcNow);store.Revoke(d.Id,DateTimeOffset.UtcNow);}return;
}
if(mode=="retire") {var c=Wire.Decode<Launch>(File.ReadAllText(Path.Combine(root,"launch.json")));new ManagedCodeSources(c.State,c.Scope,null,null,"sports",c.Analysis).Change(new("sports","source","Own instance handle QA",false,c.Profile,1,Guid.NewGuid()),default);return;}
if(mode=="public") {
 var w=new Workspace(Path.Combine(root,"state"));
 var pubUnit=w.DynamicUnits().Single(x=>x.Result.UnitPath=="OrderEntity.p").Result;
 var map=w.DynamicMaps().Single().Result;
 var pubResolution=map.Graph.Resolutions.Single(r=>r.Kind=="RunHandle"&&r.UnitResultId==pubUnit.Id);var pubTrace=w.TraceDynamic(map.Id,pubResolution.Id,"receiver");
 var flow=pubUnit.Analysis.InstanceHandleFlow!;
 if(flow.ScanComplete||flow.Facts.Count!=0||flow.RuntimeVerified||!pubResolution.UnresolvedReasons.Any(r=>r is "HANDLE_FLOW_SCOPE_OR_PREPROCESSOR_UNPROVEN" or "HANDLE_WHOLE_UNIT_ORDER_EFFECTS_OR_INSTANCE_UNPROVEN")||pubTrace.Origins.Any(o=>o.ReferenceKind=="ProcedureCreation"))throw new Exception("Public source was unsafely propagated");
 File.WriteAllText(Path.Combine(root,"handle-barrier.json"),Wire.Encode(new{pubUnit.UnitPath,pubUnit.AdapterVersion,flow,resolution=pubResolution,trace=pubTrace,
  datasetContracts=w.ContractMaps().Select(x=>x.Result.ChecksByStatus),
  dynamicCalls=w.DynamicUnits().SelectMany(u=>u.Result.Analysis.Calls).GroupBy(c=>c.Kind).ToDictionary(g=>g.Key,g=>g.Count()),acceptsF2=false}));
 File.WriteAllText(Path.Combine(root,"sealed-analysis.workspace.json"),File.ReadAllText(Path.Combine(root,"state","workspace.json")));return;
}
if(mode!="core"||Directory.Exists(root))throw new Exception("core NEW_OUTPUT NATIVE_PROOF LEGACY_STATE required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
string Sha(string p){using var s=File.OpenRead(p);return Convert.ToHexStringLower(SHA256.HashData(s));}
var native=Path.GetFullPath(args[2]);using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(native,"receipt.json")))){
 var r=proof.RootElement;Check("native-11-7-no-db-all-processes-closed",r.GetProperty("status").GetString()=="Passed"&&r.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&r.GetProperty("noDatabase").GetBoolean()&&r.GetProperty("runs").GetArrayLength()==4&&r.GetProperty("runs").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
}
using(var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(native,"hashes.json"))))Check("native-proof-frozen-before-product",hashes.RootElement.EnumerateArray().All(h=>Sha(Path.Combine(native,h.GetProperty("file").GetString()!))==h.GetProperty("sha256").GetString()));
var legacyFile=Path.GetFullPath(args[3]);var legacyRaw=File.ReadAllText(legacyFile);var legacyState=Path.Combine(root,"legacy");new WorkspaceStore(legacyState).Update(_=>true);File.WriteAllText(Path.Combine(legacyState,"workspace.json"),legacyRaw);
var legacy=WorkspaceStore.OpenReadOnly(legacyState).Read(s=>s);Check("historical-v1-state-valid-not-reinterpreted",legacy.DynamicUnits.Values.All(u=>u.AdapterVersion==AblDynamicAnalyzer.LegacyVersion&&u.Analysis.InstanceHandleFlow is null)&&File.ReadAllText(Path.Combine(legacyState,"workspace.json"))==legacyRaw);
const string decl="DEFINE VARIABLE h AS HANDLE NO-UNDO.\n",create="RUN \"alpha.p\" PERSISTENT SET h.\n",use="RUN identify IN h.\n";
const string routine="PROCEDURE invokeWorker:\n"+use+"END PROCEDURE.\n";
var profile=new AnalysisProfile{Name="Own instance source contexts",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion="own-no-database-syntax-fixture",ProPath=["."],Defines=new()};
Dictionary<string,string> Files(string main)=>new(){["main.p"]=main,["alpha.p"]="PROCEDURE identify:\nEND PROCEDURE.\n",["beta.p"]="PROCEDURE identify:\nEND PROCEDURE.\n"};
(Workspace W,Snapshot Snapshot,AblDynamicMap Map,string Source,string Analysis) Build(string name,string main,AnalysisProfile? p=null) {
 var dir=Path.Combine(root,"cases",name);var source=Path.Combine(dir,"scope","source");Directory.CreateDirectory(source);
 foreach(var f in Files(main))File.WriteAllText(Path.Combine(source,f.Key),f.Value,new UTF8Encoding(false));
 var analysis=Path.Combine(dir,"analysis");var w=new Workspace(analysis);var snapshot=w.Scan(source,"sports",p??profile,[".p"]).Snapshot;w.RunDynamic("sports",1000);
 var maps=w.DynamicMaps();if(maps.Count!=1)throw new Exception("Dynamic map missing "+name+" "+Wire.Encode(w.Tasks().Where(x=>x.EffectiveState!=WorkState.Resuelta)));
 return(w,snapshot,maps.Single().Result,source,analysis);
}
AblDynamicDraft Draft((Workspace W,Snapshot Snapshot,AblDynamicMap Map,string Source,string Analysis) x)=>x.W.DynamicUnits().Single(u=>u.Result.UnitPath=="main.p").Result.Analysis;
var positive=Build("positive",decl+create+"RUN invokeWorker.\n"+routine);var draft=Draft(positive);File.WriteAllText(Path.Combine(root,"draft.json"),Wire.Encode(draft));
Check("native-and-indexed-owner-bytes-identical",Sha(Path.Combine(positive.Source,"main.p"))==Sha(Path.Combine(native,"ordered.p")));
Check("local-routine-receiver-fact",draft.InstanceHandleFlow is {ScanComplete:true,RuntimeVerified:false}&&draft.InstanceHandleFlow.Facts.Count==1);
var fact=draft.InstanceHandleFlow!.Facts.Single();Check("declaration-creation-and-local-hop-citable",fact.DeclarationLocation.ByteOffset==0&&fact.CreationLocation.ByteOffset==Encoding.UTF8.GetByteCount(decl)&&fact.InvocationPath.Single().Location.ByteOffset==Encoding.UTF8.GetByteCount(decl+create));
var resolution=positive.Map.Graph.Resolutions.Single(r=>r.Kind=="RunHandle");var trace=positive.W.TraceDynamic(positive.Map.Id,resolution.Id,"receiver");File.WriteAllText(Path.Combine(root,"trace.json"),Wire.Encode(trace));
Check("origin-propagates-through-core-not-another-view",trace.Origins.Any(o=>o.ReferenceKind=="ProcedureCreation"&&o.ReferenceName=="alpha.p"&&!o.EligibleAsName)&&trace.Nodes.Any(n=>n.Kind=="ConditionalLocalInvocation"));
Check("no-runtime-dispatch-or-dataset-contract-promoted",resolution.Candidates.All(c=>c.Binding=="ReceiverDispatchUnknown")&&resolution.UnresolvedReasons.Contains("RECEIVER_DISPATCH_UNKNOWN")&&resolution.UnresolvedReasons.Contains("HANDLE_FLOW_MAY_CONTEXT_ONLY"));
Check("source-and-inference-support-separated",trace.Links.Where(l=>l.UnitResultId is not null).All(l=>positive.W.Evidence().Single(e=>e.Id==l.EvidenceId).Support==Support.Inferido));
var stateBefore=Sha(Path.Combine(positive.Analysis,"workspace.json"));_=positive.W.TraceDynamic(positive.Map.Id,resolution.Id,"receiver");Check("trace-is-readonly",stateBefore==Sha(Path.Combine(positive.Analysis,"workspace.json")));
Check("restart-preserves-source-context",Wire.Encode(new Workspace(positive.Analysis).TraceDynamic(positive.Map.Id,resolution.Id,"receiver"))==Wire.Encode(trace));
var state=WorkspaceStore.OpenReadOnly(positive.Analysis).Read(s=>s);var unit=state.DynamicUnits.Values.Single(u=>u.UnitPath=="main.p");var module=state.ModuleUnits[unit.ModuleResultId];var values=state.Values[module.ValueResultId];var structure=state.StructureUnits[state.CallContracts[values.ContractResultId].StructureResultId];
var legacyDraft=new AblDynamicAnalyzer().Analyze(positive.Snapshot,positive.Snapshot.Entries.Single(e=>e.Path=="main.p"),structure,values,new HashSet<string>(StringComparer.OrdinalIgnoreCase){"identify","invokeWorker"},adapterVersion:AblDynamicAnalyzer.LegacyVersion);
Check("legacy-parser-has-no-new-facts-or-json-field",legacyDraft.InstanceHandleFlow is null&&!Wire.Encode(legacyDraft).Contains("instanceHandleFlow"));
Check("new-parser-preserves-legacy-calls-and-expressions",Wire.Encode(draft with{InstanceHandleFlow=null,ReceiverScopes=null})==Wire.Encode(legacyDraft));
var beforeGraph=AblDynamicGraph.Build(state,state.DynamicUnits.Values.Select(u=>u with{Analysis=u.Analysis with{InstanceHandleFlow=null}}).ToList(),state.ModuleMaps[positive.Map.ModuleMapId],positive.Map.Limits);
File.WriteAllText(Path.Combine(root,"before-core-graph.json"),Wire.Encode(beforeGraph));
Check("red-old-core-has-no-creation-origin",!beforeGraph.Nodes.Any(n=>n.Kind=="PersistentProcedureCreation")&&!beforeGraph.Resolutions.SelectMany(r=>r.ReceiverOrigins).Any(o=>o.ReferenceKind=="ProcedureCreation"));
Check("receiver-context-never-adds-dispatch-candidates",Wire.Encode(beforeGraph.Resolutions.Select(r=>r.Candidates).ToList())==Wire.Encode(positive.Map.Graph.Resolutions.Select(r=>r.Candidates.Select(c=>c with{EvidenceId=""}).ToList()).ToList()));
var nested=Build("nested",decl+create+"RUN firstHop.\nPROCEDURE firstHop:\nRUN invokeWorker.\nEND PROCEDURE.\n"+routine);Check("two-local-hops",Draft(nested).InstanceHandleFlow!.Facts.Single().InvocationPath.Count==2);
var negative=new Dictionary<string,string>{
 ["external-order"]=decl+"PROCEDURE initialize:\n"+create+"END PROCEDURE.\n"+routine,
 ["no-main-entry"]=decl+create+routine,
 ["use-before-init"]=decl+"RUN invokeWorker.\n"+create+routine,
 ["reinit"]=decl+create+"RUN invokeWorker.\nPROCEDURE initialize:\nRUN \"beta.p\" PERSISTENT SET h.\nEND PROCEDURE.\n"+routine,
 ["alias"]=decl+create+"aliasHandle = h.\nRUN invokeWorker.\n"+routine,
 ["escape"]=decl+create+"RUN mutate (INPUT-OUTPUT h).\nRUN invokeWorker.\n"+routine,
 ["conditional"]=decl+"IF TRUE THEN DO:\n"+create+"END.\nRUN invokeWorker.\n"+routine,
 ["shared"]=decl.Replace("VARIABLE","SHARED VARIABLE")+create+"RUN invokeWorker.\n"+routine,
 ["shadow"]=decl+create+"RUN invokeWorker.\nPROCEDURE invokeWorker:\n"+decl+use+"END PROCEDURE.\n",
 ["recursive"]=decl+create+"RUN invokeWorker.\nPROCEDURE invokeWorker:\nRUN invokeWorker.\n"+use+"END PROCEDURE.\n",
 ["effect-before-second-use"]=decl+create+"RUN invokeWorker.\nRUN invokeWorker.\n"+routine,
 ["event"]=decl+"ON CLOSE OF THIS-PROCEDURE DO:\nEND.\n"+create+"RUN invokeWorker.\n"+routine,
 ["statement-limit"]=string.Concat(Enumerable.Range(0,257).Select(i=>$"DEFINE VARIABLE h{i} AS HANDLE NO-UNDO.\n"))+create+use};
foreach(var (name,text) in negative){var x=Build(name,text);var f=Draft(x).InstanceHandleFlow;File.WriteAllText(Path.Combine(root,name+".json"),Wire.Encode(f));Check(name+"-no-invented-propagation",f is {ScanComplete:false,Facts.Count:0}&&f.Diagnostics.Count>0);}
var noContext=Build("no-context",decl+create+"RUN invokeWorker.\n"+routine,profile with{SchemaVersion=null});Check("missing-profile-keeps-unknown",Draft(noContext).InstanceHandleFlow is {ScanComplete:false,Facts.Count:0});
using(var cancel=new CancellationTokenSource()){cancel.Cancel();var cancelled=false;try{var partial=new AblDynamicAnalyzer().Analyze(positive.Snapshot,positive.Snapshot.Entries.Single(e=>e.Path=="main.p"),structure,values,new HashSet<string>(),cancellation:cancel.Token);cancelled=!partial.Complete&&partial.InstanceHandleFlow is null;}catch(OperationCanceledException){cancelled=true;}Check("cancellation-does-not-publish-proof",cancelled);}
var bad=draft with{InstanceHandleFlow=draft.InstanceHandleFlow with{RuntimeVerified=true}};var rejected=false;try{Workspace.ValidateDynamicDraft(bad,positive.Snapshot,positive.Snapshot.Entries.Single(e=>e.Path=="main.p"),structure,values,new HashSet<string>{"identify","invokeWorker"});}catch(InvalidOperationException){rejected=true;}Check("runtime-promotion-tamper-rejected",rejected);
var stale=Build("stale",decl+create+"RUN invokeWorker.\n"+routine);stale.W.Scan(stale.Source,"sports",profile with{Name="Changed profile"},[".p"]);var denied=false;try{_=stale.W.TraceDynamic(stale.Map.Id,stale.Map.Graph.Resolutions.Single().Id,"receiver");}catch(InvalidOperationException){denied=true;}Check("stale-profile-trace-rejected",denied);
var webState=Path.Combine(root,"web-state");new WorkspaceStore(webState).Update(_=>true);new ManagedCodeSources(webState,Path.GetDirectoryName(positive.Source)!,null,null,"sports",positive.Analysis).Change(new("sports","source","Own instance handle QA",true,profile,0,Guid.NewGuid()),default);
File.WriteAllText(Path.Combine(root,"launch.json"),Wire.Encode(new Launch(webState,Path.GetDirectoryName(positive.Source)!,positive.Analysis,positive.Snapshot.Id,positive.Map.Generation,profile)));
File.WriteAllText(Path.Combine(root,"sealed-positive.workspace.json"),File.ReadAllText(Path.Combine(positive.Analysis,"workspace.json")));
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,acceptsF2=false,runtimeBinding=false,datasetBinding=false}));
record Launch(string State,string Scope,string Analysis,string SnapshotId,long Generation,AnalysisProfile Profile);
