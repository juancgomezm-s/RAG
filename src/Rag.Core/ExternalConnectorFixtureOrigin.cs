using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Rag.Core;

/// <summary>
/// In-memory, fictional origins for connector tests and demos: a Confluence Cloud site
/// (fixture-sitio.atlassian.net) and a public website (docs.fixture.test). Only reachable through the connector
/// fixture mode; it never touches the network. Advance() applies a scripted sequence of origin changes.
/// </summary>
public sealed class ExternalConnectorFixtureOrigin : HttpMessageHandler
{
    public const string ConfluenceHost = "fixture-sitio.atlassian.net";
    public const string WebHost = "docs.fixture.test";
    public const string EmailVariable = "RAG_CONNECTOR_FIXTURE_EMAIL";
    public const string TokenVariable = "RAG_CONNECTOR_FIXTURE_TOKEN";
    public const string FixtureEmail = "lector@ejemplo.test";
    public const string FixtureToken = "token-ficticio-conectores-NO-REAL";
    private const string SpaceId = "98001";
    private readonly object _gate = new();
    private readonly List<(string Id, string Title, string? Parent, int Version, string Storage, bool Restricted)> _pages = [];
    private readonly Dictionary<string, (string Html, string LastMod, int Version, bool Listed)> _web = new(StringComparer.Ordinal);
    private int _failNext429;
    /// <summary>When true, /docs/referencia-api redirects to another host (must be refused by the connector).</summary>
    public bool RedirectOffsite { get; set; }
    public int Step { get; private set; }
    public List<string> Requests { get; } = [];

    public ExternalConnectorFixtureOrigin()
    {
        _pages.Add(("1001", "Guía de citas", null, 1, "<h2>Formato de las citas</h2><p>El endpoint <code>/ask</code> acepta <strong>citations</strong> con dos modos: <code>llm_footnotes</code> y <code>default</code>.</p><table><tbody><tr><th>Modo</th><th>Campo</th></tr><tr><td>llm_footnotes</td><td>footnote_to_context</td></tr><tr><td>default</td><td>citations</td></tr></tbody></table>", false));
        _pages.Add(("1002", "Procedimiento de despliegue", "1001", 1, "<ol><li>Compilar el paquete.</li><li>Verificar la huella SHA-256.</li><li>Activar con respaldo previo.</li></ol>", false));
        _pages.Add(("1003", "Nómina confidencial", null, 1, "<p>SALARIOS-CONFIDENCIALES ficticios.</p>", true));
        _pages.Add(("1004", "Detalle de nómina", "1003", 1, "<p>DETALLE-HEREDADO confidencial ficticio.</p>", false));
        _pages.Add(("1005", "Glosario de ingeniería", null, 1, "<p>Un <em>espejo</em> es la copia local que el conector publica en la biblioteca.</p>", false));
        Web("/docs/guia-instalacion", "Guía de instalación", "<h1>Guía de instalación</h1><p>Instala el servicio con <code>dotnet Rag.Web.dll</code> y un estado local.</p><ul><li>Requiere .NET 10.</li><li>Escucha solo en 127.0.0.1.</li></ul>", "2026-11-01");
        Web("/docs/preguntas-frecuentes", "Preguntas frecuentes", "<h1>Preguntas frecuentes</h1><h2>¿Se pueden ingerir archivos de audio?</h2><p>Sí: MP3 y WAV se transcriben antes de indexarse.</p>", "2026-11-02");
        Web("/docs/referencia-api", "Referencia de la API", "<h1>Referencia de la API</h1><p>El campo <code>retrieval</code> lista los pasajes entregados al generador.</p><pre>{\"query\":\"…\"}</pre>", "2026-11-03");
        Web("/privado/interno", "Interno", "<h1>Interno</h1><p>CONTENIDO-PRIVADO que robots.txt no permite leer.</p>", "2026-11-03");
        Web("/docs/borrador", "Borrador", "<html><head><meta name=\"robots\" content=\"noindex\"></head><body><h1>Borrador</h1><p>BORRADOR-NOINDEX.</p></body></html>", "2026-11-04", raw: true);
        Web("/blog/novedades", "Novedades", "<h1>Novedades</h1><p>Entrada de blog fuera del prefijo /docs/.</p>", "2026-11-05");
    }

    private void Web(string path, string title, string body, string lastmod, bool raw = false) =>
        _web[path] = (raw ? body : $"<!doctype html><html><head><title>{title} · Docs ficticias</title><script>var x=1;</script><style>body{{}}</style></head><body><header>Cabecera del sitio</header><nav><a href=\"/\">Inicio</a></nav><main>{body}</main><footer>Pie del sitio © ficticio</footer></body></html>",
            lastmod, 1, true);

    /// <summary>Scripted origin changes: 1 edits content, 2 deletes and restricts items.</summary>
    public string Advance()
    {
        lock (_gate)
        {
            Step++;
            switch (Step)
            {
                case 1:
                    var guide = _pages.FindIndex(p => p.Id == "1001");
                    _pages[guide] = _pages[guide] with { Version = 2, Storage = "<h2>Formato de las citas (revisado)</h2><p>Desde la versión 2 se recomienda <code>citations=default</code> con huellas SHA-256 por párrafo.</p>" };
                    var api = _web["/docs/referencia-api"];
                    _web["/docs/referencia-api"] = (api.Html.Replace("lista los pasajes entregados al generador", "lista los pasajes entregados al generador y su puntuación de relevancia"), "2026-11-10", 2, true);
                    return "Paso 1: se editó «Guía de citas» (v2) y «Referencia de la API».";
                case 2:
                    _pages.RemoveAll(p => p.Id == "1005");
                    var deploy = _pages.FindIndex(p => p.Id == "1002");
                    _pages[deploy] = _pages[deploy] with { Restricted = true };
                    var faq = _web["/docs/preguntas-frecuentes"];
                    _web["/docs/preguntas-frecuentes"] = faq with { Listed = false };
                    return "Paso 2: se eliminó «Glosario de ingeniería», se restringió «Procedimiento de despliegue» y se quitó «Preguntas frecuentes» del sitemap.";
                default:
                    Step--;
                    return "No hay más cambios programados.";
            }
        }
    }

    /// <summary>The next N requests answer 429 once each, to exercise retries.</summary>
    public void FailNextWith429(int count) { lock (_gate) _failNext429 = count; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        lock (_gate)
        {
            Requests.Add(uri.Host + uri.PathAndQuery);
            if (request.Method != HttpMethod.Get) return Reply(HttpStatusCode.MethodNotAllowed, "text/plain", "GET only");
            if (_failNext429 > 0)
            {
                _failNext429--;
                var limited = new HttpResponseMessage((HttpStatusCode)429) { Content = new StringContent("{}") };
                limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(10));
                return Task.FromResult(limited);
            }
            return uri.Host switch
            {
                ConfluenceHost => Confluence(request, uri),
                WebHost => Website(request, uri),
                _ => Reply(HttpStatusCode.BadGateway, "text/plain", "Host no simulado.")
            };
        }
    }

    private Task<HttpResponseMessage> Confluence(HttpRequestMessage request, Uri uri)
    {
        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes(FixtureEmail + ":" + FixtureToken));
        if (request.Headers.Authorization is not { Scheme: "Basic" } auth || auth.Parameter != expected)
            return Json(HttpStatusCode.Unauthorized, new { message = "Unauthorized" });
        var query = HttpUtility.ParseQueryString(uri.Query);
        var path = uri.AbsolutePath;
        if (path == "/wiki/api/v2/spaces")
        {
            var keys = query["keys"];
            object[] all = [new { id = SpaceId, key = "ING", name = "Ingeniería ficticia", type = "global", status = "current" },
                new { id = "98002", key = "SOP", name = "Soporte ficticio", type = "global", status = "current" }];
            return Json(HttpStatusCode.OK, new { results = keys is null ? all : keys == "ING" ? [all[0]] : keys == "SOP" ? [all[1]] : Array.Empty<object>(), _links = new { } });
        }
        if (path == "/wiki/api/v2/spaces/98002/pages") return Json(HttpStatusCode.OK, new { results = Array.Empty<object>(), _links = new { } });
        if (path == $"/wiki/api/v2/spaces/{SpaceId}/pages")
        {
            var limit = int.Parse(query["limit"] ?? "25");
            var start = query["cursor"] is { } cursor ? int.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(cursor))) : 0;
            var withBody = query["body-format"] == "storage";
            var ordered = _pages.OrderBy(p => long.Parse(p.Id)).ToList();
            var slice = ordered.Skip(start).Take(limit).Select(p => Page(p, withBody)).ToArray();
            string? next = null;
            if (start + limit < ordered.Count)
            {
                var token = Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes((start + limit).ToString())));
                next = $"/wiki/api/v2/spaces/{SpaceId}/pages?{(withBody ? "body-format=storage&" : "")}status=current&sort=id&limit={limit}&cursor={token}";
            }
            return Json(HttpStatusCode.OK, new { results = slice, _links = new { next } });
        }
        if (path.StartsWith("/wiki/api/v2/pages/", StringComparison.Ordinal))
        {
            var id = path["/wiki/api/v2/pages/".Length..];
            var page = _pages.FirstOrDefault(p => p.Id == id);
            return page.Id is null ? Json(HttpStatusCode.NotFound, new { message = "Not found" }) : Json(HttpStatusCode.OK, Page(page, query["body-format"] == "storage"));
        }
        const string prefix = "/wiki/rest/api/content/";
        if (path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith("/restriction/byOperation/read", StringComparison.Ordinal))
        {
            var id = path[prefix.Length..path.IndexOf('/', prefix.Length)];
            var page = _pages.FirstOrDefault(p => p.Id == id);
            if (page.Id is null) return Json(HttpStatusCode.NotFound, new { message = "Not found" });
            var users = page.Restricted ? new object[] { new { type = "known", accountId = "acct-restringido" } } : [];
            return Json(HttpStatusCode.OK, new
            {
                operation = "read",
                restrictions = new { user = new { results = users, size = users.Length }, group = new { results = Array.Empty<object>(), size = 0 } }
            });
        }
        return Json(HttpStatusCode.NotFound, new { message = "Ruta no simulada" });
    }

    private static object Page((string Id, string Title, string? Parent, int Version, string Storage, bool Restricted) p, bool withBody) => new
    {
        id = p.Id, status = "current", title = p.Title, spaceId = SpaceId, parentId = p.Parent, parentType = p.Parent is null ? null : "page",
        version = new { number = p.Version, createdAt = $"2026-11-{10 + p.Version:00}T10:00:00.000Z" },
        body = withBody ? new { storage = new { representation = "storage", value = p.Storage } } : null,
        _links = new { webui = $"/spaces/ING/pages/{p.Id}/{Uri.EscapeDataString(p.Title.Replace(' ', '+'))}" }
    };

    private Task<HttpResponseMessage> Website(HttpRequestMessage request, Uri uri)
    {
        var path = uri.AbsolutePath;
        if (path == "/robots.txt") return Reply(HttpStatusCode.OK, "text/plain", "User-agent: *\nDisallow: /privado/\n");
        if (path == "/sitemap.xml")
            return Reply(HttpStatusCode.OK, "application/xml",
                $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><sitemapindex xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\"><sitemap><loc>https://{WebHost}/sitemap-docs.xml</loc></sitemap><sitemap><loc>https://otro-sitio.example/sitemap.xml</loc></sitemap></sitemapindex>");
        if (path == "/sitemap-docs.xml")
        {
            var urls = string.Concat(_web.Where(w => w.Value.Listed).OrderBy(w => w.Key, StringComparer.Ordinal)
                .Select(w => $"<url><loc>https://{WebHost}{w.Key}</loc><lastmod>{w.Value.LastMod}</lastmod></url>"));
            return Reply(HttpStatusCode.OK, "application/xml",
                $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">{urls}<url><loc>https://otro-sitio.example/externo</loc></url></urlset>");
        }
        if (RedirectOffsite && path == "/docs/referencia-api") return Redirect("https://otro-sitio.example/robado");
        // Like some real servers: the canonical page has a trailing slash and the redirect downgrades to http.
        if (path == "/docs/guia-instalacion") return Redirect($"http://{WebHost}/docs/guia-instalacion/");
        if (path == "/docs/guia-instalacion/") path = "/docs/guia-instalacion";
        if (!_web.TryGetValue(path, out var page)) return Reply(HttpStatusCode.NotFound, "text/html", "<h1>404</h1>");
        var etag = $"\"{path.Trim('/').Replace('/', '-')}-v{page.Version}\"";
        if (request.Headers.IfNoneMatch.Any(tag => tag.Tag == etag))
        {
            var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
            notModified.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
            return Task.FromResult(notModified);
        }
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(page.Html, Encoding.UTF8, "text/html") };
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(etag);
        return Task.FromResult(response);
    }

    private static Task<HttpResponseMessage> Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
        response.Headers.Location = new Uri(location);
        return Task.FromResult(response);
    }

    private static Task<HttpResponseMessage> Json(HttpStatusCode status, object body) =>
        Reply(status, "application/json", JsonSerializer.Serialize(body));

    private static Task<HttpResponseMessage> Reply(HttpStatusCode status, string contentType, string body) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) });
}
