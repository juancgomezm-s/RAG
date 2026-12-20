using System.Security.Cryptography;
using Rag.Core;
using Rag.Web;

var mode=args[0];var record=Path.GetFullPath(args[1]);var root=Path.GetFullPath(args[2]);
if(mode=="fixture"){
 if(Directory.Exists(record))throw new Exception("Fresh synthetic record required");Directory.CreateDirectory(Path.Combine(record,"assembled"));
 File.WriteAllText(Path.Combine(record,"assembled","entry.p"),"DEFINE VARIABLE finished AS LOGICAL NO-UNDO.\nDEFINE VARIABLE target AS HANDLE NO-UNDO.\nON CLOSE OF target DO:\n finished = TRUE.\nEND.\n",System.Text.Encoding.ASCII);
 File.WriteAllText(Path.Combine(record,"assembled","schema.df"),"ADD DATABASE \"lab\"\nADD TABLE \"TestRecord\"\nADD FIELD \"Id\" OF \"TestRecord\" AS integer\n EXTENT 0\n.\n",System.Text.Encoding.ASCII);
}
if(mode is "analyze" or "prepare" or "fixture"){
 if(mode!="prepare"){if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);}
 // Index source + schema only. Do not read an answer, reference, rule name or narrative.
 var source=Path.Combine(record,"assembled");var schema=Path.Combine(source,"schema.df");
 var sourceNames=mode=="fixture"?new[]{"entry.p","schema.df"}:new[]{"entry.p","OrderEntity.p","OrderSource.p","dsOrder.i","dsOrderTT.i","schema.df"};
 var selected=Directory.GetFiles(source,"*",SearchOption.AllDirectories).Select(p=>Path.GetRelativePath(source,p).Replace('\\','/')).Order(StringComparer.Ordinal).ToArray();
 if(!selected.SequenceEqual(sourceNames.Order(StringComparer.Ordinal)))throw new Exception("Discovery allowlist differs: do not ingest explanations, lab outputs, questions or answers");
 var manifest=new{version="public-discovery-input/1",files=selected.Select(p=>new{path=p,sha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(source,p))))}).ToArray(),policy="Source and pinned schema only; excludes vendor prose, laboratory reports, saved explanations, questions and expected answers; ABL identifiers unchanged",heldOut=false};
 File.WriteAllText(Path.Combine(root,"discovery-input-manifest.json"),Wire.Encode(new{manifest,seal=Wire.Hash(Wire.Encode(manifest))}));
 string? includeComparison=null;
 if(mode=="analyze"&&args.Length>3){
  var receiptFile=Path.GetFullPath(args[3]);var folder=Path.GetDirectoryName(receiptFile)!;using var proof=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(receiptFile));var p=proof.RootElement;
  if(p.GetProperty("status").GetString()!="Passed"||!p.GetProperty("noDatabase").GetBoolean()||p.GetProperty("fileVersion").GetString()!="11.7.0.1388"||p.GetProperty("runs").EnumerateArray().Any(x=>!x.GetProperty("closed").GetBoolean())||!Paths.Full(p.GetProperty("sourceProbeRoot").GetString()!).Equals(Paths.Full(source),StringComparison.OrdinalIgnoreCase))throw new Exception("Native platform proof not compatible with this source");
  using var hashes=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"hashes.json")));foreach(var h in hashes.RootElement.EnumerateArray()){var file=h.GetProperty("file").GetString()!.Replace('\\','/');if(!Paths.SafeRelative(file)||Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder,file))))!=h.GetProperty("sha256").GetString())throw new Exception("Native proof artifact changed");}
  foreach(var c in new[]{"ab","ba","source"}){var lines=File.ReadAllLines(Path.Combine(folder,c+".txt"));if(!lines.Contains("OPSYS=WIN32")||!lines.Contains("NUM-DBS=0")||!lines.Contains("COMPLETE=YES")||(c!="source"&&!lines.Contains("PICKED="+(c=="ab"?"A":"B"))))throw new Exception("Native comparison not confirmed");}
  if(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(source,"dsOrderTT.i"))))!=p.GetProperty("sourceProbeSha256").GetString())throw new Exception("Source differs from platform probe");
  includeComparison=AblIncludePathPolicy.WindowsAsciiIgnoreCase;
 }
 var w=new Workspace(Path.Combine(root,"state"));var prior=mode=="prepare"?Wire.Decode<RuleIngestionDossier>(File.ReadAllText(Path.Combine(root,"dossier-before-query.json"))):null;
 var snapshot=prior is null?w.Scan(source,"own",new AnalysisProfile{Name="Public source laboratory",LanguageVersion="11.7",EncodingName="iso-8859-1",SchemaVersion=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(schema))),ProPath=["."],Defines=new(),IncludePathComparison=includeComparison},[".p",".i",".df"]).Snapshot:w.GetSnapshot(prior.SnapshotId);
 var recipe=new DiscoveryRecipe{Key="public-source-path-"+AblStructureAnalyzer.Version.Replace('/','-')+"-"+AblControlAnalyzer.Version.Replace('/','-')+"-"+AblDynamicAnalyzer.Version.Replace('/','-'),RootPath="entry.p",SchemaPaths=["schema.df"],Direction="outgoing",MaxTasksPerStage=1000};
 if(!snapshot.Entries.Where(e=>!e.IsDirectory&&e.State==EntryState.Incluida).Select(e=>e.Path).Order(StringComparer.Ordinal).SequenceEqual(selected))throw new Exception("Indexed input differs from sealed discovery allowlist");
 var d=prior??w.AnalyzeRuleIngestion(snapshot.Id,recipe);
 if(prior is null)File.WriteAllText(Path.Combine(root,"dossier-before-query.json"),Wire.Encode(d));
 File.WriteAllText(Path.Combine(root,"walk.json"),Wire.Encode(w.ExploreResults().Select(x=>x.Result)));
 File.WriteAllText(Path.Combine(root,"data.json"),Wire.Encode(w.DataMaps().Select(x=>x.Result)));
 var ws=WorkspaceStore.OpenReadOnly(Path.Combine(root,"state")).Read(s=>s);
 File.WriteAllText(Path.Combine(root,"summary.json"),Wire.Encode(new{snapshot=snapshot.Id,profile=snapshot.Profile.Fingerprint,d.State,reportComplete=d.Report?.Complete,candidates=d.Report?.Candidates.Select(c=>new{c.UnitPath,c.State,c.Action,c.Condition}),walks=w.ExploreResults().Count,unresolved=d.Report?.OpenQuestionIds,acceptsF2=false}));
 File.WriteAllText(Path.Combine(root,"discovery.json"),Wire.Encode(w.ShowDiscovery(d.DiscoveryPlanId)));
 File.WriteAllText(Path.Combine(root,"structure.json"),Wire.Encode(ws.StructureUnits.Values));
 var catalog=Path.Combine(root,"web-state");new ManagedCodeSources(catalog,record,null,null,"own",Path.Combine(root,"state")).Change(new("own","assembled","Local test source",true,snapshot.Profile,0,Guid.NewGuid()),default);
 File.WriteAllText(Path.Combine(root,"launch.json"),Wire.Encode(new{state=catalog,scope=record,analysis=Path.Combine(root,"state"),snapshotId=snapshot.Id,generation=d.Generation,profileId=d.ProfileId,dossierId=d.Id,schemaMap=d.Report?.DataMapId is {} data?w.DataMaps().Single(x=>x.Result.Id==data).Result.SchemaMapId:""}));
 return;
}
if(mode=="retire"){
 using var launch=System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"launch.json")));var x=launch.RootElement;var analysis=x.GetProperty("analysis").GetString()!;var snapshot=new Workspace(analysis).GetSnapshot(x.GetProperty("snapshotId").GetString()!);
 new ManagedCodeSources(x.GetProperty("state").GetString()!,x.GetProperty("scope").GetString(),null,null,"own",analysis).Change(new("own","assembled","Local test source",false,snapshot.Profile,1,Guid.NewGuid()),default);return;
}
if(mode=="edge"){
 if(!OperatingSystem.IsWindows())throw new Exception("Windows Edge test required");
 using var launch=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"launch.json")));var catalog=launch.RootElement.GetProperty("state").GetString()!;var credentials=new ServiceCredentialStore(catalog);var(a,allowed)=credentials.Issue(new("public-source-reader",[new("code:own","reader"),new("library:qa","reader")],1),"own-test",DateTimeOffset.UtcNow);
 var(b,denied)=credentials.Issue(new("different-source-reader",[new("code:other","reader"),new("library:qa","reader")],1),"own-test",DateTimeOffset.UtcNow);
 File.WriteAllText(Path.Combine(catalog,"policy.json"),Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));
 using var process=new System.Diagnostics.Process{StartInfo=new("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};process.StartInfo.ArgumentList.Add("tests/Rag.ProDataSet.Discovery.Tests/edge.cjs");process.StartInfo.ArgumentList.Add(root);if(args.Length>3)process.StartInfo.ArgumentList.Add(args[3]);
 try{process.Start();await process.StandardInput.WriteAsync(Wire.Encode(new{allowed,denied}));process.StandardInput.Close();await process.WaitForExitAsync();Environment.ExitCode=process.ExitCode;}finally{credentials.Revoke(a.Id,DateTimeOffset.UtcNow);credentials.Revoke(b.Id,DateTimeOffset.UtcNow);}return;
}
throw new Exception("analyze, prepare, fixture, retire or edge");
