using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

// Rutas de las cargas reanudables: permisos, dueños, límites, repeticiones y publicación en curso. Todo es sintético.
var root = Path.GetFullPath(args[0]);
if (Directory.Exists(root)) throw new InvalidOperationException("Usa una carpeta nueva.");
var input = Directory.CreateDirectory(Path.Combine(root, "carpeta")).FullName;
var state = Path.Combine(root, "estado");
var checks = 0;
void Check(string name, bool pass, string? detail = null)
{
    if (!pass) throw new InvalidOperationException("FAIL " + name + (detail is null ? "" : " · " + detail));
    checks++;
    Console.WriteLine("PASS " + name + (detail is null ? "" : " · " + detail));
}

var provider = Path.Combine(root, "proveedor.json");
System.IO.File.WriteAllText(provider, JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = "http://127.0.0.1:9/", model = Flat.Vectors.Model, modelRevision = Flat.Vectors.Revision, dimensions = 2, batchSize = 8, timeoutSeconds = 5, remote = false }));
var work = new LocalWorkbench(state, null, provider, null, "cargas", true, input, null, null);
typeof(LocalWorkbench).GetField("_embeddings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(work,
    new DocumentEmbeddingConfiguration(Flat.Vectors, 30, () => new Flat(), () => new("sintetico", Flat.Vectors.Model, new string('a', 64), "Sintético")));
var journal = new ActivityJournal(state, 30);
var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start();
var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
var settings = new ProductSettings { StateDirectory = state };
settings.Overlay(new() { ["--state"] = state });
var context = new ProductContext
{
    Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = new(1), Ui = "product", McpEnabled = false, NetworkAuthority = null,
    BusinessExample = false, ActivityJournal = true, IdentityEnabled = true,
    IsAdmin = http => http.Request.Headers["X-Rol"] == "admin", CanContribute = http => http.Request.Headers["X-Rol"] != "lector"
};
var builder = WebApplication.CreateSlimBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, port); k.Limits.MaxRequestBodySize = 8192; });
await using var app = builder.Build();
app.Use((http, next) =>
{
    if (http.Request.Headers["X-Persona"].ToString() is { Length: > 0 } person) http.Items[RequestIdentity.PrincipalKey] = new IdentityPrincipal(person, "S-1-5-21-" + person.Length, [], "sintetico");
    return next(http);
});
app.Use((http, next) => journal.Observe(http, next, "library:cargas"));
ProductEndpoints.Map(app, context);
await app.StartAsync();
var origin = "http://127.0.0.1:" + port;
using var client = new HttpClient { BaseAddress = new Uri(origin) };

async Task<(int Status, JsonElement Body)> Call(HttpMethod method, string route, HttpContent? content = null, string person = "ana", string role = "autor", bool sameOrigin = true, string? sha = null)
{
    using var request = new HttpRequestMessage(method, route) { Content = content };
    if (sameOrigin) request.Headers.Add("Origin", origin);
    request.Headers.Add("X-Persona", person); request.Headers.Add("X-Rol", role);
    // El servidor corta la conexión cuando rechaza un cuerpo sin leerlo; así la siguiente petición abre otra.
    if (content?.Headers.ContentLength > Workspace.UploadChunkBytes) request.Headers.ConnectionClose = true;
    if (sha is not null) request.Headers.Add("X-Chunk-Sha256", sha);
    using var response = await client.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    return ((int)response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
}
Task<(int Status, JsonElement Body)> Post(string route, object body, string person = "ana", string role = "autor") => Call(HttpMethod.Post, route, JsonContent.Create(body), person, role);
Task<(int Status, JsonElement Body)> Get(string route, string person = "ana", string role = "autor") => Call(HttpMethod.Get, route, null, person, role);
HttpContent Bytes(byte[] bytes) { var content = new ByteArrayContent(bytes); content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream"); return content; }
static byte[] Text(string value) => Encoding.UTF8.GetBytes(value);
static object File(string path, long bytes) => new { path, bytes, lastModified = "2026-03-04T05:06:07.000Z" };
const string Uploads = "/api/documents/uploads";
async Task<string> Start(string person = "ana") => (await Post(Uploads, new { }, person)).Body.GetProperty("id").GetString()!;
async Task<JsonElement> Send(string session, string path, byte[] bytes)
{
    var row = (await Post($"{Uploads}/{session}/files", new { files = new[] { File(path, bytes.Length) } })).Body.GetProperty("files")[0];
    return row.GetProperty("state").GetString() != "Waiting" ? row : (await Call(HttpMethod.Put, $"{Uploads}/{session}/files/{row.GetProperty("number")}?offset=0", Bytes(bytes))).Body;
}
async Task Published(int expected)
{
    var plan = (await Post("/api/documents/plan", new { }, role: "admin")).Body;
    var started = await Post("/api/documents/publish", new { planId = plan.GetProperty("planId").GetString(), visible = true }, role: "admin");
    Check("publicar arranca", started.Status == 200, started.Body.ToString());
    for (var i = 0; i < 600; i++)
    {
        var job = (await Get("/api/documents/publish/status")).Body.GetProperty("publishing");
        if (job.GetProperty("state").GetString() == "Done") { Check($"se publican {expected} documentos", job.GetProperty("completed").GetInt32() == expected, job.GetProperty("completed").ToString()); return; }
        if (job.GetProperty("state").GetString() != "Running") throw new InvalidOperationException(job.ToString());
        await Task.Delay(100);
    }
    throw new TimeoutException();
}

// ---- límites y permisos
var screen = (await Get("/api/documents")).Body;
var limits = screen.GetProperty("limits");
Check("una biblioteca nueva anuncia el máximo de cada formato", limits.GetProperty("fileBytes").GetProperty(".txt").GetInt64() == 192L * 1048576 && limits.GetProperty("fileBytes").GetProperty(".docx").GetInt64() == 64L * 1048576
    && limits.GetProperty("maxDocuments").GetInt32() == 100000 && !limits.GetProperty("fileBytes").TryGetProperty(".pdf", out _), limits.GetProperty("fileBytes").ToString());
Check("sin fuente registrada no hay cargas", (await Get(Uploads)).Body.GetProperty("uploads").GetArrayLength() == 0);
Check("quien solo lee no carga", (await Post(Uploads, new { }, role: "lector")).Status == 403 && (await Get(Uploads, role: "lector")).Status == 403);
Check("otro origen no carga", (await Call(HttpMethod.Post, Uploads, JsonContent.Create(new { }), sameOrigin: false)).Status == 403);
foreach (var (pattern, method) in new[] { (Uploads, "GET"), (Uploads, "POST"), (Uploads + "/{id}", "GET"), (Uploads + "/{id}/files", "POST"), (DocumentUploadEndpoints.PiecePattern, "PUT"), (Uploads + "/{id}/commit", "POST"), (Uploads + "/{id}/discard", "POST") })
    Check($"{method} {pattern} exige aportar documentos", AccessRouteClassifier.Classify(pattern, method) == AccessRole.Contributor);

// ---- una carga completa
var session = await Start();
var big = Text(string.Concat(Enumerable.Range(0, 220_000).Select(i => $"Renglón ficticio {i}.\n")));
var declared = (await Post($"{Uploads}/{session}/files", new { files = new[] { File("Área/Informe ñ.txt", big.Length), File("Área/imagen.png", 10), File("Área/nota.md", 12) } })).Body;
var numbers = declared.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("number").GetInt32()).ToArray();
Check("declarar devuelve cada archivo en orden y su motivo", declared.GetProperty("files")[1].GetProperty("state").GetString() == "Rejected" && declared.GetProperty("upload").GetProperty("states").GetProperty("Waiting").GetInt32() == 2);
Check("mil nombres largos caben en una petición", (await Post($"{Uploads}/{await Start("eva")}/files", new { files = Enumerable.Range(0, 1000).Select(i => File(new string('ñ', 200) + i + ".txt", 5)).ToArray() }, "eva")).Status == 200);
string Piece(int number, long offset) => $"{Uploads}/{session}/files/{number}?offset={offset}";
const int Size = 4 * 1048576;
Check("la carga grande tiene dos fragmentos", big.Length is > Size and < 2 * Size, big.Length.ToString());
var first = await Call(HttpMethod.Put, Piece(numbers[0], 0), Bytes(big[..Size]), sha: Convert.ToHexStringLower(SHA256.HashData(big[..Size])));
Check("un fragmento de 4 MiB se recibe", first.Status == 200 && first.Body.GetProperty("received").GetInt64() == Size, first.Body.ToString());
var damaged = await Call(HttpMethod.Put, Piece(numbers[0], Size), Bytes(big[Size..]), sha: new string('a', 64));
Check("un fragmento dañado se rechaza y se puede repetir", damaged.Status == 409 && damaged.Body.GetProperty("error").GetString()!.Contains("dañado"));
Check("repetir el primero no escribe dos veces", (await Call(HttpMethod.Put, Piece(numbers[0], 0), Bytes(big[..Size]))).Body.GetProperty("received").GetInt64() == Size);
// El servidor contesta 413 y corta: con el equipo cargado, el corte puede llegar antes de que el cliente lea la respuesta.
var refused = false;
try { refused = (await Call(HttpMethod.Put, Piece(numbers[0], Size), Bytes(new byte[8 * 1048576 + 1]))).Status == 413; }
catch (HttpRequestException ex) when (ex.InnerException is IOException) { refused = true; }
Check("un fragmento de más de 8 MiB no entra", refused && (await Call(HttpMethod.Put, Piece(numbers[0], 0), Bytes(big[..Size]))).Body.GetProperty("received").GetInt64() == Size);
Check("otra persona no ve ni toca la carga", (await Get($"{Uploads}/{session}", "eva")).Status == 404 && (await Call(HttpMethod.Put, Piece(numbers[0], Size), Bytes(big[Size..]), "eva")).Status == 404
    && (await Get(Uploads, "eva")).Body.GetProperty("uploads").GetArrayLength() == 1);
var everyone = (await Get(Uploads, "jefatura", "admin")).Body.GetProperty("uploads").EnumerateArray().ToList();
Check("administración ve las cargas de todos y de quién son", everyone.Count == 2 && everyone.All(u => !u.GetProperty("mine").GetBoolean()) && everyone.Any(u => u.GetProperty("owner").GetString() == "ana"));
Check("el último fragmento valida el archivo", (await Call(HttpMethod.Put, Piece(numbers[0], Size), Bytes(big[Size..]))).Body.GetProperty("state").GetString() == "Ready");
Check("el segundo archivo", (await Call(HttpMethod.Put, Piece(numbers[2], 0), Bytes(Text("# Título..\n\n")[..12]))).Body.GetProperty("state").GetString() == "Ready");
var finished = await Post($"{Uploads}/{session}/commit", new { });
Check("guardar deja los archivos en su carpeta", finished.Status == 200 && finished.Body.GetProperty("state").GetString() == "Done"
    && System.IO.File.ReadAllBytes(Path.Combine(input, "Área", "Informe ñ.txt")).AsSpan().SequenceEqual(big), finished.Body.ToString());
Check("una carga terminada ya no aparece", (await Get(Uploads)).Body.GetProperty("uploads").GetArrayLength() == 0);
var records = journal.Page(null, null, 200, null).Items;
Check("la actividad anota lo importante y los fragmentos que fallan", records.Any(r => r.Route.EndsWith("/commit")) && records.Where(r => r.Route == DocumentUploadEndpoints.PiecePattern).All(r => r.Status != 200)
    && records.Count(r => r.Route == DocumentUploadEndpoints.PiecePattern) == 3);

// ---- publicación en curso, documentos ilegibles y conflictos
System.IO.File.WriteAllBytes(Path.Combine(input, "roto.docx"), [80, 75, 3, 4, 1, 2, 3]);
await Published(3);
var list = (await Get("/api/documents?list=true&unreadable=true")).Body;
Check("el documento ilegible no frena la publicación y dice por qué", list.GetProperty("page").GetProperty("unreadable").GetInt32() == 1 && list.GetProperty("published").GetArrayLength() == 1
    && list.GetProperty("published")[0].GetProperty("unreadable").GetString()!.Contains("Word"), list.GetProperty("published").ToString());
session = await Start();
var copy = Text("Copia ficticia de un texto corto.");
System.IO.File.WriteAllBytes(Path.Combine(input, "original.txt"), copy);
Check("un contenido repetido llega completo", (await Send(session, "copia.txt", copy)).GetProperty("state").GetString() == "Ready");
var held = work.Workspace().HoldDocumentLibraryPublish("cargas");
await Send(session, "Área/nota.md", Text("# Otra nota"));
var blocked = await Post($"{Uploads}/{session}/commit", new { });
Check("durante una publicación se siguen recibiendo archivos y guardar espera", blocked.Status == 409 && blocked.Body.GetProperty("code").GetString() == "busy", blocked.Body.ToString());
held.Dispose();
var conflict = (await Post($"{Uploads}/{session}/commit", new { })).Body;
Check("y al guardar no se duplica", conflict.GetProperty("states").GetProperty("Duplicate").GetInt32() == 1 && !System.IO.File.Exists(Path.Combine(input, "copia.txt")));
Check("otra versión espera decisión", conflict.GetProperty("states").GetProperty("Conflict").GetInt32() == 1 && conflict.GetProperty("state").GetString() == "Open");
var rows = (await Get($"{Uploads}/{session}?states=Conflict&limit=10")).Body;
Check("se listan solo los que esperan", rows.GetProperty("total").GetInt32() == 1 && rows.GetProperty("files")[0].GetProperty("path").GetString() == "Área/nota.md");
Check("una decisión desconocida se rechaza", (await Post($"{Uploads}/{session}/commit", new { conflicts = "borrar" })).Status == 409);
Check("reemplazar termina la carga", (await Post($"{Uploads}/{session}/commit", new { conflicts = "replace", files = new[] { rows.GetProperty("files")[0].GetProperty("number").GetInt32() } })).Body.GetProperty("state").GetString() == "Done"
    && System.IO.File.ReadAllText(Path.Combine(input, "Área", "nota.md")) == "# Otra nota");
await Published(4);

// ---- descartar y errores de petición
session = await Start();
Check("administración puede descartar la de otra persona", (await Post($"{Uploads}/{session}/discard", new { }, "jefatura", "admin")).Status == 200 && (await Get($"{Uploads}/{session}")).Status == 404);
Check("una carga inexistente responde 404", (await Get($"{Uploads}/no-existe")).Status == 404 && (await Get($"{Uploads}/{Guid.NewGuid():N}")).Status == 404 && (await Get($"{Uploads}/..%2F..%2Fsecreto")).Status == 404);
session = await Start();
Check("una declaración mal formada responde 400", (await Call(HttpMethod.Post, $"{Uploads}/{session}/files", new StringContent("{\"otro\":1}", Encoding.UTF8, "application/json"))).Status is 400 or 409);
Check("la carga anterior por formulario sigue disponible", (await Call(HttpMethod.Post, "/api/documents/upload", new MultipartFormDataContent { { new ByteArrayContent(Text("Documento por formulario.")), "files", "formulario.txt" } })).Status == 200);
Console.WriteLine($"PASS {checks} comprobaciones");
await app.StopAsync();

internal sealed class Flat : IDocumentEmbeddings
{
    internal static readonly DocumentVectorSpace Vectors = new("sintetico-cargas", "revision-1", 2);
    public DocumentVectorSpace Space => Vectors;
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text, CancellationToken token) => Task.FromResult(text.Select(_ => new double[] { 1, 0 }).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text, CancellationToken token) => EmbedDocumentsAsync(text, token);
    public void Dispose() { }
}
internal static class Reach
{
    internal static Workspace Workspace(this LocalWorkbench work) => (Workspace)typeof(LocalWorkbench).GetField("_workspace", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(work)!;
}
