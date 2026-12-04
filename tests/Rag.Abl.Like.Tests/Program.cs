using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
const string schema="ADD DATABASE \"sports2000\"\nADD TABLE \"Customer\"\nADD FIELD \"CustNum\" OF \"Customer\" AS integer\n EXTENT 0\nADD FIELD \"Name\" OF \"Customer\" AS character\n EXTENT 0\n.\n";
const string declaration="DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer.\n";
(Workspace W,AblDataMap Map,DataLineageResult L) Analyze(string name,string text,string df=schema,bool profile=true,bool duplicateSchema=false){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"probe.p"),text,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),df,new UTF8Encoding(false));
 if(duplicateSchema)File.WriteAllText(Path.Combine(source,"duplicate.df"),df,new UTF8Encoding(false));
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own static LIKE fixture",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion=profile?"selected-partial/1":null,ProPath=["."],Defines=new()},[".p",".df"]);
 var data=w.RunData("probe",duplicateSchema?["schema.df","duplicate.df"]:["schema.df"],maxTasks:1000);Check(name+"-data-complete",data.MapState=="Resuelta");var map=w.DataMaps().Single().Result;w.RunModules("probe",maxTasks:1000);var modules=w.ModuleMaps().Single().Result;
 var tp=w.PrepareSchemaTypes(map.Id,modules.ValueMapId,new("like"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,modules.Id,new("like"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;
 File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,l}));return(w,map,l);
}
int Shapes(DataLineageResult r)=>r.Report.Edges.Count(e=>e.Kind=="SchemaShapeDependencyCandidate");
void Proof((Workspace W,AblDataMap Map,DataLineageResult L) x,string name){
 Check(name+"-qualified-LIKE-has-one-schema-dependency",Shapes(x.L)==1);
 Check(name+"-LIKE-does-not-read-rows-or-write-physical-data",x.Map.Graph.Bindings.Count==0&&!x.L.Report.Edges.Any(e=>e.Kind.Contains("ReadCandidate")||e.Kind.Contains("WriteCandidate")||e.Kind.Contains("Observed")));
 var edge=x.L.Report.Edges.Single(e=>e.Kind=="SchemaShapeDependencyCandidate");var target=x.L.Report.Nodes.Single(n=>n.Id==edge.To);var origin=x.L.Report.Nodes.Single(n=>n.Id==edge.From);
 Check(name+"-schema-and-temporary-declaration-separated",origin.Kind=="SchemaTable"&&origin.Label=="sports2000.Customer"&&target.Kind=="TemporarySchemaDeclaration"&&target.Label.Contains("ttCatalog")&&edge.Uncertainties.Contains("SCHEMA_DEPENDENCY_ONLY_NO_ROW_ACCESS")&&edge.Uncertainties.Contains("INHERITED_FIELD_SET_NOT_EXPANDED"));
 var unit=x.W.DataUnits().Single().Result;var ids=edge.EvidenceIds.Concat(target.EvidenceIds).Distinct().ToList();var excerpts=x.W.ReadAblEvidenceBatch("probe",Path.Combine(root,name,"source"),unit.SnapshotId,ids);
 Check(name+"-declaration-reference-and-schema-original-citations",excerpts.Count==ids.Count&&excerpts.Any(e=>e.Text?.Contains("LIKE sports2000.Customer")==true&&e.StartLine==1)&&excerpts.Any(e=>e.Text?.Contains("ADD TABLE")==true));
 Check(name+"-report-remains-potential",x.L.Report.Decision=="PotentialLineageOnly");
}
var positive=Analyze("positive",declaration);Proof(positive,"positive");
var mixed=Analyze("mixed",declaration+"DEFINE TEMP-TABLE ttMissing NO-UNDO LIKE other.Customer.\n");Proof(mixed,"mixed");Check("mixed-missing-source-is-explicitly-unresolved",mixed.L.Report.Nodes.Count(n=>n.Kind=="UnresolvedSchemaDeclaration"&&n.Label.StartsWith("ttMissing",StringComparison.Ordinal)&&n.Uncertainties.Contains("LIKE_TARGET_NOT_IN_SELECTED_SCHEMA"))==1);
void Unknown(string name,string code,string df=schema,bool profile=true,bool duplicateSchema=false){var x=Analyze(name,code,df,profile,duplicateSchema);Check(name+"-no-fabricated-schema-dependency",Shapes(x.L)==0);}
Unknown("unqualified",declaration.Replace("sports2000.","",StringComparison.Ordinal));
Unknown("temp-homonym","DEFINE TEMP-TABLE Customer NO-UNDO FIELD CustNum AS INTEGER.\n"+declaration.Replace("sports2000.","",StringComparison.Ordinal));
Unknown("ambiguous",declaration,duplicateSchema:true);
Unknown("missing",declaration,schema.Replace("\"Customer\"","\"Other\"",StringComparison.Ordinal));
Unknown("wrong-database",declaration,schema.Replace("sports2000","other",StringComparison.Ordinal));
Unknown("profile-incomplete",declaration,profile:false);
Unknown("duplicate",declaration+declaration);
Unknown("dynamic","DEFINE VARIABLE tableName AS CHARACTER NO-UNDO.\nDEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE VALUE(tableName).\n");
Unknown("except-unsupported","DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer EXCEPT Name.\n");
var fieldLike=Analyze("field-like","DEFINE TEMP-TABLE ttField NO-UNDO FIELD Number LIKE sports2000.Customer.CustNum.\n");Check("field-LIKE-is-a-separate-schema-dependency",Shapes(fieldLike.L)==0&&fieldLike.L.Report.Edges.Count(e=>e.Kind=="FieldSchemaDependencyCandidate")==1);
Unknown("include-unresolved","{missing.i}\n"+declaration);
Unknown("other-options",declaration.Replace("NO-UNDO LIKE","NO-UNDO SERIALIZE-NAME \"Customer\" LIKE",StringComparison.Ordinal));
Unknown("class-scope","CLASS Catalog:\n"+declaration+"END CLASS.\n");
Check("lineage-reopens-identically",Wire.Encode(new Workspace(Path.Combine(root,"positive/state")).DataLineageResults().Single().Result)==Wire.Encode(positive.L));
if(args.Length>2){
 var before=Path.GetFullPath(args[2]);using var previous=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(before,"report.json")));var old=Wire.Decode<DataLineageResult>(previous.RootElement.GetProperty("l").GetRawText());var w=new Workspace(Path.Combine(before,"state"));
 Check("lineage-v1-report-reopens-byte-equivalent",old.Version=="data-lineage/1"&&Wire.Encode(w.DataLineageResults(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old));
 w.RunData("probe",["schema.df"],maxTasks:1000);w.RunModules("probe",maxTasks:1000);var map=w.DataMaps().Single().Result;var m=w.ModuleMaps().Single().Result;var tp=w.PrepareSchemaTypes(map.Id,m.ValueMapId,new("like-history"));w.RunSchemaTypes(tp.Id);var types=w.SchemaTypeResults(tp.Id).Single().Result;var plan=w.PrepareDataLineage(types.Id,m.Id,new("like"));w.RunDataLineage(plan.Id);var current=w.DataLineageResults(plan.Id).Single().Result;
 Check("new-version-adds-dependency-without-rewriting-history",current.Version=="data-lineage/2"&&Shapes(current)==1&&Shapes(w.DataLineageResults(all:true).Single(v=>v.Result.Id==old.Id).Result)==0);
}
if(args.Length>1){
 var lab=Path.GetFullPath(args[1]);using var r=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"receipt.json")));Check("native-11.7-closed-readonly",r.RootElement.GetProperty("status").GetString()=="Passed"&&r.RootElement.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&r.RootElement.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
 string Sha(string p)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));using var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"hashes.json")));Check("native-hashes-intact",hashes.RootElement.EnumerateArray().All(f=>Sha(Path.Combine(lab,f.GetProperty("file").GetString()!))==f.GetProperty("sha256").GetString()));
 var reference=File.ReadAllLines(Path.Combine(lab,"capture/reference.txt")).Where(l=>l.StartsWith("FIELD|",StringComparison.Ordinal)).Order(StringComparer.OrdinalIgnoreCase).ToList();var actual=File.ReadAllLines(Path.Combine(lab,"capture/inspect.txt")).Where(l=>l.StartsWith("FIELD|",StringComparison.Ordinal)).Order(StringComparer.OrdinalIgnoreCase).ToList();
 Check("native-inherited-metadata-matches-independent-dictionary",reference.Count>0&&reference.SequenceEqual(actual,StringComparer.OrdinalIgnoreCase));
 var xref=File.ReadAllLines(Path.Combine(lab,"capture/probe.p.xref"));Check("native-schema-reference-is-not-a-row-search",xref.Any(l=>l.Contains(" REFERENCE sports2000.Customer",StringComparison.Ordinal))&&!xref.Any(l=>l.Contains(" SEARCH ",StringComparison.Ordinal)||l.Contains(" ACCESS ",StringComparison.Ordinal)||l.Contains(" UPDATE ",StringComparison.Ordinal)));
 var source=File.ReadAllText(Path.Combine(lab,"source/probe.p"),Encoding.Latin1);var native=Analyze("native",source);Proof(native,"native");Check("native-source-bytes-exact",Sha(Path.Combine(lab,"source/probe.p"))==Sha(Path.Combine(root,"native/source/probe.p")));
 Check("reference-frozen-before-product",Sha(Path.Combine(lab,"capture/reference.txt")).Equals(r.RootElement.GetProperty("referenceSha256").GetString(),StringComparison.OrdinalIgnoreCase)&&DateTimeOffset.Parse(r.RootElement.GetProperty("referenceFrozenUtc").GetString()!)<DateTimeOffset.UtcNow);
 Check("EXCEPT-not-advertised-as-supported",r.RootElement.GetProperty("exceptCompiled").GetBoolean()==false);
 if(File.Exists(Path.Combine(lab,"source/case-a.p"))){
  var a=Analyze("native-a",File.ReadAllText(Path.Combine(lab,"source/case-a.p")),schema);var b=Analyze("native-b",File.ReadAllText(Path.Combine(lab,"source/case-b.p")),schema);
  Check("A-has-schema-dependency-but-no-physical-access",Shapes(a.L)==1&&a.Map.Graph.Bindings.All(v=>v.CandidateIds.Count==0)&&!a.L.Report.Edges.Any(e=>e.Kind.Contains("ReadCandidate",StringComparison.Ordinal)||e.Kind.Contains("WriteCandidate",StringComparison.Ordinal)));
  var unit=b.W.DataUnits().Single().Result;var reads=b.Map.Graph.Bindings.Where(v=>v.Name=="physical"&&v.Role=="ReadRecord").ToList();
  Check("B-reads-at-FIND-and-copy-not-LIKE",Shapes(b.L)==1&&reads.Count==2&&reads.All(v=>v.CandidateIds.Count==1)&&reads.Select(v=>b.W.ReadAblEvidence("probe",Path.Combine(root,"native-b/source"),unit.SnapshotId,v.SourceEvidenceId).StartLine).Order().SequenceEqual(new int?[]{6,7}));
  Check("B-has-no-persistent-write-or-inherited-field-expansion",b.Map.Graph.Bindings.Where(v=>v.Role is "WriteRecord" or "WriteField" or "CreateRecord").All(v=>v.CandidateIds.Count==0)&&b.L.Report.Edges.All(e=>e.Kind!="BufferCopyFieldCandidate"));
  foreach(var item in new[]{("native-a-no-schema","case-a.p"),("native-b-no-schema","case-b.p")}){
   var x=Analyze(item.Item1,File.ReadAllText(Path.Combine(lab,"source",item.Item2)),schema.Replace("\"Customer\"","\"Other\"",StringComparison.Ordinal));Check(item.Item1+"-never-verifies-inherited-origin",Shapes(x.L)==0&&x.Map.Graph.Bindings.All(v=>v.CandidateIds.Count==0));
  }
  var xa=File.ReadAllLines(Path.Combine(lab,"capture/case-a.p.xref"));var xb=File.ReadAllLines(Path.Combine(lab,"capture/case-b.p.xref"));
  Check("native-A-B-XREF-separates-schema-and-row-reference",!xa.Any(v=>System.Text.RegularExpressions.Regex.IsMatch(v,@" (SEARCH|ACCESS|UPDATE) sports2000\.Customer\b"))&&xb.Any(v=>System.Text.RegularExpressions.Regex.IsMatch(v,@" 6 SEARCH sports2000\.Customer\b"))&&xb.Any(v=>System.Text.RegularExpressions.Regex.IsMatch(v,@" 7 ACCESS sports2000\.Customer CustNum\b")));
  Check("native-observed-values-separate-from-static-graph",File.ReadAllLines(Path.Combine(lab,"capture/reference.txt")).Contains("REFERENCEKEY=1")&&File.ReadAllLines(Path.Combine(lab,"capture/case-a.txt")).Contains("TEMPKEY=-99")&&File.ReadAllLines(Path.Combine(lab,"capture/case-b.txt")).Contains("TEMPKEY=1")&&!b.L.Report.Edges.Any(e=>e.Kind.Contains("Observed",StringComparison.Ordinal)));
 }
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,native=args.Length>1,synthetic=true,noRowAccessClaim=true,scope="Qualified unit-global TEMP-TABLE LIKE schema dependency only; no inherited field expansion"}));
