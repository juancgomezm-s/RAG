using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

var mode=args[0];var root=Path.GetFullPath(args[1]);
if(mode=="catalog-restart"){CatalogSuite.Restart(root,args[2],args[3]);return;}
if(mode=="catalog"){await CatalogSuite.Run(root);return;}
if(mode=="catalog-bench-seed"){CatalogSuite.BenchSeed(root,int.Parse(args[2]));return;}
if(mode=="catalog-bench-read"){CatalogSuite.BenchRead(root);return;}
if(mode=="catalog-bench-migrate"){Console.WriteLine(Wire.Encode(CatalogSuite.Migrate(new Workspace(Path.Combine(root,"state")),id:"sample")));return;}
if(mode=="catalog-mass-upload"){await MassUploadSuite.Run(root,true);return;}
if(mode=="mass-upload"){await MassUploadSuite.Run(root);return;}
if(mode=="retirement-batch"){await RetirementBatchSuite.Run(root,Path.GetFullPath(args[2]));return;}
if(mode=="retirement-batch-child"){RetirementBatchSuite.Child(root);return;}
if(mode=="retirement-batch-stage"){RetirementBatchSuite.Stage(root,args[2]);return;}
if(mode=="file-admission"){await FileAdmissionSuite.Run(root,args.Contains("--baseline"));return;}
if(mode=="file-admission-child"){FileAdmissionSuite.Child(root,args[2]);return;}
if(mode=="portable-references"){await PortableReferencesSuite.Run(root,args.Contains("--baseline"));return;}
if(mode=="portable-reference-register"){PortableReferencesSuite.Register(root);return;}
if(mode=="generation-references"){await GenerationReferencesSuite.Run(root);return;}
if(mode=="generation-reference-writer"){GenerationReferencesSuite.Writer(root,args.ElementAtOrDefault(2)=="producer");return;}
if(mode=="mcp-indexed"){await McpIndexedSuite.Run(root,args.Contains("--baseline"));return;}
if(mode=="admission"){await AdmissionSuite.Run(root);return;}
if(mode=="admission-child"){AdmissionSuite.Child(root,args[2]);return;}
if(mode=="admission-control"){AdmissionSuite.Control(root,args[2]);return;}
if(mode=="generation-review"){await GenerationReviewSuite.Run(root);return;}
if(mode=="generation"){await GenerationSuite.Run(root);return;}
if(mode=="generation-fragment"){if(!File.Exists(Path.Combine(root,"synthetic-compaction.fixture")))throw new Exception("Own fixture required");CompactionSuite.Fragment(root);return;}
if(mode=="generation-child"){GenerationSuite.Child(root,args[2]);return;}
if(mode=="compaction"){await CompactionSuite.Run(root);return;}
if(mode=="compaction-child"){CompactionSuite.Candidate(root,Path.Combine(root,"interrupted"),true);return;}
if(mode=="compaction-stage"){CompactionSuite.Stage(root,args[2]);return;}
if(mode=="history"){await LibraryHistorySuite.Run(root);return;}
if(mode=="history-seed"){if(Directory.Exists(root))throw new Exception("Fresh history fixture root required");var input=Path.Combine(root,"input-one");Directory.CreateDirectory(input);new Workspace(Path.Combine(root,"state")).RegisterIndexedDocumentLibrary("one",input);File.WriteAllText(Path.Combine(root,"synthetic-compaction.fixture"),"synthetic-only");return;}
if(mode=="retention-action"){await RetentionActionSuite.Run(root);return;}
if(mode=="retention-action-seed"){await RetentionActionSuite.Seed(root);return;}
if(mode=="retention-action-child"){RetentionActionSuite.Child(root,args[2]);return;}
if(mode=="retention"){await RetentionSuite.Run(root);return;}
if(mode=="retention-seed"){await RetentionSuite.Seed(root);return;}
if(mode is "suite" or "suite-external"){MigrationFixture.External=mode=="suite-external";await MigrationSuite.Run(root);return;}
if(mode=="child"){await MigrationSuite.Child(root,args[2]);return;}
if(mode=="host"){await MigrationHost.Run(root,int.Parse(args[2]),args[3],args.ElementAtOrDefault(4),args.ElementAtOrDefault(5),args.ElementAtOrDefault(6)=="external");return;}
throw new Exception("Unknown mode");

static class MigrationFixture
{
 internal static bool External;
 internal static readonly DocumentVectorSpace Space=new("synthetic-migration","fixture-1",2);
 internal static Action? BeforeEmbeddings;
 internal static WorkspaceStore Store(Workspace core)=>(WorkspaceStore)typeof(Workspace).GetField("_store",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(core)!;
 internal static DocumentLibraryState Library(Workspace core,string id="one")=>Store(core).Read(s=>s.DocumentLibraries![id]);
 internal static string Hash(string file)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
 internal static async Task<Workspace> Seed(string root,string id="one"){
  var source=Path.Combine(root,"input-"+id);Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"visible.txt"),"FICTICIO migration control público con cita verificable.");File.WriteAllText(Path.Combine(source,"hidden.txt"),"FICTICIO secreto de ensayo sin permiso.");
  var core=new Workspace(Path.Combine(root,"state"));if(External&&id=="one"){core.Initialize();core.CreateExternalIndexDocumentLibrary(id,source);}await core.SyncDocumentLibraryAsync(id,source,new Constant());core.SetDocumentLibraryAccess(id,"hidden.txt",false);return core;
 }
 internal static LocalWorkbench Work(string root,string id,string? python=null,string? worker=null){
  var file=Path.Combine(root,"embeddings.json");if(!File.Exists(file))File.WriteAllText(file,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",Space.Model,"fixture-1",2,VerifyModel:false)));
  var w=new LocalWorkbench(Path.Combine(root,"state"),null,file,null,id,true,Path.Combine(root,"input-"+id),python,worker);
  typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(w,new DocumentEmbeddingConfiguration(Space,30,()=>new Constant(),()=>new("synthetic",Space.Model,new string('a',64),"Synthetic")));return w;
 }
 internal static Workspace Core(LocalWorkbench work)=>(Workspace)typeof(LocalWorkbench).GetField("_workspace",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(work)!;
 internal sealed class Constant:IDocumentEmbeddings{public DocumentVectorSpace Space=>MigrationFixture.Space;public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text,CancellationToken ct){BeforeEmbeddings?.Invoke();return Task.FromResult(text.Select(_=>new double[]{1,0}).ToList());}public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text,CancellationToken ct)=>Task.FromResult(text.Select(_=>new double[]{1,0}).ToList());public void Dispose(){}}
}

static partial class MigrationSuite
{
 static readonly List<object> Checks=[];static string Output="";
 static void Check(string name,bool pass){Checks.Add(new{name,pass});File.WriteAllText(Path.Combine(Output,"checks.json"),Wire.Encode(Checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
 static bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is IOException or InvalidOperationException or UnauthorizedAccessException){return true;}}
 static string State(string root)=>MigrationFixture.Hash(Path.Combine(root,"state","workspace.json"));
 static Process Spawn(string root,string stage){var start=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};foreach(var a in new[]{Assembly.GetExecutingAssembly().Location,"child",root,stage})start.ArgumentList.Add(a);var p=Process.Start(start)!;_ = p.StandardOutput.ReadToEndAsync();_ = p.StandardError.ReadToEndAsync();return p;}
 static async Task Wait(Process p,string root){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));while(!File.Exists(Path.Combine(root,"ready.json"))){if(p.HasExited)throw new Exception("Child exited before barrier");await Task.Delay(20,timeout.Token);}}
 static async Task Kill(Process p){if(!p.HasExited)p.Kill();await p.WaitForExitAsync();}
 internal static async Task Child(string root,string stage){
  var core=new Workspace(Path.Combine(root,"state"));
  void Barrier(string current){if(current!=stage)return;using var release=new ManualResetEventSlim();using var watcher=new FileSystemWatcher(root,"continue"){EnableRaisingEvents=true};watcher.Created+=(_,_)=>release.Set();File.WriteAllText(Path.Combine(root,"ready.json"),Wire.Encode(new{pid=Environment.ProcessId,stage}));if(!File.Exists(Path.Combine(root,"continue"))&&!release.Wait(TimeSpan.FromSeconds(45)))throw new TimeoutException("Parent did not release barrier");}
  if(stage=="Producer"){using var held=core.HoldDocumentLibraryPublish("one");Barrier(stage);return;}
  if(stage=="Publishing"){
   File.WriteAllText(Path.Combine(root,"input-one","new.txt"),"FICTICIO documento de publicación concurrente.");var work=MigrationFixture.Work(root,"one");MigrationFixture.BeforeEmbeddings=()=>Barrier(stage);
   var plan=JsonSerializer.SerializeToElement(work.ProductPlanView(default),Wire.Json);await work.ProductPublishAsync(new(plan.GetProperty("planId").GetString(),true),default);return;
  }
  if(stage=="Migration"){core.LibraryMigrationCheckpoint=s=>{if(s=="BackupVerified")Barrier(stage);};}
  else core.LibraryMigrationCheckpoint=Barrier;
  var preview=core.PreviewDocumentLibraryMigration("one");core.ApplyDocumentLibraryMigration("one",preview.PreviewId!,true);
 }
 internal static async Task Run(string output){
  if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);Output=output;
  {
   var root=Path.Combine(output,"success");var core=await MigrationFixture.Seed(root);var before=MigrationFixture.Library(core);var hash=State(root);var preview=core.PreviewDocumentLibraryMigration("one");
   Check("preview-does-not-mutate-state",State(root)==hash&&preview.CanApply&&preview.Documents==2&&preview.Visible==1);
   Check("preview-has-no-machine-paths-or-document-text",!Wire.Encode(preview).Contains(root)&&!Wire.Encode(preview).Contains("público"));
   Check("confirmation-required",Reject(()=>core.ApplyDocumentLibraryMigration("one",preview.PreviewId!,false))&&State(root)==hash);
   var step=before.Published!.Manifest.Completed.Single(s=>s.Document.Path=="visible.txt");var staging=new Workspace(Path.Combine(root,"state","document-library","state"));var selected=staging.ReadLibraryVersionBundle(step.Document.VersionId,step.ResultId).Evidence[0].Id;var original=core.ResolveDocumentLibraryCitation("one",selected);
   var result=core.ApplyDocumentLibraryMigration("one",preview.PreviewId!,true);var after=MigrationFixture.Library(core);
   Check("conversion-receipt-persisted",result.BackupVerified&&after.Storage=="sqlite-index/1"&&after.IndexMigration?.Id==result.Operation);
   if(!MigrationFixture.External){var unchanged=State(root);Check("legacy-migration-cannot-claim-external-origin",Reject(()=>core.CreateExternalIndexDocumentLibrary("one",Path.Combine(root,"input-one")))&&State(root)==unchanged);}
   Check("publication-identity-acl-and-audiences-preserved",after.Published!.Manifest.Id==before.Published.Manifest.Id&&Wire.Encode(after.Revoked)==Wire.Encode(before.Revoked)&&Wire.Encode(after.ReadAudiences)==Wire.Encode(before.ReadAudiences));
   Check("existing-citation-same-bytes-after-migration",core.ResolveDocumentLibraryCitation("one",selected).Segment.Text==original.Segment.Text);
   Check("hidden-content-not-found-after-migration",core.SearchDocumentLibraryLexical("one",new("secreto",DocumentHybridMode.Lexical)).Search?.Hits.Count==0);
   var fresh=new Workspace(Path.Combine(root,"state"));Check("restart-keeps-sqlite-capacity-and-receipt",fresh.IsIndexedDocumentLibrary("one")&&fresh.DocumentLibraryCapacity("one")==100000&&MigrationFixture.Library(fresh).IndexMigration!.State=="Converted");
   Check("old-apply-preview-cannot-replay",Reject(()=>fresh.ApplyDocumentLibraryMigration("one",preview.PreviewId!,true)));
   var undo=fresh.PreviewDocumentLibraryMigration("one",true);var undone=fresh.ApplyDocumentLibraryMigration("one",undo.PreviewId!,true,true);var restored=MigrationFixture.Library(fresh);
   Check("guarded-rollback-restores-original-manifest-and-capacity",undone.State=="RolledBack"&&!fresh.IsIndexedDocumentLibrary("one")&&fresh.DocumentLibraryCapacity("one")==Workspace.LibraryCapacity(before)&&restored.Storage==before.Storage&&restored.Published!.Manifest.Id==before.Published.Manifest.Id);
   Check("rollback-citation-and-denial-preserved",fresh.ResolveDocumentLibraryCitation("one",selected).Segment.Text==original.Segment.Text&&fresh.GetDocumentLibraryAdministration("one")!.Documents.Single(d=>d.Document.Path=="hidden.txt").Allowed==false);
  }
  foreach(var change in new[]{"access","audience","publication"}){
   var root=Path.Combine(output,"stale-"+change);var c=await MigrationFixture.Seed(root);var p=c.PreviewDocumentLibraryMigration("one");
   if(change=="access")c.SetDocumentLibraryAccess("one","visible.txt",false);
   else if(change=="audience"){var l=MigrationFixture.Library(c);var d=l.Published!.Manifest.Documents[0];c.SetPublishedDocumentReadAudiences("one",l.Published.Manifest.Id,d.ResourceId,[],["vip"]);}
   else {File.AppendAllText(Path.Combine(root,"input-one","visible.txt")," Nueva versión.");await c.SyncDocumentLibraryAsync("one",Path.Combine(root,"input-one"),new MigrationFixture.Constant());}
   var hash=State(root);Check("stale-preview-rejected-"+change,Reject(()=>c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true))&&State(root)==hash&&!c.IsIndexedDocumentLibrary("one"));
  }
  {
   var root=Path.Combine(output,"access-ABA");var c=await MigrationFixture.Seed(root);var before=Wire.Encode(MigrationFixture.Library(c));var p=c.PreviewDocumentLibraryMigration("one");c.SetDocumentLibraryAccess("one","visible.txt",false);c.SetDocumentLibraryAccess("one","visible.txt",true);
   Check("legacy-shape-returned-after-access-ABA",Wire.Encode(MigrationFixture.Library(c))==before);Check("intervening-revision-invalidates-ABA-preview",Reject(()=>c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true))&&!c.IsIndexedDocumentLibrary("one"));
  }
  {
   var root=Path.Combine(output,"concurrent-state-update");var c=await MigrationFixture.Seed(root);var before=Wire.Encode(MigrationFixture.Library(c));var p=c.PreviewDocumentLibraryMigration("one");c.LibraryMigrationCheckpoint=s=>{if(s=="BackupVerified")MigrationFixture.Store(c).Update(state=>state.Revision);};
   Check("optimistic-state-guard-rejects-change-during-copy",Reject(()=>c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true))&&Wire.Encode(MigrationFixture.Library(c))==before);c.LibraryMigrationCheckpoint=null;
  }
  {
   var root=Path.Combine(output,"rollback-revocation");var c=await MigrationFixture.Seed(root);var p=c.PreviewDocumentLibraryMigration("one");c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);var u=c.PreviewDocumentLibraryMigration("one",true);c.SetDocumentLibraryAccess("one","visible.txt",false);var h=State(root);
   Check("rollback-never-restores-later-revoked-access",Reject(()=>c.ApplyDocumentLibraryMigration("one",u.PreviewId!,true,true))&&State(root)==h&&c.GetDocumentLibraryAdministration("one")!.Documents.All(d=>!d.Allowed));
   Check("fresh-preview-explains-later-change-blocker",!c.PreviewDocumentLibraryMigration("one",true).CanApply);
   if(MigrationFixture.External){c.CreateExternalIndexDocumentLibrary("one",Path.Combine(root,"input-one"));Check("startup-replay-preserves-later-revocation",State(root)==h&&c.GetDocumentLibraryAdministration("one")!.Documents.All(d=>!d.Allowed));}
  }
  foreach(var fault in new[]{"before-seal","state-save","cancel"}){
   var root=Path.Combine(output,"fault-"+fault);var c=await MigrationFixture.Seed(root);var p=c.PreviewDocumentLibraryMigration("one");var h=State(root);using var cancellation=new CancellationTokenSource();
   if(fault=="state-save")MigrationFixture.Store(c).BeforeStateReplace=_=>throw new IOException("synthetic save fault");
   else c.LibraryMigrationCheckpoint=s=>{if(s!="BeforeSeal")return;if(fault=="cancel")cancellation.Cancel();else throw new IOException("synthetic fault");};
   try{c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true,ct:cancellation.Token);Check(fault+"-must-not-succeed",false);}catch(Exception e)when(e is IOException or OperationCanceledException){}
   Check(fault+"-leaves-old-state-unchanged",h==State(root)&&!c.IsIndexedDocumentLibrary("one"));
   c.LibraryMigrationCheckpoint=null;MigrationFixture.Store(c).BeforeStateReplace=null;
   var retry=c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);Check(fault+"-retry-same-preview-is-safe",retry.BackupVerified&&c.IsIndexedDocumentLibrary("one"));
  }
  {
   var root=Path.Combine(output,"two-libraries");var c=await MigrationFixture.Seed(root);await MigrationFixture.Seed(root,"two");var two=Wire.Encode(MigrationFixture.Library(c,"two"));var p=c.PreviewDocumentLibraryMigration("one");
   Check("preview-bound-to-library",Reject(()=>c.ApplyDocumentLibraryMigration("two",p.PreviewId!,true))&&Wire.Encode(MigrationFixture.Library(c,"two"))==two);
   c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);Check("migration-does-not-change-other-library",Wire.Encode(MigrationFixture.Library(c,"two"))==two);
   using var child=Spawn(root,"Producer");try{await Wait(child,root);Check("cross-process-producer-blocks-migration",Reject(()=>c.PreviewDocumentLibraryMigration("one")));Check("different-library-can-be-reviewed",c.PreviewDocumentLibraryMigration("two").CanApply);}finally{await Kill(child);}
  }
  foreach(var checkpoint in new[]{"BackupVerified","AfterSeal"}){
   var root=Path.Combine(output,"crash-"+checkpoint);var c=await MigrationFixture.Seed(root);using var child=Spawn(root,checkpoint);try{await Wait(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var fresh=new Workspace(Path.Combine(root,"state"));Check("fresh-process-honest-state-"+checkpoint,fresh.IsIndexedDocumentLibrary("one")==(checkpoint=="AfterSeal"));
   Check("cold-reader-can-query-after-crash-"+checkpoint,fresh.SearchDocumentLibraryLexical("one",new("control",DocumentHybridMode.Lexical)).Search?.Hits.Count>0);
   var p=fresh.PreviewDocumentLibraryMigration("one",checkpoint=="AfterSeal");Check("fresh-process-can-recover-"+checkpoint,p.CanApply);fresh.ApplyDocumentLibraryMigration("one",p.PreviewId!,true,checkpoint=="AfterSeal");Check("killed-child-closed-"+checkpoint,child.HasExited);
  }
  {
   var root=Path.Combine(output,"backup-corrupt");var c=await MigrationFixture.Seed(root);var p=c.PreviewDocumentLibraryMigration("one");var r=c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true);var h=State(root);File.AppendAllText(Path.Combine(root,"state","document-library","migrations",r.Operation.ToString("N")+".json"),"corrupt");
   Check("corrupt-backup-blocks-reversal-without-installing",!c.PreviewDocumentLibraryMigration("one",true).CanApply&&State(root)==h);
  }
  {
   var root=Path.Combine(output,"audience-parity");var c=await MigrationFixture.Seed(root);var l=MigrationFixture.Library(c);var d=l.Published!.Manifest.Documents.Single(x=>x.Path=="visible.txt");c.SetPublishedDocumentReadAudiences("one",l.Published.Manifest.Id,d.ResourceId,[],["vip"]);var preview=c.PreviewDocumentLibraryMigration("one");
   foreach(var phase in new[]{"legacy","sqlite","rollback"}){
    if(phase=="sqlite")c.ApplyDocumentLibraryMigration("one",preview.PreviewId!,true);
    if(phase=="rollback"){var undo=c.PreviewDocumentLibraryMigration("one",true);c.ApplyDocumentLibraryMigration("one",undo.PreviewId!,true,true);}
    using(DocumentReaderScope.Enter(new(new HashSet<string>())))Check(phase+"-nonmember-cannot-search",(c.SearchDocumentLibraryLexical("one",new("control",DocumentHybridMode.Lexical)).Search?.Hits.Count??0)==0);
    using(DocumentReaderScope.Enter(new(new HashSet<string>{"vip"})))Check(phase+"-audience-member-can-search",c.SearchDocumentLibraryLexical("one",new("control",DocumentHybridMode.Lexical)).Search?.Hits.Count>0);
   }
  }
  {
   var root=Path.Combine(output,"pending");var source=Path.Combine(root,"input-one");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"a.txt"),"FICTICIO A");File.WriteAllText(Path.Combine(source,"b.txt"),"FICTICIO B");var c=new Workspace(Path.Combine(root,"state"));if(MigrationFixture.External){c.Initialize();c.CreateExternalIndexDocumentLibrary("one",source);}await c.SyncDocumentLibraryAsync("one",source,new MigrationFixture.Constant(),maxDocuments:1);var h=State(root);
   Check("pending-sync-is-explicit-blocker",!c.PreviewDocumentLibraryMigration("one").CanApply&&State(root)==h);
  }
  {
   var root=Path.Combine(output,"real-publishing-process");var c=await MigrationFixture.Seed(root);var old=MigrationFixture.Library(c).Published!.Manifest.Id;var p=c.PreviewDocumentLibraryMigration("one");using var child=Spawn(root,"Publishing");try{
    await Wait(child,root);Check("real-Web-publisher-retains-previous-publication",MigrationFixture.Library(c).Published!.Manifest.Id==old);Check("real-Web-publisher-excludes-migration",Reject(()=>c.PreviewDocumentLibraryMigration("one")));
    File.WriteAllText(Path.Combine(root,"continue"),"release");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));Check("real-Web-publisher-finishes-without-interference",child.ExitCode==0&&MigrationFixture.Library(c).Published!.Manifest.Id!=old);Check("pre-publication-preview-is-stale-after-finish",Reject(()=>c.ApplyDocumentLibraryMigration("one",p.PreviewId!,true)));
   }finally{if(!child.HasExited)await Kill(child);}
  }
  {
   var root=Path.Combine(output,"read-only-host");await MigrationFixture.Seed(root);_=MigrationFixture.Work(root,"one");var readOnly=new LocalWorkbench(Path.Combine(root,"state"),null,Path.Combine(root,"embeddings.json"),null,"one",false,null,null,null);
   Check("read-only-host-cannot-enable-migration",Reject(()=>readOnly.RequireMigrationLibrary("one")));
  }
  if(MigrationFixture.External)await ExternalCases(output);
  if(OperatingSystem.IsWindows())await Auth(output);
  File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,synthetic=true,independentProcesses=true,external=MigrationFixture.External}));
 }
}
