using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

var mode = args[0]; var root = Path.GetFullPath(args[1]);
if(mode=="web-prepare"){
 var output=root+"-browser";if(Directory.Exists(output))throw new Exception("Fresh browser output required");Directory.CreateDirectory(output);
 var workspace=new Workspace(Path.Combine(root,"state"));var d=Wire.Decode<RuleIngestionDossier>(File.ReadAllText(Path.Combine(root,"dossier-before-query.json")));var snap=workspace.GetSnapshot(d.SnapshotId);
 var catalog=Path.Combine(output,"state");new ManagedCodeSources(catalog,root,null,null,"own",Path.Combine(root,"state")).Change(new("own","source","Own guarded-effect cycle fixture",true,snap.Profile,0,Guid.NewGuid()),default);
 File.WriteAllText(Path.Combine(output,"launch.json"),Wire.Encode(new{state=catalog,scope=root,analysis=Path.Combine(root,"state"),snapshotId=snap.Id,generation=d.Generation,profileId=d.ProfileId,dossierId=d.Id,schemaMap=d.Report!.DataMapId is {} data?workspace.DataMaps().Single(x=>x.Result.Id==data).Result.SchemaMapId:""}));return;
}
if(mode=="retire"){
 using var launch=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"launch.json")));var x=launch.RootElement;var analysis=x.GetProperty("analysis").GetString()!;
 var snap=new Workspace(analysis).GetSnapshot(x.GetProperty("snapshotId").GetString()!);
 new ManagedCodeSources(x.GetProperty("state").GetString()!,x.GetProperty("scope").GetString(),null,null,"own",analysis).Change(new("own","source","Own cycle fixture",false,snap.Profile,1,Guid.NewGuid()),default);return;
}
if(mode=="edge"){
 if(!OperatingSystem.IsWindows())throw new Exception("Windows browser fixture required");
 var credentials=new ServiceCredentialStore(Path.Combine(root,"state"));var(a,allowed)=credentials.Issue(new("propagation-reader",[new("code:own","reader"),new("library:qa","reader")],1),"own-test",DateTimeOffset.UtcNow);
 var(b,denied)=credentials.Issue(new("different-source-reader",[new("code:other","reader"),new("library:qa","reader")],1),"own-test",DateTimeOffset.UtcNow);
 File.WriteAllText(Path.Combine(root,"policy.json"),Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
 using var edgeProcess=new System.Diagnostics.Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};edgeProcess.StartInfo.ArgumentList.Add("tests/Rag.RulePropagation.Tests/edge.cjs");edgeProcess.StartInfo.ArgumentList.Add(root);
 try{edgeProcess.Start();await edgeProcess.StandardInput.WriteAsync(Wire.Encode(new{allowed,denied}));edgeProcess.StandardInput.Close();await edgeProcess.WaitForExitAsync();Environment.ExitCode=edgeProcess.ExitCode;}finally{credentials.Revoke(a.Id,DateTimeOffset.UtcNow);credentials.Revoke(b.Id,DateTimeOffset.UtcNow);}return;
}
if (Directory.Exists(root)) throw new Exception("Fresh own output required"); Directory.CreateDirectory(root);
const string schema = "ADD DATABASE \"laboratory\"\nADD TABLE \"Customer\"\nADD FIELD \"CustNum\" OF \"Customer\" AS integer\n EXTENT 0\nADD FIELD \"Balance\" OF \"Customer\" AS decimal\n EXTENT 0\nADD FIELD \"Name\" OF \"Customer\" AS character\n EXTENT 0\n.\n";
var source = Path.Combine(root, "source"); Directory.CreateDirectory(source);
File.WriteAllText(Path.Combine(source, "schema.df"), schema, new UTF8Encoding(false));
File.WriteAllText(Path.Combine(source, "A.p"), "RUN B.p.\nRUN C.p.\n", new UTF8Encoding(false));
File.WriteAllText(Path.Combine(source, "B.p"), "IF Customer.CustNum > 0 THEN DO:\n ASSIGN Customer.Balance = 10.\n RUN A.p.\nEND.\n", new UTF8Encoding(false));
File.WriteAllText(Path.Combine(source, "C.p"), "IF Customer.Balance > 5 THEN\n ASSIGN Customer.Name = \"synthetic\".\n", new UTF8Encoding(false));
var state = Path.Combine(root, "state"); var w = new Workspace(state);
var snapshot = w.Scan(source, "own", new AnalysisProfile { Name = "Own guarded effect cycle", LanguageVersion = "11.7", EncodingName = "utf-8", SchemaVersion = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(schema))), ProPath = ["."], Defines = new() }, [".p", ".df"]).Snapshot;
var recipe = new DiscoveryRecipe { Key = "guarded-cycle", RootPath = "A.p", Direction = "outgoing", SchemaPaths = ["schema.df"], MaxTasksPerStage = 1000 };
var dossier = w.AnalyzeRuleIngestion(snapshot.Id, recipe);
File.WriteAllText(Path.Combine(root, "dossier-before-query.json"), Wire.Encode(dossier));
var walk = w.ExploreResults().Single().Result;
var json = JsonSerializer.SerializeToElement(dossier, Wire.Json);
var hasPropagation = json.TryGetProperty("effectPropagation", out var propagation);
var hasC = hasPropagation && propagation.GetProperty("arrivals").EnumerateArray().Any(a => a.GetProperty("unitPath").GetString() == "C.p");
File.WriteAllText(Path.Combine(root, "baseline.json"), Wire.Encode(new { walkComplete = walk.Analysis.Complete, alreadyVisited = walk.Analysis.Arcs.Any(a => a.Disposition == "AlreadyVisited"), hasPropagation, hasC, candidateUnits = dossier.Report?.Candidates.Select(c => c.UnitPath) }));
if (mode == "baseline") { if (!hasC) throw new Exception("RED: inventory traversed; no guarded B effect context at C in sealed ingestion dossier"); return; }
if(mode!="suite")return;
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
void Reject(string name,Action action){var rejected=false;try{action();}catch(InvalidOperationException){rejected=true;}Check(name,rejected);}
var p=dossier.EffectPropagation!;
Check("sealed-before-functional-query-v2",dossier.Version=="rule-candidate-ingestion/2"&&dossier.State=="Candidates"&&hasC&&p is not null);
Check("original-walker-inventory-contract-unchanged",walk.Analysis.Complete&&walk.Analysis.Arcs.Any(a=>a.Disposition=="AlreadyVisited")&&walk.Analysis.Visits.Select(v=>v.NodeId).Distinct().Count()==walk.Analysis.Visits.Count);
var bFact=p!.Facts.Single(f=>f.UnitPath=="B.p");var arrival=p.Arrivals.Single(a=>a.UnitPath=="C.p"&&a.FactId==bFact.Id);
Check("effect-discovered-in-B-updates-C",p.Converged&&p.State=="ConvergedInScope"&&p.Units.Single(u=>u.UnitPath=="A.p").Processed>1&&p.Units.Single(u=>u.UnitPath=="C.p").Processed>1);
Check("guard-action-schema-and-call-citations-real",bFact.Condition.Citations.Any(c=>c.Text!.Contains("CustNum > 0",StringComparison.Ordinal))&&bFact.Action.Citations.Any(c=>c.Text!.Contains("Balance = 10",StringComparison.Ordinal))&&RuleEffectPropagationBuilder.Citations(p).All(c=>c.Text is not null&&c.RangeSha256.Length==64));
var hops=p.Hops.ToDictionary(h=>h.EdgeId);var parents=p.Arrivals.ToDictionary(a=>a.Id);var path=new List<string>();for(var current=arrival;current is not null;current=current.ParentArrivalId is {} parent?parents[parent]:null)path.Insert(0,hops[current.ViaEdgeId].From+">"+hops[current.ViaEdgeId].To);
Check("witness-B-A-C-no-invented-destination",path.SequenceEqual(new[]{"B.p>A.p","A.p>C.p"}));
Check("not-a-C-write-or-runtime-rule",p.ScopeStatement.Contains("No prueba",StringComparison.Ordinal)&&dossier.Report!.Candidates.Where(c=>c.UnitPath=="C.p").All(c=>c.State=="Desconocido"&&c.ControlAssessment?.RuntimeVerified!=true));
Check("bounded-finite-domain-terminates",p.Steps<=p.Limits.MaxSteps&&p.Arrivals.Count<=p.Units.Count*p.Facts.Count&&p.Revisits>0);
var ws=WorkspaceStore.OpenReadOnly(state).Read(s=>s);var graph=ws.ExploreGraphs[walk.GraphId];
var once=new Dictionary<string,HashSet<string>>();foreach(var node in graph.Graph.Nodes.Where(n=>n.Kind=="Unit"))once[node.Id]=new(StringComparer.Ordinal);
foreach(var visit in walk.Analysis.Visits.Where(v=>once.ContainsKey(v.NodeId))){var n=graph.Graph.Nodes.Single(n=>n.Id==visit.NodeId);foreach(var edge in graph.Graph.Edges.Where(e=>e.From==n.Id&&e.Kind=="CallCandidate")){
 var values=once[n.Id].Concat(p.Facts.Where(f=>f.UnitPath==n.UnitPath&&f.AfterOffset<=ws.Evidence[edge.SourceEvidenceId].Location.ByteOffset).Select(f=>f.Id)).ToList();once[edge.To].UnionWith(values);}}
var cNode=graph.Graph.Nodes.Single(n=>n.Kind=="Unit"&&n.UnitPath=="C.p");Check("single-visit-control-misses-C",!once[cNode.Id].Contains(bFact.Id));
var reverse=RuleEffectPropagationBuilder.Build(ws,dossier.Report!,p.Limits,reverseOrder:true);
string Semantics(RuleEffectPropagation x)=>string.Join(";",x.Arrivals.Select(a=>a.UnitPath+":"+a.FactId).Order(StringComparer.Ordinal));
Check("two-work-orders-same-abstract-fixed-point",reverse.Converged&&Semantics(reverse)==Semantics(p));
Check("restart-and-replay-exact-immutable-dossier",Wire.Encode(new Workspace(state).ReadRuleIngestion(dossier.Id))==Wire.Encode(dossier)&&Wire.Encode(w.AnalyzeRuleIngestion(snapshot.Id,recipe))==Wire.Encode(dossier));
var partial=w.AnalyzeRuleIngestion(snapshot.Id,recipe,propagationLimits:new(MaxSteps:1));
Check("step-limit-partial-not-inventory-success",partial.State=="Partial"&&partial.Report!.Complete&&partial.EffectPropagation is{Converged:false}&&partial.Reasons.Contains("STEP_BUDGET"));
var transfer=w.AnalyzeRuleIngestion(snapshot.Id,recipe,propagationLimits:new(MaxTransfers:1));
Check("transfer-limit-partial",transfer.State=="Partial"&&transfer.Reasons.Contains("TRANSFER_BUDGET"));
var small=w.AnalyzeRuleIngestion(snapshot.Id,recipe,propagationLimits:new(MaxCitations:1));Check("evidence-limit-partial-no-false-empty",small.State=="Partial"&&small.Reasons.Contains("CITATION_BUDGET"));
using(var cancelled=new CancellationTokenSource()){w.RulePropagationAfterStep=step=>{if(step==2)cancelled.Cancel();};try{var d=w.AnalyzeRuleIngestion(snapshot.Id,recipe,cancellation:cancelled.Token,propagationLimits:new(MaxSteps:9999));Check("mid-propagation-cancelled-sealed-before-query",d.State=="Cancelled"&&d.EffectPropagation is{State:"Cancelled",Converged:false}&&d.Reasons.Contains("CANCELLED"));Check("cancelled-restart-honest",new Workspace(state).ReadRuleIngestion(d.Id).State=="Cancelled");}finally{w.RulePropagationAfterStep=null;}}
(Workspace W,Snapshot Snapshot,RuleIngestionDossier D,string Source) Variant(string name,bool guard,bool pinned=true,bool wrongPin=false,string? body=null){var dir=Path.Combine(root,name);var src=Path.Combine(dir,"source");Directory.CreateDirectory(src);foreach(var file in Directory.GetFiles(source))File.Copy(file,Path.Combine(src,Path.GetFileName(file)));
 if(!guard||body is not null)File.WriteAllText(Path.Combine(src,"B.p"),body??"IF Customer.CustNum > 0 THEN DO:\n RUN A.p.\nEND.\nASSIGN Customer.Balance = 10.\n",new UTF8Encoding(false));var local=new Workspace(Path.Combine(dir,"state"));var snap=local.Scan(src,"own",snapshot.Profile with{SchemaVersion=wrongPin?new string('0',64):pinned?snapshot.Profile.SchemaVersion:null},[".p",".df"]).Snapshot;
 var d=local.AnalyzeRuleIngestion(snap.Id,recipe);File.WriteAllText(Path.Combine(dir,"dossier-before-query.json"),Wire.Encode(d));return(local,snap,d,src);}
var negative=Variant("no-new-guard",false);
string Topology(AblExploreGraph g){var nodes=g.Graph.Nodes.ToDictionary(n=>n.Id,n=>n.Kind+":"+n.UnitPath+":"+n.Label);return string.Join(";",nodes.Values.Order(StringComparer.Ordinal))+"|"+string.Join(";",g.Graph.Edges.Select(e=>nodes[e.From]+":"+e.Kind+":"+nodes[e.To]).Order(StringComparer.Ordinal));}
Check("negative-identical-inventory-call-and-data-topology",Topology(graph)==Topology(negative.W.ExploreGraphs().Single().Result));
Check("negative-without-B-condition-no-B-context-in-C",negative.D.EffectPropagation!.Facts.All(f=>f.UnitPath!="B.p")&&negative.D.EffectPropagation.Arrivals.All(a=>a.UnitPath!="C.p")&&negative.D.Report!.Candidates.Any(c=>c.UnitPath=="B.p"));
var unknown=Variant("no-pinned-schema",true,false);Check("missing-catalog-profile-is-partial-unknown",unknown.D.State=="Partial"&&(unknown.D.EffectPropagation is null||unknown.D.EffectPropagation.Facts.Count==0));
var incompatible=Variant("incompatible-catalog",true,wrongPin:true);Check("incompatible-catalog-no-derived-context",incompatible.D.State=="Partial"&&(incompatible.D.EffectPropagation is null||incompatible.D.EffectPropagation.Facts.Count==0));
var dynamic=Variant("dynamic-boundary",true,body:"IF Customer.CustNum > 0 THEN DO:\n ASSIGN Customer.Balance = 10.\n RUN VALUE(SESSION:PARAMETER).\nEND.\n");Check("unknown-target-not-invented",dynamic.D.State=="Partial"&&(dynamic.D.EffectPropagation is null||dynamic.D.EffectPropagation.Arrivals.All(a=>a.UnitPath!="C.p")));
var tampered=p with{ProfileId="wrong-profile"};tampered=RuleEffectPropagationBuilder.Seal(tampered);Reject("tampered-profile-rejected-even-resealed",()=>RuleIngestionContract.Validate(ws,dossier with{EffectPropagation=tampered}));
negative.W.Scan(negative.Source,"own",negative.Snapshot.Profile with{Name="changed-profile"},[".p",".df"]);Reject("old-profile-dossier-not-current",()=>negative.W.ReadRuleIngestion(negative.D.Id));
if(args.Length>2){
 var legacyRoot=Path.GetFullPath(args[2]);var legacy=Wire.Decode<RuleIngestionDossier>(File.ReadAllText(Path.Combine(legacyRoot,"dossier-before-query.json")));var old=new Workspace(Path.Combine(legacyRoot,"state"));
 RuleIngestionDossier Historical()=>old.RuleIngestionDossiers(legacy.SnapshotId).Single(d=>d.Id==legacy.Id);
 Check("legacy-v1-not-reinterpreted",legacy.Version=="rule-candidate-ingestion/1"&&Wire.Encode(Historical())==Wire.Encode(legacy)&&Historical().EffectPropagation is null);
 Reject("legacy-analysis-contract-is-not-current",()=>old.ReadRuleIngestion(legacy.Id));
 var v2=old.AnalyzeRuleIngestion(legacy.SnapshotId,recipe with{Key=recipe.Key+"-current-contract"});
 Check("v2-has-separate-id-preserves-v1",v2.Id!=legacy.Id&&v2.EffectPropagation is not null&&Wire.Encode(Historical())==Wire.Encode(legacy));
}
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,acceptsF2=false,oracle="Own static source controls, not business acceptance or AVM execution",p.Steps,p.Transfers,p.Revisits,facts=p.Facts.Count,arrivals=p.Arrivals.Count}));
