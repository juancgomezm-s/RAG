using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Net;
using Rag.Core;
using Rag.Web;

if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();
if(args[0]=="retire")
{
 var fixture=Path.GetFullPath(args[1]);if(!Paths.Within(fixture,Path.GetFullPath("artifacts")))throw new Exception("Own fixture only");
 var launch=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture,"launch.json"))).RootElement;var retirement=new RepositoryCodeOperations(launch.GetProperty("state").GetString()!,[]);
 var change=new RepositoryMaintenanceChangeInput(RepositoryMaintenanceAction.Retire,1,Guid.NewGuid(),"Synthetic fixture revocation");var preview=JsonSerializer.SerializeToElement(retirement.PreviewMaintenance("alpha",change),Wire.Json);
 retirement.ApplyMaintenance("alpha",change,preview.GetProperty("id").GetString()!,default);return;
}
var output=Path.GetFullPath(args[0]);if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(output,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
bool Reject(Action action){try{action();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException){File.AppendAllText(Path.Combine(output,"rejections.txt"),e.Message+"\n");return true;}}
string Git(string root,params string[] args){var info=new ProcessStartInfo("git"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};info.ArgumentList.Add("-C");info.ArgumentList.Add(root);foreach(var a in args)info.ArgumentList.Add(a);using var p=Process.Start(info)!;var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();if(!p.WaitForExit(5000)){p.Kill(true);throw new Exception("Git timeout");}if(p.ExitCode!=0)throw new Exception(stderr.Result);return stdout.Result.Trim();}
void Copy(string from,string to){Directory.CreateDirectory(to);foreach(var f in Directory.GetFiles(from))File.Copy(f,Path.Combine(to,Path.GetFileName(f)));foreach(var d in Directory.GetDirectories(from))Copy(d,Path.Combine(to,Path.GetFileName(d)));}
var donor=Path.Combine(output,"donor");var state=Path.Combine(donor,"state");new Workspace(state).Initialize();
var profile=new AnalysisProfile{Name="portable-repository",LanguageVersion="11.7",EncodingName="utf-8",SchemaVersion="synthetic",ProPath=["."],Defines=new()};
var seeds=new Dictionary<string,Seed>();var registrations=new List<RepositoryRegistration>();
foreach(var id in new[]{"alpha","beta"})
{
 var git=Path.Combine(donor,"inputs",id);var src=Path.Combine(git,"src");Directory.CreateDirectory(src);var table=id=="alpha"?"LedgerAlpha":"LedgerBeta";
 var files=new Dictionary<string,byte[]>{{"src/probe.p",Encoding.UTF8.GetBytes($"FIND FIRST {table} NO-LOCK.\n")},{"src/schema.df",Encoding.UTF8.GetBytes($"UPDATE DATABASE \"?\"\nADD TABLE \"{table}\"\nADD FIELD \"Amount\" OF \"{table}\" AS integer\n.\n")}};
 foreach(var (path,bytes)in files)File.WriteAllBytes(Path.Combine(git,path.Replace('/',Path.DirectorySeparatorChar)),bytes);
 Git(git,"init","-q");Git(git,"add",".");Git(git,"-c","user.name=Synthetic QA","-c","user.email=synthetic@example.invalid","commit","-qm","Synthetic repository "+id);
 seeds.Add(id,new(Git(git,"rev-parse","HEAD"),Git(git,"rev-parse","HEAD^{tree}"),files));
 registrations.Add(new(id,"Synthetic "+id,new(RepositoryProvider.GitHub,"https://github.com/fixture/"+id,RepositoryRefKind.Branch,"main","src"),profile));
}
var registry=new RepositorySourceCatalog(state,[]);foreach(var r in registrations)registry.AddRegistration(r);
var httpCalls=0;var operations=new RepositoryCodeOperations(state,[],_=>new SeedHandler(seeds,()=>httpCalls++));
var rows=new List<object>();
foreach(var entry in registrations)
{
 var preview=await operations.PreviewAsync(entry.Id,new(entry.Source.Url,entry.Source.RefKind,entry.Source.Revision,"src"),default);var repository=operations.Confirm(entry.Id,new(preview.PreviewSha256),default);
 var physical=new RepositorySourceCatalog(state,[]).SnapshotRoot(entry.Id,repository.Id);var analysis=Path.Combine(state,"repository-analysis","code-analysis",Wire.Id(physical));var w=new Workspace(analysis);var snap=WorkspaceStore.OpenReadOnly(analysis).Read(s=>s.Snapshots.Values.Single());
 w.RunData("codigo-local",["schema.df"],maxTasks:1000);w.RunModules("codigo-local",maxTasks:1000);var data=w.DataMaps().Single().Result;var modules=w.ModuleMaps().Single().Result;var typePlan=w.PrepareSchemaTypes(data.Id,modules.ValueMapId,new("portable"));w.RunSchemaTypes(typePlan.Id);var types=w.SchemaTypeResults(typePlan.Id).Single().Result;var plan=w.PrepareDataLineage(types.Id,modules.Id,new("portable"));w.RunDataLineage(plan.Id);var result=w.DataLineageResults(plan.Id).Single().Result;var evidence=result.Report.Nodes.SelectMany(n=>n.EvidenceIds).Distinct().First();
 rows.Add(new{id=entry.Id,repositoryId=repository.Id,snapshotId=snap.Id,generation=1,resultId=result.Id,evidence,table=entry.Id=="alpha"?"LedgerAlpha":"LedgerBeta",physical});
}
foreach(var row in new[]{"alpha","beta"})
{
 // Evidencia de código de la memoria del equipo: un archivo de la copia publicada, sin recorrer el árbol.
 var stored=registry.ReadCurrentFile(row,"src/probe.p");var short_=registry.ReadCurrentFile(row,"PROBE.p");
 Check("current-file-of-"+row+"-read-by-either-path",stored?.Bytes is {} b1&&b1.SequenceEqual(seeds[row].Files["src/probe.p"])&&short_?.Bytes is {} b2&&b2.SequenceEqual(b1)&&stored.Value.Commit==seeds[row].Commit);
 Check("absent-file-of-"+row+"-has-no-bytes",registry.ReadCurrentFile(row,"src/none.p") is {Bytes:null}&&registry.ReadCurrentFile(row,"../probe.p") is {Bytes:null});
}
Check("sources-list-only-the-selected",operations.CurrentFiles("src/probe.p",id=>id=="beta").Single() is {Id:"beta",Bytes:not null});
var analysisPath=Path.Combine(state,"repository-analysis");var heldAnalysis=Path.Combine(output,"held-analysis");Wire.Require(Paths.Within(analysisPath,output)&&Paths.Within(heldAnalysis,output),"Own synthetic paths only");Directory.Move(analysisPath,heldAnalysis);
try{Check("missing-anchored-analysis-diagnosed",!PortableWorkspaceRecovery.Preview(state,[]).Ready);}finally{Directory.Move(heldAnalysis,analysisPath);}
var original=Wire.Encode(PilotContinuity.Fingerprint(state));var previewExport=PortableWorkspaceRecovery.Preview(state,[]);File.WriteAllText(Path.Combine(output,"preview.json"),Wire.Encode(previewExport));Check("materialized-catalog-preflight-ready",previewExport.Ready&&previewExport.Code!.Repositories!.Count==1&&previewExport.Code.Roots.Count==2);
var package=Path.Combine(output,"portable.zip");var created=PortableWorkspaceRecovery.Create(state,package,[],previewExport.Revision,true);Check("trees-explicitly-excluded-from-state",previewExport.Excluded.Count(f=>f.StartsWith("repository-code/trees/"))==4);
using(var zip=System.IO.Compression.ZipFile.OpenRead(package)){var e=zip.GetEntry("files/state.zip")!;using var input=e.Open();using var target=File.Create(Path.Combine(output,"inner.zip"));input.CopyTo(target);}var inner=LocalWorkspaceBackup.Verify(Path.Combine(output,"inner.zip"));Check("archive-contains-metadata-not-repository-files",inner.Valid&&!inner.Files.Any(f=>f.RelativePath.StartsWith("repository-code/trees/")||f.RelativePath.EndsWith("/.git/config")));
var external=Path.Combine(output,"external");foreach(var id in seeds.Keys)Copy(Path.Combine(donor,"inputs",id),Path.Combine(external,id));var maps=previewExport.Code!.Roots.Select(r=>new PortableRootMapping(r.Id,Path.Combine(external,previewExport.Code.Repositories![0].Trees.Single(t=>t.RootId==r.Id).SourceId,"src"))).ToList();File.WriteAllText(Path.Combine(external,"alpha","src","not-in-snapshot.txt"),"SYNTHETIC_NON_SELECTED_MUST_NOT_APPEAR");var targetRoot=Path.Combine(output,"restored");
Check("missing-physical-root-rejected",Reject(()=>PortableWorkspaceRecovery.Restore(package,targetRoot,created.PackageSha256,true,rootMappings:maps.Select(m=>m with{Destination=Path.Combine(output,"missing",m.Id,"src")}).ToList()))&&!Directory.Exists(targetRoot));
Check("mapping-required-before-install",!PortableWorkspaceRecovery.PreviewRestore(package,targetRoot,created.PackageSha256).Ready);
var first=Path.Combine(external,"alpha");Git(first,"-c","user.name=Synthetic QA","-c","user.email=synthetic@example.invalid","commit","--allow-empty","-qm","Alternate commit");Check("alternate-commit-same-bytes-rejected",Reject(()=>PortableWorkspaceRecovery.Restore(package,targetRoot,created.PackageSha256,true,rootMappings:maps))&&!Directory.Exists(targetRoot));Git(first,"reset","--soft","HEAD~1");
var alphaFile=new FileInfo(Path.Combine(first,"src","probe.p"));var savedSddl=System.IO.FileSystemAclExtensions.GetAccessControl(alphaFile).GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);var changedAcl=System.IO.FileSystemAclExtensions.GetAccessControl(alphaFile);changedAcl.AddAccessRule(new(new System.Security.Principal.SecurityIdentifier("S-1-1-0"),System.Security.AccessControl.FileSystemRights.Read,System.Security.AccessControl.AccessControlType.Allow));System.IO.FileSystemAclExtensions.SetAccessControl(alphaFile,changedAcl);
try{Check("broader-existing-root-ACL-rejected",Reject(()=>PortableWorkspaceRecovery.Restore(package,targetRoot,created.PackageSha256,true,rootMappings:maps))&&!Directory.Exists(targetRoot));}finally{var restoreAcl=new System.Security.AccessControl.FileSecurity();restoreAcl.SetSecurityDescriptorSddlForm(savedSddl,System.Security.AccessControl.AccessControlSections.Access);System.IO.FileSystemAclExtensions.SetAccessControl(alphaFile,restoreAcl);}
var rollbackRoot=Path.Combine(output,"rollback");var rollback=PortableWorkspaceRecovery.Restore(package,rollbackRoot,created.PackageSha256,true,rootMappings:maps);PortableWorkspaceRecovery.Rollback(rollbackRoot,rollbackRoot+"-quarantine",rollback.ReceiptSha256,true);Check("rollback-preserves-external-repositories",!Directory.Exists(rollbackRoot)&&Directory.Exists(rollbackRoot+"-quarantine")&&File.Exists(Path.Combine(first,"src","probe.p")));
Check("source-state-unchanged",Wire.Encode(PilotContinuity.Fingerprint(state))==original);Directory.Move(donor,donor+"-offline");Check("original-state-and-trees-absent",!Directory.Exists(state));
var mapFile=Path.Combine(output,"root-map.json");File.WriteAllText(mapFile,Wire.Encode(maps));var cli=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var arg in new[]{typeof(Rag.Cli.Program).Assembly.Location,"pilot","portable-restore","--package",package,"--destination",targetRoot,"--sha256",created.PackageSha256,"--root-map",mapFile,"--offline-confirmed","true"})cli.ArgumentList.Add(arg);PortableRecoveryResult restored;
using(var process=Process.Start(cli)!){var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();if(!process.WaitForExit(30000)){process.Kill(true);throw new Exception("CLI timeout");}File.WriteAllText(Path.Combine(output,"cli.json"),stdout.Result);Check("CLI-v3-explicit-root-restoration",process.ExitCode==0);if(process.ExitCode!=0)throw new Exception(stderr.Result);restored=Wire.Decode<PortableRecoveryResult>(stdout.Result);}
var restoredState=Path.Combine(targetRoot,"state");Check("no-repository-rematerialization",!Directory.Exists(Path.Combine(restoredState,"repository-code","trees")));
var fresh=new RepositoryCodeOperations(restoredState,[]);Check("catalog-history-identifiers-preserved",Wire.Encode(WorkspaceStore.OpenReadOnly(Path.Combine(restoredState,"repository-code")).Read(s=>new{s.RegisteredRepositorySources,s.RepositorySources}))==Wire.Encode(WorkspaceStore.OpenReadOnly(Path.Combine(donor+"-offline","state","repository-code")).Read(s=>new{s.RegisteredRepositorySources,s.RepositorySources})));
foreach(var row in rows)
{
 var r=JsonSerializer.SerializeToElement(row,Wire.Json);var id=r.GetProperty("id").GetString()!;var repo=r.GetProperty("repositoryId").GetString()!;var snap=r.GetProperty("snapshotId").GetString()!;var evidence=r.GetProperty("evidence").GetString()!;
 Check(id+"-fresh-process-equivalent-lineage",fresh.Use(id,repo,1,1,(w,c)=>JsonSerializer.SerializeToElement(w.LineageCatalog(snap,1,c),Wire.Json).GetProperty("results")[0].GetProperty("id").GetString())==r.GetProperty("resultId").GetString());
 var citation=fresh.Use(id,repo,1,1,(w,c)=>w.Evidence(snap,evidence,default));Check(id+"-citation-keeps-repository-and-source",citation.RepositorySourceId==id&&citation.RepositorySnapshotId==repo&&citation.Text!.Contains(r.GetProperty("table").GetString()!));
}
Check("unselected-working-copy-file-is-outside-analysis",!Wire.Encode(WorkspaceStore.OpenReadOnly(PortableCodeRecovery.ResolveMount(Path.Combine(restoredState,"repository-analysis"),Path.Combine(external,"alpha","src"))!.AnalysisState).Read(s=>s)).Contains("SYNTHETIC_NON_SELECTED_MUST_NOT_APPEAR"));
Check("no-network-synchronization-on-restored-catalog",Reject(()=>new RepositoryCodeOperations(restoredState,[],allowNetwork:true)));
var config=Path.Combine(output,"repository-catalog.json");File.WriteAllText(config,"[]");var service=new ServiceCredentialStore(restoredState);var(allow,a)=service.Issue(new("repo-reader",[new("code:alpha","reader"),new("code:beta","reader"),new("library:qa","reader")],1),"synthetic",DateTimeOffset.UtcNow);var(deny,d)=service.Issue(new("other-reader",[new("code:other","reader"),new("library:qa","reader")],1),"synthetic",DateTimeOffset.UtcNow);var policy=Path.Combine(output,"policy.json");File.WriteAllText(policy,Wire.Encode(new{version="access-policy/1",grants=new[]{new{principal=System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value,role="administrator",space="*"}}}));File.WriteAllText(Path.Combine(output,"launch.json"),Wire.Encode(new{state=restoredState,config,rows}));
try{if(args.Length>1&&args[1]=="edge"){var ni=new ProcessStartInfo("node"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true};ni.ArgumentList.Add(Path.GetFullPath("tests/Rag.Portable.Repositories.Tests/edge.cjs"));ni.ArgumentList.Add(output);using var process=Process.Start(ni)!;await process.StandardInput.WriteAsync(Wire.Encode(new{allowed=a,denied=d,policy}));process.StandardInput.Close();await process.WaitForExitAsync();Check("Edge-passed",process.ExitCode==0);}}finally{service.Revoke(allow.Id,DateTimeOffset.UtcNow);service.Revoke(deny.Id,DateTimeOffset.UtcNow);}
Check("no-unexpected-original-fixture-HTTP",httpCalls>0);File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=checks.Count,physicalOtherMachine=false,httpFixtureRequests=httpCalls,remoteRequests=0,productCloned=false}));Console.WriteLine("RESULT "+checks.Count+"/"+checks.Count);

record Seed(string Commit,string Tree,Dictionary<string,byte[]> Files);
sealed class SeedHandler(Dictionary<string,Seed> seeds,Action called):HttpMessageHandler
{
 static string Blob(byte[] b)=>Convert.ToHexStringLower(SHA1.HashData(Encoding.ASCII.GetBytes("blob "+b.Length+"\0").Concat(b).ToArray()));
 protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellation)
 {
  called();var uri=request.RequestUri!;if(uri.Host!="api.github.com")throw new Exception("Unexpected fixture host");var path=uri.AbsolutePath;var id=path.Split('/',StringSplitOptions.RemoveEmptyEntries)[2];var s=seeds[id];object? value=null;
  if(path.EndsWith("/git/ref/heads/main"))value=new Dictionary<string,object>{{"ref","refs/heads/main"},{"object",new{type="commit",sha=s.Commit}}};
  else if(path.EndsWith("/commits/"+s.Commit))value=new{sha=s.Commit,commit=new{tree=new{sha=s.Tree}}};
  else if(path.EndsWith("/git/trees/"+s.Tree))value=new{sha=s.Tree,truncated=false,tree=s.Files.Select(f=>new{path=f.Key,mode="100644",type="blob",sha=Blob(f.Value),size=f.Value.Length})};
  else{var file=s.Files.FirstOrDefault(f=>path.EndsWith("/git/blobs/"+Blob(f.Value)));if(file.Key is not null)value=new{sha=Blob(file.Value),encoding="base64",content=Convert.ToBase64String(file.Value),size=file.Value.Length};}
  return Task.FromResult(new HttpResponseMessage(value is null?HttpStatusCode.NotFound:HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")});
 }
}
