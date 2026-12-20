using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Rag.Core;
using Rag.Web;
var mode=args[0];var root=Path.GetFullPath(args[1]);
if(mode=="runtime-query-prepare"){await RuntimeQueryTests.Prepare(root,Path.GetFullPath(args[2]));return;}
if(mode=="runtime-query-check"){await RuntimeQueryTests.Check(root,Path.GetFullPath(args[2]));return;}
if(mode=="runtime-query-guards"){RuntimeQueryTests.Guards(root,Path.GetFullPath(args[2]));return;}
if(mode=="runtime-query-compat"){RuntimeQueryTests.Compatibility(root,Path.GetFullPath(args[2]));return;}
if(mode=="query-relation-prepare"){await QueryRelationTests.Prepare(root);return;}
if(mode=="query-relation-check"){await QueryRelationTests.Check(root);return;}
if(mode=="query-relation-guards"){QueryRelationTests.Guards(root);return;}
if(mode=="relation-intent"){RelationIntentTests.Run(root,Path.GetFullPath(args[2]),Path.GetFullPath(args[3]),Path.GetFullPath(args[4]));return;}
if(mode=="meaning-prepare"){SourceMeaningTests.Prepare(root);return;}
if(mode=="meaning-check"){SourceMeaningTests.Check(root);return;}
if(mode=="observed-hypotheses"){ObservedHypothesisTests.Run(root,Path.GetFullPath(args[2]),Path.GetFullPath(args[3]));return;}
if(mode=="observed-rules"){ObservedRuleTests.Run(root,Path.GetFullPath(args[2]),Path.GetFullPath(args[3]));return;}
if(mode=="instances"){InstanceTests.Run(root,Path.GetFullPath(args[2]),Path.GetFullPath(args[3]));return;}
if(mode=="instances-schema"){InstanceTests.Run(root,Path.GetFullPath(args[2]),Path.GetFullPath(args[3]),true);return;}
if(mode=="instances-callback"){InstanceTests.Run(root,Path.GetFullPath(args[2]),Path.GetFullPath(args[3]),true,true);return;}
if(mode is "edge" or "retire"){
 if(!OperatingSystem.IsWindows())throw new Exception("Owned Windows Edge required");
 using var launch=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"launch.json")));var config=launch.RootElement;
 var statePath=config.GetProperty("state").GetString()!;var analysis=config.GetProperty("analysis").GetString()!;
 if(mode=="retire"){var snapshot=new Workspace(analysis).GetSnapshot(config.GetProperty("snapshotId").GetString()!);new ManagedCodeSources(statePath,config.GetProperty("scope").GetString(),null,null,"own",analysis).Change(new("own",Path.GetRelativePath(config.GetProperty("scope").GetString()!,snapshot.Root).Replace(Path.DirectorySeparatorChar,'/'),"Local test source",false,snapshot.Profile,1,Guid.NewGuid()),default);return;}
 var store=new ServiceCredentialStore(statePath);var(a,allow)=store.Issue(new("scope-reader",[new("code:own","reader"),new("library:qa","reader")],1),"own-qa",DateTimeOffset.UtcNow);var(d,deny)=store.Issue(new("other-reader",[new("code:other","reader"),new("library:qa","reader")],1),"own-qa",DateTimeOffset.UtcNow);
 var policy=Path.Combine(root,"policy.json");File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
 using var p=new System.Diagnostics.Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};p.StartInfo.ArgumentList.Add("tests/Rag.Abl.ReceiverScopes.Tests/edge.cjs");p.StartInfo.ArgumentList.Add(root);
 try{p.Start();await p.StandardInput.WriteAsync(Wire.Encode(new{allowed=allow,denied=deny,policy}));p.StandardInput.Close();await p.WaitForExitAsync();Environment.ExitCode=p.ExitCode;}finally{store.Revoke(a.Id,DateTimeOffset.UtcNow);store.Revoke(d.Id,DateTimeOffset.UtcNow);}return;
}
if(mode=="public"){
 var w=new Workspace(Path.Combine(root,"state"));var u=w.DynamicUnits().Single(x=>x.Result.UnitPath=="OrderEntity.p").Result;var m=w.DynamicMaps().Single().Result;
 var pubCall=u.Analysis.Calls.Single(c=>c.Kind=="RunHandle");var expr=u.Analysis.Expressions.Single(e=>e.Id==pubCall.ReceiverExpressionId);var scoped=u.Analysis.ReceiverScopes!;
 File.WriteAllText(Path.Combine(root,"receiver-scope.json"),Wire.Encode(new{unit=u.UnitPath,scoped,expr,resolutions=m.Graph.Resolutions.Where(r=>r.UnitResultId==u.Id)}));
 if(expr.DeclarationId is null||expr.ScopeId is null||!scoped.Bindings.Any(b=>b.Name=="hSourceProc"&&b.DeclarationId==expr.DeclarationId)||scoped.RuntimeVerified)throw new Exception("Public receiver scope not linked");
 var trace=w.TraceDynamic(m.Id,m.Graph.Resolutions.Single(r=>r.LocalCallId==pubCall.Id&&r.UnitResultId==u.Id).Id,"receiver");File.WriteAllText(Path.Combine(root,"receiver-trace.json"),Wire.Encode(trace));
 if(!trace.Nodes.Any(n=>n.Symbol=="hSourceProc")||trace.Origins.Any(o=>o.ReferenceKind=="ProcedureCreation"))throw new Exception("Scope promoted or declaration missing");
 File.WriteAllText(Path.Combine(root,"contract-statuses.json"),Wire.Encode(w.ContractMaps().Where(x=>x.Current).Select(x=>x.Result.ChecksByStatus).ToList()));
 File.WriteAllText(Path.Combine(root,"sealed-analysis.workspace.json"),File.ReadAllText(Path.Combine(root,"state","workspace.json")));return;
}
if(mode!="core"||Directory.Exists(root))throw new Exception("core NEW_OUTPUT NATIVE_ROOT LEGACY_V2_SEAL FROZEN_RECORD");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
string Sha(string p){using var s=File.OpenRead(p);return Convert.ToHexStringLower(SHA256.HashData(s));}
var native=Path.GetFullPath(args[2]);var nativePids=new Dictionary<string,int>();using(var proof=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(native,"receipt.json")))){var p=proof.RootElement;Check("real-11-7-laboratory-all-nine-processes-closed",p.GetProperty("status").GetString()=="Captured"&&p.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&p.GetProperty("exeSha256").GetString()==AblLaboratoryRuns.CompilerSha256&&p.GetProperty("processes").GetArrayLength()==9&&p.GetProperty("processes").EnumerateArray().All(x=>x.GetProperty("closed").GetBoolean()&&x.GetProperty("exit").GetInt32()==0));foreach(var process in p.GetProperty("processes").EnumerateArray()){var label=process.GetProperty("label").GetString()!;nativePids[label]=process.GetProperty("pid").GetInt32();if(label!="copy")Check(label+"-native-read-only-flags",process.GetProperty("arguments").EnumerateArray().Any(a=>a.GetString()=="-RO")&&process.GetProperty("arguments").EnumerateArray().Any(a=>a.GetString()=="-1"));}}
using(var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(native,"hashes.json"))))Check("native-artifacts-fixed",hashes.RootElement.EnumerateArray().All(x=>Sha(Path.Combine(native,x.GetProperty("file").GetString()!))==x.GetProperty("sha256").GetString()));
var phase=new Regex(@"P-(?<pid>\d+) T-(?<tid>\d+).* RAGOBS\s+RAGOBS\|(?<phase>created|before|enter|after)\|(?<owner>\d+)\|(?<receiver>\d+)(?:\|(?<dataset>\d+))?$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
var observed=new Dictionary<string,List<Event>>();foreach(var name in new[]{"normal","second","absent","instances","reassign","noinit","copyrequest"}){
 var lines=File.ReadAllLines(Path.Combine(native,"capture",name+".trace.log"));var events=lines.Select((line,i)=>(Match:phase.Match(line),Line:i+1)).Where(x=>x.Match.Success).Select(x=>new Event(x.Match.Groups["phase"].Value,x.Match.Groups["owner"].Value,x.Match.Groups["receiver"].Value,x.Match.Groups["dataset"].Value,int.Parse(x.Match.Groups["pid"].Value),int.Parse(x.Match.Groups["tid"].Value),x.Line)).ToList();observed[name]=events;
 var marker=File.ReadAllLines(Path.Combine(native,"capture","markers-"+name+".txt"));Check(name+"-read-only-database-context",marker.Contains("NUM-DBS=1")&&marker.Contains("END-NUM-DBS=1")&&marker.Contains("COMPLETE=YES"));Check(name+"-events-bound-to-receipt-process",events.All(e=>e.Pid==nativePids[name])&&events.Select(e=>e.Tid).Distinct().Count()<=1);
 if(name=="noinit"){Check("noinit-is-native-error-not-confirmed-zero",events.Count==0&&lines.Any(l=>l.Contains("(5705)"))&&lines.Any(l=>l.Contains("(2125)")));continue;}
 var triples=events.Where(e=>e.Phase!="created").Chunk(3).ToList();Check(name+"-observed-during-call-identity",triples.All(t=>t.Length==3&&t[0].Phase=="before"&&t[1].Phase=="enter"&&t[2].Phase=="after"&&t.Select(e=>(e.Owner,e.Receiver,e.Dataset,e.Pid,e.Tid)).Distinct().Count()==1));
 var caller=marker.Single(l=>l.StartsWith("CALLER-DATASET="))[15..];Check(name+"-inner-reference-outer-copy-not-from-rows",triples.All(t=>t[0].Dataset!=caller));
}
var two=observed["instances"].Where(e=>e.Phase=="before").ToList();Check("two-instances-same-file-not-one-identity",two.Count==3&&two[0].Owner==two[2].Owner&&two[0].Receiver==two[2].Receiver&&two[0].Owner!=two[1].Owner&&two[0].Receiver!=two[1].Receiver&&two[0].Dataset!=two[1].Dataset);
var changed=observed["reassign"];Check("reassigned-handle-does-not-follow-original-creator",changed.First(e=>e.Phase=="created").Receiver!=changed.Single(e=>e.Phase=="before").Receiver);
File.WriteAllText(Path.Combine(root,"native-identity.json"),Wire.Encode(new{instrumented=true,observed,acceptsF2=false,runtimeGuarantee=false,negativeZeroIsUnknown=true}));
// Original direct-query reference is frozen separately; never index the comparison.
var record=Path.GetFullPath(args[4]);Check("same-independent-reference-not-read-by-product",Sha(Path.Combine(record,"reference-before-rag.json"))=="6c6905577f167b578fee194172cd7e49cb8b69d06d6d32e0b6f07d483f668b5f");using(var oracle=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(record,"reference-before-rag.json"))))foreach(var pair in new[]{("normal","1"),("second","2"),("absent","99999999")}){
 var want=oracle.RootElement.GetProperty("cases").GetProperty(pair.Item2);var marker=File.ReadAllLines(Path.Combine(native,"capture","markers-"+pair.Item1+".txt"));Check(pair.Item1+"-same-independent-frozen-result",marker.Contains("ROWS="+want.GetProperty("rows").GetInt32())&&marker.Contains("TOTAL="+want.GetProperty("total").GetString()));}
var history=Path.Combine(root,"history");new WorkspaceStore(history).Update(_=>true);var raw=File.ReadAllText(Path.GetFullPath(args[3]));File.WriteAllText(Path.Combine(history,"workspace.json"),raw);var old=WorkspaceStore.OpenReadOnly(history).Read(s=>s);Check("v2-history-valid-and-not-reinterpreted",old.DynamicUnits.Values.All(u=>u.AdapterVersion==AblDynamicAnalyzer.PreviousVersion&&u.Analysis.ReceiverScopes is null)&&File.ReadAllText(Path.Combine(history,"workspace.json"))==raw);
var profile=new AnalysisProfile{Name="Own physical receiver scopes",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion="own-source-shape",ProPath=["."],Defines=new()};
const string main="{shape.i}\nDEFINE VARIABLE h AS HANDLE NO-UNDO.\nRUN \"alpha.p\" PERSISTENT SET h.\nPROCEDURE invokeWorker:\nRUN identify IN h.\nEND PROCEDURE.\n";
const string shape="DEFINE TEMP-TABLE ownRow NO-UNDO FIELD Id AS INTEGER.\n";
(Workspace W,AblDynamicResult Unit,Snapshot Snapshot,string Source) Build(string name,string text=main,Dictionary<string,string>? includes=null,AnalysisProfile? p=null){var folder=Path.Combine(root,"cases",name);var source=Path.Combine(folder,"source");Directory.CreateDirectory(source);var files=new Dictionary<string,string>{{"main.p",text},{"alpha.p","PROCEDURE identify:\nEND PROCEDURE.\n"},{"shape.i",shape}};foreach(var f in includes??[])files[f.Key]=f.Value;foreach(var f in files){var file=Path.Combine(source,f.Key);Directory.CreateDirectory(Path.GetDirectoryName(file)!);File.WriteAllText(file,f.Value,new UTF8Encoding(false));}var w=new Workspace(Path.Combine(folder,"state"));var snapshot=w.Scan(source,"own",p??profile,[".p",".i"]).Snapshot;w.RunDynamic("own",1000);return(w,w.DynamicUnits().Single(u=>u.Result.UnitPath=="main.p").Result,snapshot,source);}
var positive=Build("positive");var input=positive.Unit.Analysis.ReceiverScopes!;var call=positive.Unit.Analysis.Calls.Single(c=>c.Kind=="RunHandle");var expression=positive.Unit.Analysis.Expressions.Single(e=>e.Id==call.ReceiverExpressionId);
Check("physical-include-unblocks-module-variable-scope",input.Bindings.Count==1&&expression.DeclarationId==input.Bindings[0].DeclarationId&&expression.ScopeId==input.Bindings[0].ScopeId&&!input.RuntimeVerified);
var state=WorkspaceStore.OpenReadOnly(Path.Combine(root,"cases","positive","state")).Read(s=>s);var module=state.ModuleUnits[positive.Unit.ModuleResultId];var values=state.Values[module.ValueResultId];var structure=state.StructureUnits[state.CallContracts[values.ContractResultId].StructureResultId];
var previous=new AblDynamicAnalyzer().Analyze(positive.Snapshot,positive.Snapshot.Entries.Single(e=>e.Path=="main.p"),structure,values,new HashSet<string>{"identify","invokeWorker"},adapterVersion:AblDynamicAnalyzer.PreviousVersion);
Check("red-previous-version-receiver-has-no-binding",previous.Expressions.Single(e=>e.Id==previous.Calls.Single(c=>c.Kind=="RunHandle").ReceiverExpressionId).DeclarationId is null);
Check("binding-does-not-prove-creation-or-order",positive.Unit.Analysis.InstanceHandleFlow is {Facts.Count:0,RuntimeVerified:false});
var again=new Workspace(Path.Combine(root,"cases","positive","state")).DynamicUnits().Single(u=>u.Result.UnitPath=="main.p").Result;Check("restart-keeps-bound-physical-scope",Wire.Encode(again)==Wire.Encode(positive.Unit));
var negatives=new Dictionary<string,(string Text,Dictionary<string,string>? Includes)>{["local-shadow"]=(main.Replace("PROCEDURE invokeWorker:","PROCEDURE invokeWorker:\nDEFINE VARIABLE h AS HANDLE NO-UNDO."),null),["typed-shadow"]=(main.Replace("PROCEDURE invokeWorker:","PROCEDURE invokeWorker:\nDEFINE VARIABLE h AS CHARACTER NO-UNDO."),null),["included-duplicate"]=(main,new(){{"shape.i",shape+"DEFINE VARIABLE h AS HANDLE NO-UNDO.\n"}}),["field-name-collision"]=(main,new(){{"shape.i",shape.Replace("Id","h")}}),["missing-include"]=(main.Replace("shape.i","absent.i"),null)};
foreach(var (name,fixture) in negatives){var x=Build(name,fixture.Text,fixture.Includes);Check(name+"-not-invented",x.Unit.Analysis.ReceiverScopes!.Bindings.Count==0);
 if(name=="missing-include"){var partial=x.W.ProfileIncludeMaps().Single().Result;var unrelated=x.W.Enqueue(x.Snapshot.Id,"own.unrelated","blocked","Own dependency negative",dependencies:[partial.TaskId]);Check("partial-map-does-not-unblock-other-task-types",x.W.Claim("own",kind:"own.unrelated",taskId:unrelated.Id) is null);}}
var ab=Build("AB",main.Replace("shape.i","choice.i"),includes:new(){{"A/choice.i",shape+"DEFINE VARIABLE h AS HANDLE NO-UNDO.\n"},{"B/choice.i",shape}},p:profile with{ProPath=["A","B","."]});var ba=Build("BA",main.Replace("shape.i","choice.i"),includes:new(){{"A/choice.i",shape+"DEFINE VARIABLE h AS HANDLE NO-UNDO.\n"},{"B/choice.i",shape}},p:profile with{ProPath=["B","A","."]});
Check("physical-PROPATH-order-not-mixed",ab.Unit.Analysis.ReceiverScopes!.Bindings.Count==0&&ba.Unit.Analysis.ReceiverScopes!.Bindings.Count==1);
var mixedCase=Build("case",main.Replace("IN h.","IN H."));Check("ABL-identifier-case-preserved",mixedCase.Unit.Analysis.ReceiverScopes!.Bindings.Count==1);
var abbreviated=Build("abbreviated-shadow",main.Replace("PROCEDURE invokeWorker:","PROCEDURE invokeWorker:\nDEF VAR h AS HANDLE NO-UNDO."));Check("abbreviated-declaration-not-assumed-absent",abbreviated.Unit.Analysis.ReceiverScopes!.Bindings.Count==0);
var noProfile=Build("missing-profile",p:profile with{SchemaVersion=null});Check("incomplete-profile-not-promoted",noProfile.Unit.Analysis.ReceiverScopes!.Bindings.Count==0);
var newer=Build("other-language",p:profile with{LanguageVersion="12.2"});Check("unvalidated-language-remains-unknown",newer.Unit.Analysis.ReceiverScopes!.Bindings.Count==0);
var unicode=Build("unverified-identifier",main.Replace(" h "," hé ").Replace(" h."," hé."));Check("identifier-outside-native-subset-not-promoted",unicode.Unit.Analysis.ReceiverScopes!.Bindings.Count==0);
bool Reject(Action action){try{action();return false;}catch(InvalidOperationException){return true;}}
var names=new HashSet<string>{"identify","invokeWorker"};var entry=positive.Snapshot.Entries.Single(e=>e.Path=="main.p");
Check("scope-runtime-promotion-rejected",Reject(()=>Workspace.ValidateDynamicDraft(positive.Unit.Analysis with{ReceiverScopes=input with{RuntimeVerified=true}},positive.Snapshot,entry,structure,values,names)));
Check("scope-other-root-rejected",Reject(()=>Workspace.ValidateDynamicDraft(positive.Unit.Analysis with{ReceiverScopes=input with{RootPath="other.p"}},positive.Snapshot,entry,structure,values,names)));
Check("missing-proof-does-not-authorize-unsafe-scope",Reject(()=>Workspace.ValidateDynamicDraft(positive.Unit.Analysis with{ReceiverScopes=input with{Bindings=[]}},positive.Snapshot,entry,structure,values,names)));
Check("receiver-proof-cannot-authorize-a-dynamic-target",Reject(()=>Workspace.ValidateDynamicDraft(positive.Unit.Analysis with{Calls=positive.Unit.Analysis.Calls.Select(c=>c.Id==call.Id?c with{Kind="RunValue",TargetExpressionId=expression.Id,ReceiverExpressionId=null}:c).ToList()},positive.Snapshot,entry,structure,values,names)));
using(var cancellation=new CancellationTokenSource()){cancellation.Cancel();var stopped=false;try{_=positive.W.ReadReceiverScopes(input.IncludeMapId,structure,cancellation.Token);}catch(OperationCanceledException){stopped=true;}Check("cancelled-scope-has-no-result",stopped);}
File.AppendAllText(Path.Combine(positive.Source,"shape.i"),"DEFINE VARIABLE h AS HANDLE NO-UNDO.\n");Check("changed-include-not-reused",positive.W.ReadReceiverScopes(input.IncludeMapId,structure).Bindings.Count==0);
var stale=Build("stale");var staleState=WorkspaceStore.OpenReadOnly(Path.Combine(root,"cases","stale","state")).Read(s=>s);var staleModule=staleState.ModuleUnits[stale.Unit.ModuleResultId];var staleStructure=staleState.StructureUnits[staleState.CallContracts[staleState.Values[staleModule.ValueResultId].ContractResultId].StructureResultId];stale.W.Scan(stale.Source,"own",profile with{Name="Changed"},[".p",".i"]);Check("stale-map-cannot-bind-new-profile",Reject(()=>stale.W.ReadReceiverScopes(stale.Unit.Analysis.ReceiverScopes!.IncludeMapId,staleStructure)));
File.WriteAllText(Path.Combine(root,"positive.json"),Wire.Encode(positive.Unit));File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,acceptsF2=false,staticInstanceBinding=false}));
record Event(string Phase,string Owner,string Receiver,string Dataset,int Pid,int Tid,int TraceLine);
