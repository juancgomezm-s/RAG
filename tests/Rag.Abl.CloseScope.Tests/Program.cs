using System.Text;
using System.Text.Json;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string n,bool pass){checks.Add(new{name=n,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(n);}
const string after="\nRUN cleanup.\nPROCEDURE cleanup:\nDEFINE VARIABLE marker AS INTEGER NO-UNDO.\nEND PROCEDURE.\n";
const string simple="DEFINE VARIABLE flag AS LOGICAL NO-UNDO.\nON CLOSE OF THIS-PROCEDURE DO:\nASSIGN flag = TRUE.\nRUN cleanup.\nEND.\n";
var cases=new Dictionary<string,string>{["simple"]=simple+after,["nested"]="PROCEDURE outer:\nON CLOSE OF THIS-PROCEDURE DO:\nIF TRUE THEN DO:\nASSIGN flag = 1.\nEND.\nEND.\nASSIGN outside = 2.\nEND PROCEDURE.\n"+after,["two"]=simple+simple+after,["missing"]="ON CLOSE OF THIS-PROCEDURE DO:\nRUN cleanup.\n",["wrong-end"]="ON CLOSE OF THIS-PROCEDURE DO:\nRUN cleanup.\nEND PROCEDURE.\n",["other-target"]="ON CLOSE OF hOther DO:\nRUN cleanup.\nEND.\n",["other-event"]="ON OPEN OF THIS-PROCEDURE DO:\nRUN cleanup.\nEND.\n",["lower"]="on close of this-procedure do:\nrun cleanup.\nend.\n"+after};
var current=new Dictionary<string,AblStructureDraft>();var historical=new Dictionary<string,AblStructureDraft>();
foreach(var (name,text) in cases){var source=Path.Combine(root,name,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"entry.p"),text,new UTF8Encoding(false));var w=new Workspace(Path.Combine(root,name,"state"));var snapshot=w.Scan(source,"own",new AnalysisProfile{Name="Own CLOSE scope",LanguageVersion="11.7",EncodingName="utf-8",ProPath=["."],Defines=new()},[".p"]).Snapshot;var unit=snapshot.Entries.Single(e=>e.Path=="entry.p");var analyzer=new AblStructureAnalyzer();current[name]=analyzer.Analyze(snapshot,unit);historical[name]=analyzer.Analyze(snapshot,unit,adapterVersion:AblStructureAnalyzer.LikeFieldsVersion);}
File.WriteAllText(Path.Combine(root,"current.json"),Wire.Encode(current));File.WriteAllText(Path.Combine(root,"historical-v10.json"),Wire.Encode(historical));
if(args.Length>1&&args[1]=="baseline"){Check("RED-simple-recovers-delimited-structure",current["simple"].Complete);return;}
foreach(var name in new[]{"simple","nested","two","lower"}){
 var d=current[name];Check(name+"-complete-syntax-not-safe-binding",d.Complete&&!d.LocalBindingSafe);
 Check(name+"-event-and-body-evidence",d.Diagnostics.Any(x=>x.Code=="STRUCT_CLOSE_SCOPE")&&d.Diagnostics.Any(x=>x.Code=="STRUCT_CLOSE_BODY"));
 Check(name+"-following-routines-closed",d.Routines.All(r=>r.Closed)&&d.Routines.Any(r=>r.Name=="cleanup"));
 Check(name+"-no-execution-or-local-binding-inferred",d.Calls.All(c=>c.Binding!=AblLocalBinding.UniqueLocalDefinition)&&d.DataReferences.All(x=>x.BufferDeclarationId is null));
 Check(name+"-historical-v10-remains-partial",!historical[name].Complete&&historical[name].Diagnostics.Any(x=>x.Code=="STRUCT_UNSUPPORTED_SCOPE")&&!historical[name].Diagnostics.Any(x=>x.Code.StartsWith("STRUCT_CLOSE_",StringComparison.Ordinal)));
}
var s=current["simple"];var calls=s.Calls.Where(x=>x.Kind==AblCallKind.Run&&x.Name=="cleanup").OrderBy(x=>x.Location.ByteOffset).ToArray();
Check("body-call-preserved-unknown-scope-and-exterior-restored",calls.Length==2&&calls[0].ScopeId is null&&calls[1].ScopeId==AblStructureAnalyzer.MainScope);
Check("body-assignment-not-discarded",s.DataReferences.Any(x=>x.TargetName=="flag"&&x.ScopeId is null));
var body=s.Diagnostics.Single(x=>x.Code=="STRUCT_CLOSE_BODY").Location!;var bytes=Encoding.UTF8.GetBytes(cases["simple"]);var bodyText=Encoding.UTF8.GetString(bytes.AsSpan((int)body.ByteOffset,(int)body.ByteLength));
Check("body-span-includes-statement-not-following-code",bodyText.Contains("ASSIGN flag = TRUE",StringComparison.Ordinal)&&bodyText.Contains("RUN cleanup",StringComparison.Ordinal)&&!bodyText.Contains("PROCEDURE cleanup",StringComparison.Ordinal));
var nested=current["nested"];var outer=nested.Routines.Single(r=>r.Name=="outer");Check("scope-resumes-enclosing-routine",nested.DataReferences.Any(x=>x.TargetName=="outside"&&x.ScopeId==outer.Id));
foreach(var name in new[]{"missing","wrong-end","other-target","other-event"})Check(name+"-still-partial-unknown",!current[name].Complete&&!current[name].LocalBindingSafe);
Check("missing-close-no-complete-body-claim",!current["missing"].Diagnostics.Any(x=>x.Code=="STRUCT_CLOSE_BODY"));
var storedSource=Path.Combine(root,"stored","source");Directory.CreateDirectory(storedSource);File.WriteAllText(Path.Combine(storedSource,"entry.p"),cases["simple"],new UTF8Encoding(false));var stored=new Workspace(Path.Combine(root,"stored","state"));var storedSnapshot=stored.Scan(storedSource,"own",new AnalysisProfile{Name="Own stored CLOSE evidence",LanguageVersion="11.7",EncodingName="utf-8",ProPath=["."],Defines=new()},[".p"]).Snapshot;
Check("new-version-publishes-structural-map",stored.RunStructure("own",1000).MapState=="Resuelta");var structural=stored.StructureUnits().Single().Result;var bodyIndex=structural.Analysis.Diagnostics.FindIndex(x=>x.Code=="STRUCT_CLOSE_BODY");var bodyId=structural.EvidenceByItem["diagnostic:"+bodyIndex];var quote=stored.ReadAblEvidenceBatch("own",storedSource,storedSnapshot.Id,[bodyId]).Single();
Check("persisted-body-citation-reads-exact-original",quote.Text==bodyText&&quote.RangeSha256==Wire.Hash(bodyText)&&quote.Evidence.SourceSha256==storedSnapshot.Entries.Single(e=>e.Path=="entry.p").Sha256);
if(args.Length>1){var prior=Wire.Decode<Dictionary<string,AblStructureDraft>>(File.ReadAllText(Path.Combine(args[1],"historical-v10.json")));Check("v10-parser-byte-exact-before-after",Wire.Encode(prior)==Wire.Encode(historical));}
if(args.Length>2){using var doc=JsonDocument.Parse(File.ReadAllBytes(args[2]));var text=doc.RootElement.GetProperty("payload").GetString()!;Check("legacy-envelope-integrity",Wire.Hash(text)==doc.RootElement.GetProperty("sha256").GetString());var state=Wire.Decode<WorkspaceState>(text);var before=Wire.Encode(state);WorkspaceStore.Validate(state);Check("legacy-state-valid-without-upgrade-or-mutation",Wire.Encode(state)==before&&state.StructureUnits.Values.All(x=>x.AdapterVersion==AblStructureAnalyzer.LikeFieldsVersion));
 var directory=Path.Combine(root,"legacy-read");Directory.CreateDirectory(directory);File.Copy(args[2],Path.Combine(directory,"workspace.json"));var oldBytes=File.ReadAllBytes(Path.Combine(directory,"workspace.json"));var legacy=new Workspace(directory);
 Check("historical-v10-not-offered-as-current",legacy.StructureUnits().Count==0&&legacy.StructureUnits(all:true).Count==state.StructureUnits.Count);
 Check("historical-read-keeps-exact-file",oldBytes.SequenceEqual(File.ReadAllBytes(Path.Combine(directory,"workspace.json"))));
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,parser=AblStructureAnalyzer.Version,runtimeObserved=false,acceptsF2=false}));
