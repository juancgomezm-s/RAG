using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace Rag.Confluence.Tests;

/// <summary>In-memory Confluence Cloud (REST v2 + v1 restrictions). Only fictional data; no network.</summary>
internal sealed class FakeConfluence : HttpMessageHandler
{
    internal const string Host = "fixture-sitio.atlassian.net";
    internal const string Email = "lector@ejemplo.test";
    internal const string Token = "token-ficticio-NO-REAL-7c1d";
    internal const string SpaceKey = "ING";
    internal const string SpaceId = "98001";

    internal enum Fault { None, Redirect, ForeignNext, OtherSpaceNext, Unauthorized, DuplicatePage, MalformedRestriction, RateLimited }

    internal sealed record Page(string Id, string Title, string? ParentId, int Version, string Storage, bool Restricted = false);

    internal List<Page> Pages { get; } = [];
    internal List<string> Requests { get; } = [];
    internal Fault Mode { get; set; }
    internal string? MalformedFor { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var uri = request.RequestUri!;
        Requests.Add(uri.PathAndQuery);
        Program.Check(uri.Scheme == "https" && uri.Host == Host && uri.IsDefaultPort, "El conector salió del sitio configurado: " + uri);
        Program.Check(request.Method == HttpMethod.Get, "El conector envió un método distinto de GET.");
        var auth = request.Headers.Authorization;
        var expected = Convert.ToBase64String(Encoding.UTF8.GetBytes(Email + ":" + Token));
        if (Mode == Fault.Unauthorized || auth is null || auth.Scheme != "Basic" || auth.Parameter != expected)
            return Reply(HttpStatusCode.Unauthorized, new { message = "Unauthorized" });
        if (Mode == Fault.RateLimited) return Reply((HttpStatusCode)429, new { message = "Too many requests" });

        var path = uri.AbsolutePath;
        var query = HttpUtility.ParseQueryString(uri.Query);
        if (path == "/wiki/api/v2/spaces")
        {
            if (Mode == Fault.Redirect)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://otro.example/") } });
            var keys = query["keys"];
            var results = keys == SpaceKey
                ? new object[] { new { id = SpaceId, key = SpaceKey, name = "Ingeniería ficticia", type = "global", status = "current" } }
                : [];
            return Reply(HttpStatusCode.OK, new { results, _links = new { } });
        }
        if (path == $"/wiki/api/v2/spaces/{SpaceId}/pages")
        {
            Program.Check(query["body-format"] == "storage" && query["status"] == "current", "Listado sin body-format=storage o status=current.");
            var limit = int.Parse(query["limit"] ?? "25");
            var start = query["cursor"] is { } cursor ? int.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(cursor))) : 0;
            var ordered = Pages.OrderBy(p => long.Parse(p.Id)).ToList();
            var slice = ordered.Skip(start).Take(limit).ToList();
            if (Mode == Fault.DuplicatePage && start > 0 && ordered.Count > 0) slice.Insert(0, ordered[0]);
            string? next = null;
            if (start + limit < ordered.Count)
            {
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes((start + limit).ToString()));
                next = Mode switch
                {
                    Fault.ForeignNext => $"https://otro.example/wiki/api/v2/spaces/{SpaceId}/pages?cursor={token}",
                    Fault.OtherSpaceNext => $"/wiki/api/v2/spaces/12345/pages?body-format=storage&status=current&cursor={token}",
                    _ => $"/wiki/api/v2/spaces/{SpaceId}/pages?body-format=storage&status=current&sort=id&limit={limit}&cursor={Uri.EscapeDataString(token)}"
                };
            }
            return Reply(HttpStatusCode.OK, new
            {
                results = slice.Select(p => new
                {
                    id = p.Id, status = "current", title = p.Title, spaceId = SpaceId, parentId = p.ParentId,
                    parentType = p.ParentId is null ? null : "page", authorId = "acct-ficticio",
                    version = new { number = p.Version, createdAt = "2026-11-0" + Math.Min(9, p.Version) + "T10:00:00.000Z" },
                    body = new { storage = new { representation = "storage", value = p.Storage } },
                    _links = new { webui = $"/spaces/{SpaceKey}/pages/{p.Id}/{Uri.EscapeDataString(p.Title.Replace(' ', '+'))}" }
                }).ToArray(),
                _links = new { next }
            });
        }
        var prefix = "/wiki/rest/api/content/";
        if (path.StartsWith(prefix, StringComparison.Ordinal) && path.EndsWith("/restriction/byOperation/read", StringComparison.Ordinal))
        {
            var id = path[prefix.Length..path.IndexOf('/', prefix.Length)];
            var page = Pages.SingleOrDefault(p => p.Id == id);
            if (page is null) return Reply(HttpStatusCode.NotFound, new { message = "Not found" });
            if (Mode == Fault.MalformedRestriction && MalformedFor == id)
                return Reply(HttpStatusCode.OK, new { operation = "read", restrictions = new { user = new { results = Array.Empty<object>(), size = 0 } } });
            var users = page.Restricted ? new object[] { new { type = "known", accountId = "acct-restringido" } } : [];
            return Reply(HttpStatusCode.OK, new
            {
                operation = "read",
                restrictions = new
                {
                    user = new { results = users, start = 0, limit = 100, size = users.Length },
                    group = new { results = Array.Empty<object>(), start = 0, limit = 100, size = 0 }
                }
            });
        }
        return Reply(HttpStatusCode.NotFound, new { message = "Ruta no simulada: " + path });
    }

    private static Task<HttpResponseMessage> Reply(HttpStatusCode status, object body) =>
        Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        });
}

/// <summary>Fictional Ollama-compatible embeddings with the model and digest the sealed fixture CLI publishes.</summary>
internal sealed class FakeEmbeddings : HttpMessageHandler
{
    internal const string Model = "vectores-exportacion-ficticia:1";
    internal static readonly string Digest = new('d', 64);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        Program.Check(request.RequestUri!.Host == "127.0.0.1", "Los embeddings ficticios salieron del endpoint local.");
        if (request.Method == HttpMethod.Get && request.RequestUri.AbsolutePath == "/api/tags")
            return Json(new { models = new[] { new { model = Model, digest = Digest, size = 17 } } });
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
        var texts = body.RootElement.GetProperty("input").EnumerateArray().Select(e => e.GetString()!).ToArray();
        return Json(new { model = Model, embeddings = texts.Select(_ => new[] { 1.0, 0.0, 0.0 }).ToArray(), prompt_eval_count = 3 });
    }

    private static HttpResponseMessage Json(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };
}
