using System.Reflection;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

static partial class DurableSuite
{
 static WorkspaceStore Store(Workspace core)=>(WorkspaceStore)typeof(Workspace).GetField("_store",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(core)!;
 static async Task Sync(Workspace core,string source){using var e=Fixture.Embeddings();var preview=core.PreviewLibraryRefresh("control");await core.SyncDocumentLibraryAsync("control",source,e,previewId:preview.Id);}
 static async Task Extra(string output){
  if(OperatingSystem.IsWindows())await Auth(output);
  {
   var root=Path.Combine(output,"cancel-during-embedding");var source=await Seed(root);using var child=Spawn(root,"InEmbedding",true);try{await Barrier(child,root);var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var id=core.ReadDocumentLibraryPublishJob("control")!.Id;work.CancelProductPublish(id);File.WriteAllText(Path.Combine(root,"continue"),"release");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
    Check("cross-process-cancellation-stops-producer-after-inflight-batch",core.ReadDocumentLibraryPublishJob("control")!.State=="Cancelled"&&core.GetDocumentLibraryAdministration("control")!.Documents.Count==1);
   }finally{if(!child.HasExited)await Kill(child);}
  }
  {
   var root=Path.Combine(output,"effective-space-conflict");var source=await Seed(root);using var child=Spawn(root,"BeforeSeal",true);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var job=core.ReadDocumentLibraryPublishJob("control")!;var previous=core.GetDocumentLibraryAdministration("control")!.Library.PublishedId;
   Fixture.EffectiveSpaceOverride=new("other-synthetic-runtime","fixture-2",2);try{work.ResumeProductPublish(job.Id,default);var ended=await Terminal(work);Check("same-declared-profile-cannot-mix-effective-vector-spaces",ended.GetProperty("state").GetString()=="Conflict"&&core.GetDocumentLibraryAdministration("control")!.Library.PublishedId==previous);}finally{Fixture.EffectiveSpaceOverride=null;}
  }
  foreach(var point in new[]{"seal","confirmation"}){
   var root=Path.Combine(output,"save-failure-"+point);var source=await Seed(root);var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var store=Store(core);var before=core.GetDocumentLibraryAdministration("control")!.Library.PublishedId;var injected=false;
   store.BeforeStateReplace=temp=>{using var envelope=JsonDocument.Parse(File.ReadAllText(temp));using var doc=JsonDocument.Parse(envelope.RootElement.GetProperty("payload").GetString()!);var library=doc.RootElement.GetProperty("documentLibraries").GetProperty("control");if(!library.TryGetProperty("productPublish",out var job))return;
    if(!injected&&(point=="seal"?job.GetProperty("stage").GetString()=="PreparingFigures":job.GetProperty("state").GetString()=="Done")){injected=true;throw new IOException("Synthetic save failure");}};
   await Start(work,true);var failed=await Terminal(work);var job=core.ReadDocumentLibraryPublishJob("control")!;
   Check(point+"-save-failure-has-no-false-success",injected&&failed.GetProperty("state").GetString()=="Failed"&&job.State!="Done");
   Check(point+"-atomic-publication-and-visibility",point=="seal"?core.GetDocumentLibraryAdministration("control")!.Library.PublishedId==before:core.GetDocumentLibraryAdministration("control")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed);
   if(point=="confirmation")core.SetDocumentLibraryAccess("control","new.txt",false);
   store.BeforeStateReplace=null;var fresh=Fixture.Work(root,"control",source);fresh.ResumeProductPublish(job.Id,default);var done=await Terminal(fresh);
   Check(point+"-retry-same-job-after-save-failure",done.GetProperty("state").GetString()=="Done"&&Guid.Parse(done.GetProperty("job").GetString()!)==job.Id);
   Check(point+"-retry-does-not-regrant-confirmed-visibility",core.GetDocumentLibraryAdministration("control")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed==(point=="seal"));
  }
  {
   var root=Path.Combine(output,"source-conflict");var source=await Seed(root);using var child=Spawn(root,"BeforeSync",true);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var work=Fixture.Work(root,"control",source);var core=Fixture.Core(work);var job=core.ReadDocumentLibraryPublishJob("control")!;var previous=core.GetDocumentLibraryAdministration("control")!.Library.PublishedId;
   File.WriteAllText(Path.Combine(source,"new.txt"),"FICTICIO OTRA REVISION no autorizada por el trabajo anterior.");work.ResumeProductPublish(job.Id,default);var conflict=await Terminal(work);
   Check("changed-source-cannot-be-substituted-under-original-job",conflict.GetProperty("state").GetString()=="Conflict"&&core.GetDocumentLibraryAdministration("control")!.Library.PublishedId==previous);
  }
  {
   var root=Path.Combine(output,"profile-conflict");var source=await Seed(root);using var child=Spawn(root,"BeforeSync",true);try{await Barrier(child,root);await Kill(child);}finally{if(!child.HasExited)await Kill(child);}
   var core=new Workspace(Path.Combine(root,"state"));var job=core.ReadDocumentLibraryPublishJob("control")!;try{core.ResumeDocumentLibraryPublish("control",job.Id,new string('b',64));Check("different-profile-rejected",false);}catch(InvalidOperationException){Check("different-profile-rejected",core.ReadDocumentLibraryPublishJob("control")!.ProfileId==job.ProfileId);}
   var work=Fixture.Work(root,"control",source);work.ResumeProductPublish(job.Id,default);Check("original-profile-still-resumes-original-job",(await Terminal(work)).GetProperty("state").GetString()=="Done");
  }
  {
   var root=Path.Combine(output,"ABA-publication");var source=await Seed(root);var work=Fixture.Work(root,"control",source);await Start(work,true);await Terminal(work);var core=Fixture.Core(work);var original=core.ReadDocumentLibraryPublishJob("control")!;
   core.SetDocumentLibraryAccess("control","new.txt",false);var text=File.ReadAllText(Path.Combine(source,"new.txt"));File.WriteAllText(Path.Combine(source,"new.txt"),"FICTICIO PUBLICACION B.");await Sync(core,source);File.WriteAllText(Path.Combine(source,"new.txt"),text);await Sync(core,source);
   Check("same-manifest-id-does-not-erase-publication-generation",core.GetDocumentLibraryAdministration("control")!.Library.PublishedId==original.PublicationId&&View(work).GetProperty("state").GetString()=="Superseded");
   Check("displaced-job-never-regrants-on-ABA",!core.GetDocumentLibraryAdministration("control")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed);
  }
  {
   var root=Path.Combine(output,"parallel-libraries");var a=await Seed(root,"alpha");var b=await Seed(root,"beta");using var child=Spawn(root,"BeforeSync",true,"alpha");try{await Barrier(child,root);var work=Fixture.Work(root,"beta",b);await Start(work,false);var beta=await Terminal(work);File.WriteAllText(Path.Combine(root,"continue"),"release");await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));var core=Fixture.Core(work);
    Check("different-processes-and-libraries-do-not-share-intent",beta.GetProperty("state").GetString()=="Done"&&core.ReadDocumentLibraryPublishJob("alpha")!.State=="Done"&&core.ReadDocumentLibraryPublishJob("alpha")!.MakeVisible&&!core.ReadDocumentLibraryPublishJob("beta")!.MakeVisible&&core.GetDocumentLibraryAdministration("alpha")!.Documents.All(d=>d.Allowed)&&!core.GetDocumentLibraryAdministration("beta")!.Documents.Single(d=>d.Document.Path=="new.txt").Allowed);
   }finally{if(!child.HasExited)await Kill(child);}
  }
  {
   var root=Path.Combine(output,"legacy");var source=Path.Combine(root,"input");Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"legacy.txt"),"FICTICIO LEGADO conserva flujo síncrono.");var work=Fixture.Work(root,"control",source);
   // Una biblioteca nueva ya nace indexada: la legada es la que existía antes.
   using(var embeddings=Fixture.Embeddings())await Fixture.Core(work).SyncDocumentLibraryAsync("control",source,embeddings);File.WriteAllText(Path.Combine(source,"nuevo.txt"),"FICTICIO LEGADO documento nuevo.");
   var plan=JsonSerializer.SerializeToElement(work.ProductPlanView(default));var result=JsonSerializer.SerializeToElement(await work.ProductPublishAsync(new(plan.GetProperty("planId").GetString(),true),default));
   Check("legacy-publish-remains-synchronous-and-visible",!result.TryGetProperty("background",out _)&&result.GetProperty("outcome").GetString()=="Published"&&Fixture.Core(work).GetDocumentLibraryAdministration("control")!.Documents is{Count:2} documents&&documents.All(d=>d.Allowed)&&work.PublishJobView() is null&&work.LibraryCapacity==8);
  }
  {
   var root=Path.Combine(output,"journal-integrity");var source=await Seed(root);var work=Fixture.Work(root,"control",source);await Start(work,true);await Terminal(work);var core=Fixture.Core(work);var store=Store(core);var file=Path.Combine(root,"state/workspace.json");var bytes=File.ReadAllBytes(file);
   try{store.Update(s=>{var l=s.DocumentLibraries!["control"];s.DocumentLibraries["control"]=l with{ProductPublish=l.ProductPublish! with{Version="unknown"}};return true;});Check("journal-contract-rejects-unknown-version",false);}catch(InvalidOperationException){Check("journal-contract-rejects-unknown-version",bytes.SequenceEqual(File.ReadAllBytes(file)));}
   var encoded=Wire.Encode(core.ReadDocumentLibraryPublishJob("control"));Check("journal-keeps-identifiers-not-content-secrets-or-absolute-paths",!encoded.Contains("FICTICIO")&&!encoded.Contains(root)&&!encoded.Contains("http://"));
   using var envelope=JsonDocument.Parse(bytes);var changed=System.Text.Encoding.UTF8.GetString(bytes).Replace(envelope.RootElement.GetProperty("sha256").GetString()!,new string('0',64),StringComparison.Ordinal);File.WriteAllText(file,changed);
   try{core.ReadDocumentLibraryPublishJob("control");Check("journal-checksum-fails-closed",false);}catch(InvalidOperationException){Check("journal-checksum-fails-closed",File.ReadAllText(file)==changed);}
  }
 }
}
