using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Rag.Core;

var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
const string schema="ADD DATABASE \"sports2000\"\nADD TABLE \"Customer\"\nADD FIELD \"CustNum\" OF \"Customer\" AS integer\n EXTENT 0\nADD FIELD \"Name\" OF \"Customer\" AS character\n EXTENT 0\nADD FIELD \"Flags\" OF \"Customer\" AS logical\n EXTENT 3\n.\n";
const string declaration="DEFINE TEMP-TABLE ttCatalog NO-UNDO LIKE sports2000.Customer.\n";
(Workspace W,AblDataMap Map,DataLineageResult L) Analyze(string name,string text,string df=schema,bool profile=true,bool duplicate=false){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"probe.p"),text,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),df,new UTF8Encoding(false));
 if(duplicate)File.WriteAllText(Path.Combine(source,"duplicate.df"),df,new UTF8Encoding(false));
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own static inheritance fixture",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion=profile?"pinned-catalog/1":null,ProPath=["."],Defines=new()},[".p",".df"]);
 var r=w.RunData("probe",duplicate?["schema.df","duplicate.df"]:["schema.df"],maxTasks:1000);Check(name+"-data-complete",r.MapState=="Resuelta");var map=w.DataMaps().Single().Result;w.RunModules("probe",maxTasks:1000);var m=w.ModuleMaps().Single().Result;
 var tp=w.PrepareSchemaTypes(map.Id,m.ValueMapId,new("inheritance"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,m.Id,new("inheritance"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,l}));return(w,map,l);
}
List<DataLineageNode> Fields(DataLineageResult l)=>l.Report.Nodes.Where(n=>n.Kind=="InheritedTemporarySchemaField").ToList();
var p=Analyze("positive",declaration);Check("all-selected-fields-expanded",Fields(p.L).Count==3);
Check("types-and-array-extent-not-guessed",Fields(p.L).Any(n=>n.Label.Contains("ttCatalog.Flags")&&n.TypeName=="LOGICAL"&&n.Label.Contains("EXTENT 3")));
Check("schema-inheritance-not-physical-read",p.Map.Graph.Bindings.Count==0&&!p.L.Report.Edges.Any(e=>e.Kind.Contains("ReadCandidate")||e.Kind.Contains("WriteCandidate")||e.Kind.Contains("Observed")));
var mixed=Analyze("mixed",declaration.Replace(".\n","\n FIELD LocalMarker AS CHARACTER.\n",StringComparison.Ordinal)+"DEFINE TEMP-TABLE ttMissing NO-UNDO LIKE other.Customer.\n");
Check("local-field-retained-separately",Fields(mixed.L).Count==3&&mixed.L.Report.Nodes.Any(n=>n.Kind=="LocalTemporarySchemaField"&&n.Label.Contains("LocalMarker")&&n.TypeName=="CHARACTER"));
Check("missing-table-not-expanded",mixed.L.Report.Nodes.Any(n=>n.Kind=="UnresolvedSchemaDeclaration"&&n.Label.StartsWith("ttMissing",StringComparison.Ordinal))&&!Fields(mixed.L).Any(n=>n.Label.StartsWith("ttMissing",StringComparison.Ordinal)));
foreach(var c in new[]{("missing",schema.Replace("Customer","Other",StringComparison.Ordinal),true,false),("incomplete-profile",schema,false,false),("ambiguous",schema,true,true),("unknown-extent",schema.Replace(" EXTENT 3\n","",StringComparison.Ordinal),true,false)}){
 var x=Analyze(c.Item1,declaration,c.Item2,c.Item3,c.Item4);Check(c.Item1+"-no-partial-field-expansion",Fields(x.L).Count==0);
}
var collision=Analyze("collision",declaration.Replace(".\n","\n FIELD Name AS CHARACTER.\n",StringComparison.Ordinal));Check("collision-no-invented-effective-fields",Fields(collision.L).Count==0);
Check("restart-identical",Wire.Encode(new Workspace(Path.Combine(root,"positive/state")).DataLineageResults().Single().Result)==Wire.Encode(p.L));
var ids=Fields(mixed.L).SelectMany(n=>n.EvidenceIds).Distinct().ToList();var unit=mixed.W.DataUnits().Single().Result;var quotes=mixed.W.ReadAblEvidenceBatch("probe",Path.Combine(root,"mixed/source"),unit.SnapshotId,ids);
Check("field-schema-and-declaration-citations",quotes.Count==ids.Count&&quotes.Any(e=>e.Text?.Contains("ADD FIELD")==true)&&quotes.Any(e=>e.Text?.Contains("LIKE sports2000.Customer")==true));
foreach(var item in new[]{("unqualified",declaration.Replace("sports2000.","",StringComparison.Ordinal)),("dynamic",declaration.Replace("sports2000.Customer","VALUE(target)",StringComparison.Ordinal)),("unsupported-except",declaration.Replace("Customer.","Customer EXCEPT Name.",StringComparison.Ordinal)),("include","{missing.i}\n"+declaration)}){
 var x=Analyze(item.Item1,item.Item2);Check(item.Item1+"-no-fabricated-fields",Fields(x.L).Count==0);
}
var budgetPlan=p.W.PrepareDataLineage(p.W.SchemaTypeResults().Single().Result.Id,p.W.ModuleMaps().Single().Result.Id,new("tiny-budget"));
var limited=p.W.RunDataLineage(budgetPlan.Id,new(MaxNodes:1));Check("budget-exhausted-no-partial-graph",limited.TaskState=="Parcial"&&p.W.DataLineageResults(budgetPlan.Id).Count==0);
if(args.Length>2){
 var before=Path.GetFullPath(args[2]);using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(before,"report.json")));var old=Wire.Decode<DataLineageResult>(doc.RootElement.GetProperty("l").GetRawText());var w=new Workspace(Path.Combine(before,"state"));
 Check("saved-lineage-v2-identical-not-upgraded",old.Version=="data-lineage/2"&&Wire.Encode(w.DataLineageResults(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old));
 var st=w.StructureUnits(all:true).Single().Result;var snap=w.GetSnapshot(st.SnapshotId);Check("structure-v9-parser-remains-exact",st.AdapterVersion=="abl-local-structure/9"&&Wire.Encode(new AblStructureAnalyzer().Analyze(snap,snap.Entries.Single(e=>e.Path==st.UnitPath),adapterVersion:st.AdapterVersion))==Wire.Encode(st.Analysis));
 Check("old-report-is-not-offered-as-current",w.DataLineageResults().Count==0);
}
if(args.Length>1){
 var lab=Path.GetFullPath(args[1]);using var receipt=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"receipt.json")));Check("native-readonly-11.7-closed",receipt.RootElement.GetProperty("status").GetString()=="Passed"&&receipt.RootElement.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&receipt.RootElement.GetProperty("processes").EnumerateArray().All(v=>v.GetProperty("closed").GetBoolean()));
 string Sha(string f)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(f)));using var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"hashes.json")));Check("native-hashes-intact",hashes.RootElement.EnumerateArray().All(f=>Sha(Path.Combine(lab,f.GetProperty("file").GetString()!))==f.GetProperty("sha256").GetString()));
 var reference=File.ReadAllLines(Path.Combine(lab,"capture/reference.txt")).Where(l=>l.StartsWith("FIELD|",StringComparison.Ordinal)).Order(StringComparer.OrdinalIgnoreCase).ToList();var actual=File.ReadAllLines(Path.Combine(lab,"capture/inspect.txt")).Where(l=>l.StartsWith("FIELD|",StringComparison.Ordinal)&&!l.StartsWith("FIELD|LocalMarker|",StringComparison.Ordinal)).Order(StringComparer.OrdinalIgnoreCase).ToList();Check("native-metadata-comparison-by-name-not-ordinal",reference.Count>0&&reference.SequenceEqual(actual,StringComparer.OrdinalIgnoreCase));
 var native=Analyze("native",File.ReadAllText(Path.Combine(lab,"source/probe.p")),File.ReadAllText(Path.Combine(lab,"capture/catalog.df")));var fields=Fields(native.L);
 Check("product-all-native-fields-match-name-type-extent",reference.Count==fields.Count&&reference.All(line=>{var v=line.Split('|');return fields.Any(n=>n.Label.StartsWith("ttCatalog."+v[1]+" ",StringComparison.OrdinalIgnoreCase)&&n.TypeName!.Equals(v[2],StringComparison.OrdinalIgnoreCase)&&n.Label.Contains("EXTENT "+v[3]+" ",StringComparison.Ordinal));}));
 Check("native-source-bytes-exact",Sha(Path.Combine(lab,"source/probe.p"))==Sha(Path.Combine(root,"native/source/probe.p")));
 Check("native-local-field-separate",native.L.Report.Nodes.Count(n=>n.Kind=="LocalTemporarySchemaField"&&n.Label.Contains("LocalMarker"))==1);
 var xref=File.ReadAllLines(Path.Combine(lab,"capture/probe.p.xref"));Check("native-XREF-schema-only",xref.Any(l=>l.Contains(" REFERENCE sports2000.Customer",StringComparison.Ordinal))&&!xref.Any(l=>System.Text.RegularExpressions.Regex.IsMatch(l,@" (SEARCH|ACCESS|UPDATE) sports2000\.Customer\b")));
 Check("reference-frozen-before-RAG",Sha(Path.Combine(lab,"capture/reference.txt")).Equals(receipt.RootElement.GetProperty("referenceSha256").GetString(),StringComparison.OrdinalIgnoreCase));
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,native=args.Length>1,synthetic=true,noRows=true}));
