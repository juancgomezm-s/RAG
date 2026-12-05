using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var native=Path.GetFullPath(args[1]);var baseline=args.Contains("--baseline");
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
string Sha(string p)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant();
using var receipt=JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"receipt.json")));var r=receipt.RootElement;
Check("native-comparison-passed-owned-processes-closed",r.GetProperty("status").GetString()=="Passed"&&r.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
Check("native-hashes-unchanged",JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"hashes.json"))).RootElement.EnumerateArray().All(h=>Sha(Path.Combine(native,h.GetProperty("file").GetString()!)).Equals(h.GetProperty("sha256").GetString(),StringComparison.OrdinalIgnoreCase)));
var declaration=File.ReadAllText(Path.Combine(native,"source/line-shape.i"));var fetch=File.ReadAllText(Path.Combine(native,"source/fetch-lines.p"));var caller=File.ReadAllText(Path.Combine(native,"source/caller.p"));var schema=File.ReadAllText(Path.Combine(native,"capture/catalog.df"));
(Workspace W,AblDataMap Map,DataLineageResult Lineage) Analyze(string name,string body,bool include=true){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);
 File.WriteAllText(Path.Combine(source,"fetch-lines.p"),body,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),schema,new UTF8Encoding(false));
 if(include){File.WriteAllText(Path.Combine(source,"line-shape.i"),declaration,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"caller.p"),caller,new UTF8Encoding(false));}
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own table return laboratory",LanguageVersion="11.7",EncodingName="iso-8859-1",SchemaVersion=Sha(Path.Combine(source,"schema.df")),ProPath=["."],Defines=new()},[".p",".i",".df"]);
 var run=w.RunData("probe",["schema.df"],maxTasks:1000);Check(name+"-data-map-complete",run.MapState=="Resuelta");w.RunModules("probe",maxTasks:1000);var map=w.DataMaps().Single().Result;var modules=w.ModuleMaps().Single().Result;
 var tp=w.PrepareSchemaTypes(map.Id,modules.ValueMapId,new("return"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,modules.Id,new("return"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;
 File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,units=w.DataUnits(),structure=w.StructureUnits(),modules,l}));return(w,map,l);
}
var original=Analyze("original",fetch);var unit=original.W.DataUnits().Single(u=>u.Result.UnitPath=="fetch-lines.p").Result;var copy=unit.Analysis.Statements.Single(s=>s.Operation=="BufferCopy");
File.WriteAllText(Path.Combine(root,"measured.json"),Wire.Encode(new{adapter=unit.AdapterVersion,copy.FormUnknown,copyDependencies=original.Map.Graph.Dependencies.Count(d=>d.Kind=="BufferCopyPotential"),moduleChecks=original.W.ModuleMaps().Single().Result.Checks.Select(c=>new{c.Binding,c.Reason,c.Status})}));
if(baseline){Console.WriteLine("Baseline captured without claiming acceptance.");return;}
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
