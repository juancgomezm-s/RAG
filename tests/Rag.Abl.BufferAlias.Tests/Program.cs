using System.Text;
using System.Text.Json;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
const string schema="ADD DATABASE \"sports2000\"\nADD TABLE \"Customer\"\nADD FIELD \"CustNum\" OF \"Customer\" AS integer\n EXTENT 0\n.\n";
const string declarations="DEFINE TEMP-TABLE Customer NO-UNDO FIELD CustNum AS INTEGER.\nDEFINE BUFFER physical FOR Customer.\nDEFINE BUFFER localRow FOR TEMP-TABLE Customer.\n";
const string reads="FIND physical WHERE physical.CustNum = 1 NO-LOCK NO-ERROR.\nFOR EACH physical NO-LOCK WHERE physical.CustNum = 1:\nEND.\nFIND localRow WHERE localRow.CustNum = -99 NO-LOCK NO-ERROR.\n";
(Workspace W,AblDataMap Map,DataLineageResult Lineage) Analyze(string name,string text,string df=schema,string encoding="iso-8859-1"){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"probe.p"),text,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),df,new UTF8Encoding(false));
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own static alias contrast",LanguageVersion="11.7",SchemaVersion="selected/1",EncodingName=encoding,ProPath=["."],Defines=new()},[".p",".df"]);var run=w.RunData("probe",["schema.df"],maxTasks:1000);Check(name+"-data-complete",run.MapState=="Resuelta");var map=w.DataMaps().Single().Result;
 w.RunModules("probe",maxTasks:1000);var modules=w.ModuleMaps().Single().Result;var tp=w.PrepareSchemaTypes(map.Id,modules.ValueMapId,new("alias"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,modules.Id,new("alias"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;
 File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,l}));return(w,map,l);
}
void AliasProof((Workspace W,AblDataMap Map,DataLineageResult Lineage) x,string prefix){
 var records=x.Map.Graph.Bindings.Where(b=>b.Name=="physical"&&b.Role=="ReadRecord").ToList();
 Check(prefix+"-FIND-and-FOR-use-physical-candidate",records.Count==2&&records.All(b=>b.CandidateIds.Count==1&&b.Status!="TemporaryTable"&&b.Reasons.Contains("BUFFER_FOR_DATABASE_CANDIDATE_PRECEDENCE")));
 Check(prefix+"-physical-field-not-shadowed",x.Map.Graph.Bindings.Where(b=>b.Name=="physical.CustNum").All(b=>b.CandidateIds.Count==1&&b.Status!="TemporaryTable"));
 Check(prefix+"-alias-declaration-cited",records.All(b=>b.DeclarationEvidenceId is not null));
 Check(prefix+"-explicit-TEMP-TABLE-alias-is-temporary-not-physical",x.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("localRow",StringComparison.Ordinal)==true).All(b=>b.CandidateIds.Count==0&&b.Status=="TemporaryTable"&&b.Reasons.Contains("EXPLICIT_TEMP_TABLE_BUFFER_ALIAS")));
 Check(prefix+"-temp-alias-and-table-declarations-cited",x.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("localRow",StringComparison.Ordinal)==true).All(b=>b.DeclarationEvidenceId is not null&&b.TargetDeclarationEvidenceId is not null));
 Check(prefix+"-lineage-static-not-observed",x.Lineage.Report.Decision=="PotentialLineageOnly"&&x.Lineage.Report.Edges.Any(e=>e.Kind=="SchemaRecordReadCandidate")&&!x.Lineage.Report.Edges.Any(e=>e.Kind.Contains("Observed",StringComparison.Ordinal)));
 var ids=x.Lineage.Report.Nodes.SelectMany(n=>n.EvidenceIds).Concat(x.Lineage.Report.Edges.SelectMany(e=>e.EvidenceIds)).Distinct().ToList();var unit=x.W.DataUnits().Single().Result;
 Check(prefix+"-original-citations-open",x.W.ReadAblEvidenceBatch("probe",Path.Combine(root,prefix,"source"),unit.SnapshotId,ids).Count==ids.Count);
 Check(prefix+"-no-persistent-write-inferred",x.Map.Graph.Bindings.Where(b=>b.Role is "WriteRecord" or "CreateRecord" or "WriteField").All(b=>b.CandidateIds.Count==0));
}
var positive=Analyze("positive",declarations+reads);AliasProof(positive,"positive");
var qualified=Analyze("qualified",(declarations+reads).Replace("physical FOR Customer","physical FOR sports2000.Customer",StringComparison.Ordinal));AliasProof(qualified,"qualified");
var direct=Analyze("direct-temp",declarations+"CREATE Customer.\nFIND Customer WHERE Customer.CustNum = -99 NO-LOCK.\n");Check("direct-temp-homonym-stays-temporary",direct.Map.Graph.Bindings.All(b=>b.CandidateIds.Count==0&&b.Status=="TemporaryTable"));
var missing=Analyze("schema-omitted",declarations+reads,schema.Replace("\"Customer\"","\"Other\"",StringComparison.Ordinal));Check("missing-schema-no-fabricated-temp-alias",missing.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("physical",StringComparison.Ordinal)==true).All(b=>b.CandidateIds.Count==0&&b.Status=="ContextUnknown"));
var dynamic=Analyze("dynamic","DEFINE VARIABLE target AS CHARACTER NO-UNDO.\nDEFINE BUFFER physical FOR VALUE(target).\nFIND physical NO-LOCK.\n",schema.Replace("\"Customer\"","\"physical\"",StringComparison.Ordinal));Check("dynamic-target-no-fabricated-homonym",dynamic.Map.Graph.Bindings.All(b=>b.CandidateIds.Count==0&&b.Status=="ContextUnknown"));
var duplicate=Analyze("duplicate",declarations+"DEFINE BUFFER physical FOR Customer.\n"+reads);Check("duplicate-alias-no-target",duplicate.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("physical",StringComparison.Ordinal)==true).All(b=>b.CandidateIds.Count==0&&b.Status=="ContextUnknown"));
var after=Analyze("after-use",reads+declarations);Check("declaration-after-use-unknown",after.Map.Graph.Bindings.All(b=>b.CandidateIds.Count==0&&b.Status=="ContextUnknown"));
var ambiguous=Analyze("ambiguous",declarations+reads,schema.Replace("\n.\n","\n",StringComparison.Ordinal)+schema.Replace("sports2000","other",StringComparison.Ordinal));Check("two-schema-candidates-never-pick-one",ambiguous.Map.Graph.Bindings.Where(b=>b.Name=="physical").All(b=>b.CandidateIds.Count==2&&b.Status=="ContextUnknown"));
void TempUnknown(string name,string code){var x=Analyze(name,code);Check(name+"-never-physical-or-invented-temporary",x.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("localRow",StringComparison.Ordinal)==true).ToList() is {Count:>0} bindings&&bindings.All(b=>b.CandidateIds.Count==0&&b.Status=="ContextUnknown"&&b.TargetDeclarationEvidenceId is null));}
TempUnknown("temp-missing","DEFINE BUFFER localRow FOR TEMP-TABLE Customer.\nFIND localRow NO-LOCK.\n");
TempUnknown("temp-after-alias","DEFINE BUFFER localRow FOR TEMP-TABLE Customer.\nDEFINE TEMP-TABLE Customer NO-UNDO FIELD CustNum AS INTEGER.\nFIND localRow NO-LOCK.\n");
TempUnknown("temp-duplicate",declarations+"DEFINE TEMP-TABLE Customer NO-UNDO FIELD CustNum AS INTEGER.\nFIND localRow NO-LOCK.\n");
TempUnknown("temp-qualified-invalid",declarations.Replace("TEMP-TABLE Customer.\n","TEMP-TABLE sports2000.Customer.\n",StringComparison.Ordinal)+"FIND localRow NO-LOCK.\n");
TempUnknown("temp-extra-options",declarations.Replace("TEMP-TABLE Customer.\n","TEMP-TABLE Customer UNKNOWN.\n",StringComparison.Ordinal)+"FIND localRow NO-LOCK.\n");
TempUnknown("temp-quoted-alias",declarations.Replace("BUFFER localRow", "BUFFER \"localRow\"",StringComparison.Ordinal)+"FIND localRow NO-LOCK.\n");
TempUnknown("temp-field-missing",declarations+"ASSIGN localRow.MissingField = 1.\n");
TempUnknown("temp-dynamic-target","DEFINE VARIABLE target AS CHARACTER NO-UNDO.\nDEFINE BUFFER localRow FOR TEMP-TABLE VALUE(target).\nFIND localRow NO-LOCK.\n");
TempUnknown("temp-routine-scope",declarations+"PROCEDURE inner:\nFIND localRow NO-LOCK.\nEND PROCEDURE.\n");
TempUnknown("temp-include-scope",declarations+"{missing.i}\nFIND localRow NO-LOCK.\n");
var likeOnly=Analyze("LIKE-schema-not-read","DEFINE TEMP-TABLE ttCard NO-UNDO LIKE sports2000.Customer.\n");Check("LIKE-alone-is-never-data-read",likeOnly.Map.Graph.Bindings.Count==0&&likeOnly.Lineage.Report.Edges.All(e=>e.Kind!="SchemaRecordReadCandidate"));
TempUnknown("LIKE-inherited-field-unexpanded","DEFINE TEMP-TABLE Customer NO-UNDO LIKE sports2000.Customer.\nDEFINE BUFFER localRow FOR TEMP-TABLE Customer.\nASSIGN localRow.CustNum = 1.\n");
Check("v9-lineage-reopens",new Workspace(Path.Combine(root,"positive/state")).DataLineageResults().Single().Result.Id==positive.Lineage.Id);
var utf8=Analyze("utf8-lines","/* año\rsegunda línea */\rDEFINE BUFFER physical FOR sports2000.Customer.\rFIND physical NO-LOCK.\r",encoding:"utf-8");
var utf8Unit=utf8.W.DataUnits().Single().Result;var utf8Binding=utf8.Map.Graph.Bindings.Single();
var lineExcerpt=utf8.W.ReadAblEvidence("probe",Path.Combine(root,"utf8-lines/source"),utf8Unit.SnapshotId,utf8Binding.SourceEvidenceId);
Check("UTF8-multibyte-and-CR-only-original-line",lineExcerpt.StartLine==4&&lineExcerpt.EndLine==4);
Check("optional-read-lines-do-not-change-export-contract",!Wire.Encode(lineExcerpt).Contains("startLine",StringComparison.Ordinal));
if(args.Length>2){
 var legacy=Path.GetFullPath(args[2]);var old=Wire.Decode<AblDataMap>(File.ReadAllText(Path.Combine(legacy,"baseline.json")));var reopened=new Workspace(Path.Combine(legacy,"state"));
 Check("v7-map-byte-equivalent-not-reinterpreted",old.AdapterVersion==AblDataAnalyzer.FieldCopyVersion&&Wire.Encode(reopened.DataMaps(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old)&&old.Graph.Bindings.Where(b=>b.Name=="physical").All(b=>b.Status=="TemporaryTable"));
 reopened.RunData("probe",["schema.df"],maxTasks:1000);Check("new-contract-coexists-with-history",reopened.DataMaps(all:true).Select(v=>v.Result.AdapterVersion).Contains(AblDataAnalyzer.Version)&&Wire.Encode(reopened.DataMaps(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old));
}
if(args.Length>3){
 var legacy=Path.GetFullPath(args[3]);using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(legacy,"report.json")));var old=Wire.Decode<AblDataMap>(doc.RootElement.GetProperty("map").GetRawText());var w=new Workspace(Path.Combine(legacy,"state"));
 var previousData=w.DataUnits(all:true).Single(v=>v.Result.Id==old.UnitResultIds.Single()).Result;var previousStructure=w.StructureUnits(all:true).Single(v=>v.Result.Id==previousData.StructureResultId).Result;
 Check("v8-data-and-v7-structure-reopen-unchanged",old.AdapterVersion==AblDataAnalyzer.BufferAliasVersion&&previousStructure.AdapterVersion==AblStructureAnalyzer.PreviousV7Version&&Wire.Encode(w.DataMaps(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old));
 var snapshot=w.GetSnapshot(previousStructure.SnapshotId);var unit=snapshot.Entries.Single(e=>e.Path=="probe.p");var draft=new AblStructureAnalyzer().Analyze(snapshot,unit,adapterVersion:AblStructureAnalyzer.PreviousV7Version);
 Check("historical-structure-parser-is-byte-equivalent",Wire.Encode(draft)==Wire.Encode(previousStructure.Analysis));
 w.RunData("probe",["schema.df"],maxTasks:1000);
 Check("v9-adds-result-without-rewriting-v8",Wire.Encode(w.DataMaps(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old)&&w.DataMaps().Single().Result.AdapterVersion==AblDataAnalyzer.Version);
}
if(args.Length>1){
 var lab=Path.GetFullPath(args[1]);using var receipt=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"receipt.json")));var r=receipt.RootElement;
 Check("native-fixed-11.7-and-processes-closed",r.GetProperty("status").GetString()=="Passed"&&r.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&r.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
 string Sha(string p)=>Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)));
 using var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"hashes.json")));Check("native-artifact-hashes-intact",hashes.RootElement.EnumerateArray().All(f=>Sha(Path.Combine(lab,f.GetProperty("file").GetString()!))==f.GetProperty("sha256").GetString()));
 Check("reference-frozen-before-RAG",Sha(Path.Combine(lab,"capture/reference.txt")).Equals(r.GetProperty("referenceSha256").GetString(),StringComparison.OrdinalIgnoreCase)&&DateTimeOffset.Parse(r.GetProperty("referenceFrozenUtc").GetString()!)<DateTimeOffset.UtcNow);
 var markers=File.ReadAllLines(Path.Combine(lab,"capture/probe.txt"));Check("native-physical-temp-distinct",markers.Contains("PHYSICAL-DB=sports2000")&&markers.Contains("TEMP-DB=PROGRESST")&&markers.Contains("COUNT=1")&&markers.Contains("TEMPKEY=-99"));
 var reference=File.ReadAllLines(Path.Combine(lab,"capture/reference.txt"));Check("native-selected-field-type",reference.Contains("FIELD|CustNum|integer|0")&&reference.Contains("KEY=1"));
 var nativeSource=File.ReadAllText(Path.Combine(lab,"source/probe.p"),Encoding.Latin1);var result=Analyze("native",nativeSource);AliasProof(result,"native");
 Check("AVM-source-byte-exact",Sha(Path.Combine(lab,"source/probe.p"))==Sha(Path.Combine(root,"native/source/probe.p")));
 var lines=File.ReadAllLines(Path.Combine(lab,"source/probe.p"));var find=Array.FindIndex(lines,l=>l.StartsWith("FIND physical ",StringComparison.Ordinal))+1;var loop=Array.FindIndex(lines,l=>l.StartsWith("FOR EACH physical ",StringComparison.Ordinal))+1;var xref=File.ReadAllLines(Path.Combine(lab,"capture/probe.p.xref"));
 Check("XREF-searches-match-original-lines",new[]{find,loop}.All(line=>xref.Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\s"+line+@" SEARCH sports2000\.Customer \S+\s*$"))));
 var nativeUnit=result.W.DataUnits().Single().Result;
 Check("verified-source-lines-agree-with-native-XREF",result.Map.Graph.Bindings.Where(b=>b.Name=="physical"&&b.Role=="ReadRecord").All(b=>{
  var excerpt=result.W.ReadAblEvidence("probe",Path.Combine(root,"native/source"),nativeUnit.SnapshotId,b.SourceEvidenceId);
  return excerpt.StartLine==excerpt.EndLine&&(excerpt.StartLine==find||excerpt.StartLine==loop);
 }));
 var tempFind=Array.FindIndex(lines,l=>l.StartsWith("FIND localRow ",StringComparison.Ordinal))+1;
 Check("XREF-temp-search-has-original-line-and-no-physical-table",xref.Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\s"+tempFind+@" SEARCH Customer \S+ TEMPTABLE\b"))&&!xref.Any(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\s"+tempFind+@" SEARCH sports2000\.Customer\b")));
 Check("native-temporary-create-and-field-write-never-persistent",result.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("localRow",StringComparison.Ordinal)==true&&b.Role is "CreateRecord" or "WriteField").ToList() is {Count:2} writes&&writes.All(b=>b.Status=="TemporaryTable"&&b.CandidateIds.Count==0));
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,native=args.Length>1,staticContract=AblDataAnalyzer.Version,noRuntimePromotion=true}));
