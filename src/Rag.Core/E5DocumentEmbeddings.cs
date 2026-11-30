using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
namespace Rag.Core;

/// <summary>Contrato Python /embed: el servidor añade passage/query; la revisión es declarada, no atestada.</summary>
public sealed class E5DocumentEmbeddings : IDocumentEmbeddings
{
    public const string ProviderName="e5-http";
    public const string ModelName="intfloat/multilingual-e5-large";
    private const int MaxResponseBytes=2097152;
    private readonly HttpClient _client;
    private readonly DocumentEmbeddingProfile _profile;
    public DocumentVectorSpace Space {get;}
    public E5DocumentEmbeddings(DocumentEmbeddingProfile profile,HttpMessageHandler? transport=null)
    {
        Wire.Require(profile.Provider==ProviderName && profile.Model==ModelName && profile.Dimensions==1024
            && profile.BatchSize is >=1 and <=32 && profile.TimeoutSeconds is >=1 and <=300
            && profile.Digest is {Length:64} && profile.Digest.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f'),"Perfil E5 incompatible: modelo, dimensión, revisión o límites.");
        Wire.Require(Uri.TryCreate(profile.Endpoint,UriKind.Absolute,out var uri)&&uri.Scheme=="http"
            && IPAddress.TryParse(uri.DnsSafeHost,out var ip)&&IPAddress.IsLoopback(ip)&&uri.AbsolutePath=="/"
            && uri.Query.Length==0&&uri.Fragment.Length==0&&uri.UserInfo.Length==0,"E5 requiere endpoint raíz HTTP loopback explícito, sin credenciales.");
        _profile=profile;Space=new(ModelName,"e5-http/1:"+profile.Digest,1024);
        _client=new HttpClient(transport??new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false})
            {BaseAddress=uri,Timeout=Timeout.InfiniteTimeSpan};
    }
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts,CancellationToken cancellation)=>Embed(texts,"passage",cancellation);
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts,CancellationToken cancellation)=>Embed(texts,"query",cancellation);
    private async Task<List<double[]>> Embed(IReadOnlyList<string> texts,string role,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(texts.Count<=4096&&texts.All(t=>t is not null&&Encoding.UTF8.GetByteCount(t)<=32768),"Lote E5 fuera de presupuesto textual.");
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(cancellation);deadline.CancelAfter(TimeSpan.FromSeconds(_profile.TimeoutSeconds));
        var token=deadline.Token;var vectors=new List<double[]>();
        foreach(var batch in texts.Chunk(_profile.BatchSize))
        {
            using var request=new HttpRequestMessage(HttpMethod.Post,"embed")
            {
                // Python http.server requires Content-Length; do not send a chunked body or add prefixes twice.
                Content=new StringContent(JsonSerializer.Serialize(new{texts=batch,role}),Encoding.UTF8,"application/json")
            };
            using var response=await _client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            Wire.Require(response.Content.Headers.ContentLength is null or <=MaxResponseBytes,"Respuesta E5 fuera de presupuesto.");
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var memory=new MemoryStream();var buffer=new byte[8192];int count;
            while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
            {Wire.Require(memory.Length+count<=MaxResponseBytes,"Respuesta E5 fuera de presupuesto.");memory.Write(buffer,0,count);}
            var body=JsonSerializer.Deserialize<Reply>(memory.ToArray());
            Wire.Require(body is not null&&body.Model==ModelName&&body.Dimensions==1024&&body.Vectors is not null&&body.Vectors.Length==batch.Length,"Modelo, dimensión o cantidad E5 incompatibles.");
            foreach(var vector in body.Vectors){Workspace.ValidateHybridVector(vector,1024);vectors.Add(vector);}
        }
        token.ThrowIfCancellationRequested();return vectors;
    }
    public void Dispose()=>_client.Dispose();
    private sealed record Reply([property:JsonPropertyName("modelo")]string Model,[property:JsonPropertyName("dims")]int Dimensions,
        [property:JsonPropertyName("vectors")]double[][] Vectors);
}
