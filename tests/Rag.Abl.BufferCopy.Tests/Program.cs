using System.Text;
using Rag.Core;
var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
const string schema="UPDATE DATABASE \"?\"\nADD TABLE \"Ledger\"\nADD FIELD \"Amount\" OF \"Ledger\" AS integer\n.\n";
const string declaration="DEFINE TEMP-TABLE ttDraft NO-UNDO SERIALIZE-NAME \"Ledger\" LIKE Ledger.\n";
(Workspace W,AblDataResult Unit,AblDataMap Map) Analyze(string name,string text,string df=schema){var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"probe.p"),text,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),df,new UTF8Encoding(false));var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Synthetic",LanguageVersion="11.7",EncodingName="utf-8",ProPath=["."],Defines=new()},[".p",".df"]);var run=w.RunData("probe",["schema.df"],maxTasks:1000);Check(name+"-map-complete",run.MapState=="Resuelta");var unit=w.DataUnits().Single(u=>u.Result.UnitPath=="probe.p").Result;var map=w.DataMaps().Single().Result;File.WriteAllText(Path.Combine(dir,"data.json"),Wire.Encode(new{unit,map}));return(w,unit,map);}
var plain=Analyze("plain",declaration+"FIND FIRST Ledger NO-LOCK.\nCREATE ttDraft.\nBUFFER-COPY Ledger TO ttDraft.\n");
Check("copy-is-not-opaque",plain.Unit.Analysis.Statements.Any(s=>s.Operation=="BufferCopy"&&!s.FormUnknown));
Check("copy-has-record-extremes-only",plain.Unit.Analysis.Accesses.Count(a=>plain.Unit.Analysis.Statements.Single(s=>s.Id==a.StatementId).Operation=="BufferCopy"&&a.Role is "ReadRecord" or "WriteRecord")==2);
Check("copy-does-not-invent-fields",!plain.Unit.Analysis.Accesses.Any(a=>a.Role is "WriteField" or "ReadField"));
Check("temporary-copy-and-create-have-no-physical-candidates",plain.Map.Graph.Bindings.Where(b=>b.Name=="ttDraft").All(b=>b.Status=="TemporaryTable"&&b.CandidateIds.Count==0));
Check("copy-relation-is-potential",plain.Map.Graph.Dependencies.Count(d=>d.Kind=="BufferCopyPotential")==1);
var reopened=new Workspace(Path.Combine(root,"plain","state"));Check("persisted-map-reopens",reopened.DataMaps().Single().Result.Id==plain.Map.Id);
var structure=plain.W.StructureUnits().Single(u=>u.Result.UnitPath=="probe.p").Result;
var temp=structure.Analysis.DataDeclarations!.Single(d=>d.Kind==AblDataDeclarationKind.TempTable);
Check("like-and-serialization-preserved-without-fields",temp.Name=="ttDraft"&&temp.Options!.Any(o=>o.Kind=="LIKE"&&o.Value=="Ledger")&&temp.Options!.Any(o=>o.Kind=="SERIALIZE-NAME"&&o.Value=="Ledger")&&!structure.Analysis.DataDeclarations!.Any(d=>d.Kind==AblDataDeclarationKind.Field));
var moduleRun=plain.W.RunModules("probe",maxTasks:1000);Check("modules-complete",moduleRun.MapState=="Resuelta");var modules=plain.W.ModuleMaps().Single().Result;
var tp=plain.W.PrepareSchemaTypes(plain.Map.Id,modules.ValueMapId,new("copy"));plain.W.RunSchemaTypes(tp.Id);var types=plain.W.SchemaTypeResults(tp.Id).Single().Result;
var lp=plain.W.PrepareDataLineage(types.Id,modules.Id,new("copy"));plain.W.RunDataLineage(lp.Id);var lineage=plain.W.DataLineageResults(lp.Id).Single().Result;
Check("lineage-exposes-temporary-copy-and-declaration-citation",lineage.Report.Edges.Any(e=>e.Kind=="BufferCopyPotential")&&lineage.Report.Nodes.Any(n=>n.Kind=="TemporaryDataAccess"&&n.Label.Contains("WriteRecord")&&n.EvidenceIds.Contains(structure.EvidenceByItem[temp.Id])));
Check("lineage-remains-potential",lineage.Report.Decision=="PotentialLineageOnly"&&lineage.Report.Edges.Where(e=>e.Kind=="BufferCopyPotential").All(e=>e.Uncertainties.Contains("NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF")));
Check("lineage-reopens",new Workspace(Path.Combine(root,"plain","state")).DataLineageResults(lp.Id).Single().Result.Id==lineage.Id);
var originalCitations=lineage.Report.Nodes.SelectMany(n=>n.EvidenceIds).Concat(lineage.Report.Edges.SelectMany(e=>e.EvidenceIds)).Distinct().ToList();
Check("all-offered-citations-open-original-ranges",plain.W.ReadAblEvidenceBatch("probe",Path.Combine(root,"plain","source"),plain.Unit.SnapshotId,originalCitations).Count==originalCitations.Count);
var inferredRejected=false;try{plain.W.ReadAblEvidenceBatch("probe",Path.Combine(root,"plain","source"),plain.Unit.SnapshotId,[plain.Map.Graph.Dependencies.Single(d=>d.Kind=="BufferCopyPotential").EvidenceId]);}catch(InvalidOperationException){inferredRejected=true;}
Check("derived-relation-still-rejected-as-original",inferredRejected);
var alias=Analyze("alias",declaration+"DEFINE BUFFER src FOR Ledger.\nDEFINE BUFFER dst FOR ttDraft.\nBUFFER-COPY src TO dst NO-ERROR.\n");
Check("alias-to-temporary-unconfirmed-never-physical",alias.Map.Graph.Bindings.Single(b=>b.Role=="WriteRecord") is {Status:"ContextUnknown",CandidateIds.Count:0});
Check("alias-source-keeps-nominal-candidate",alias.Map.Graph.Bindings.Single(b=>b.Role=="ReadRecord").CandidateIds.Count==1);
var homonym=Analyze("homonym","DEFINE TEMP-TABLE Ledger NO-UNDO FIELD Amount AS INTEGER.\nCREATE Ledger.\nBUFFER-COPY Ledger TO Ledger.\n");
Check("physical-temp-homonym-is-not-physical-write",homonym.Map.Graph.Bindings.All(b=>b.CandidateIds.Count==0&&b.Status=="TemporaryTable"));
var missing=Analyze("missing","BUFFER-COPY Missing TO Unknown.\n");Check("missing-extremes-not-invented",missing.Map.Graph.Bindings.All(b=>b.CandidateIds.Count==0&&b.Status is "MissingInSelection" or "ContextUnknown"));
foreach(var (name,body) in new[]{("assign","BUFFER-COPY Ledger TO ttDraft ASSIGN ttDraft.Amount = INTEGER(x)."),("no-lobs","BUFFER-COPY Ledger TO ttDraft NO-LOBS."),("dynamic","BUFFER-COPY VALUE(x) TO ttDraft."),("missing-to","BUFFER-COPY Ledger ttDraft.")})
{
 var unsupported=Analyze(name,declaration+body+"\n");Check(name+"-explicitly-unsupported",unsupported.Unit.Analysis.Statements.Single().FormUnknown&&unsupported.Unit.Analysis.Accesses.Single().Role=="Unknown"&&unsupported.Unit.Analysis.Diagnostics.Any(d=>d.Code=="DATA_BUFFER_COPY_UNSUPPORTED")&&unsupported.Map.Graph.Dependencies.Count==0);
}
foreach(var mode in new[]{"EXCEPT","USING"}){
 var selection=Analyze(mode.ToLowerInvariant(),declaration+"BUFFER-COPY Ledger "+mode+" Amount TO ttDraft.\n");
 Check(mode+"-literal-selection-without-LIKE-field-expansion",!selection.Unit.Analysis.Statements.Single().FormUnknown&&selection.Unit.Analysis.Statements.Single().CopySelection!.Mode==mode&&selection.Map.Graph.Dependencies.Single().Kind=="BufferCopyPotential");
}
var malformed=Analyze("bad-like","DEFINE TEMP-TABLE ttDraft LIKE Ledger EXCEPT Amount.\nBUFFER-COPY Ledger TO ttDraft.\n");
Check("unsupported-like-not-accepted-as-prefix",!malformed.W.StructureUnits().Single(u=>u.Result.UnitPath=="probe.p").Result.Analysis.DataDeclarations!.Any()&&malformed.Map.Graph.Bindings.Single(b=>b.Role=="WriteRecord").Status=="ContextUnknown");
var qualified=Analyze("qualified",declaration+"BUFFER-COPY alpha.Ledger TO ttDraft.\n","ADD DATABASE \"alpha\"\nADD TABLE \"Ledger\"\nADD FIELD \"Amount\" OF \"Ledger\" AS integer\n.\n");
Check("qualified-source-and-temporary-target-stay-separate",qualified.Map.Graph.Bindings.Single(b=>b.Role=="ReadRecord").CandidateIds.Count==1&&qualified.Map.Graph.Bindings.Single(b=>b.Role=="WriteRecord").CandidateIds.Count==0);
Check("source-ranges-preserved",plain.Unit.Analysis.Accesses.All(a=>a.Location.ByteLength>0&&plain.Unit.Analysis.Statements.Single(s=>s.Id==a.StatementId).Location.ByteOffset<=a.Location.ByteOffset));
var copyStatement=plain.Unit.Analysis.Statements.Single(s=>s.Operation=="BufferCopy");var bytes=File.ReadAllBytes(Path.Combine(root,"plain","source","probe.p"));
Check("copy-extremes-cite-exact-original-bytes",plain.Unit.Analysis.Accesses.Where(a=>a.StatementId==copyStatement.Id).All(a=>Encoding.UTF8.GetString(bytes.AsSpan((int)a.Location.ByteOffset,(int)a.Location.ByteLength))==a.Name));
var snapshot=plain.W.GetSnapshot(plain.Unit.SnapshotId);var entry=snapshot.Entries.Single(e=>e.Path=="probe.p");
var budget=new AblDataAnalyzer().Analyze(snapshot,entry,structure,limits:new(MaxAccesses:3));
Check("budget-does-not-publish-one-sided-copy",!budget.Complete&&!budget.Statements.Any(s=>s.Operation=="BufferCopy")&&budget.Diagnostics.Any(d=>d.Code=="DATA_BUDGET"));
Check("copy-does-not-add-implicit-create",plain.Unit.Analysis.Accesses.Count(a=>a.Role=="CreateRecord")==1);
var reverse=Analyze("reverse",declaration+"BUFFER-COPY ttDraft TO Ledger.\n");
Check("explicit-reverse-retains-only-potential-physical-target",reverse.Map.Graph.Bindings.Single(b=>b.Role=="ReadRecord").Status=="TemporaryTable"&&reverse.Map.Graph.Bindings.Single(b=>b.Role=="WriteRecord").CandidateIds.Count==1&&reverse.Map.Graph.Dependencies.Single().Kind=="BufferCopyPotential");
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,runtimeObserved=false,contract=AblDataAnalyzer.Version}));
