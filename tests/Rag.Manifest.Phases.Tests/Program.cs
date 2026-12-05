using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

if(args.Length==7&&args[0]=="verify-restart"){
 var directory=Path.GetFullPath(args[1]);var allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath("artifacts"))+Path.DirectorySeparatorChar;
 if(!directory.StartsWith(allowed,StringComparison.OrdinalIgnoreCase)||args[5] is not ("restart-cancelled.json" or "restart-revoked.json" or "reader-preembeddings.json"))throw new Exception("Own synthetic artifacts required");
 var reader=new Workspace(Path.Combine(directory,"state"));bool denied=bool.Parse(args[6]);bool resolved=false;bool rejected=false;
 try{resolved=reader.ResolveDocumentLibraryCitation("sample",args[3]).Segment.Text.Contains(args[4]);}catch(InvalidOperationException ex)when(denied&&ex.Message=="Cita ajena a la publicaci\u00f3n accesible."){rejected=true;}
 var competingProducerRejected=false;if(args[5]=="reader-preembeddings.json"){try{using var other=reader.HoldDocumentLibraryPublish("sample");}catch(IOException){competingProducerRejected=true;}}
 var pass=reader.GetDocumentLibraryStatus("sample").PublishedId==args[2]&&(denied?rejected:resolved)&&(args[5]!="reader-preembeddings.json"||competingProducerRejected);
 using var process=Process.GetCurrentProcess();process.Refresh();
 File.WriteAllText(Path.Combine(directory,args[5]),Wire.Encode(new{pid=Environment.ProcessId,pass,denied,competingProducerRejected,privateBytes=process.PrivateMemorySize64,workingSetBytes=process.WorkingSet64,freeMiB=Memory.FreeMiB(),synthetic=true}));
 if(!pass)throw new Exception("Fresh process did not preserve publication/citation policy");return;
}

var root=Path.GetFullPath(args[0]);var count=args.Length>1?int.Parse(args[1]):128;var fullWindow=args.Contains("--full-window");
var artifacts=Path.TrimEndingDirectorySeparator(Path.GetFullPath("artifacts"))+Path.DirectorySeparatorChar;
if(!OperatingSystem.IsWindows()||!root.StartsWith(artifacts,StringComparison.OrdinalIgnoreCase)||Directory.Exists(root)||count<32||count>(fullWindow?512:256)||count%8!=0)throw new Exception("Windows, fresh own artifacts and bounded documents divisible by8 required (32..256, or 512 with --full-window)");
Directory.CreateDirectory(root);var clock=Stopwatch.StartNew();var samples=new List<object>();var checks=new List<object>();var gate=new object();int op=0;bool observing=false;long observerAllocated=0;string window="none";var phases=new HashSet<string>(StringComparer.Ordinal);
// Full-window measurements do not retain their own event objects/strings in the measured heap.
StreamWriter? streamed=fullWindow?new StreamWriter(Path.Combine(root,"samples.jsonl"),false,new System.Text.UTF8Encoding(false),65536):null;
var sampleJson=new JsonSerializerOptions(Wire.Json){WriteIndented=false};
int sampleCount=0;bool workbenchObserved=false;
var lane=new AsyncLocal<string?>();
void Stats(string phase,string storeName="probe"){
 var allocated=GC.GetTotalAllocatedBytes(true);var thread=GC.GetAllocatedBytesForCurrentThread();using var p=Process.GetCurrentProcess();p.Refresh();var g=GC.GetGCMemoryInfo();
 var item=new{window,phase,store=storeName,lane=lane.Value??"probe",operation=op,observerAllocatedBefore=Interlocked.Read(ref observerAllocated),pid=Environment.ProcessId,thread=Environment.CurrentManagedThreadId,elapsedMs=clock.Elapsed.TotalMilliseconds,privateBytes=p.PrivateMemorySize64,workingSetBytes=p.WorkingSet64,heapEstimateBytes=GC.GetTotalMemory(false),lastGcHeapBytes=g.HeapSizeBytes,lastGcCommittedBytes=g.TotalCommittedBytes,lastGcFragmentedBytes=g.FragmentedBytes,totalAllocatedBytes=allocated,threadAllocatedBytes=thread,gen0=GC.CollectionCount(0),gen1=GC.CollectionCount(1),gen2=GC.CollectionCount(2),freeMiB=Memory.FreeMiB()};
 lock(gate){sampleCount++;workbenchObserved|=storeName=="workbench";if(streamed is null)samples.Add(item);else{streamed.WriteLine(JsonSerializer.Serialize(item,sampleJson));if(sampleCount>=50000){streamed.Flush();File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{outcome="StoppedSampleBudget",sampleCount,noCapacityClaim=true}));Environment.Exit(3);}}phases.Add(phase);}Interlocked.Add(ref observerAllocated,Math.Max(0,GC.GetAllocatedBytesForCurrentThread()-thread));
}
void FlushSamples(){lock(gate){if(streamed is null)File.WriteAllText(Path.Combine(root,"samples.json"),Wire.Encode(samples));else streamed.Flush();}}
void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);Console.WriteLine("PASS "+name);}
if(Memory.FreeMiB()<2816){Stats("insufficient-headroom");FlushSamples();streamed?.Dispose();File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{outcome="SkippedInsufficientMemory",noCapacityClaim=true}));return;}
try {
using var watchdog=new Timer(_=>{using var p=Process.GetCurrentProcess();if(Memory.FreeMiB()<2304||p.PrivateMemorySize64>384L*1024*1024||clock.Elapsed>TimeSpan.FromMinutes(5)){Stats("safe-stop");FlushSamples();File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{outcome="StoppedSafetyBudget",noCapacityClaim=true}));Environment.Exit(3);}},null,500,500);
var source=Path.Combine(root,"input");Directory.CreateDirectory(source);
void FileAt(int i,int revision)=>File.WriteAllText(Path.Combine(source,$"doc-{i:000000}.txt"),$"FICTICIO token{i:000000}, revision {revision}. Evidencia propia, sin personas ni datos de negocio.\n");
for(var i=0;i<count;i++)FileAt(i,0);
var profile=Path.Combine(root,"embedding.json");File.WriteAllText(profile,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1","synthetic-phases","fixture-1",1024,VerifyModel:false)));
var space=new DocumentVectorSpace("synthetic-phases","fixture-1",1024);var embeddings=new Synthetic(space);
LocalWorkbench Work(){var w=new LocalWorkbench(Path.Combine(root,"state"),null,profile,null,"sample",true,source,null,null);typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(w,new DocumentEmbeddingConfiguration(space,30,()=>embeddings,()=>new("synthetic",space.Model,new string('a',64),"Synthetic")));return w;}
Workspace Core(LocalWorkbench w)=>(Workspace)typeof(LocalWorkbench).GetField("_workspace",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
WorkspaceStore Store(Workspace w)=>(WorkspaceStore)typeof(Workspace).GetField("_store",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
WorkspaceStore WebStore(LocalWorkbench w)=>(WorkspaceStore)typeof(LocalWorkbench).GetField("_store",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
void Observe(WorkspaceStore target,string name)=>target.ObservePhase=p=>{if(p=="store.load.begin")Interlocked.Increment(ref op);Stats(p,name);};
void BeginWindow(LocalWorkbench w,string name){window=name;lane.Value="publish.request";Volatile.Write(ref observing,true);Stats("window.begin");Observe(Store(Core(w)),"core");Observe(WebStore(w),"workbench");}
void EndWindow(LocalWorkbench w){Stats("window.end");Volatile.Write(ref observing,false);Store(Core(w)).ObservePhase=null;WebStore(w).ObservePhase=null;}
async Task Restart(string publication,string evidence,string token,string receipt,bool denied=false){
 var stateFile=Path.Combine(root,"state","workspace.json");var before=System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(stateFile));
 var psi=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true};psi.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
 foreach(var a in new[]{"verify-restart",root,publication,evidence,token,receipt,denied.ToString()})psi.ArgumentList.Add(a);
 using var child=Process.Start(psi)!;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
 try{await child.WaitForExitAsync(timeout.Token);}finally{if(!child.HasExited){child.Kill();await child.WaitForExitAsync();}}
 Check("fresh-process-"+receipt,child.ExitCode==0&&System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(stateFile)).SequenceEqual(before));
}
var core=new Workspace(Path.Combine(root,"state"));core.RegisterIndexedDocumentLibrary("sample",source);var work=Work();core=Core(work);var store=Store(core);
async Task Start(LocalWorkbench w){var plan=JsonSerializer.SerializeToElement(w.ProductPlanView(default),Wire.Json);await w.ProductPublishAsync(new(plan.GetProperty("planId").GetString(),true),default);}
async Task<string> Terminal(LocalWorkbench w){var previous=lane.Value;lane.Value="harness.poll";try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));while(true){timeout.Token.ThrowIfCancellationRequested();var v=JsonSerializer.SerializeToElement(w.PublishJobView(),Wire.Json);if(v.ValueKind==JsonValueKind.Object&&v.GetProperty("state").GetString()!="Running"){var c=Core(w);while(c.DocumentLibraryPublishIsRunning("sample"))await Task.Delay(10,timeout.Token);return v.GetProperty("state").GetString()!;}await Task.Delay(20,timeout.Token);}}finally{lane.Value=previous;}}
for(var round=0;round<3;round++){if(round>0)for(var i=0;i<count/4;i++)FileAt(i,round);await Start(work);Check("seed-publication-"+round,await Terminal(work)=="Done");}
var density=Store(core).Read(s=>{var l=s.DocumentLibraries!["sample"];return new{documents=l.Published!.Manifest.Documents.Count,completed=l.Published.Manifest.Completed.Count,maintenanceDocuments=l.Maintenance!.Documents.Count,maintenanceEvents=l.Maintenance.History.Count,journal=l.ProductPublish!.State,sequence=l.PublicationSequence};});
var history=Directory.GetFiles(Path.Combine(root,"state","document-library","publication-proofs"),"*.json").Length;
File.WriteAllText(Path.Combine(root,"density.json"),Wire.Encode(new{density,historyProofFiles=history,stateBytes=new FileInfo(Path.Combine(root,"state","workspace.json")).Length,dimensions=1024}));
Check("dense-fixture-has-maintenance-history-and-journal",density.maintenanceDocuments==count&&density.maintenanceEvents>=count&&history>=2&&density.journal=="Done");
var prior=core.GetDocumentLibraryStatus("sample").PublishedId;var stableToken=$"token{count-1:000000}";var citation=core.SearchDocumentLibraryLexical("sample",new(stableToken,DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
var changedCitation=core.SearchDocumentLibraryLexical("sample",new("token000000",DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
var embeddedBefore=embeddings.Documents;for(var i=count;i<count+count/4;i++)FileAt(i,3);for(var i=0;i<count/8;i++)FileAt(i,3);
bool armed=false;work.ProductPublishCheckpoint=phase=>{if(fullWindow){lane.Value="publish.worker";Stats("product."+phase);}if(phase!="BeforeSync"||armed)return;armed=true;if(!fullWindow)window="cancelled-preflight";File.WriteAllText(Path.Combine(root,"target-density.json"),Wire.Encode(store.Read(s=>new{maintenanceDocuments=s.DocumentLibraries!["sample"].Maintenance!.Documents.Count,maintenanceEvents=s.DocumentLibraries["sample"].Maintenance!.History.Count,journal=s.DocumentLibraries["sample"].ProductPublish!.State,stateBytes=new FileInfo(Path.Combine(root,"state","workspace.json")).Length})));if(fullWindow)Restart(prior!,citation,stableToken,"reader-preembeddings.json").GetAwaiter().GetResult();if(!fullWindow){Volatile.Write(ref observing,true);Stats("window.begin");Observe(store,"core");}store.BeforeStateReplace=_=>{Stats("window.before-state-replace");EndWindow(work);store.BeforeStateReplace=null;var cts=(CancellationTokenSource)typeof(LocalWorkbench).GetField("_publishCancellation",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(work)!;cts.Cancel();cts.Token.ThrowIfCancellationRequested();};};
if(fullWindow)BeginWindow(work,"full-cancelled-preflight");
await using(var sampler=new Timer(_=>{if(Volatile.Read(ref observing))Stats("sample");},null,10,10)){await Start(work);Check("real-producer-cancelled-before-state-replace",await Terminal(work)=="Cancelled");}
store.ObservePhase=null;store.BeforeStateReplace=null;work.ProductPublishCheckpoint=null;
Check("comparison-window-has-no-new-embeddings",embeddings.Documents==embeddedBefore);
Check("prior-publication-and-citation-survive",new Workspace(Path.Combine(root,"state")).GetDocumentLibraryStatus("sample").PublishedId==prior&&core.ResolveDocumentLibraryCitation("sample",citation).Segment.Text.Contains(stableToken));
await Restart(prior!,citation,stableToken,"restart-cancelled.json");
bool changedRejected=false;try{core.ResolveDocumentLibraryCitation("sample",changedCitation);}catch(InvalidOperationException ex)when(ex.InnerException?.GetType().Name=="LibrarySourceChangedException"){changedRejected=true;}Check("changed-source-citation-is-not-silently-substituted",changedRejected);
var fresh=Work();var freshCore=Core(fresh);bool previousRead=false;embeddings.BeforeBatch=()=>{if(previousRead)return;previousRead=true;if(fullWindow){Stats("product.first-new-embedding");EndWindow(fresh);Check("full-window-stops-before-first-new-embedding",embeddings.Documents==embeddedBefore);}Check("previous-publication-query-during-building",freshCore.SearchDocumentLibraryLexical("sample",new(stableToken,DocumentHybridMode.Lexical)).Search!.Hits.Count==1&&freshCore.GetDocumentLibraryStatus("sample").PublishedId==prior);};
var retryStore=Store(freshCore);fresh.ProductPublishCheckpoint=p=>{if(fullWindow){lane.Value="publish.worker";if(Volatile.Read(ref observing))Stats("product."+p);return;}if(p!="BeforeSync")return;window="successful-retry-preflight";Volatile.Write(ref observing,true);Stats("window.begin");retryStore.ObservePhase=name=>{if(name=="store.load.begin")Interlocked.Increment(ref op);Stats(name,"core");if(name=="save.replace.end"){Volatile.Write(ref observing,false);retryStore.ObservePhase=null;}};};
if(fullWindow)BeginWindow(fresh,"full-successful-retry");
await using(var sampler=new Timer(_=>{if(Volatile.Read(ref observing))Stats("sample");},null,10,10)){await Start(fresh);Check("fresh-explicit-retry-completes",await Terminal(fresh)=="Done");}fresh.ProductPublishCheckpoint=null;retryStore.ObservePhase=null;embeddings.BeforeBatch=null;
Check("retry-publishes-exact-document-count",freshCore.GetDocumentLibraryStatus("sample").PublishedDocuments==count+count/4);
Check("only-added-and-changed-documents-embedded",embeddings.Documents-embeddedBefore==count/4+count/8);
var admin=freshCore.GetDocumentLibraryAdministration("sample")!;var document=admin.Documents.Single(d=>d.Document.Path=="doc-000000.txt").Document;
var newCitation=freshCore.SearchDocumentLibraryLexical("sample",new("token000000",DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;Check("current-citation-is-valid-before-revocation",freshCore.ResolveDocumentLibraryCitation("sample",newCitation).Segment.Text.Contains("revision 3"));freshCore.SetPublishedDocumentLibraryAccess("sample",admin.Library.PublishedId!,document.ResourceId,true,false);
bool denied=false;try{freshCore.ResolveDocumentLibraryCitation("sample",newCitation);}catch(InvalidOperationException ex)when(ex.Message=="Cita ajena a la publicaci\u00f3n accesible."){denied=true;}
Check("saved-citation-denied-after-revocation",denied);Check("fresh-reader-does-not-return-revoked-content",new Workspace(Path.Combine(root,"state")).SearchDocumentLibraryLexical("sample",new("token000000",DocumentHybridMode.Lexical)).Search?.Hits.Count is null or 0);
await Restart(freshCore.GetDocumentLibraryStatus("sample").PublishedId!,newCitation,"token000000","restart-revoked.json",true);
foreach(var phase in new[]{"load.envelope","load.payload-utf8","load.deserialize","load.validation","store.validation","library.compare-current","library.compare-registered","save.payload","save.envelope","save.replace"})Check("observed-"+phase,phases.Contains(phase+".begin")&&phases.Contains(phase+".end"));
if(fullWindow){Check("workbench-store-observed-separately",workbenchObserved);Check("observer-does-not-collapse-both-store-instances",!ReferenceEquals(store,WebStore(work)));Check("streamed-observer-retains-no-sample-list",samples.Count==0);}
Stats("closed");FlushSamples();File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{outcome="Passed",passed=checks.Count,seed=count,documents=count+count/4,historyProofFiles=history,observerAllocatedBytes=observerAllocated,sampleCount,forcedGC=false,actualProductPublish=true,fullWindow,noCapacityClaim=true}));

}
finally { FlushSamples();streamed?.Dispose(); }

sealed class Synthetic(DocumentVectorSpace space):IDocumentEmbeddings{
 public long Documents;public Action? BeforeBatch;public DocumentVectorSpace Space=>space;
 public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken ct){BeforeBatch?.Invoke();ct.ThrowIfCancellationRequested();Documents+=texts.Count;return Task.FromResult(texts.Select(_=>{var v=new double[1024];v[0]=1;return v;}).ToList());}
 public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts,CancellationToken ct)=>Task.FromResult(texts.Select(_=>{var v=new double[1024];v[0]=1;return v;}).ToList());public void Dispose(){}
}
static class Memory{
 [StructLayout(LayoutKind.Sequential)]private class Status{public uint Length=(uint)Marshal.SizeOf<Status>();public uint Load;public ulong TotalPhys,AvailPhys,TotalPage,AvailPage,TotalVirtual,AvailVirtual,AvailExtended;}
 [DllImport("kernel32.dll")]private static extern bool GlobalMemoryStatusEx([In,Out]Status s);
 public static long FreeMiB(){var s=new Status();return GlobalMemoryStatusEx(s)?(long)(s.AvailPhys/1048576):-1;}
}
