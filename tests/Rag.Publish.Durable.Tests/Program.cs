using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

var output=Path.GetFullPath(args[1]);
if(args[0]=="suite"){await DurableSuite.Run(output);return;}
if(args[0]=="host"){await DurableHost.Run(output,int.Parse(args[2]),args[3],args.Length>4?args[4]:null,args.Length>5?args[5]:null);return;}
if(args[0]=="child"){await DurableSuite.Child(output,args[2],bool.Parse(args[3]),args.Length>4?args[4]:"control");return;}
if(args[0]=="baseline-child") {
 var source=Path.Combine(output,"input");var state=Path.Combine(output,"state");
 Directory.CreateDirectory(source);File.WriteAllText(Path.Combine(source,"control.txt"),"FICTICIO DURABLE CONTROL saldo documentado.");
 var workspace=new Workspace(state);workspace.RegisterIndexedDocumentLibrary("control",source);
 var work=Fixture.Work(output,"control",source);
 work.EnsureProductSourceRegistered(default);
 var plan=typeof(LocalWorkbench).GetMethod("Plan",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(work,[CancellationToken.None]);
 var revision=workspace.DocumentMaintenance("control",source).Maintenance!.Revision;
 workspace.AddDocumentMaintenanceBatch("control",source,revision,Guid.NewGuid(),["control.txt"]);
 Action<int> checkpoint=_=>{File.WriteAllText(Path.Combine(output,"sealed.ready"),"sealed");using var barrier=new ManualResetEventSlim();barrier.Wait(TimeSpan.FromSeconds(45));throw new TimeoutException("Parent must terminate its own child");};
 await (Task<object>)typeof(LocalWorkbench).GetMethod("FinishProductPublishAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(work,[plan,new List<string>{"control.txt"},true,int.MaxValue,CancellationToken.None,checkpoint])!;
 return;
}
if(args[0]=="baseline") {
 if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);
 var psi=new ProcessStartInfo("dotnet"){UseShellExecute=false,CreateNoWindow=true};psi.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);psi.ArgumentList.Add("baseline-child");psi.ArgumentList.Add(output);
 using var child=Process.Start(psi)!;using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
 while(!File.Exists(Path.Combine(output,"sealed.ready"))){timeout.Token.ThrowIfCancellationRequested();if(child.HasExited)throw new Exception("Child exited before barrier");await Task.Delay(20,timeout.Token);}
 child.Kill();await child.WaitForExitAsync();
 var w=new Workspace(Path.Combine(output,"state"));var admin=w.GetDocumentLibraryAdministration("control")!;
 var fresh=Fixture.Work(output,"control",Path.Combine(output,"input"));
 var result=new{childPid=child.Id,childClosed=child.HasExited,publicationSealed=admin.Library.PublishedId is not null,hiddenAfterCrash=!admin.Documents.Single().Allowed,journalMissing=fresh.PublishJobView() is null,synthetic=true};
 File.WriteAllText(Path.Combine(output,"baseline.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
 if(!result.publicationSealed||!result.hiddenAfterCrash||!result.journalMissing)throw new Exception("Baseline defect not reproduced");Console.WriteLine("REPRODUCED sealed publication, lost visibility intent and missing job after restart");return;
}
throw new Exception("Unknown mode");

static class Fixture {
 internal static DocumentVectorSpace? EffectiveSpaceOverride;
 internal static Action? BeforeEmbeddings;
 internal static readonly DocumentVectorSpace Space=new("synthetic-durable","fixture-1",2);
 internal static LocalWorkbench Work(string root,string library,string source,string? python=null,string? worker=null){
  var profile=Path.Combine(root,"embeddings.json");if(!File.Exists(profile))File.WriteAllText(profile,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1","synthetic-durable","fixture-1",2,VerifyModel:false)));
  var work=new LocalWorkbench(Path.Combine(root,"state"),null,profile,null,library,true,source,python,worker);
  typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(work,new DocumentEmbeddingConfiguration(Space,30,()=>new Constant(),()=>new("synthetic","synthetic-durable",new string('a',64),"Synthetic")));
  return work;
 }
 internal static Workspace Core(LocalWorkbench work)=>(Workspace)typeof(LocalWorkbench).GetField("_workspace",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(work)!;
 internal static IDocumentEmbeddings Embeddings()=>new Constant();
 private sealed class Constant:IDocumentEmbeddings {public DocumentVectorSpace Space=>EffectiveSpaceOverride??Fixture.Space;public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken cancellation){BeforeEmbeddings?.Invoke();return Task.FromResult(texts.Select(_=>new double[]{1,0}).ToList());}public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts,CancellationToken cancellation)=>Task.FromResult(texts.Select(_=>new double[]{1,0}).ToList());public void Dispose(){} }
}
