using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Rag.Core;
var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
const string schema="ADD DATABASE \"sports2000\"\nADD TABLE \"Customer\"\nADD FIELD \"CustNum\" OF \"Customer\" AS integer\n EXTENT 0\nADD FIELD \"Name\" OF \"Customer\" AS character\n EXTENT 0\n.\n";
const string declaration="DEFINE TEMP-TABLE ttField NO-UNDO\n FIELD Number LIKE sports2000.Customer.CustNum\n FIELD Caption LIKE sports2000.Customer.Name.\n";
(Workspace W,AblDataMap Map,DataLineageResult L) Analyze(string name,string text,string df=schema,bool profile=true,bool duplicate=false){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"probe.p"),text,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),df,new UTF8Encoding(false));if(duplicate)File.WriteAllText(Path.Combine(source,"second.df"),df,new UTF8Encoding(false));
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own FIELD LIKE fixture",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion=profile?"selected/1":null,ProPath=["."],Defines=new()},[".p",".df"]);var run=w.RunData("probe",duplicate?["schema.df","second.df"]:["schema.df"],maxTasks:1000);Check(name+"-data-complete",run.MapState=="Resuelta");var map=w.DataMaps().Single().Result;w.RunModules("probe",maxTasks:1000);var m=w.ModuleMaps().Single().Result;
 var tp=w.PrepareSchemaTypes(map.Id,m.ValueMapId,new("field-like"));w.RunSchemaTypes(tp.Id);var lp=w.PrepareDataLineage(w.SchemaTypeResults(tp.Id).Single().Result.Id,m.Id,new("field-like"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{map,l}));return(w,map,l);
}
List<DataLineageNode> Fields(DataLineageResult l)=>l.Report.Nodes.Where(n=>n.Kind=="TemporaryFieldSchemaDeclaration").ToList();
void Proof((Workspace W,AblDataMap Map,DataLineageResult L) x,string name,int expected=2){
 var fields=Fields(x.L);Check(name+"-field-schema-dependencies",fields.Count==expected&&x.L.Report.Edges.Count(e=>e.Kind=="FieldSchemaDependencyCandidate")==expected);
 Check(name+"-types-come-from-catalog",fields.Any(n=>n.Label.StartsWith("ttField.Number ")&&n.TypeName=="INTEGER")&&fields.Any(n=>n.Label.StartsWith("ttField.Caption ")&&n.TypeName=="CHARACTER"));
 Check(name+"-declaration-is-not-row-access",x.Map.Graph.Bindings.Count==0&&x.L.Report.Edges.All(e=>!e.Kind.Contains("ReadCandidate")&&!e.Kind.Contains("WriteCandidate")&&!e.Kind.Contains("Observed")));
 var unit=x.W.DataUnits().Single().Result;var ids=fields.SelectMany(f=>f.EvidenceIds).Distinct().ToList();var excerpts=x.W.ReadAblEvidenceBatch("probe",Path.Combine(root,name,"source"),unit.SnapshotId,ids);
 Check(name+"-field-parent-and-catalog-original-citations",excerpts.Any(e=>e.Text?.StartsWith("FIELD Number LIKE")==true&&e.StartLine==2)&&excerpts.Any(e=>e.Text?.Contains("DEFINE TEMP-TABLE ttField")==true)&&excerpts.Any(e=>e.Text?.Contains("ADD FIELD")==true));
 if(expected>2)Check(name+"-decimal-date-original-field-lines-and-catalog",excerpts.Any(e=>e.Text?.StartsWith("FIELD Net LIKE")==true&&e.StartLine==4)&&excerpts.Any(e=>e.Text?.StartsWith("FIELD OrderedOn LIKE")==true&&e.StartLine==5)&&excerpts.Any(e=>e.Text?.Contains("ADD FIELD \"Price\"")==true)&&excerpts.Any(e=>e.Text?.Contains("ADD FIELD \"OrderDate\"")==true));
 Check(name+"-no-effective-type-or-execution-claim",fields.All(n=>n.Uncertainties.Contains("CATALOG_TYPE_CANDIDATE_NOT_EFFECTIVE")&&n.Uncertainties.Contains("SCHEMA_DEPENDENCY_ONLY_NO_ROW_ACCESS"))&&x.L.Report.Decision=="PotentialLineageOnly");
}
var positive=Analyze("positive",declaration);Proof(positive,"positive");
var mixed=Analyze("mixed",declaration+"DEFINE TEMP-TABLE ttMissing NO-UNDO FIELD Number LIKE sports2000.Customer.RagMissingField.\n");Proof(mixed,"mixed");Check("missing-field-type-is-unknown",mixed.L.Report.Nodes.Any(n=>n.Kind=="UnresolvedFieldSchemaDeclaration"&&n.TypeName is null&&n.Label.StartsWith("ttMissing")));
void Unknown(string name,string code,string df=schema,bool profile=true,bool duplicate=false){var x=Analyze(name,code,df,profile,duplicate);Check(name+"-no-type-or-dependency-invented",Fields(x.L).Count==0&&x.L.Report.Edges.All(e=>e.Kind!="FieldSchemaDependencyCandidate")&&x.L.Report.Nodes.Where(n=>n.Kind=="UnresolvedFieldSchemaDeclaration").All(n=>n.TypeName is null));}
Unknown("unqualified",declaration.Replace("sports2000.","",StringComparison.Ordinal));
Unknown("no-catalog-fields",declaration,schema.Replace("\"CustNum\"","\"OtherNumber\"",StringComparison.Ordinal).Replace("\"Name\"","\"OtherText\"",StringComparison.Ordinal));
Unknown("wrong-database",declaration,schema.Replace("sports2000","other",StringComparison.Ordinal));
Unknown("ambiguous",declaration,duplicate:true);
Unknown("profile-incomplete",declaration,profile:false);
Unknown("duplicate-table",declaration+declaration);
Unknown("include-unresolved","{missing.i}\n"+declaration);
Unknown("dynamic","DEFINE VARIABLE target AS CHARACTER NO-UNDO.\nDEFINE TEMP-TABLE ttField NO-UNDO FIELD Number LIKE VALUE(target).\n");
Unknown("overrides",declaration.Replace("Customer.CustNum","Customer.CustNum EXTENT 2",StringComparison.Ordinal).Replace("Customer.Name","Customer.Name EXTENT 2",StringComparison.Ordinal));
Unknown("catalog-array",declaration,schema.Replace("EXTENT 0","EXTENT 2",StringComparison.Ordinal));
Unknown("type-outside-subset",declaration,schema.Replace("AS integer","AS raw",StringComparison.Ordinal).Replace("AS character","AS logical",StringComparison.Ordinal));
Unknown("class-scope","CLASS FieldProbe:\n"+declaration+"END CLASS.\n");
var scalars=Analyze("extended-scalars",declaration,schema.Replace("AS integer","AS decimal",StringComparison.Ordinal).Replace("AS character","AS date",StringComparison.Ordinal));
Check("decimal-date-scalar-schema-candidates",Fields(scalars.L).Count==2&&Fields(scalars.L).Any(n=>n.TypeName=="DECIMAL")&&Fields(scalars.L).Any(n=>n.TypeName=="DATE"));
Check("extended-types-do-not-create-row-access",scalars.Map.Graph.Bindings.Count==0&&scalars.L.Report.Edges.All(e=>e.Kind=="FieldSchemaDependencyCandidate"));
Unknown("extended-array",declaration,schema.Replace("AS integer","AS decimal",StringComparison.Ordinal).Replace("AS character","AS date",StringComparison.Ordinal).Replace("EXTENT 0","EXTENT 2",StringComparison.Ordinal));
var scalarSchema=schema.Replace("AS integer","AS decimal",StringComparison.Ordinal).Replace("AS character","AS date",StringComparison.Ordinal);
Unknown("extended-profile-incomplete",declaration,scalarSchema,profile:false);
Unknown("extended-ambiguous",declaration,scalarSchema,duplicate:true);
Unknown("extended-extent-unknown",declaration,scalarSchema.Replace(" EXTENT 0\n","",StringComparison.Ordinal));
Unknown("extended-include-unresolved","{missing.i}\n"+declaration,scalarSchema);
if(args.Contains("--previous-v5")){
 var previous=Path.Combine(Path.GetDirectoryName(root)!,"baseline");using var saved=JsonDocument.Parse(File.ReadAllText(Path.Combine(previous,"positive/report.json")));var old=Wire.Decode<DataLineageResult>(saved.RootElement.GetProperty("l").GetRawText());
 var history=new Workspace(Path.Combine(previous,"positive/state"));Check("saved-v5-graph-exact-and-not-current",old.Version=="data-lineage/5"&&Wire.Encode(history.DataLineageResults(all:true).Single(x=>x.Result.Id==old.Id).Result)==Wire.Encode(old)&&history.DataLineageResults().Count==0);
 var oldPath=Path.Combine(Path.GetDirectoryName(root)!,"red/extended-scalars");using var unresolved=JsonDocument.Parse(File.ReadAllText(Path.Combine(oldPath,"report.json")));var oldUnknown=Wire.Decode<DataLineageResult>(unresolved.RootElement.GetProperty("l").GetRawText());var oldWork=new Workspace(Path.Combine(oldPath,"state"));
 Check("saved-v5-unresolved-not-upgraded-retroactively",oldUnknown.Version=="data-lineage/5"&&Wire.Encode(oldWork.DataLineageResults(all:true).Single(x=>x.Result.Id==oldUnknown.Id).Result)==Wire.Encode(oldUnknown)&&Fields(oldUnknown).Count==0);
}
Check("new-lineage-reopens-exactly",Wire.Encode(new Workspace(Path.Combine(root,"positive/state")).DataLineageResults().Single().Result)==Wire.Encode(positive.L));
if(args.Length>2&&!args[2].StartsWith("--",StringComparison.Ordinal)){
 var before=Path.GetFullPath(args[2]);using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(before,"report.json")));var old=Wire.Decode<DataLineageResult>(doc.RootElement.GetProperty("l").GetRawText());var oldMap=Wire.Decode<AblDataMap>(doc.RootElement.GetProperty("map").GetRawText());var w=new Workspace(Path.Combine(before,"state"));
 var oldData=w.DataUnits(all:true).Single(v=>v.Result.Id==oldMap.UnitResultIds.Single()).Result;var structure=w.StructureUnits(all:true).Single(v=>v.Result.Id==oldData.StructureResultId).Result;
 Check("structure-v8-and-lineage-v2-history-unchanged",structure.AdapterVersion=="abl-local-structure/8"&&Wire.Encode(w.DataLineageResults(all:true).Single(v=>v.Result.Id==old.Id).Result)==Wire.Encode(old));
 var snapshot=w.GetSnapshot(structure.SnapshotId);Check("previous-structure-parser-exact",Wire.Encode(new AblStructureAnalyzer().Analyze(snapshot,snapshot.Entries.Single(e=>e.Path=="probe.p"),adapterVersion:"abl-local-structure/8"))==Wire.Encode(structure.Analysis));
}
if(args.Length>1&&!args[1].StartsWith("--",StringComparison.Ordinal)){
 var lab=Path.GetFullPath(args[1]);using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"receipt.json")));var r=doc.RootElement;Check("native-11.7-closed-readonly",r.GetProperty("status").GetString()=="Passed"&&r.GetProperty("fileVersion").GetString()=="11.7.0.1388"&&r.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
 string Sha(string p)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));using var hashes=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(lab,"hashes.json")));Check("native-hashes-intact",hashes.RootElement.EnumerateArray().All(f=>Sha(Path.Combine(lab,f.GetProperty("file").GetString()!))==f.GetProperty("sha256").GetString()));
 var reference=File.ReadAllLines(Path.Combine(lab,"capture/reference.txt"));var actual=File.ReadAllLines(Path.Combine(lab,"capture/inspect.txt"));Check("native-effective-types-by-field-name",reference.Contains("SOURCE|CustNum|integer|0")&&reference.Contains("SOURCE|Name|character|0")&&actual.Contains("TARGET|Number|integer|0")&&actual.Contains("TARGET|Caption|character|0")&&actual.Contains("SHORT|Number|integer|0"));
 var compiled=File.ReadAllLines(Path.Combine(lab,"capture/compile.txt"));Check("native-qualification-and-absent-field-control",compiled.Contains("probe.p|ERROR=no")&&compiled.Contains("short.p|ERROR=no")&&compiled.Contains("missing.p|ERROR=yes"));
 var xref=File.ReadAllLines(Path.Combine(lab,"capture/probe.p.xref"));Check("native-compile-reference-not-row-access",xref.Any(l=>l.Contains(" REFERENCE sports2000.Customer CustNum",StringComparison.Ordinal))&&xref.Any(l=>l.Contains(" REFERENCE sports2000.Customer Name",StringComparison.Ordinal))&&!xref.Any(l=>l.Contains(" SEARCH ",StringComparison.Ordinal)||l.Contains(" ACCESS ",StringComparison.Ordinal)||l.Contains(" UPDATE ",StringComparison.Ordinal)));
 var nativeText=File.ReadAllText(Path.Combine(lab,"source/probe.p"),Encoding.Latin1);var extended=nativeText.Contains("FIELD Net LIKE",StringComparison.Ordinal);
 var native=Analyze("native",nativeText,extended?File.ReadAllText(Path.Combine(lab,"capture/catalog.df")):schema);Proof(native,"native",extended?4:2);
 if(extended){Check("native-decimal-date-types-by-name",reference.Contains("SOURCE|OrderLine.Price|decimal|0")&&reference.Contains("SOURCE|Order.OrderDate|date|0")&&actual.Contains("TARGET|Net|decimal|0")&&actual.Contains("TARGET|OrderedOn|date|0")&&Fields(native.L).Any(n=>n.Label.StartsWith("ttField.Net ")&&n.TypeName=="DECIMAL")&&Fields(native.L).Any(n=>n.Label.StartsWith("ttField.OrderedOn ")&&n.TypeName=="DATE"));Check("native-no-persistent-row-access",native.Map.Graph.Bindings.Count==0&&xref.All(l=>!l.Contains(" SEARCH ")&&!l.Contains(" ACCESS ")&&!l.Contains(" UPDATE ")));}
 Check("native-source-bytes-exact",Sha(Path.Combine(lab,"source/probe.p"))==Sha(Path.Combine(root,"native/source/probe.p")));
 Check("reference-frozen-before-product",Sha(Path.Combine(lab,"capture/reference.txt")).Equals(r.GetProperty("referenceSha256").GetString(),StringComparison.OrdinalIgnoreCase)&&DateTimeOffset.Parse(r.GetProperty("referenceFrozenUtc").GetString()!)<DateTimeOffset.UtcNow);
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,native=args.Length>1&&!args[1].StartsWith("--",StringComparison.Ordinal),noRowAccess=true,scope="Qualified FIELD LIKE; INTEGER/CHARACTER/DECIMAL/DATE scalar catalog candidates only"}));
