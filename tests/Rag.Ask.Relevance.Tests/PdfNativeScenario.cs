using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

// Explicit opt-in: own PDF, real local Docling and the existing local generation profile.
// Vectors are deterministic fixtures; this does not measure semantic retrieval quality.
internal static class PdfNativeScenario
{
    internal static async Task Run(string[] args)
    {
        if(args[0]=="native-pdf-inspect")
        {if(args.Length!=5)throw new Exception("native-pdf-inspect STATE LIBRARY CAPTURED_REQUEST NEW_OUTPUT");Inspect(args);return;}
        if(args.Length!=(args[0]=="native-pdf-host"?7:6))throw new Exception("native-pdf[-host] NEW_OUTPUT LOCAL_PROFILE OWN_PDF PYTHON WORKER [PORT]");
        var root=Path.GetFullPath(args[1]);if(Directory.Exists(root))throw new Exception("Fresh output required");
        if(new FileInfo(args[2]).Length is <1 or >8192)throw new Exception("Bounded local profile required");
        var profile=Wire.Decode<DocumentGenerationProfile>(File.ReadAllText(args[2]));
        if(!new Uri(profile.Endpoint).IsLoopback)throw new Exception("Existing local model only");
        Directory.CreateDirectory(Path.Combine(root,"input"));
        var source=Path.Combine(root,"input/catalog.pdf");File.Copy(args[3],source,false);
        var report=await LocalDoclingWorker.ExtractPdfAsync(args[4],args[5],source,default,structured:true);
        File.WriteAllText(Path.Combine(root,"extracted.json"),Wire.Encode(report));
        var state=Path.Combine(root,"state");var ws=new Workspace(state);var vectors=new EntityScenario.Vectors();
        await ws.SyncDocumentLibraryWithExtractionAsync("catalog",Path.Combine(root,"input"),vectors,
            (_,extractor,_)=>report.Extractor==extractor?Task.FromResult(report):throw new Exception("Extractor changed"),structuredPdf:true);
        var embedding=Path.Combine(root,"embedding.json");File.WriteAllText(embedding,Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible","http://127.0.0.1:1",vectors.Space.Model,vectors.Space.Revision,2,VerifyModel:false)));
        var work=new LocalWorkbench(state,null,embedding,null,"catalog",false,null,null,null);
        typeof(LocalWorkbench).GetField("_embeddings",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(work,new DocumentEmbeddingConfiguration(vectors.Space,1,()=>new EntityScenario.Vectors(),()=>new("synthetic",vectors.Space.Model,new string('a',64),"Synthetic")));
        work.UseGeneration(new(style=>new OllamaDocumentGeneration(profile,new Capture(root),style),()=>new("ollama",profile.Model,profile.Digest,"Explicit existing local profile")));
        if(args[0]=="native-pdf-host"){await EntityScenario.Host(root,int.Parse(args[6]),work,new(),"catalog.pdf");return;}
        var result=await work.ProductSearchAsync(PdfContextCases.Question,default);File.WriteAllText(Path.Combine(root,"answer.json"),Wire.Encode(result));
        File.WriteAllText(Path.Combine(root,"metadata.json"),Wire.Encode(new{result.Status,result.Reason,result.Answer,claims=result.Claims?.Count,citations=result.Citations.Select(c=>new{c.UnitPath,c.Page,c.SourceSha256,c.SnapshotId}),profile.Model,profile.Digest,profile.MaxOutputTokens,profile.MaxPromptUtf8Bytes,sourceSha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(source))),report.Extractor,realGeneration=true,realExtraction=true,deterministicVectors=true}));
        Console.WriteLine(Wire.Encode(new{result.Status,result.Reason,result.Answer,claims=result.Claims?.Count}));
    }
    static void Inspect(string[] args)
    {
        // Local metadata-only reconciliation with the exact captured request. Never exports text.
        using var request=JsonDocument.Parse(File.ReadAllText(args[3]));
        using var body=JsonDocument.Parse(request.RootElement.GetProperty("messages").EnumerateArray().Last().GetProperty("content").GetString()!);
        var groups=body.RootElement.GetProperty("passages").EnumerateObject().GroupBy(p=>p.Name.Split('.')[0]).ToList();
        var ws=new Workspace(args[1]);var published=new WorkspaceStore(args[1]).Read(s=>s.DocumentLibraries![args[2]].Published!);
        var resources=published.Manifest.Documents.Select(d=>ws.ReadPublishedLibraryResource(args[2],published.Manifest.Id,d.ResourceId,d.Sha256,default)).ToList();
        string Normalize(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        var rows=groups.Select(group=>new{fragment=group.Key,matches=resources.SelectMany(resource=>resource.Segments
            .Where(segment=>group.All(p=>Normalize(segment.Text).Contains(p.Value.GetString()!,StringComparison.Ordinal)))
            .Select(segment=>new{suffix=Path.GetExtension(resource.Resource.UnitPath),segment.EvidenceId,segment.Location.PdfPage,pdfResource=resource.Resource.Pdf is not null,resource.Resource.SourceSha256})).ToList()}).ToList();
        File.WriteAllText(args[4],Wire.Encode(rows));Console.WriteLine(Wire.Encode(rows));
    }
    private sealed class Capture(string root):DelegatingHandler(new HttpClientHandler{AllowAutoRedirect=false})
    {
        readonly string session=Guid.NewGuid().ToString("N");int calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(!request.RequestUri!.IsLoopback)throw new Exception("Local model only");var call=Interlocked.Increment(ref calls);
            if(request.RequestUri.AbsolutePath=="/api/chat"&&request.Content is not null)File.WriteAllText(Path.Combine(root,$"model-{session}-{call}-request.private.json"),await request.Content.ReadAsStringAsync(ct));
            var response=await base.SendAsync(request,ct);await response.Content.LoadIntoBufferAsync(ct);
            if(request.RequestUri.AbsolutePath=="/api/chat")File.WriteAllText(Path.Combine(root,$"model-{session}-{call}-response.private.json"),await response.Content.ReadAsStringAsync(ct));return response;
        }
    }
}
