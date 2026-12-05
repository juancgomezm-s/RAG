using System.Text;
using Rag.Core;
var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
const string schema="UPDATE DATABASE \"?\"\nADD TABLE \"Ledger\"\nADD FIELD \"Amount\" OF \"Ledger\" AS integer\n EXTENT 0\nADD FIELD \"Caption\" OF \"Ledger\" AS character\n EXTENT 0\nADD FIELD \"Region\" OF \"Ledger\" AS character\n EXTENT 0\n.\n";
const string declaration="DEFINE TEMP-TABLE ttCard NO-UNDO FIELD Amount AS INTEGER FIELD Caption AS CHARACTER FIELD Region AS CHARACTER.\n";
(Workspace W,AblDataResult Unit,AblDataMap Map,DataLineageResult Lineage) Analyze(string name,string text,string df=schema,bool fullProfile=true,string schemaVersion="synthetic/1"){
 var dir=Path.Combine(root,name);var source=Path.Combine(dir,"source");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"probe.p"),text,new UTF8Encoding(false));File.WriteAllText(Path.Combine(source,"schema.df"),df,new UTF8Encoding(false));
 var w=new Workspace(Path.Combine(dir,"state"));w.Scan(source,"probe",new AnalysisProfile{Name="Own static field-copy fixture",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion=fullProfile?schemaVersion:null,ProPath=["."],Defines=new()},[".p",".df"]);
 var run=w.RunData("probe",["schema.df"],maxTasks:1000);Check(name+"-map-complete",run.MapState=="Resuelta");var u=w.DataUnits().Single().Result;var map=w.DataMaps().Single().Result;w.RunModules("probe",maxTasks:1000);var m=w.ModuleMaps().Single().Result;var tp=w.PrepareSchemaTypes(map.Id,m.ValueMapId,new("copy"));w.RunSchemaTypes(tp.Id);var types=w.SchemaTypeResults(tp.Id).Single().Result;var lp=w.PrepareDataLineage(types.Id,m.Id,new("copy"));w.RunDataLineage(lp.Id);var l=w.DataLineageResults(lp.Id).Single().Result;File.WriteAllText(Path.Combine(dir,"report.json"),Wire.Encode(new{u,map,l}));return(w,u,map,l);
}
var selected=Analyze("using",declaration+"BUFFER-COPY Ledger USING Amount Caption TO ttCard.\n");
Check("using-is-a-supported-selection",selected.Unit.Analysis.Statements.Single().Operation=="BufferCopy"&&!selected.Unit.Analysis.Statements.Single().FormUnknown);
Check("using-has-two-field-candidates",selected.Lineage.Report.Edges.Count(e=>e.Kind=="BufferCopyFieldCandidate")==2);
var selectedLabels=selected.Lineage.Report.Edges.Where(e=>e.Kind=="BufferCopyFieldCandidate").Select(e=>selected.Lineage.Report.Nodes.Single(n=>n.Id==e.To).Label).ToList();
Check("using-excludes-unselected-field",selectedLabels.All(n=>!n.Contains("Region"))&&selectedLabels.Any(n=>n.StartsWith("ttCard.Amount"))&&selectedLabels.Any(n=>n.StartsWith("ttCard.Caption")));
Check("field-edges-are-potential-not-observed",selected.Lineage.Report.Decision=="PotentialLineageOnly"&&selected.Lineage.Report.Edges.Where(e=>e.Kind=="BufferCopyFieldCandidate").All(e=>e.Uncertainties.Contains("NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF")&&e.Uncertainties.Contains("FIELD_SET_MAY_BE_PARTIAL")));
Check("no-persistent-target-for-temporary-fields",!selected.Map.Graph.Bindings.Any(b=>b.Role=="WriteRecord"&&b.CandidateIds.Count>0));
var selectors=selected.Unit.Analysis.Statements.Single().CopySelection!;
var bytes=File.ReadAllBytes(Path.Combine(root,"using/source/probe.p"));
Check("selector-citations-are-exact-original-tokens",selectors.Fields.All(f=>Encoding.UTF8.GetString(bytes.AsSpan((int)f.Location.ByteOffset,(int)f.Location.ByteLength))==f.Name&&selected.Unit.EvidenceByItem.ContainsKey(f.Id)));
var ids=selected.Lineage.Report.Nodes.SelectMany(n=>n.EvidenceIds).Concat(selected.Lineage.Report.Edges.SelectMany(e=>e.EvidenceIds)).Distinct().ToList();
Check("all-field-graph-citations-open",selected.W.ReadAblEvidenceBatch("probe",Path.Combine(root,"using/source"),selected.Unit.SnapshotId,ids).Count==ids.Count);
Check("field-graph-reopens-identically",Wire.Encode(new Workspace(Path.Combine(root,"using/state")).DataLineageResults().Single().Result.Report)==Wire.Encode(selected.Lineage.Report));
int Fields(DataLineageResult r)=>r.Report.Edges.Count(e=>e.Kind=="BufferCopyFieldCandidate");
var excluded=Analyze("except",declaration+"BUFFER-COPY Ledger EXCEPT Caption TO ttCard.\n");
Check("except-two-fields-not-excluded-one",Fields(excluded.Lineage)==2&&excluded.Lineage.Report.Edges.Where(e=>e.Kind=="BufferCopyFieldCandidate").All(e=>!excluded.Lineage.Report.Nodes.Single(n=>n.Id==e.To).Label.Contains("Caption")));
var plain=Analyze("plain",declaration+"BUFFER-COPY Ledger TO ttCard NO-ERROR.\n");Check("plain-three-explicit-scalar-fields",Fields(plain.Lineage)==3);
var overridden=Analyze("assign-override",declaration+"BUFFER-COPY Ledger TO ttCard ASSIGN ttCard.Amount = 2.\n");
Check("explicit-override-never-offered-as-copied-final-field",overridden.Map.Graph.Dependencies.Any(d=>d.Kind=="BufferCopyPotential")&&overridden.Unit.Analysis.Statements.Count(s=>s.CopyAssignmentOf is not null)==1&&overridden.Lineage.Report.Edges.Where(e=>e.Kind=="BufferCopyFieldCandidate").All(e=>!overridden.Lineage.Report.Nodes.Single(n=>n.Id==e.To).Label.StartsWith("ttCard.Amount",StringComparison.Ordinal)));
var overrideStructure=overridden.W.StructureUnits().Single().Result;var overrideSnapshot=overridden.W.GetSnapshot(overridden.Unit.SnapshotId);var overrideEntry=overrideSnapshot.Entries.Single(e=>e.Path=="probe.p");
foreach(var limit in new[]{new AblDataLimits(MaxAccesses:2),new AblDataLimits(MaxStatements:1)}){
 var small=new AblDataAnalyzer().Analyze(overrideSnapshot,overrideEntry,overrideStructure,limits:limit);
 Check("copy-assign-budget-atomic-"+(limit.MaxStatements==1?"statements":"accesses"),!small.Complete&&small.Statements.Count==0&&small.Accesses.Count==0&&small.Diagnostics.Any(d=>d.Code=="DATA_BUDGET"));
}
var mismatch=Analyze("type-mismatch",declaration.Replace("Amount AS INTEGER","Amount AS CHARACTER")+"BUFFER-COPY Ledger USING Amount Caption TO ttCard.\n");Check("type-mismatch-no-invented-conversion",Fields(mismatch.Lineage)==0);
var array=Analyze("array",declaration+"BUFFER-COPY Ledger TO ttCard.\n",schema.Replace("AS integer\n EXTENT 0","AS integer\n EXTENT 3"));Check("source-array-outside-scalar-contract",Fields(array.Lineage)==0);
var otherType=Analyze("other-type",declaration.Replace("Amount AS INTEGER","Amount AS DECIMAL")+"BUFFER-COPY Ledger TO ttCard.\n",schema.Replace("AS integer","AS decimal"));Check("unverified-scalar-type-kept-record-only",Fields(otherType.Lineage)==0);
var renamed=Analyze("renamed",declaration.Replace("Caption AS","Renamed AS")+"BUFFER-COPY Ledger USING Caption TO ttCard.\n");Check("no-guessed-renamed-field",Fields(renamed.Lineage)==0);
var missing=Analyze("unknown-selector",declaration+"BUFFER-COPY Ledger USING NoSuchField TO ttCard.\n");Check("unknown-selector-no-field-attribution",Fields(missing.Lineage)==0);
var ambiguous=Analyze("ambiguous",declaration+"BUFFER-COPY Ledger TO ttCard.\n",schema.Replace("UPDATE DATABASE \"?\"","ADD DATABASE \"alpha\"").Replace("\n.\n","\n")+schema.Replace("UPDATE DATABASE \"?\"","ADD DATABASE \"beta\""));Check("ambiguous-table-no-field-attribution",Fields(ambiguous.Lineage)==0);
var homonym=Analyze("temp-homonym",declaration+"DEFINE TEMP-TABLE Ledger NO-UNDO FIELD Amount AS INTEGER.\nBUFFER-COPY Ledger TO ttCard.\n");Check("temp-source-homonym-not-physical",Fields(homonym.Lineage)==0&&homonym.Map.Graph.Bindings.All(b=>b.CandidateIds.Count==0));
var alias=Analyze("alias",declaration+"DEFINE BUFFER src FOR Ledger.\nBUFFER-COPY src USING Amount TO ttCard.\n");Check("alias-not-expanded-without-effective-binding",Fields(alias.Lineage)==0);
var unknownProfile=Analyze("unknown-profile",declaration+"BUFFER-COPY Ledger USING Amount TO ttCard.\n",fullProfile:false);Check("incomplete-profile-no-field-expansion",Fields(unknownProfile.Lineage)==0);
var inherited=Analyze("like","DEFINE TEMP-TABLE ttCard NO-UNDO LIKE Ledger.\nBUFFER-COPY Ledger USING Amount TO ttCard.\n");Check("LIKE-is-record-only-in-this-increment",Fields(inherited.Lineage)==0&&inherited.Map.Graph.Dependencies.Any(d=>d.Kind=="BufferCopyPotential"));
foreach(var (name,body) in new[]{("empty","Ledger USING TO ttCard"),("duplicate","Ledger USING Amount Amount TO ttCard"),("comma","Ledger USING Amount, Caption TO ttCard"),("qualified-field","Ledger USING Ledger.Amount TO ttCard"),("extent","Ledger USING Amount[1] TO ttCard"),("dynamic","VALUE(v) USING Amount TO ttCard"),("assign","Ledger USING Amount TO ttCard ASSIGN ttCard.Amount = INTEGER(x)"),("lobs","Ledger EXCEPT Caption TO ttCard NO-LOBS"),("double-selection","Ledger USING Amount EXCEPT Caption TO ttCard")}){
 var bad=Analyze("unsupported-"+name,declaration+"BUFFER-COPY "+body+".\n");Check(name+"-closed-grammar-with-no-field-proof",bad.Unit.Analysis.Statements.Single().FormUnknown&&Fields(bad.Lineage)==0&&bad.Map.Graph.Dependencies.Count==0);
}
var structure=selected.W.StructureUnits().Single().Result;var snapshot=selected.W.GetSnapshot(selected.Unit.SnapshotId);var entry=snapshot.Entries.Single(e=>e.Path=="probe.p");
var bounded=new AblDataAnalyzer().Analyze(snapshot,entry,structure,limits:new(MaxAccesses:3));Check("field-budget-atomic-no-one-sided-copy",!bounded.Complete&&bounded.Statements.Count==0&&bounded.Diagnostics.Any(d=>d.Code=="DATA_BUDGET"));
var previousValues=selected.W.ModuleMaps().Single().Result.ValueMapId;
selected.W.Scan(Path.Combine(root,"using/source"),"probe",snapshot.Profile with{SchemaVersion="synthetic/2"},[".p",".df"]);selected.W.RunData("probe",["schema.df"],maxTasks:1000);var changed=selected.W.DataMaps().Single().Result;
var rejected=false;try{selected.W.PrepareSchemaTypes(changed.Id,previousValues,new("cross-profile"));}catch(InvalidOperationException){rejected=true;}Check("cross-profile-overlay-rejected",rejected);
Check("previous-profile-lineage-preserved",selected.W.DataLineageResults(all:true).Any(x=>x.Result.Id==selected.Lineage.Id));
var deletion=Analyze("delete-regression","FIND FIRST Ledger NO-LOCK.\nDELETE Ledger.\n");
deletion.W.RunDynamic("probe",maxTasks:1000);var dynamicMap=deletion.W.DynamicMaps().Single().Result;
var exploration=deletion.W.PrepareExplore(dynamicMap.Id,deletion.Map.Id,["probe.p"]);deletion.W.RunExplore(exploration.Id,maxTasks:1000);
var candidateReport=deletion.W.SuggestRuleCandidates(deletion.W.ExploreResults(exploration.Id).Single().Result.Id);
Check("v7-preserves-existing-delete-schema-candidate",candidateReport.Candidates.Any(c=>c.NominalSchemaCandidates?.Any(n=>n.Name=="Ledger")==true));
if(args.Length>1){
 var native=Path.GetFullPath(args[1]);using var receipt=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"receipt.json")));
 var packet=receipt.RootElement;Check("native-receipt-passed-and-children-closed",packet.GetProperty("status").GetString()=="Passed"&&packet.GetProperty("processes").EnumerateArray().All(p=>p.GetProperty("closed").GetBoolean()));
 string Sha(string p)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p)));
 Check("native-reference-pinned-before-analysis",Sha(Path.Combine(native,"capture/reference.txt"))==packet.GetProperty("referenceSha256").GetString()&&DateTimeOffset.Parse(packet.GetProperty("referenceFrozenUtc").GetString()!)<DateTimeOffset.UtcNow);
 using var hashes=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(native,"hashes.json")));
 Check("native-capture-inventory-intact",hashes.RootElement.EnumerateArray().All(f=>Sha(Path.Combine(native,f.GetProperty("file").GetString()!))==f.GetProperty("sha256").GetString()));
 var reference=File.ReadAllLines(Path.Combine(native,"capture/reference.txt"),Encoding.Latin1);var fields=reference.Where(l=>l.StartsWith("FIELD|")).Select(l=>l.Split('|')).ToList();
 Check("native-dictionary-scalar-types",fields.Count==3&&fields.All(f=>f[3]=="0")&&fields.Single(f=>f[1]=="CustNum")[2]=="integer"&&fields.Where(f=>f[1]!="CustNum").All(f=>f[2]=="character"));
 var nativeSchema="/* Native-verified selected fields; not a complete schema export. */\nUPDATE DATABASE \"?\"\nADD TABLE \"Customer\"\n"+string.Join("\n",fields.Select(f=>$"ADD FIELD \"{f[1]}\" OF \"Customer\" AS {f[2]}\n EXTENT 0"))+"\n.\n";
 var row=reference.Single(l=>l.StartsWith("ROW|")).Split('|');
 foreach(var mode in new[]{"plain","except","using"}){
  var own=File.ReadAllLines(Path.Combine(native,"capture/"+mode+".txt"),Encoding.Latin1);var actual=own.Single(l=>l.StartsWith("ROW|")).Split('|');
  Check("native-"+mode+"-temporary-values-match-independent-reference",own.Contains("COMPLETE=YES")&&actual[1]==row[1]&&actual[2]==(mode=="except"?"UNTOUCHED":row[2])&&actual[3]==(mode=="using"?"UNTOUCHED":row[3]));
  var original=Path.Combine(native,"source/"+mode+".p");var a=Analyze("native-"+mode,File.ReadAllText(original,Encoding.Latin1),nativeSchema,schemaVersion:"native-selected-fields:"+Wire.Hash(nativeSchema));
  Check("native-"+mode+"-analyzed-source-byte-exact",Sha(original)==Sha(Path.Combine(root,"native-"+mode+"/source/probe.p")));
  var expected=mode=="plain"?new[]{"Country","CustNum","Name"}:mode=="except"?new[]{"Country","CustNum"}:new[]{"CustNum","Name"};
  var edges=a.Lineage.Report.Edges.Where(e=>e.Kind=="BufferCopyFieldCandidate").ToList();
  Check("native-"+mode+"-product-fields-match-independent-XREF",edges.Count==expected.Length&&expected.All(n=>edges.Any(e=>a.Lineage.Report.Nodes.Single(x=>x.Id==e.To).Label.StartsWith("ttCard."+n+" "))));
  var xref=File.ReadAllLines(Path.Combine(native,"capture/"+mode+".p.xref"));var copyLine=File.ReadAllLines(original).Select((line,i)=>(line,i)).Single(x=>x.line.StartsWith("BUFFER-COPY ")).i+1;
  var accessed=xref.Where(x=>System.Text.RegularExpressions.Regex.IsMatch(x,@"\s"+copyLine+@" ACCESS sports2000\.Customer \S+\s*$")).Select(x=>x.Trim().Split(' ').Last()).Order(StringComparer.Ordinal).ToList();
  Check("native-"+mode+"-XREF-has-exact-selected-source-fields",accessed.SequenceEqual(expected.Order(StringComparer.Ordinal)));
  Check("native-"+mode+"-no-persistent-write-candidate",a.Map.Graph.Bindings.Where(b=>b.Role is "WriteRecord" or "CreateRecord" or "WriteField").All(b=>b.CandidateIds.Count==0));
 }
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,contract=AblDataAnalyzer.Version,syntheticSources=true,nativeSports2000Comparison=args.Length>1,runtimeEvidencePromoted=false}));
