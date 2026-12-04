using System.Diagnostics;
using Rag.Core;
var root=Path.GetFullPath(args[0]);if(Directory.Exists(root))throw new Exception("Fresh synthetic directory required");Directory.CreateDirectory(root);
var input=Path.Combine(root,"input");Directory.CreateDirectory(input);File.WriteAllText(Path.Combine(input,"control.txt"),"FICTICIO marcadorpropio: contenido propio de control.");var state=Path.Combine(root,"state");var w=new Workspace(state);w.RegisterIndexedDocumentLibrary("control",input);using var embeddings=new Synthetic();await w.SyncDocumentLibraryAsync("control",input,embeddings);
var checks=new List<object>();void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
var other=Path.Combine(root,"other");Directory.CreateDirectory(other);File.WriteAllText(Path.Combine(other,"other.txt"),"FICTICIO control de otra biblioteca.");await w.SyncDocumentLibraryAsync("other",other,embeddings);var otherBefore=new WorkspaceStore(state).Read(s=>Wire.Encode(s.DocumentLibraries!["other"]));
var search=w.SearchDocumentLibraryLexical("control",new("marcadorpropio",DocumentHybridMode.Lexical));var citation=search.Search!.Hits.Single().Citation.Id;var admin=w.GetDocumentLibraryAdministration("control")!;var publication=admin.Library.PublishedId!;var resource=admin.Documents.Single().Document.ResourceId;
var lockPath=Path.Combine(state,"document-library","access.lock");
TaskCompletionSource<bool> Observe(){var signal=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);w.DocumentLibraryAccessWaiting=shared=>signal.TrySetResult(shared);return signal;}
{
 using var activeReader=new FileStream(lockPath,FileMode.Open,FileAccess.Read,FileShare.Read);var observed=Observe();var writer=Task.Run(()=>w.SetPublishedDocumentLibraryAccess("control",publication,resource,true,false));
 Check("writer-waits-for-existing-reader",!await observed.Task.WaitAsync(TimeSpan.FromSeconds(3))&&!writer.IsCompleted);activeReader.Dispose();await writer.WaitAsync(TimeSpan.FromSeconds(3));Check("revocation-commits-after-reader",w.GetDocumentLibraryAdministration("control")!.Documents.Single().Allowed==false);
}
{
 using var activeWriter=new FileStream(lockPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None);var observed=Observe();var reader=Task.Run(()=>w.SearchDocumentLibraryLexical("control",new("marcadorpropio",DocumentHybridMode.Lexical)));
 Check("reader-waits-for-existing-writer",await observed.Task.WaitAsync(TimeSpan.FromSeconds(3))&&!reader.IsCompleted);activeWriter.Dispose();var denied=await reader.WaitAsync(TimeSpan.FromSeconds(3));Check("reader-checks-current-revocation-after-wait",denied.Search is null||denied.Search.Hits.Count==0);
 var rejected=false;try{w.ResolveDocumentLibraryCitation("control",citation);}catch(InvalidOperationException){rejected=true;}Check("saved-citation-remains-denied",rejected);
}
w.SetPublishedDocumentLibraryAccess("control",publication,resource,false,true);
{
 using var activeWriter=new FileStream(lockPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None);using var cancel=new CancellationTokenSource();var observed=Observe();var reader=Task.Run(()=>w.SearchDocumentLibraryLexical("control",new("marcadorpropio",DocumentHybridMode.Lexical),cancel.Token));await observed.Task.WaitAsync(TimeSpan.FromSeconds(3));cancel.Cancel();var rejected=false;try{await reader.WaitAsync(TimeSpan.FromSeconds(2));}catch(OperationCanceledException){rejected=true;}Check("waiting-read-is-cancellable-without-content",rejected);
}
{
 using var activeWriter=new FileStream(lockPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None);var observed=Observe();var watch=Stopwatch.StartNew();var reader=Task.Run(()=>w.SearchDocumentLibraryLexical("control",new("marcadorpropio",DocumentHybridMode.Lexical)));await observed.Task.WaitAsync(TimeSpan.FromSeconds(3));var bounded=false;try{await reader.WaitAsync(TimeSpan.FromSeconds(8));}catch(IOException e){bounded=e.Message.Contains("biblioteca esta ocupada")&&!e.Message.Contains(lockPath);}Check("persistent-contention-is-bounded-and-clear",bounded&&watch.Elapsed.TotalSeconds is >=4 and <10);
}
using(var producer=w.HoldDocumentLibraryPublish("control")){var busy=false;try{w.HoldDocumentLibraryPublish("control").Dispose();}catch(DocumentPublishBusyException){busy=true;}Check("producer-lock-still-fails-fast",busy);}
Check("publication-and-citation-preserved",new Workspace(state).GetDocumentLibraryStatus("control").PublishedId==publication&&w.ResolveDocumentLibraryCitation("control",citation).Segment.Text.Contains("marcadorpropio"));
Check("unrelated-library-state-identical",new WorkspaceStore(state).Read(s=>Wire.Encode(s.DocumentLibraries!["other"]))==otherBefore);
var register=new LibraryMaintenanceChange(LibraryMaintenanceAction.Register,0,Guid.NewGuid(),Title:"Synthetic batch");
w.ApplyDocumentMaintenance("control",input,register,w.PreviewDocumentMaintenance("control",input,register).Id);
File.WriteAllText(Path.Combine(input,"new.txt"),"FICTICIO nueva fuente.");
using(var released=new ManualResetEventSlim()){
 var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var waiting=Observe();
 w.ProductPublishCheckpoint=stage=>{if(stage=="BeforeRegistrationScan"){entered.TrySetResult();if(!released.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Own scan barrier");}};
 var revision=w.DocumentMaintenance("control",input).Maintenance!.Revision;
 var producer=Task.Run(()=>w.AddDocumentMaintenanceBatch("control",input,revision,Guid.NewGuid(),["new.txt"]));
 var readable=false;
 try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));var reader=Task.Run(()=>w.SearchDocumentLibraryLexical("control",new("marcadorpropio",DocumentHybridMode.Lexical)));
  var first=await Task.WhenAny(reader,waiting.Task).WaitAsync(TimeSpan.FromSeconds(3));
  readable=first==reader&&(await reader).Search!.Hits.Any(h=>h.UnitPath=="control.txt");
 }finally{released.Set();await producer.WaitAsync(TimeSpan.FromSeconds(5));w.ProductPublishCheckpoint=null;}
 Check("source-scan-does-not-block-previous-publication",readable);
}
File.WriteAllText(Path.Combine(input,"after-revoke.txt"),"FICTICIO registro con revocacion concurrente.");
using(var released=new ManualResetEventSlim()){
 var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
 w.ProductPublishCheckpoint=stage=>{if(stage=="BeforeRegistrationScan"){entered.TrySetResult();if(!released.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Own scan barrier");}};
 var revision=w.DocumentMaintenance("control",input).Maintenance!.Revision;
 var producer=Task.Run(()=>w.AddDocumentMaintenanceBatch("control",input,revision,Guid.NewGuid(),["after-revoke.txt"]));
 try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));w.SetPublishedDocumentLibraryAccess("control",publication,resource,true,false);}
 finally{released.Set();await producer.WaitAsync(TimeSpan.FromSeconds(5));w.ProductPublishCheckpoint=null;}
 var denied=false;try{w.ResolveDocumentLibraryCitation("control",citation);}catch(InvalidOperationException){denied=true;}
 Check("revocation-during-source-scan-is-preserved",denied&&w.GetDocumentLibraryStatus("control").PublishedId==publication);
}
File.WriteAllText(Path.Combine(input,"cancelled.txt"),"FICTICIO registro cancelado.");
using(var released=new ManualResetEventSlim())using(var cancel=new CancellationTokenSource()){
 var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var revision=w.DocumentMaintenance("control",input).Maintenance!.Revision;
 w.ProductPublishCheckpoint=stage=>{if(stage=="BeforeRegistrationScan"){entered.TrySetResult();if(!released.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Own scan barrier");}};
 var producer=Task.Run(()=>w.AddDocumentMaintenanceBatch("control",input,revision,Guid.NewGuid(),["cancelled.txt"],cancel.Token));
 var stopped=false;try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));cancel.Cancel();released.Set();try{await producer.WaitAsync(TimeSpan.FromSeconds(5));}catch(OperationCanceledException){stopped=true;}}
 finally{released.Set();w.ProductPublishCheckpoint=null;}
 Check("cancelled-scan-does-not-commit-registration",stopped&&w.DocumentMaintenance("control",input).Maintenance!.Revision==revision);
}
Check("other-library-unchanged-after-registration-contention",new WorkspaceStore(state).Read(s=>Wire.Encode(s.DocumentLibraries!["other"]))==otherBefore);
File.WriteAllText(Path.Combine(input,"reader-held.txt"),"FICTICIO entrada nueva, oculta hasta publicar.");
var priorAdministration=Wire.Encode(w.GetDocumentLibraryAdministration("control"));
var registeredWithoutExclusion=false;
using(var readerHeld=new FileStream(lockPath,FileMode.Open,FileAccess.Read,FileShare.Read)){
 var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
 w.ProductPublishCheckpoint=stage=>{if(stage=="BeforeRegistrationScan")entered.TrySetResult();};
 var revision=w.DocumentMaintenance("control",input).Maintenance!.Revision;
 var producer=Task.Run(()=>w.AddDocumentMaintenanceBatch("control",input,revision,Guid.NewGuid(),["reader-held.txt"]));
 try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));await producer.WaitAsync(TimeSpan.FromSeconds(3));registeredWithoutExclusion=true;}
 catch(TimeoutException){}
 finally{readerHeld.Dispose();await producer.WaitAsync(TimeSpan.FromSeconds(5));w.ProductPublishCheckpoint=null;}
}
Check("hidden-registration-does-not-exclude-existing-reader",registeredWithoutExclusion);
Check("registration-keeps-published-scope-and-ACL-exact",Wire.Encode(w.GetDocumentLibraryAdministration("control"))==priorAdministration);
Check("registered-entry-remains-hidden",new WorkspaceStore(state).Read(s=>{
 var library=s.DocumentLibraries!["control"];var added=library.Maintenance!.Documents.Values.Single(d=>d.Path=="reader-held.txt");
 return library.Revoked.Contains(added.ResourceId)&&!library.Published!.Manifest.Documents.Any(d=>d.ResourceId==added.ResourceId);
}));
var fingerprint=Wire.Id(Wire.Encode(Directory.GetFiles(input).Order(StringComparer.Ordinal).Select(p=>new[]{Path.GetFileName(p),Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(p))).ToLowerInvariant()})));
var readyJob=w.BeginDocumentLibraryPublish("control",input,new string('a',64),fingerprint,new string('b',64),w.DocumentLibraryAccessRevision("control"),false,[],[],[]);
var readyWithoutExclusion=false;
using(var readerHeld=new FileStream(lockPath,FileMode.Open,FileAccess.Read,FileShare.Read)){
 var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
 var producer=Task.Run(()=>{entered.TrySetResult();return w.ReadyDocumentLibraryPublish("control",readyJob.Id,default);});
 try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));await producer.WaitAsync(TimeSpan.FromSeconds(3));readyWithoutExclusion=true;}
 catch(TimeoutException){}
 finally{readerHeld.Dispose();await producer.WaitAsync(TimeSpan.FromSeconds(5));}
}
Check("preparation-does-not-exclude-existing-reader",readyWithoutExclusion);
Check("preparation-keeps-published-scope-and-ACL-exact",Wire.Encode(w.GetDocumentLibraryAdministration("control"))==priorAdministration);
w.StopDocumentLibraryPublish("control",readyJob.Id,"Cancelled");
foreach(var revoke in new[]{false,true}){
 var allowed=w.GetDocumentLibraryAdministration("control")!.Documents.Single().Allowed;
 if(!allowed)w.SetPublishedDocumentLibraryAccess("control",publication,resource,false,true);
 var job=w.BeginDocumentLibraryPublish("control",input,new string('a',64),fingerprint,new string('b',64),w.DocumentLibraryAccessRevision("control"),false,[],[],[]);
 using var released=new ManualResetEventSlim();using var cancel=new CancellationTokenSource();
 var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
 w.ProductPublishCheckpoint=stage=>{if(stage=="BeforeReadyCommit"){entered.TrySetResult();if(!released.Wait(TimeSpan.FromSeconds(10)))throw new TimeoutException("Own preparation barrier");}};
 var producer=Task.Run(()=>w.ReadyDocumentLibraryPublish("control",job.Id,cancel.Token));
 var rejected=false;
 try{await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
  if(revoke)w.SetPublishedDocumentLibraryAccess("control",publication,resource,true,false);else cancel.Cancel();
  released.Set();try{await producer.WaitAsync(TimeSpan.FromSeconds(5));}
  catch(DocumentPublishConflictException) when(revoke){rejected=true;}
  catch(OperationCanceledException) when(!revoke){rejected=true;}
 }finally{released.Set();w.ProductPublishCheckpoint=null;}
 Check(revoke?"preparation-rechecks-concurrent-revocation":"cancelled-preparation-never-commits",rejected
  &&w.ReadDocumentLibraryPublishJob("control")!.Stage=="Registering"&&w.GetDocumentLibraryStatus("control").PublishedId==publication);
 if(revoke)Check("preparation-never-restores-revoked-access",!w.GetDocumentLibraryAdministration("control")!.Documents.Single().Allowed);
 w.StopDocumentLibraryPublish("control",job.Id,revoke?"Conflict":"Cancelled");
}
Check("other-library-unchanged-after-preparation",new WorkspaceStore(state).Read(s=>Wire.Encode(s.DocumentLibraries!["other"]))==otherBefore);
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,maxAccessWaitSeconds=5,deterministicOrdering="OS lock plus contention callback, no sleeps to decide ordering"}));
sealed class Synthetic:IDocumentEmbeddings{public DocumentVectorSpace Space=>new("synthetic","access",2);public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> t,CancellationToken c)=>Task.FromResult(t.Select(_=>new double[]{1,0}).ToList());public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> t,CancellationToken c)=>EmbedDocumentsAsync(t,c);public void Dispose(){}}
