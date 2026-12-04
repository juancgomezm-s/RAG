using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Rag.Core;

var root=Path.GetFullPath(args[0]);
var artifacts=Path.TrimEndingDirectorySeparator(Path.GetFullPath("artifacts"))+Path.DirectorySeparatorChar;
if(!root.StartsWith(artifacts,StringComparison.OrdinalIgnoreCase)||Directory.Exists(root))
    throw new Exception("Fresh synthetic output inside repository artifacts required");
Directory.CreateDirectory(root);var clock=Stopwatch.StartNew();
void Stats(string phase){var p=Process.GetCurrentProcess();var g=GC.GetGCMemoryInfo();Console.WriteLine(JsonSerializer.Serialize(new{phase,pid=p.Id,elapsedMs=clock.Elapsed.TotalMilliseconds,p.PrivateMemorySize64,p.WorkingSet64,p.PeakWorkingSet64,p.PeakPagedMemorySize64,heap=GC.GetTotalMemory(false),g.HeapSizeBytes,g.FragmentedBytes,g.TotalCommittedBytes,allocated=GC.GetTotalAllocatedBytes(false),freeMiB=Memory.FreeMiB(),serverGC=System.Runtime.GCSettings.IsServerGC}));Console.Out.Flush();}
if(Memory.FreeMiB()<2816){Stats("insufficient-headroom");return;}
using var watchdog=new Timer(_=>{if(Memory.FreeMiB()<2304||Process.GetCurrentProcess().PrivateMemorySize64>384L*1024*1024||clock.Elapsed>TimeSpan.FromMinutes(5)){Stats("safe-stop");Environment.Exit(3);}},null,500,500);
var input=Path.Combine(root,"input");Directory.CreateDirectory(input);var state=Path.Combine(root,"state");
void Files(int from,int count){for(var i=from;i<from+count;i++)File.WriteAllText(Path.Combine(input,$"doc-{i:D6}.txt"),$"FICTICIO retention{i:D6}. Evidencia propia sin personas ni datos reales.\n");}
Files(0,128);var w=new Workspace(state);w.RegisterIndexedDocumentLibrary("sample",input);using var embeddings=new Synthetic();
await w.SyncDocumentLibraryAsync("sample",input,embeddings,maxDocuments:256);var initial=w.GetDocumentLibraryStatus("sample");
if(initial.PublishedDocuments!=128)throw new Exception("Synthetic seed incomplete");
var originalId=initial.PublishedId;var checks=new List<object>();
void Check(string name,bool pass){checks.Add(new{name,pass});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(checks));if(!pass)throw new Exception(name);}
Check("previous-publication-queryable",w.SearchDocumentLibraryLexical("sample",new("retention000000",DocumentHybridMode.Lexical)).Search!.Hits.Count==1);
Files(128,32);var store=(WorkspaceStore)typeof(Workspace).GetField("_store",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(w)!;
using var cancel=new CancellationTokenSource();var frozen=false;
store.BeforeStateReplace=_=>{
 if(frozen)return;frozen=true;Check("no-new-embeddings-at-preflight-barrier",embeddings.Documents==128);Stats("frozen-before-state-replace");
 while(Console.ReadLine() is {} line){
  if(line=="stats"){Stats("frozen");continue;}
  if(line=="gc"){GC.Collect(2,GCCollectionMode.Forced,true,true);GC.WaitForPendingFinalizers();Stats("frozen-after-gc");continue;}
  if(line=="cancel"){store.BeforeStateReplace=null;cancel.Cancel();cancel.Token.ThrowIfCancellationRequested();}
  if(line=="continue"){store.BeforeStateReplace=null;return;}
  throw new Exception("Unknown own controller command");
 }
 throw new Exception("Own controller closed without releasing barrier");
};
try{await w.SyncDocumentLibraryAsync("sample",input,embeddings,maxDocuments:256,cancellation:cancel.Token);throw new Exception("Expected explicit producer cancellation");}
catch(OperationCanceledException)when(cancel.IsCancellationRequested){}
finally{store.BeforeStateReplace=null;}
Check("cancel-before-replace-keeps-original-publication",new Workspace(state).GetDocumentLibraryStatus("sample").PublishedId==originalId);
Check("fresh-reader-after-cancellation",new Workspace(state).SearchDocumentLibraryLexical("sample",new("retention000000",DocumentHybridMode.Lexical)).Search!.Hits.Count==1);
await new Workspace(state).SyncDocumentLibraryAsync("sample",input,embeddings,maxDocuments:256);
Check("explicit-retry-publishes-160",new Workspace(state).GetDocumentLibraryStatus("sample").PublishedDocuments==160);
Check("unchanged-documents-not-reembedded",embeddings.Documents==160);
var admin=w.GetDocumentLibraryAdministration("sample")!;var resource=admin.Documents.Single(d=>d.Document.Path=="doc-000000.txt").Document.ResourceId;
var citation=w.SearchDocumentLibraryLexical("sample",new("retention000000",DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
w.SetPublishedDocumentLibraryAccess("sample",admin.Library.PublishedId!,resource,true,false);
var denied=false;try{w.ResolveDocumentLibraryCitation("sample",citation);}catch(InvalidOperationException){denied=true;}
Check("revocation-denies-saved-citation",denied);
Check("revocation-denies-search",new Workspace(state).SearchDocumentLibraryLexical("sample",new("retention000000",DocumentHybridMode.Lexical)).Search?.Hits.Count is null or 0);
File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=checks.Count,synthetic=true,actualCoreSynchronization=true,seed=128,added=32,documents=160,dimensions=1024,forcedGCForLivenessOnly=true,noPerformanceOrCapacityClaim=true}));Stats("closed");

sealed class Synthetic:IDocumentEmbeddings{
 public long Documents;public DocumentVectorSpace Space=>new("synthetic-retention","fixture-1024",1024);
 public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken token){token.ThrowIfCancellationRequested();Documents+=texts.Count;return Task.FromResult(texts.Select(_=>{var a=new double[1024];a[0]=1;return a;}).ToList());}
 public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts,CancellationToken token)=>Task.FromResult(texts.Select(_=>{var a=new double[1024];a[0]=1;return a;}).ToList());
 public void Dispose(){}
}
static class Memory{
 [StructLayout(LayoutKind.Sequential)]private class Status{public uint Length=(uint)Marshal.SizeOf<Status>();public uint Load;public ulong TotalPhys,AvailPhys,TotalPage,AvailPage,TotalVirtual,AvailVirtual,AvailExtended;}
 [DllImport("kernel32.dll")]private static extern bool GlobalMemoryStatusEx([In,Out]Status s);
 public static long FreeMiB(){var s=new Status();return GlobalMemoryStatusEx(s)?(long)(s.AvailPhys/1048576):-1;}
}
