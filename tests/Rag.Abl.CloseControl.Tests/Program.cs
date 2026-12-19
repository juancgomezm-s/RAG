using System.Text;
using System.Text.Json;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
const string simple="DEFINE VARIABLE flag AS INTEGER NO-UNDO.\nASSIGN flag = 1.\nON CLOSE OF THIS-PROCEDURE DO:\nIF flag = 1 THEN DO:\nASSIGN flag = 2.\nEND.\nRUN cleanup.\nEND.\nASSIGN flag = 3.\n";
var cases=new Dictionary<string,string>{["simple"]=simple,["normal"]="DEFINE VARIABLE flag AS INTEGER NO-UNDO.\nASSIGN flag = 1.\nASSIGN flag = 3.\n",["empty"]="ON CLOSE OF THIS-PROCEDURE DO:\nEND.\nASSIGN flag = 3.\n",["lower"]="on close of this-procedure do:\nreturn.\nend.\nassign flag = 3.\n",["outer-loop"]="outerLoop: DO:\nON CLOSE OF THIS-PROCEDURE DO:\nLEAVE outerLoop.\nEND.\nASSIGN flag = 3.\nEND.\n",["missing"]="ON CLOSE OF THIS-PROCEDURE DO:\nRUN cleanup.\n",["wrong-end"]="ON CLOSE OF THIS-PROCEDURE DO:\nRUN cleanup.\nEND PROCEDURE.\n",["other-event"]="ON OPEN OF THIS-PROCEDURE DO:\nRUN cleanup.\nEND.\n",["other-target"]="ON CLOSE OF hOther DO:\nRUN cleanup.\nEND.\n",["nested-event"]="ON CLOSE OF THIS-PROCEDURE DO:\nON CLOSE OF THIS-PROCEDURE DO:\nEND.\nEND.\n"};
var drafts=new Dictionary<string,AblControlDraft>();
foreach(var (name,text) in cases){var source=Path.Combine(root,name,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"entry.p"),text,new UTF8Encoding(false));var w=new Workspace(Path.Combine(root,name,"state"));var snapshot=w.Scan(source,"own",new AnalysisProfile{Name="Own event control",LanguageVersion="11.7",EncodingName="utf-8",ProPath=["."],Defines=new()},[".p"]).Snapshot;drafts[name]=new AblControlAnalyzer().Analyze(snapshot,snapshot.Entries.Single(e=>e.Path=="entry.p"));}
File.WriteAllText(Path.Combine(root,"current.json"),Wire.Encode(drafts));
if(args.Length>1&&args[1]=="baseline"){
 var source=Path.Combine(root,"history","source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"entry.p"),cases["normal"],new UTF8Encoding(false));
 File.WriteAllText(Path.Combine(source,"schema.df"),"ADD DATABASE \"lab\"\nADD TABLE \"OwnRecord\"\nADD FIELD \"Id\" OF \"OwnRecord\" AS integer\n EXTENT 0\n.\n");
 var w=new Workspace(Path.Combine(root,"history","state"));w.Scan(source,"own",new AnalysisProfile{Name="Own historical control and data",LanguageVersion="11.7",EncodingName="utf-8",ProPath=["."],Defines=new()},[".p",".df"]);
 var data=w.RunData("own",["schema.df"],1000);File.WriteAllText(Path.Combine(root,"historical-data-result.json"),Wire.Encode(data));
 File.Copy(Path.Combine(root,"history","state","workspace.json"),Path.Combine(root,"historical-v2.workspace.json"));
}
if(args.Length>1&&args[1]=="baseline"){Check("RED-event-region-delimits-without-main-fallthrough",drafts["simple"].Complete&&drafts["simple"].Nodes.Any(n=>n.Kind=="EventRegion"));return;}
Check("event-region-delimits-without-main-fallthrough",drafts["simple"].Complete&&drafts["simple"].Nodes.Any(n=>n.Kind=="EventRegion"));
HashSet<string> Reach(AblControlDraft d){var reached=new HashSet<string>(d.Nodes.Where(n=>n.Kind=="Module").Select(n=>n.Id));bool changed;do{changed=false;foreach(var e in d.Edges.Where(e=>e.Kind is not("Contains" or "PolicyDeclared" or "CatchDeclared" or "FinallyDeclared")))if(reached.Contains(e.From))changed|=reached.Add(e.To);}while(changed);return reached;}
foreach(var name in new[]{"simple","empty","lower","outer-loop"}){
 var d=drafts[name];var ev=d.Nodes.Single(n=>n.Kind=="EventRegion");var reached=Reach(d);
 Check(name+"-syntax-complete-activation-unknown",d.Complete&&d.ContextUnknown&&d.Diagnostics.Any(x=>x.Code=="CONTROL_EVENT_ACTIVATION_UNKNOWN"));
 Check(name+"-declaration-own-scope-no-dispatch",ev.Role=="Declaration"&&ev.ScopeId==ev.Id&&ev.Effects.Count==0&&ev.Transfers.Count==0&&d.Edges.All(e=>e.Kind=="Contains"||e.From!=ev.Id&&e.To!=ev.Id));
 Check(name+"-event-body-not-main-reachable",d.Nodes.Where(n=>n.ScopeId==ev.Id).All(n=>!reached.Contains(n.Id)));
 var text=cases[name];var following=text.LastIndexOf("assign flag = 3.",StringComparison.OrdinalIgnoreCase);var node=d.Nodes.Single(n=>n.Kind=="Statement"&&n.Header!.ByteOffset==following);
 Check(name+"-following-statement-remains-normal",reached.Contains(node.Id)&&node.ScopeId!=ev.Id);
 var entry=new InventoryEntry("entry.p",false,Encoding.UTF8.GetByteCount(text),new string('a',64),EntryState.Incluida,null,null);Workspace.ValidateControlDraft(d,entry);
 Check(name+"-validated-draft",true);
}
foreach(var name in new[]{"missing","wrong-end","other-event","other-target","nested-event"})Check(name+"-partial-with-cause",!drafts[name].Complete&&drafts[name].Diagnostics.Count>0);
Check("incomplete-close-does-not-claim-full-body",!drafts["missing"].Diagnostics.Any(x=>x.Code=="CONTROL_EVENT_BODY_UNKNOWN"));
Check("event-transfer-does-not-capture-enclosing-loop",!drafts["outer-loop"].Edges.Any(e=>e.Kind=="LEAVETargetCandidate")&&drafts["outer-loop"].Edges.Any(e=>e.Kind=="TransferTargetUnknown"));
Check("normal-flow-unaffected",drafts["normal"].Complete&&Reach(drafts["normal"]).Count>2&&!drafts["normal"].Nodes.Any(n=>n.Kind=="EventRegion"));
var ownSource=Path.Combine(root,"simple","source");var stored=new Workspace(Path.Combine(root,"simple","state"));var snapshotNow=stored.Snapshots().Single();
Check("run-control-publishes-delimited-map",stored.RunControl("own",1000).MapState=="Resuelta");
var storedUnit=stored.ControlUnits().Single().Result;var region=storedUnit.Analysis.Nodes.Single(n=>n.Kind=="EventRegion");var id=storedUnit.EvidenceByItem["extent:"+region.Id];var quote=stored.ReadAblEvidenceBatch("own",ownSource,snapshotNow.Id,[id]).Single();
Check("exact-event-citation-preserves-original-not-following",quote.Text is {} quotedText&&quotedText.StartsWith("ON CLOSE OF THIS-PROCEDURE DO:",StringComparison.Ordinal)&&quotedText.Contains("RUN cleanup",StringComparison.Ordinal)&&!quotedText.Contains("flag = 3",StringComparison.Ordinal));
var map=stored.ControlMaps().Single().Result;var bodyOffset=cases["simple"].IndexOf("ASSIGN flag = 2",StringComparison.Ordinal);var context=stored.ControlContext(map.Id,"entry.p",bodyOffset);
Check("body-context-retains-event-ancestor-unknown",context.ContextUnknown&&context.Ancestors.Any(n=>n.Node.Kind=="EventRegion")&&context.Ancestors.First().Node.ScopeId==region.Id);
var outside=stored.ControlContext(map.Id,"entry.p",cases["simple"].IndexOf("ASSIGN flag = 3",StringComparison.Ordinal));
Check("outside-context-is-not-event-body",outside.Ancestors.All(n=>n.Node.Kind!="EventRegion"));
bool Reject(Action a){try{a();return false;}catch(InvalidOperationException){return true;}}
var unitNow=snapshotNow.Entries.Single(e=>e.Path=="entry.p");var draft=drafts["simple"];var module=draft.Nodes.Single(n=>n.Kind=="Module");
Check("forged-main-to-event-edge-rejected",Reject(()=>Workspace.ValidateControlDraft(draft with{Edges=draft.Edges.Append(new("own-tamper",module.Id,region.Id,"NextCandidate",module.Id)).ToList()},unitNow)));
Check("forged-event-context-known-rejected",Reject(()=>Workspace.ValidateControlDraft(draft with{ContextUnknown=false},unitNow)));
Check("v2-does-not-accept-new-event-node",Reject(()=>Workspace.ValidateControlDraft(draft,unitNow,true,false)));
foreach(var limit in new[]{3,4,5,6,8,12}){var bounded=new AblControlAnalyzer().Analyze(snapshotNow,unitNow,limits:new(MaxNodes:limit));Check("budget-"+limit+"-partial",!bounded.Complete&&bounded.Diagnostics.Any(x=>x.Code=="CONTROL_BUDGET"));Workspace.ValidateControlDraft(bounded,unitNow);}
foreach(var limit in new[]{1,2,4,6,10}){var bounded=new AblControlAnalyzer().Analyze(snapshotNow,unitNow,limits:new(MaxEdges:limit));Check("edge-budget-"+limit+"-partial",!bounded.Complete&&bounded.Diagnostics.Any(x=>x.Code=="CONTROL_BUDGET"));Workspace.ValidateControlDraft(bounded,unitNow);}
var cancelled=false;using(var cts=new CancellationTokenSource()){cts.Cancel();try{cancelled=!new AblControlAnalyzer().Analyze(snapshotNow,unitNow,cancellation:cts.Token).Complete;}catch(OperationCanceledException){cancelled=true;}}Check("cancellation-no-completion",cancelled);
if(args.Length>1){var prior=Wire.Decode<Dictionary<string,AblControlDraft>>(File.ReadAllText(Path.Combine(args[1],"current.json")));var historical=new Dictionary<string,AblControlDraft>();foreach(var (name,_) in cases){var w=new Workspace(Path.Combine(root,name,"state"));var s=w.Snapshots().Single();historical[name]=new AblControlAnalyzer().Analyze(s,s.Entries.Single(e=>e.Path=="entry.p"),adapterVersion:AblControlAnalyzer.ObjectScopesVersion);}Check("v2-parser-exact-before-after",Wire.Encode(prior)==Wire.Encode(historical));
 var file=Path.Combine(args[1],"history","state","workspace.json");var before=File.ReadAllBytes(file);using var doc=JsonDocument.Parse(before);var payload=doc.RootElement.GetProperty("payload").GetString()!;Check("v2-envelope-hash",Wire.Hash(payload)==doc.RootElement.GetProperty("sha256").GetString());var state=Wire.Decode<WorkspaceState>(payload);var original=Wire.Encode(state);WorkspaceStore.Validate(state);Check("v2-state-including-data-map-valid-unmodified",state.ControlMaps.Count>0&&state.DataMaps.Count>0&&Wire.Encode(state)==original);var old=new Workspace(Path.GetDirectoryName(file)!);Check("v2-results-historical-not-current",old.ControlUnits().Count==0&&old.ControlMaps().Count==0&&old.ControlUnits(all:true).Count>0);Check("v2-reading-does-not-write",before.SequenceEqual(File.ReadAllBytes(file)));
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,parser=AblControlAnalyzer.Version,activationVerified=false,nativeRerun=false,acceptsF2=false}));
