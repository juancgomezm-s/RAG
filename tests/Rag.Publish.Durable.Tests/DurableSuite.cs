using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

static partial class DurableSuite
{
 static readonly List<object> Checks=[];
 static string _output="";
 static void Check(string name,bool pass){Checks.Add(new{name,pass});File.WriteAllText(Path.Combine(_output,"checks.json"),Wire.Encode(Checks));if(!pass)throw new Exception(name);Console.WriteLine("PASS "+name);}
 static JsonElement View(LocalWorkbench work)=>JsonSerializer.SerializeToElement(work.PublishJobView());
 static async Task<JsonElement> Terminal(LocalWorkbench work){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));while(true){timeout.Token.ThrowIfCancellationRequested();var v=View(work);if(v.ValueKind==JsonValueKind.Object&&v.GetProperty("state").GetString()!="Running")return v;await Task.Delay(20,timeout.Token);}}
 static async Task<string> Seed(string root,string library="control"){
  Directory.CreateDirectory(root);var source=Path.Combine(root,"input-"+library);Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"previous.txt"),"FICTICIO ANTERIOR visible y verificable.");
  var w=new Workspace(Path.Combine(root,"state"));w.RegisterIndexedDocumentLibrary(library,source);var work=Fixture.Work(root,library,source);work.EnsureProductSourceRegistered(default);
  w.AddDocumentMaintenanceBatch(library,source,w.DocumentMaintenance(library,source).Maintenance!.Revision,Guid.NewGuid(),["previous.txt"]);
  using(var embeddings=Fixture.Embeddings()){var p=w.PreviewLibraryRefresh(library);await w.SyncDocumentLibraryAsync(library,source,embeddings,previewId:p.Id);}
  w.SetDocumentLibraryAccess(library,"previous.txt",true);File.WriteAllText(Path.Combine(source,"new.txt"),"FICTICIO NUEVO datos documentados.");return source;
 }
 static async Task Start(LocalWorkbench work,bool visible){var p=JsonSerializer.SerializeToElement(work.ProductPlanView(default));await work.ProductPublishAsync(new(p.GetProperty("planId").GetString(),visible),default);}
 static Process Spawn(string root,string stage,bool visible,string library="control"){var psi=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};psi.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);foreach(var a in new[]{"child",root,stage,visible.ToString(),library})psi.ArgumentList.Add(a);var p=Process.Start(psi)!;_ = p.StandardOutput.ReadToEndAsync().ContinueWith(t=>File.WriteAllText(Path.Combine(root,"child-"+p.Id+".out.log"),t.Result));_ = p.StandardError.ReadToEndAsync().ContinueWith(t=>File.WriteAllText(Path.Combine(root,"child-"+p.Id+".err.log"),t.Result));return p;}
 static async Task Barrier(Process p,string root){using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));while(!File.Exists(Path.Combine(root,"ready.json"))){timeout.Token.ThrowIfCancellationRequested();if(p.HasExited)throw new Exception("Child exited before deterministic barrier: "+p.ExitCode);await Task.Delay(20,timeout.Token);}}
 static async Task Kill(Process p){if(!p.HasExited)p.Kill();await p.WaitForExitAsync();}
 internal static async Task Child(string root,string stage,bool visible,string library="control"){
  var source=Path.Combine(root,"input-"+library);var work=Fixture.Work(root,library,source);var core=Fixture.Core(work);
  void Stop(string checkpoint){if(checkpoint!=stage)return;var released=new AutoResetEvent(false);using var watcher=new FileSystemWatcher(root,"continue"){EnableRaisingEvents=true};watcher.Created+=(_,_)=>released.Set();var job=core.ReadDocumentLibraryPublishJob(library)!;File.WriteAllText(Path.Combine(root,"ready.json"),Wire.Encode(new{pid=Environment.ProcessId,checkpoint,job=job.Id}));if(!File.Exists(Path.Combine(root,"continue"))&&!released.WaitOne(TimeSpan.FromSeconds(40)))throw new TimeoutException("Parent did not release child barrier");}
  core.ProductPublishCheckpoint=Stop;work.ProductPublishCheckpoint=Stop;Fixture.BeforeEmbeddings=()=>Stop("InEmbedding");await Start(work,visible);var end=await Terminal(work);using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));while(core.DocumentLibraryPublishIsRunning(library))await Task.Delay(20,timeout.Token);File.WriteAllText(Path.Combine(root,"child-result.json"),end.GetRawText());
 }
 internal static async Task Run(string output){
  if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);_output=output;
  foreach(var stage in new[]{"BeforeRegistration","AfterRegistrationBatch","BeforeSync","BeforeSeal","AfterSeal","BeforeFigures"}){
   var root=Path.Combine(output,stage);var source=await Seed(root);var core=new Workspace(Path.Combine(root,"state"));var before=core.GetDocumentLibraryAdministration("control")!.Library.PublishedId;
   using var child=Spawn(root,stage,true);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var job=core.ReadDocumentLibraryPublishJob("control")!;var fresh=Fixture.Work(root,"control",source);var admin=core.GetDocumentLibraryAdministration("control")!;var sealedJob=stage is "AfterSeal" or "BeforeFigures";
   Check(stage+"-closed-independent-child-and-durable-id",child.HasExited&&job.Id!=Guid.Empty&&View(fresh).GetProperty("state").GetString()=="Interrupted");
   Check(stage+"-previous-or-atomic-new-publication",sealedJob?admin.Documents.Single(d=>d.Document.Path=="new.txt").Allowed:admin.Library.PublishedId==before&&admin.Documents.Count==1);
   Check(stage+"-previous-publication-still-queryable",core.SearchDocumentLibraryLexical("control",new("ANTERIOR",DocumentHybridMode.Lexical)).Search?.Hits.Count>0);
   if(sealedJob){core.SetDocumentLibraryAccess("control","new.txt",false);Check(stage+"-explicit-revocation-after-seal",!core.GetDocumentLibraryAdministration("control")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed);}
   fresh.ResumeProductPublish(job.Id,default);var done=await Terminal(fresh);admin=core.GetDocumentLibraryAdministration("control")!;
   Check(stage+"-resume-same-job-and-option",done.GetProperty("state").GetString()=="Done"&&Guid.Parse(done.GetProperty("job").GetString()!)==job.Id&&core.ReadDocumentLibraryPublishJob("control")!.MakeVisible);
   Check(stage+"-never-regrant-after-revocation",admin.Documents.Single(d=>d.Document.Path=="new.txt").Allowed==!sealedJob);
  }
  {
   var root=Path.Combine(output,"unselected");var source=await Seed(root);using var child=Spawn(root,"AfterSeal",false);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var job=core.ReadDocumentLibraryPublishJob("control")!;work.ResumeProductPublish(job.Id,default);var done=await Terminal(work);
   Check("unchecked-option-survives-process-restart",done.GetProperty("state").GetString()=="Done"&&!job.MakeVisible&&!core.GetDocumentLibraryAdministration("control")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed);
  }
  {
   var root=Path.Combine(output,"interrupted-revocation");var source=await Seed(root);using var child=Spawn(root,"BeforeSync",true);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var job=core.ReadDocumentLibraryPublishJob("control")!;core.SetDocumentLibraryAccess("control","new.txt",false);
   try{work.ResumeProductPublish(job.Id,default);Check("revocation-during-interruption-rejected",false);}catch(DocumentPublishConflictException){Check("revocation-during-interruption-rejected",View(work).GetProperty("state").GetString()=="Conflict");}
   Check("revoked-before-seal-keeps-previous-publication",core.GetDocumentLibraryAdministration("control")!.Documents.Count==1);
  }
  {
   var root=Path.Combine(output,"cancel-producer");var source=await Seed(root);using var child=Spawn(root,"BeforeSync",true);try{await Barrier(child,root);var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var job=core.ReadDocumentLibraryPublishJob("control")!;work.CancelProductPublish(job.Id);File.WriteAllText(Path.Combine(root,"continue"),"release");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
    Check("producer-cancelled-not-HTTP-disconnect",core.ReadDocumentLibraryPublishJob("control")!.State=="Cancelled"&&core.GetDocumentLibraryAdministration("control")!.Documents.Count==1);
   }finally{if(!child.HasExited)await Kill(child);}
  }
  {
   var root=Path.Combine(output,"concurrent-process");var source=await Seed(root);using var child=Spawn(root,"BeforeSync",true);try{await Barrier(child,root);var second=Fixture.Work(root,"control",source);var id=Fixture.Core(second).ReadDocumentLibraryPublishJob("control")!.Id;
    try{second.ResumeProductPublish(id,default);Check("concurrent-producer-rejected-by-owned-lease",false);}catch(IOException){Check("concurrent-producer-rejected-by-owned-lease",true);}
    File.WriteAllText(Path.Combine(root,"continue"),"release");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));Check("first-producer-still-completes-same-job",Fixture.Core(second).ReadDocumentLibraryPublishJob("control")!.State=="Done");
   }finally{if(!child.HasExited)await Kill(child);}
  }
  {
   var root=Path.Combine(output,"two-libraries");var a=await Seed(root,"alpha");var b=await Seed(root,"beta");var wa=Fixture.Work(root,"alpha",a);var wb=Fixture.Work(root,"beta",b);await Start(wa,true);var va=await Terminal(wa);await Start(wb,false);var vb=await Terminal(wb);
   Check("two-libraries-own-independent-jobs-and-options",va.GetProperty("state").GetString()=="Done"&&vb.GetProperty("state").GetString()=="Done"&&va.GetProperty("job").GetString()!=vb.GetProperty("job").GetString()&&Fixture.Core(wa).GetDocumentLibraryAdministration("alpha")!.Documents.All(d=>d.Allowed)&&!Fixture.Core(wb).GetDocumentLibraryAdministration("beta")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed);
  }
  await Extra(output);
  File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,synthetic=true,independentProcesses=true,parentPid=Environment.ProcessId}));
 }
}
