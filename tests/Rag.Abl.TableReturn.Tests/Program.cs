using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Rag.Core;

if(args[0]=="identity"){IdentityTests.Run(args[1..]);return;}

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var native=Path.GetFullPath(args[1]);var baseline=args.Contains("--baseline");
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
string Sha(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();
using var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"receipt.json")));var r=receipt.RootElement;
Check("native-comparison-passed-owned-processes-closed",r.GetProperty("status").GetString()=="Passed"&&r.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
Check("native-hashes-unchanged",JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"hashes.json"))).RootElement.EnumerateArray().All(h=>Sha(Path.Combine(native,h.GetProperty("file").GetString()!)).Equals(h.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase)));
var declaration=File.ReadAllText(Path.Combine(native,"source/line-shape.i"));var fetch=File.ReadAllText(Path.Combine(native,"source/fetch-lines.p"));var caller=File.ReadAllText(Path.Combine(native,"source/caller.p"));var schema=File.ReadAllText(Path.Combine(native,"capture/catalog.df"));
(Workspace W,AblDataMap Map,DataLineageResult Lineage) Analyze(string name,string body,bool include=true,
 string? callerOverride=null,Dictionary<string,string>? includeFiles=null,List<string>? propath=null,string? catalogOverride=null,bool pinned=true){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);
 File.WriteAllText(Path.Combine(source,"fetch-lines.p"),body,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),catalogOverride??schema,new UTF8Encoding(false));
 if(include){foreach(var file in includeFiles??new(){["line-shape.i"]=declaration}){var path=Path.Combine(source,file.Key);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,file.Value,new UTF8Encoding(false));}File.WriteAllText(Path.Combine(source,"caller.p"),callerOverride??caller,new UTF8Encoding(false));}
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own table return laboratory",LanguageVersion="11.7",EncodingName="iso-8859-1",SchemaVersion=pinned?Sha(Path.Combine(source,"schema.df")):null,ProPath=propath??["."],Defines=new()},[".p",".i",".df"]);
 var run=w.RunData("probe",["schema.df"],maxTasks:1000);Check(name+"-data-map-complete",run.MapState=="Resuelta");w.RunModules("probe",maxTasks:1000);var map=w.DataMaps().Single().Result;var modules=w.ModuleMaps().Single().Result;
 var tp=w.PrepareSchemaTypes(map.Id,modules.ValueMapId,new("return"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,modules.Id,new("return"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;
 File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,units=w.DataUnits(),structure=w.StructureUnits(),modules,l}));return(w,map,l);
}
var original=Analyze("original",fetch);var unit=original.W.DataUnits().Single(u=>u.Result.UnitPath=="fetch-lines.p").Result;var copy=unit.Analysis.Statements.Single(s=>s.Operation=="BufferCopy");
File.WriteAllText(Path.Combine(root,"measured.json"),Wire.Encode(new{adapter=unit.AdapterVersion,copy.FormUnknown,copyDependencies=original.Map.Graph.Dependencies.Count(d=>d.Kind=="BufferCopyPotential"),moduleChecks=original.W.ModuleMaps().Single().Result.Checks.Select(c=>new{c.Binding,c.Reason,c.Status})}));
if(baseline){Console.WriteLine("Baseline captured without claiming acceptance.");return;}
if(args.Contains("--bridge")){
 Check("native-shared-include-output-table-has-one-static-copy-bridge",original.Lineage.Report.Edges.Count(e=>e.Kind=="TableReturnCopyCandidate")==1);
 Check("formal-and-actual-nodes-have-both-source-files",original.Lineage.Report.Nodes.Any(n=>n.Kind=="TableOutputFormal"&&n.UnitPath=="fetch-lines.p")&&original.Lineage.Report.Nodes.Any(n=>n.Kind=="TableOutputActual"&&n.UnitPath=="caller.p"));
 Check("buffer-and-formula-writes-reach-formal-only-as-candidates",original.Lineage.Report.Edges.Any(e=>e.Kind=="TableOutputBufferCandidate")&&original.Lineage.Report.Edges.Where(e=>e.Kind=="TableReturnCopyCandidate").All(e=>e.Uncertainties.Contains("NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF")));
 var bridgeQuotes=original.Lineage.Report.Nodes.Where(n=>n.Kind=="TableOutputActual").SelectMany(n=>n.EvidenceIds).Distinct().ToList();
 var originalSource=Path.Combine(root,"original/source");var bridgeEvidence=original.W.ReadAblEvidenceBatch("probe",originalSource,unit.SnapshotId,bridgeQuotes);
 Check("call-formal-actual-include-and-catalog-citations-are-original",bridgeEvidence.Count==bridgeQuotes.Count&&bridgeEvidence.Any(e=>e.Text?.Contains("RUN fetch-lines.p")==true)&&bridgeEvidence.Any(e=>e.Text?.Contains("DEFINE OUTPUT PARAMETER TABLE FOR ttLines")==true)&&bridgeEvidence.Any(e=>e.Evidence.UnitPath=="line-shape.i"&&e.Text?.Contains("DEFINE TEMP-TABLE")==true)&&bridgeEvidence.Any(e=>e.Text?.Contains("ADD FIELD")==true));
 var weight=original.Lineage.Report.Nodes.Single(n=>n.Kind=="SchemaField"&&n.Label=="sports2000.Item.Weight");var output=original.Lineage.Report.Nodes.Single(n=>n.Kind=="TableOutputActual");
 var weightRoute=original.W.RouteDataLineage(original.Lineage.Id,weight.Id,output.Id);
 Check("weight-reaches-caller-output-without-value-or-execution-proof",weightRoute.Reachable==true&&new[]{"CopyAssignmentDependencyCandidate","TableOutputBufferCandidate","TableReturnCopyCandidate"}.All(k=>weightRoute.Edges.Any(e=>e.Kind==k))&&weightRoute.Edges.All(e=>!e.Kind.Contains("Observed",StringComparison.Ordinal)));
 var oldDirectory=args.Length>3?Path.GetFullPath(args[3]):null;
 if(oldDirectory is not null){using var old=JsonDocument.Parse(File.ReadAllText(Path.Combine(oldDirectory,"report.json")));var oldMap=Wire.Decode<AblDataMap>(old.RootElement.GetProperty("map").GetRawText());var oldLineage=Wire.Decode<DataLineageResult>(old.RootElement.GetProperty("l").GetRawText());var oldWorkspace=new Workspace(Path.Combine(oldDirectory,"state"));
  Check("b2fb-baseline-reproduces-no-table-bridge",oldMap.AdapterVersion=="abl-data-access/10"&&oldLineage.Version=="data-lineage/3"&&!oldLineage.Report.Edges.Any(e=>e.Kind=="TableReturnCopyCandidate"));
  Check("historical-v10-v3-content-not-reinterpreted",Wire.Encode(oldWorkspace.DataMaps(all:true).Single(x=>x.Result.Id==oldMap.Id).Result)==Wire.Encode(oldMap)&&Wire.Encode(oldWorkspace.DataLineageResults(all:true).Single(x=>x.Result.Id==oldLineage.Id).Result)==Wire.Encode(oldLineage));
 }
 bool Pending(DataLineageResult l)=>!l.Report.Edges.Any(e=>e.Kind=="TableReturnCopyCandidate")&&l.Report.Nodes.Any(n=>n.Kind=="TableReturnCheck"&&n.Label.EndsWith("Pending",StringComparison.Ordinal));
 foreach(var c in new[]{
  ("wrong-position",caller.Replace("INPUT requestedOrder, OUTPUT TABLE ttLines","OUTPUT TABLE ttLines, INPUT requestedOrder",StringComparison.Ordinal),fetch),
  ("wrong-mode",caller.Replace("OUTPUT TABLE ttLines","INPUT TABLE ttLines",StringComparison.Ordinal),fetch),
  ("wrong-count",caller.Replace("INPUT requestedOrder, ","",StringComparison.Ordinal),fetch),
  ("wrong-scalar-type",caller.Replace("requestedOrder AS INTEGER","requestedOrder AS CHARACTER",StringComparison.Ordinal),fetch),
  ("by-reference",caller.Replace("OUTPUT TABLE ttLines","OUTPUT TABLE ttLines BY-REFERENCE",StringComparison.Ordinal),fetch),
  ("bind",caller.Replace("OUTPUT TABLE ttLines","OUTPUT TABLE ttLines BIND",StringComparison.Ordinal),fetch),
  ("table-handle",caller.Replace("OUTPUT TABLE ttLines","OUTPUT TABLE-HANDLE h",StringComparison.Ordinal),fetch),
  ("unaccounted-default-parameter",caller.Replace("INPUT requestedOrder, ","",StringComparison.Ordinal),fetch.Replace("DEFINE INPUT PARAMETER requestedOrder","DEFINE PARAMETER requestedOrder",StringComparison.Ordinal)),
  ("formal-options",caller,fetch.Replace("TABLE FOR ttLines.","TABLE FOR ttLines BY-REFERENCE.",StringComparison.Ordinal))}){
  var bad=Analyze("bridge-"+c.Item1,c.Item3,callerOverride:c.Item2);Check(c.Item1+"-stays-Pending-without-table-bridge",Pending(bad.Lineage));
 }
 foreach(var c in new[]{("fields",declaration.Replace(" FIELD ShippingWeight AS DECIMAL.",".",StringComparison.Ordinal)),("types",declaration.Replace("ShippingWeight AS DECIMAL","ShippingWeight AS CHARACTER",StringComparison.Ordinal)),("same-bytes-distinct-declaration",declaration)}){
  var bad=Analyze("shape-"+c.Item1,fetch,callerOverride:caller.Replace("{line-shape.i}","{other-shape.i}",StringComparison.Ordinal),includeFiles:new(){["line-shape.i"]=declaration,["other-shape.i"]=c.Item2});Check(c.Item1+"-no-guessed-compatible-ordinal-layout",Pending(bad.Lineage));
 }
 foreach(var c in new[]{("missing-catalog",".\n",true),("missing-field",schema.Replace("\"ItemName\"","\"OtherName\"",StringComparison.Ordinal),true),("extent-unknown",schema.Replace(" EXTENT 0\r\n","",StringComparison.Ordinal).Replace(" EXTENT 0\n","",StringComparison.Ordinal),true),("profile-unpinned",schema,false)}){
  var bad=Analyze(c.Item1,fetch,catalogOverride:c.Item2,pinned:c.Item3);Check(c.Item1+"-does-not-claim-table-shape",Pending(bad.Lineage));
 }
 var orderBlock=System.Text.RegularExpressions.Regex.Match(schema,"ADD TABLE \"OrderLine\"[\\s\\S]*?(?=ADD TABLE|\\.\\s*$)").Value;
 Check("extent-control-has-captured-table-definition",orderBlock.Contains("EXTENT 0"));
 var alternate=orderBlock.Replace("\"OrderLine\"","\"OtherLine\"",StringComparison.Ordinal);var extentAt=alternate.IndexOf("EXTENT 0",StringComparison.Ordinal);alternate=alternate[..extentAt]+"EXTENT 3"+alternate[(extentAt+8)..];
 var extentCase=Analyze("extent-mismatch",fetch,callerOverride:caller.Replace("{line-shape.i}","{other-shape.i}",StringComparison.Ordinal),includeFiles:new(){["line-shape.i"]=declaration,["other-shape.i"]=declaration.Replace("LIKE sports2000.OrderLine","LIKE sports2000.OtherLine",StringComparison.Ordinal)},catalogOverride:schema.TrimEnd().TrimEnd('.')+"\n"+alternate+".\n");
 Check("different-catalog-extent-does-not-get-a-return-bridge",Pending(extentCase.Lineage)&&extentCase.Lineage.Report.Nodes.Any(n=>n.Kind=="TableReturnCheck"&&n.Uncertainties.Contains("TABLE_FIELDS_TYPES_OR_EXTENTS_DIFFER")));
 var homonymCatalog=schema.TrimEnd().TrimEnd('.')+"\nADD TABLE \"ttLines\"\nADD FIELD \"ShippingWeight\" OF \"ttLines\" AS decimal\n EXTENT 0\n.\n";
 var missingInclude=Analyze("missing-include",fetch,includeFiles:new(),catalogOverride:homonymCatalog);
 Check("missing-include-and-physical-homonym-no-fabricated-write",Pending(missingInclude.Lineage)&&missingInclude.Map.Graph.Bindings.Where(b=>b.Name?.StartsWith("ttLines",StringComparison.Ordinal)==true&&b.Role is "WriteRecord" or "CreateRecord" or "WriteField").All(b=>b.CandidateIds.Count==0));
 var files=new Dictionary<string,string>{["first/line-shape.i"]=declaration,["second/line-shape.i"]=declaration.Replace("ShippingWeight AS DECIMAL","ShippingWeight AS CHARACTER",StringComparison.Ordinal)};
 var rootedFetch=fetch.Replace("{line-shape.i}","{first/line-shape.i}",StringComparison.Ordinal);
 var ab=Analyze("propath-ab",rootedFetch,includeFiles:files,propath:["first","second","."]);
 var ba=Analyze("propath-ba",rootedFetch,includeFiles:files,propath:["second","first","."]);
 Check("same-named-includes-resolve-per-profile-not-basename",ab.Lineage.Report.Edges.Count(e=>e.Kind=="TableReturnCopyCandidate")==1&&Pending(ba.Lineage)&&ab.Map.ProfileId!=ba.Map.ProfileId);
 var changed=ab.W.GetSnapshot(ab.Map.SnapshotId).Profile with{ProPath=["second","first","."]};ab.W.Scan(Path.Combine(root,"propath-ab/source"),"probe",changed,[".p",".i",".df"]);
 Check("profile-change-does-not-expose-previous-bridge-as-current",ab.W.DataLineageResults().Count==0&&ab.W.DataLineageResults(all:true).Single(x=>x.Result.Id==ab.Lineage.Id).Result.Report.Edges.Any(e=>e.Kind=="TableReturnCopyCandidate"));
}
Check("copy-with-assign-preserves-record-endpoints",!copy.FormUnknown&&original.Map.Graph.Dependencies.Any(d=>d.Kind=="BufferCopyPotential"));
var assignments=unit.Analysis.Statements.Where(s=>s.CopyAssignmentOf==copy.Id).ToList();
Check("two-assignments-with-exact-parent-and-ranges",assignments.Count==2&&assignments.All(s=>s.Operation=="Assign"&&!s.FormUnknown&&s.Location.ByteOffset>=copy.Location.ByteOffset+copy.Location.ByteLength));
Check("three-formula-inputs-kept-not-evaluated",original.Lineage.Report.Edges.Count(e=>e.Kind=="CopyAssignmentDependencyCandidate")==3&&original.Lineage.Report.Edges.Where(e=>e.Kind=="CopyAssignmentDependencyCandidate").All(e=>e.Uncertainties.Contains("EXPRESSION_NOT_EVALUATED")));
Check("only-correct-physical-read-candidates",original.Map.Graph.Bindings.Where(b=>b.UnitResultId==unit.Id&&b.Role=="ReadRecord").SelectMany(b=>b.CandidateIds).Distinct().Count()==2);
Check("no-physical-write-from-copy-create-or-return",!original.Map.Graph.Bindings.Where(b=>b.Role is "WriteRecord" or "CreateRecord" or "WriteField").Any(b=>b.CandidateIds.Count>0)&&!original.Lineage.Report.Edges.Any(e=>e.Kind=="SchemaRecordWriteCandidate"||e.Kind=="SchemaWriteCandidate"));
Check("output-table-does-not-become-scalar-flow",original.W.StructureUnits().Any(s=>s.Result.Analysis.Diagnostics.Any(d=>d.Code=="STRUCT_DECLARATION_TYPE"))&&original.W.ModuleMaps().Single().Result.Checks.All(c=>c.Status==AblCallStatus.Pending)&&original.W.ModuleMaps().Single().Result.Bridges.Count==0);
original.W.RunIncludes("probe",maxTasks:1000);var includes=original.W.IncludeMaps().Single().Result;
Check("include-origin-reused-without-flattening",includes.Projection.Occurrences.Count(o=>o.Binding=="CandidateExpanded")==2&&includes.Projection.Occurrences.All(o=>o.TargetUnitResultId is not null));
Check("unexpanded-data-scope-remains-explicit",original.Map.Graph.Bindings.Where(b=>b.UnitResultId==unit.Id).All(b=>b.ContextReasons?.Contains("INCLUDE_OR_PREPROCESSOR_SCOPE_UNEXPANDED")==true));
var inline=Analyze("inline",fetch.Replace("{line-shape.i}",declaration,StringComparison.Ordinal),include:false);
Check("inline-temporary-create-copy-and-fields-are-not-persistent",inline.Map.Graph.Bindings.Where(b=>b.Role is "CreateRecord" or "WriteRecord" or "WriteField").All(b=>b.Status=="TemporaryTable"&&b.CandidateIds.Count==0));
var shape=Analyze("shape-only",declaration,include:false);
Check("LIKE-dependency-not-a-row-read",shape.Lineage.Report.Edges.Any(e=>e.Kind=="SchemaShapeDependencyCandidate")&&shape.Map.Graph.Bindings.Count==0);
var ids=inline.Lineage.Report.Edges.Where(e=>e.Kind is "CopyAssignmentDependencyCandidate" or "BufferCopyPotential").SelectMany(e=>e.EvidenceIds).Distinct().ToList();
var quotes=inline.W.ReadAblEvidenceBatch("probe",Path.Combine(root,"inline/source"),inline.W.DataUnits().Single().Result.SnapshotId,ids);
Check("original-file-citations-open-copy-RHS-and-catalog",quotes.Count==ids.Count&&quotes.Any(q=>q.Text?.Contains("BUFFER-COPY")==true)&&quotes.Any(q=>q.Text?.Contains("ShippingWeight")==true));
Check("restart-preserves-exact-graph",Wire.Encode(new Workspace(Path.Combine(root,"inline/state")).DataLineageResults().Single().Result.Report)==Wire.Encode(inline.Lineage.Report));
foreach(var (name,tail) in new[]{("function","ttLines.ShippingWeight = DECIMAL(SESSION:PARAMETER)"),("other-target","other.ShippingWeight = sports2000.Item.Weight"),("duplicate","ttLines.ShippingWeight = 1 ttLines.ShippingWeight = 2"),("array","ttLines.ShippingWeight[1] = 1"),("missing-value","ttLines.ShippingWeight ="),("invalid-rhs","ttLines.ShippingWeight = sports2000.Item.Weight *"),("macro","ttLines.ShippingWeight = {&weight}")}){
 var bad=Analyze("unsupported-"+name,declaration+"\nBUFFER-COPY sports2000.OrderLine TO ttLines ASSIGN "+tail+".\n",include:false);
 Check(name+"-no-accepted-copy-prefix-or-formula",bad.W.DataUnits().Single().Result.Analysis.Statements.All(s=>s.CopyAssignmentOf is null)&&!bad.Map.Graph.Dependencies.Any(d=>d.Kind=="BufferCopyPotential"));
}
var structure=inline.W.StructureUnits().Single().Result;var snapshot=inline.W.GetSnapshot(structure.SnapshotId);var entry=snapshot.Entries.Single(e=>e.Path=="fetch-lines.p");
var bounded=new AblDataAnalyzer().Analyze(snapshot,entry,structure,limits:new(MaxAccesses:4));
Check("budget-exhaustion-does-not-emit-partial-copy-or-assign",!bounded.Complete&&!bounded.Statements.Any(s=>s.Operation=="BufferCopy"||s.CopyAssignmentOf is not null));
var xref=File.ReadAllText(Path.Combine(native,"capture/fetch-lines.p.xref"));
Check("native-xref-anchors-include-and-temporary-write",xref.Contains("line-shape.i")&&xref.Contains("ttLines")&&xref.Contains("OrderLine")&&xref.Contains("Item"));
Check("native-trace-separately-observes-call-and-return",File.ReadAllText(Path.Combine(native,"capture/present.trace.log")).Contains("Run fetch-lines.p")&&File.ReadAllText(Path.Combine(native,"capture/missing.trace.log")).Contains("Return from Main Block \"ttLines\""));
if(args.Length>2&&!args[2].StartsWith("--",StringComparison.Ordinal)){
 var previous=Path.GetFullPath(args[2]);using var old=JsonDocument.Parse(File.ReadAllText(Path.Combine(previous,"report.json")));var saved=Wire.Decode<AblDataMap>(old.RootElement.GetProperty("map").GetRawText());var read=new Workspace(Path.Combine(previous,"state"));
 Check("saved-v9-map-is-not-reinterpreted",saved.AdapterVersion=="abl-data-access/9"&&Wire.Encode(read.DataMaps(all:true).Single(v=>v.Result.Id==saved.Id).Result)==Wire.Encode(saved)&&read.DataMaps().Count==0);
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,nativeReferenceSeparate=true}));
