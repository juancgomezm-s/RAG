using System.Reflection;
using Rag.Core;
using Rag.Web;

// Opt-in real generation, own two-document fixture and deterministic vectors.
internal static class NarrativeNativeScenario
{
    internal static async Task Run(string[] args)
    {
        var root=Path.GetFullPath(args[1]);var (ws,work,_,_)=await EntityScenario.Seed(root);
        File.WriteAllText(Path.Combine(root,"input/guide.md"),"# Aurora\nAurora es un recubrimiento acuoso de demostración.\n");
        File.WriteAllText(Path.Combine(root,"input/other.md"),"# Detalles de Aurora\nAurora contiene pigmento azul.\nAurora incluye fibra vegetal de ensayo.\n");
        File.WriteAllText(Path.Combine(root,"input/third.md"),"# Nubelia\nNubelia es otra mezcla ficticia y contiene cobre.\nNo son componentes de Aurora.\n");
        await ws.SyncDocumentLibraryAsync("catalog",Path.Combine(root,"input"),new EntityScenario.Vectors());
        var profile=Wire.Decode<DocumentGenerationProfile>(File.ReadAllText(args[2]));
        if(!new Uri(profile.Endpoint).IsLoopback)throw new Exception("Existing local model only");
        typeof(LocalWorkbench).GetField("_generator",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(work,
            new DocumentGenerationConfiguration(style=>new OllamaDocumentGeneration(profile,new Capture(root),style),()=>new("ollama",profile.Model,profile.Digest,"Explicit local fixture profile")));
        await EntityScenario.Host(root,int.Parse(args[3]),work,new EntityScenario.Mode());
    }
    private sealed class Capture(string root):DelegatingHandler(new HttpClientHandler{AllowAutoRedirect=false})
    {
        readonly string session=Guid.NewGuid().ToString("N");
        int call;protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r,CancellationToken ct)
        {
            if(!r.RequestUri!.IsLoopback)throw new Exception("Local only");var n=Interlocked.Increment(ref call);
            if(r.RequestUri.AbsolutePath=="/api/chat"&&r.Content is not null)File.WriteAllText(Path.Combine(root,$"model-{session}-{n}-request.json"),await r.Content.ReadAsStringAsync(ct));
            var v=await base.SendAsync(r,ct);await v.Content.LoadIntoBufferAsync(ct);
            if(r.RequestUri.AbsolutePath=="/api/chat")File.WriteAllText(Path.Combine(root,$"model-{session}-{n}-response.json"),await v.Content.ReadAsStringAsync(ct));return v;
        }
    }
}
