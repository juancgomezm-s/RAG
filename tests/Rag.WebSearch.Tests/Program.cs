// F8-W: búsqueda web de respaldo (SearXNG interno, Brave y Google). Un servidor loopback de esta prueba hace de los tres
// proveedores y del servicio de embeddings: nada sale a Internet. Se comprueba cuándo se consulta la web, que sus resultados
// quedan aparte y saneados, la política de dominios y antigüedad, el trato de las claves, los fallos del proveedor, las
// conversaciones, el MCP, la configuración en pantalla y el mantenimiento «Búsqueda web».
// Opcional: RAG_TEST_WEB_REAL_SEARXNG=http://127.0.0.1:8888/ añade una consulta real a un SearXNG del operador.
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "rag-websearch-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(output);
var checks = new List<object>();
void Check(string name, bool pass, string detail = "")
{
    checks.Add(new { name, pass });
    File.WriteAllText(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(checks));
    if (!pass) throw new Exception(name + (detail.Length > 0 ? ": " + detail : ""));
    Console.WriteLine("PASS " + name);
}
void Rejects(Action action, string fragment, string name)
{
    try { action(); Check(name, false, "se aceptó"); }
    catch (ArgumentException ex) { Check(name, ex.Message.Contains(fragment, StringComparison.Ordinal), ex.Message); }
}

const string Key = "clave-secreta-de-prueba-7781", Cx = "motor-cx-de-prueba-42";
Environment.SetEnvironmentVariable("RAG_TEST_WEB_KEY", Key);
Environment.SetEnvironmentVariable("RAG_TEST_WEB_CX", Cx);
Environment.SetEnvironmentVariable("RAG_TEST_WEB_UNDEFINED", null);

// ---- Configuración: mismas reglas en arranque y en pantalla.
Rejects(() => WebSearchConfiguration.Create("bing", null, null, null, null, null, null, null), "searxng, brave o google", "config-unknown-provider");
Rejects(() => WebSearchConfiguration.Create("brave", "http://buscador.example/", "RAG_TEST_WEB_KEY", null, null, null, null, null), "https", "config-external-requires-https");
Rejects(() => WebSearchConfiguration.Create("brave", null, "RAG_TEST_WEB_UNDEFINED", null, null, null, null, null), "no está definida", "config-key-variable-defined");
Rejects(() => WebSearchConfiguration.Create("brave", null, Key, null, null, null, null, null), "NOMBRE", "config-key-name-not-value");
Rejects(() => WebSearchConfiguration.Create("google", null, "RAG_TEST_WEB_KEY", null, null, null, null, null), "cx", "config-google-needs-cx");
Rejects(() => WebSearchConfiguration.Create("searxng", "http://s.example/", "RAG_TEST_WEB_KEY", null, null, null, null, null), "SearXNG no usa", "config-searxng-no-key");
Rejects(() => WebSearchConfiguration.Create("searxng", "http://u:p@s.example/", null, null, null, null, null, null), "sin usuario", "config-endpoint-no-credentials");
Rejects(() => WebSearchConfiguration.Create("searxng", "http://s.example/", null, null, "a.example", "a.example", null, null), "a la vez", "config-domain-overlap");
Rejects(() => WebSearchConfiguration.Create("searxng", "http://s.example/", null, null, "no valido", null, null, null), "dominio válido", "config-domain-format");
Rejects(() => WebSearchConfiguration.Create("searxng", "http://s.example/", null, null, null, null, "decade", null), "day, week", "config-freshness");
Rejects(() => WebSearchConfiguration.Create("searxng", "http://s.example/", null, null, null, null, null, 11), "entre 1 y 10", "config-max-results");
Rejects(() => WebSearchConfiguration.FromOptions(new Dictionary<string, string> { ["--web-search-endpoint"] = "http://s.example/" }), "--web-search", "config-options-need-provider");
Check("config-off-by-default", WebSearchConfiguration.FromOptions(new Dictionary<string, string> { ["--state"] = "x" }) is null);
var policy = WebSearchConfiguration.Create("searxng", "http://s.example/", null, null, "bueno.example", "malo.bueno.example", null, null);
Check("domain-policy-subdomains", policy.Admits("bueno.example") && policy.Admits("docs.bueno.example") && !policy.Admits("malo.bueno.example")
    && !policy.Admits("x.malo.bueno.example") && !policy.Admits("otrobueno.example") && !policy.Admits("example"));
Check("sanitize-markup-entities-controls", WebSearchClient.Clean("<b>Hola</b>&nbsp;&amp;\u0007 mundo <script>x</script>", 100) == "Hola & mundo x");
Check("variable-name-validation", WebSearchConfiguration.IsVariableName("BRAVE_SEARCH_API_KEY") && !WebSearchConfiguration.IsVariableName("BSA clave") && !WebSearchConfiguration.IsVariableName(""));

// ---- Biblioteca sintética: un documento que coincide con «TEMA» y nada más.
using var fake = new FakeProviders();
var state = Path.Combine(output, "state");
var input = Path.Combine(output, "input");
Directory.CreateDirectory(input);
File.WriteAllText(Path.Combine(input, "regla.md"), "FICTICIO TEMA requiere revision.");
var profile = Path.Combine(output, "embeddings.json");
var profileJson = Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible", fake.Root, "synthetic-web", "fixture-1", 2, VerifyModel: false));
File.WriteAllText(profile, profileJson);
var workspace = new Workspace(state);
workspace.Initialize();
using (var embeddings = new ConstantEmbeddings(DocumentInferenceProviders.Default.ReadEmbeddings(profileJson).Space))
    for (var round = 0; round < 4; round++)
        if ((await workspace.SyncDocumentLibraryAsync("synthetic", input, embeddings)).Outcome == LibrarySyncOutcome.Published) break;

async Task Host(WebSearchConfiguration? web, Func<HttpClient, Task> exercise, string library = "synthetic", bool administrator = true)
{
    var port = FreePort();
    var authority = "127.0.0.1:" + port;
    var work = new LocalWorkbench(state, null, profile, null, library, false, null, null, null);
    if (web is not null) work.UseWebSearch(new WebSearchClient(web));
    var settings = new ProductSettings { StateDirectory = state };
    settings.Overlay(new() { ["--state"] = state });
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    if (Environment.GetEnvironmentVariable("RAG_TEST_LOG") == "1") builder.Logging.AddConsole();
    builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
    await using var app = builder.Build();
    using var gate = new SemaphoreSlim(1);
    var ctx = new ProductContext
    {
        Workbench = work, Settings = settings, Authority = authority, Port = port, Gate = gate, IsAdmin = _ => administrator, CanContribute = _ => administrator,
        IdentityEnabled = false, Ui = "product", McpEnabled = true, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false
    };
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new Microsoft.Extensions.FileProviders.PhysicalFileProvider(Path.GetFullPath("src/Rag.Web/wwwroot")) });
    app.MapGet("/qa-marker", () => Results.Ok(new { synthetic = true, kind = "web-library-policy" }));
    ProductEndpoints.Map(app, ctx);
    McpHttpEndpoint.Map(app, ctx);
    QuerySessionEndpoints.Map(app, work, new QuerySessionStore(state) { Visibility = work.CitationVisibility }, authority, gate, _ => true);
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new("http://" + authority) };
    client.DefaultRequestHeaders.Add("Origin", "http://" + authority);
    try { await exercise(client); } finally { await app.StopAsync(); }
}

static async Task<(HttpStatusCode Status, JsonElement Body, string Text)> Send(HttpClient client, string path, object? body = null)
{
    using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, path);
    if (body is not null) request.Content = new StringContent(Wire.Encode(body), Encoding.UTF8, "application/json");
    using var response = await client.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    var json = response.Content.Headers.ContentType?.MediaType == "application/json" && text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default;
    return (response.StatusCode, json, text);
}
async Task<JsonElement> Ok(HttpClient client, string path, object? body = null)
{
    var r = await Send(client, path, body);
    if (r.Status != HttpStatusCode.OK) Check("http-ok " + path, false, $"{(int)r.Status}: {r.Text}");
    return r.Body;
}
static string[] Urls(JsonElement answer) => answer.GetProperty("web").GetProperty("results").EnumerateArray().Select(r => r.GetProperty("url").GetString()!).ToArray();

// ---- SearXNG interno de respaldo.
var searx = WebSearchConfiguration.Create("searxng", fake.Root, null, null, null, "malo.example", null, null);
await Host(searx, async client =>
{
    var info = (await Ok(client, "/api/product")).GetProperty("web");
    Check("product-declares-web", info.GetProperty("enabled").GetBoolean() && info.GetProperty("provider").GetString() == "searxng" && !info.GetProperty("external").GetBoolean(), info.ToString());

    fake.Clear();
    var docs = await Ok(client, "/api/ask", new { question = "TEMA" });
    Check("documents-match-no-web", docs.GetProperty("citations").GetArrayLength() > 0 && docs.GetProperty("web").ValueKind == JsonValueKind.Null && fake.WebRequests == 0, docs.ToString());

    var fallback = await Ok(client, "/api/ask", new { question = "ZZQXNOEXISTE QWZJX" });
    var w = fallback.GetProperty("web");
    Check("no-match-falls-back-to-web", w.GetProperty("status").GetString() == "results" && w.GetProperty("trigger").GetString() == "fallback" && w.GetProperty("provider").GetString() == "searxng", fallback.ToString());
    Check("unsafe-duplicate-excluded-dropped", Urls(fallback).SequenceEqual(["https://bueno.example/normas", "https://otro.example/guia"]), string.Join(", ", Urls(fallback)));
    var first = w.GetProperty("results")[0];
    Check("results-sanitized-numbered", first.GetProperty("title").GetString() == "Normas & guía" && first.GetProperty("snippet").GetString() == "Texto con negrita y ruido."
        && first.GetProperty("n").GetInt32() == 1 && first.GetProperty("host").GetString() == "bueno.example", first.ToString());
    Check("product-state-web", fallback.GetProperty("state").GetString() is "web" or "passages", fallback.GetProperty("state").ToString());
    Check("searxng-request-json-no-key", fake.LastWeb is { } req && req.Path == "/search" && req.Query["format"] == "json" && req.Query["q"]!.StartsWith("ZZQXNOEXISTE", StringComparison.Ordinal)
        && req.Headers.Get("X-Subscription-Token") is null, fake.LastWeb?.Raw ?? "sin petición");

    fake.Clear();
    var requested = await Ok(client, "/api/ask", new { question = "TEMA", web = true });
    Check("web-on-request", requested.GetProperty("citations").GetArrayLength() > 0 && requested.GetProperty("web").GetProperty("trigger").GetString() == "requested" && fake.WebRequests == 1, requested.ToString());

    foreach (var (question, fragment, name) in new[] { ("FALLA500 QWZJX", "error (500)", "provider-500"), ("REDIRIGE QWZJX", "redirigir", "provider-redirect-not-followed"), ("NOJSON QWZJX", "JSON", "provider-not-json"), ("VACIO QWZJX", "no encontró", "provider-empty") })
    {
        var failed = (await Ok(client, "/api/ask", new { question })).GetProperty("web");
        Check(name, failed.GetProperty("results").GetArrayLength() == 0 && failed.GetProperty("message").GetString()!.Contains(fragment, StringComparison.Ordinal), failed.ToString());
    }
    Check("redirect-target-never-hit", fake.RedirectTargetHits == 0);

    // Conversaciones: el turno guarda los resultados web.
    var session = await Ok(client, "/api/sessions", new { title = "web" });
    var id = session.GetProperty("id").GetString()!;
    await Ok(client, $"/api/sessions/{id}/ask", new { requestId = "f8-web-turno-0001", question = "ZZQXNOEXISTE QWZJY" });
    var turn = await Ok(client, $"/api/sessions/{id}/turns/f8-web-turno-0001");
    Check("session-turn-keeps-web", turn.ToString().Contains("https://otro.example/guia", StringComparison.Ordinal), turn.ToString());

    // MCP: líneas W1… con aviso de que no son documentos.
    var mcp = await Ok(client, "/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = "rag_ask", arguments = new { question = "ZZQXNOEXISTE QWZJM" } } });
    var text = mcp.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
    Check("mcp-web-lines", text.Contains("[W1]", StringComparison.Ordinal) && text.Contains("No proceden de los documentos", StringComparison.Ordinal), text);

    // Mantenimiento: estado y prueba directa.
    var status = await Ok(client, "/api/web-search");
    Check("maintenance-status-searxng", status.GetProperty("enabled").GetBoolean() && status.GetProperty("provider").GetString() == "searxng" && status.GetProperty("key").ValueKind == JsonValueKind.Null, status.ToString());
    var probe = await Ok(client, "/api/web-search/test", new { question = "ZZQXNOEXISTE QWZJT" });
    Check("maintenance-test-queries-provider", probe.GetProperty("status").GetString() == "results" && probe.GetProperty("trigger").GetString() == "requested", probe.ToString());
});

// ---- Sin búsqueda web: mantenimiento, comprobación de variables y configuración en pantalla (Brave).
await Host(null, async client =>
{
    var none = await Ok(client, "/api/ask", new { question = "ZZQXNOEXISTE QWZJS" });
    Check("off-no-web", none.GetProperty("web").ValueKind == JsonValueKind.Null);
    var off = await Ok(client, "/api/web-search");
    Check("maintenance-off", !off.GetProperty("enabled").GetBoolean() && off.GetProperty("probe").ValueKind == JsonValueKind.Null, off.ToString());
    var seen = await Ok(client, "/api/web-search?variable=RAG_TEST_WEB_KEY");
    var unseen = await Ok(client, "/api/web-search?variable=RAG_TEST_WEB_UNDEFINED");
    Check("maintenance-variable-probe", seen.GetProperty("probe").GetProperty("defined").GetBoolean() && !unseen.GetProperty("probe").GetProperty("defined").GetBoolean()
        && !seen.ToString().Contains(Key, StringComparison.Ordinal), seen.ToString() + unseen);
    var asValue = await Send(client, "/api/web-search?variable=" + Uri.EscapeDataString("BSA-clave con espacios"));
    Check("maintenance-rejects-value-as-name", asValue.Status == HttpStatusCode.BadRequest && asValue.Text.Contains("NOMBRE", StringComparison.Ordinal), asValue.Text);
    var blocked = await Send(client, "/api/web-search/test", new { question = "algo" });
    Check("maintenance-test-needs-web", blocked.Status == HttpStatusCode.Conflict && blocked.Text.Contains("desactivada", StringComparison.Ordinal), blocked.Text);

    var bad = await Ok(client, "/api/settings/preview", new { settings = new { version = "rag-settings/1", web = new { enabled = true, provider = "brave", keyEnv = "RAG_TEST_WEB_UNDEFINED" } } });
    Check("settings-preview-rejects-undefined-key", !bad.GetProperty("valid").GetBoolean() && bad.ToString().Contains("RAG_TEST_WEB_UNDEFINED", StringComparison.Ordinal), bad.ToString());
    var proposal = new { version = "rag-settings/1", web = new { enabled = true, provider = "brave", endpoint = fake.Root + "res/v1/web/search", keyEnv = "RAG_TEST_WEB_KEY",
        allowedDomains = "bueno.example", freshness = "week", maxResults = 3 } };
    var preview = await Ok(client, "/api/settings/preview", new { settings = proposal });
    Check("settings-preview-warns-egress", preview.GetProperty("valid").GetBoolean() && preview.GetProperty("changes").EnumerateArray().Any(c =>
        c.GetString()!.StartsWith("Búsqueda web: desactivada → Brave Search", StringComparison.Ordinal) && c.GetString()!.Contains("la pregunta sale a 127.0.0.1", StringComparison.Ordinal)), preview.ToString());
    await Ok(client, "/api/settings/apply", new { settings = proposal, previewId = preview.GetProperty("previewId").GetString() });
});
var saved = File.ReadAllText(Path.Combine(state, "rag-settings.json"));
Check("settings-file-stores-variable-name-only", saved.Contains("\"keyEnv\": \"RAG_TEST_WEB_KEY\"", StringComparison.Ordinal) && !saved.Contains(Key, StringComparison.Ordinal), saved);

// ---- «Reinicio»: la configuración guardada se aplica como en el arranque (Brave externo).
var restartOptions = new Dictionary<string, string> { ["--state"] = state };
var restartSettings = new ProductSettings { StateDirectory = state };
restartSettings.Overlay(restartOptions);
var brave = WebSearchConfiguration.FromOptions(restartOptions);
Check("saved-settings-apply-on-restart", brave is { Provider: "brave", External: true, MaxResults: 3 }, brave?.Describe() ?? "null");
await Host(brave, async client =>
{
    var product = await Ok(client, "/api/product");
    Check("brave-declared-without-key", product.GetProperty("web").GetProperty("provider").GetString() == "brave" && !product.ToString().Contains(Key, StringComparison.Ordinal), product.ToString());
    fake.Clear();
    var answer = await Ok(client, "/api/ask", new { question = "ZZQXNOEXISTE QWZJB" });
    Check("brave-allowed-domains", Urls(answer).SequenceEqual(["https://bueno.example/normas"]), answer.ToString());
    Check("brave-request-key-freshness-count-site", fake.LastWeb is { } req && req.Path == "/res/v1/web/search" && req.Headers.Get("X-Subscription-Token") == Key
        && req.Query["freshness"] == "pw" && req.Query["count"] == "3" && req.Query["q"]!.EndsWith("(site:bueno.example)", StringComparison.Ordinal), fake.LastWeb?.Raw ?? "sin petición");
    var denied = await Ok(client, "/api/ask", new { question = "FALLA401 QWZJB" });
    var dw = denied.GetProperty("web");
    Check("brave-401-reported-without-key", dw.GetProperty("status").GetString() == "failed" && dw.GetProperty("message").GetString()!.Contains("rechazó la clave", StringComparison.Ordinal)
        && !denied.ToString().Contains(Key, StringComparison.Ordinal), denied.ToString());
    var status = await Ok(client, "/api/web-search");
    Check("maintenance-status-brave", status.GetProperty("external").GetBoolean() && status.GetProperty("host").GetString() == "127.0.0.1"
        && status.GetProperty("key").GetProperty("name").GetString() == "RAG_TEST_WEB_KEY" && status.GetProperty("key").GetProperty("defined").GetBoolean()
        && !status.ToString().Contains(Key, StringComparison.Ordinal), status.ToString());
    var probeDenied = await Ok(client, "/api/web-search/test", new { question = "FALLA401 QWZJT" });
    Check("maintenance-test-reports-401", probeDenied.GetProperty("status").GetString() == "failed" && !probeDenied.ToString().Contains(Key, StringComparison.Ordinal), probeDenied.ToString());
    var empty = await Send(client, "/api/web-search/test", new { question = " " });
    Check("maintenance-test-rejects-empty", empty.Status == HttpStatusCode.BadRequest, empty.Text);
});

// ---- Google Programmable Search: clave e identificador por variable.
var google = WebSearchConfiguration.Create("google", fake.Root + "customsearch/v1", "RAG_TEST_WEB_KEY", "RAG_TEST_WEB_CX", null, null, "month", null);
await Host(google, async client =>
{
    fake.Clear();
    var answer = await Ok(client, "/api/ask", new { question = "ZZQXNOEXISTE QWZJG" });
    Check("google-results", answer.GetProperty("web").GetProperty("provider").GetString() == "google" && Urls(answer).Length == 3, answer.ToString());
    Check("google-request-key-cx-date-num", fake.LastWeb is { } req && req.Path == "/customsearch/v1" && req.Query["key"] == Key && req.Query["cx"] == Cx
        && req.Query["dateRestrict"] == "m1" && req.Query["num"] == "5" && req.Query["safe"] == "active", fake.LastWeb?.Raw ?? "sin petición");
});

// ---- Library policy: same provider and state, exact library identity. No provider request on denial.
Rejects(() => WebSearchConfiguration.ValidateLibraries(["*"]), "comodines", "library-policy-rejects-wildcard");
Rejects(() => WebSearchConfiguration.ValidateLibraries(["x", "x"]), "distintos", "library-policy-rejects-duplicates");
Rejects(() => WebSearchConfiguration.ValidateLibraries(Enumerable.Range(0, 33).Select(n => "lib" + n).ToArray()), "32", "library-policy-bounded");
var restricted = WebSearchConfiguration.Create("searxng", fake.Root, null, null, null, null, null, null, allowedLibraries: ["other"]);
Check("library-policy-exact-not-prefix-case-or-unknown", !restricted.AllowsLibrary("other-2") && !restricted.AllowsLibrary("Other") && !restricted.AllowsLibrary(null));
Check("library-policy-legacy-remains-global", searx.AllowsLibrary("synthetic") && searx.AllowsLibrary("other"));
await Host(restricted, async client =>
{
    fake.Clear();
    var answer = await Ok(client, "/api/ask", new { question = "ZZQXNOEXISTE" });
    Check("excluded-library-fallback-never-calls-provider", answer.GetProperty("web").GetProperty("status").GetString() == "blocked" && fake.WebRequests == 0);
    var requested = await Ok(client, "/api/ask", new { question = "TEMA", web = true });
    Check("excluded-library-explicit-request-keeps-documents", requested.GetProperty("citations").GetArrayLength() > 0 && requested.GetProperty("web").GetProperty("status").GetString() == "blocked" && fake.WebRequests == 0);
    var info = await Ok(client, "/api/product");
    Check("excluded-library-no-web-button-capability", !info.GetProperty("web").GetProperty("enabled").GetBoolean());
    var probe = await Send(client, "/api/web-search/test", new { question = "ZZQXNOEXISTE" });
    Check("excluded-library-maintenance-cannot-bypass", probe.Status == HttpStatusCode.Conflict && fake.WebRequests == 0);
    var session = await Ok(client, "/api/sessions", new { title = "Synthetic library policy" });
    await Ok(client, "/api/sessions/" + session.GetProperty("id").GetString() + "/ask", new { question = "ZZQXNOEXISTE", requestId = Guid.NewGuid().ToString("N"), web = true });
    Check("excluded-library-session-never-calls-provider", fake.WebRequests == 0);
    var mcp = await Ok(client, "/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = "rag_ask", arguments = new { question = "ZZQXNOEXISTE" } } });
    Check("excluded-library-MCP-never-calls-provider", fake.WebRequests == 0 && !mcp.ToString().Contains("[W1]", StringComparison.Ordinal));
});
await Host(restricted, async client =>
{
    var r = await Send(client, "/api/settings/preview", new { settings = new { version = "rag-settings/1" } });
    Check("reader-cannot-change-library-egress-policy", r.Status == HttpStatusCode.Forbidden);
}, administrator: false);
var otherInput = Path.Combine(output, "other-input"); Directory.CreateDirectory(otherInput);
File.WriteAllText(Path.Combine(otherInput, "otra.md"), "FICTICIO OTRA biblioteca independiente.");
using (var embeddings = new ConstantEmbeddings(DocumentInferenceProviders.Default.ReadEmbeddings(profileJson).Space))
    for (var round = 0; round < 4; round++) if ((await workspace.SyncDocumentLibraryAsync("other", otherInput, embeddings)).Outcome == LibrarySyncOutcome.Published) break;
await Host(restricted, async client =>
{
    fake.Clear();
    var answer = await Ok(client, "/api/ask", new { question = "ZZQXNOEXISTE" });
    Check("second-library-same-provider-explicitly-allowed", answer.GetProperty("web").GetProperty("status").GetString() == "results" && fake.WebRequests == 1);
}, library: "other");
var nobody = WebSearchConfiguration.Create("searxng", fake.Root, null, null, null, null, null, null, allowedLibraries: []);
Check("explicit-empty-policy-denies-all", !nobody.AllowsLibrary("synthetic") && !nobody.AllowsLibrary("other"));
var disabledScope = ProductSettings.Normalize(new(null, null, null, null, null, null, null, new(false, null, null, null, null, null, null, null, null, [])));
Check("disabling-web-retains-library-restriction", disabledScope.Web?.AllowedLibraries is { Count: 0 });
await Host(null, async client =>
{
    var invalid = await Ok(client, "/api/settings/preview", new { settings = new { version = "rag-settings/1", web = new { enabled = true, provider = "searxng", endpoint = fake.Root, allowedLibraries = new[] { "*" } } } });
    Check("invalid-policy-preview-cannot-be-saved", !invalid.GetProperty("valid").GetBoolean());
    var emptyProposal = new { version = "rag-settings/1", web = new { enabled = true, provider = "searxng", endpoint = fake.Root, allowedLibraries = Array.Empty<string>() } };
    var emptyPreview = await Ok(client, "/api/settings/preview", new { settings = emptyProposal });
    await Ok(client, "/api/settings/apply", new { settings = emptyProposal, previewId = emptyPreview.GetProperty("previewId").GetString() });
    var emptyOptions = new Dictionary<string, string>(); new ProductSettings { StateDirectory = state }.Overlay(emptyOptions);
    Check("explicit-empty-policy-save-restart-denies-all", !WebSearchConfiguration.FromOptions(emptyOptions)!.AllowsLibrary("synthetic"));
    var proposal = new { version = "rag-settings/1", web = new { enabled = true, provider = "searxng", endpoint = fake.Root, allowedLibraries = new[] { "other" } } };
    var p = await Ok(client, "/api/settings/preview", new { settings = proposal });
    Check("library-policy-preview-describes-scope", p.GetProperty("valid").GetBoolean() && p.GetProperty("changes").ToString().Contains("bibliotecas: other", StringComparison.Ordinal));
    await Ok(client, "/api/settings/apply", new { settings = proposal, previewId = p.GetProperty("previewId").GetString() });
});
var scopedOptions = new Dictionary<string, string>(); new ProductSettings { StateDirectory = state }.Overlay(scopedOptions);
var scoped = WebSearchConfiguration.FromOptions(scopedOptions)!;
Check("library-policy-save-restart-preserves-denial", scoped.AllowsLibrary("other") && !scoped.AllowsLibrary("synthetic"));
scopedOptions["--web-search-libraries"] = "[]";
Check("library-policy-cli-explicit-empty", !WebSearchConfiguration.FromOptions(scopedOptions)!.AllowsLibrary("other"));
scopedOptions["--web-search-libraries"] = "none";
Check("literal-none-library-is-not-empty-sentinel", WebSearchConfiguration.FromOptions(scopedOptions)!.AllowsLibrary("none"));
if (args.Contains("--edge"))
{
    await Host(scoped, client => RunEdge(client, "blocked"));
    var afterUi = new Dictionary<string, string>(); new ProductSettings { StateDirectory = state }.Overlay(afterUi);
    Check("Edge-policy-saved-for-restart", WebSearchConfiguration.FromOptions(afterUi)!.AllowsLibrary("synthetic"));
    await Host(WebSearchConfiguration.FromOptions(afterUi), client => RunEdge(client, "allowed"));
}
async Task RunEdge(HttpClient client, string phase)
{
    var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true };
    foreach (var arg in new[] { "tests/Rag.WebSearch.Tests/library-policy-edge.cjs", client.BaseAddress!.GetLeftPart(UriPartial.Authority), Path.Combine(output, "edge-" + phase), phase }) start.ArgumentList.Add(arg);
    using var child = System.Diagnostics.Process.Start(start)!;
    try { using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(90)); await child.WaitForExitAsync(limit.Token); Check("Edge-library-policy-" + phase, child.ExitCode == 0); }
    finally { if (!child.HasExited) { child.Kill(true); await child.WaitForExitAsync(); } }
}

// ---- Opcional: un SearXNG real del operador (sale a Internet a través de él).
if (Environment.GetEnvironmentVariable("RAG_TEST_WEB_REAL_SEARXNG") is { Length: > 0 } real)
{
    await Host(WebSearchConfiguration.Create("searxng", real, null, null, null, "stackoverflow.com", null, null), async client =>
    {
        var answer = await Ok(client, "/api/ask", new { question = "OpenEdge ABL DEFINE TEMP-TABLE statement" });
        var results = answer.GetProperty("web").GetProperty("results").EnumerateArray().ToArray();
        Check("real-searxng-results", answer.GetProperty("web").GetProperty("status").GetString() == "results" && results.Length is > 0 and <= 5, answer.ToString());
        Check("real-searxng-safe-and-filtered", results.All(r => new Uri(r.GetProperty("url").GetString()!) is { Scheme: "http" or "https" } u
            && !u.Host.EndsWith("stackoverflow.com", StringComparison.OrdinalIgnoreCase)));
    });
}
else Console.WriteLine("OMITIDO real-searxng: RAG_TEST_WEB_REAL_SEARXNG no está definida.");

File.WriteAllText(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = checks.Count, internet = false }));
Console.WriteLine($"Comprobaciones: {checks.Count}/{checks.Count}");

static int FreePort()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    listener.Stop();
    return port;
}

sealed class ConstantEmbeddings(DocumentVectorSpace space) : IDocumentEmbeddings
{
    public DocumentVectorSpace Space => space;
    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct) => Task.FromResult(texts.Select(_ => new double[] { 1, 0 }).ToList());
    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken ct) => EmbedDocumentsAsync(texts, ct);
    public void Dispose() { }
}

sealed record FakeWebRequest(string Path, NameValueCollection Query, WebHeaderCollection Headers, string Raw);

/// <summary>SearXNG (/search), Brave (/res/v1/web/search), Google (/customsearch/v1) y embeddings OpenAI-compatibles, en loopback.</summary>
sealed class FakeProviders : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly Task _server;
    private int _redirectHits;
    private ConcurrentQueue<FakeWebRequest> _web = new();
    public string Root { get; }
    public int RedirectTargetHits => Volatile.Read(ref _redirectHits);
    public int WebRequests => _web.Count;
    public FakeWebRequest? LastWeb => _web.LastOrDefault();
    public void Clear() => _web = new();

    public FakeProviders()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Root = $"http://127.0.0.1:{port}/";
        _listener.Prefixes.Add(Root);
        _listener.Start();
        _server = Task.Run(ServeAsync);
    }

    private static readonly (string Url, string Title, string Text)[] Rows =
    [
        ("https://bueno.example/normas", "<b>Normas</b> &amp; guía", "Texto con <strong>negrita</strong>\n y   ruido."),
        ("javascript:alert(1)", "Peligroso", "no"),
        ("https://bueno.example/normas", "Duplicado", "dup"),
        ("https://otro.example/guia", "Guía", "Otra fuente."),
        ("https://malo.example/x", "Excluido", "No debe salir con la política.")
    ];

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); } catch { return; }
            var request = context.Request;
            var response = context.Response;
            var path = request.Url!.AbsolutePath;
            if (path == "/v1/embeddings")
            {
                using var payload = await JsonDocument.ParseAsync(request.InputStream);
                var count = payload.RootElement.GetProperty("input").GetArrayLength();
                await Write(response, JsonSerializer.Serialize(new { data = Enumerable.Range(0, count).Select(i => new { index = i, embedding = new[] { 1.0, 0.0 } }) }));
                continue;
            }
            if (path == "/destino-redirigido") { Interlocked.Increment(ref _redirectHits); response.StatusCode = 200; response.Close(); continue; }
            _web.Enqueue(new(path, request.QueryString, (WebHeaderCollection)request.Headers, request.Url.PathAndQuery + " " + request.Headers));
            var q = request.QueryString["q"] ?? "";
            if (q.StartsWith("FALLA500", StringComparison.Ordinal)) { response.StatusCode = 500; response.Close(); continue; }
            if (q.StartsWith("FALLA401", StringComparison.Ordinal)) { response.StatusCode = 401; response.Close(); continue; }
            if (q.StartsWith("REDIRIGE", StringComparison.Ordinal)) { response.StatusCode = 302; response.RedirectLocation = Root + "destino-redirigido"; response.Close(); continue; }
            if (q.StartsWith("NOJSON", StringComparison.Ordinal)) { await Write(response, "<html>no</html>"); continue; }
            var rows = q.StartsWith("VACIO", StringComparison.Ordinal) ? [] : Rows;
            await Write(response, path switch
            {
                "/search" => JsonSerializer.Serialize(new { results = rows.Select(r => new { url = r.Url, title = r.Title, content = r.Text, publishedDate = "2026-11-30" }) }),
                "/res/v1/web/search" => JsonSerializer.Serialize(new { web = new { results = rows.Select(r => new { url = r.Url, title = r.Title, description = r.Text, age = "2 días" }) } }),
                _ => JsonSerializer.Serialize(new { items = rows.Select(r => new { link = r.Url, title = r.Title, snippet = r.Text }) })
            });
        }
    }

    private static async Task Write(HttpListenerResponse response, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        response.ContentType = "application/json";
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    public void Dispose()
    {
        _listener.Stop();
        _listener.Close();
        try { _server.Wait(2000); } catch (AggregateException) { }
    }
}
