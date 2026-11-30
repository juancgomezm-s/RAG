using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Core;

/// <summary>Run-time credential for Confluence Cloud. It is never serialized into specs, packages or reports.</summary>
public sealed class ConfluenceCloudCredential(string email, string apiToken)
{
    internal string Email { get; } = email;
    internal string ApiToken { get; } = apiToken;
    public override string ToString() => "ConfluenceCloudCredential(***)";
}

/// <summary>Space to enumerate. SourceId and FixtureDatasetId keep the fixture- prefix of the sealed test format.</summary>
public sealed record ConfluenceCloudSpaceSpec(string SiteUrl, string SpaceKey, string SourceId, string FixtureDatasetId,
    string ConfigRevision, int PageSize = 25);

public sealed record ConfluencePageOutcome(string PageId, string Title, int Version, string ExternalId, string Access,
    string? Reason, bool SimplifiedConversion);

public sealed record ConfluenceSpaceSnapshot(SealedSnapshotFixtureSpec Spec, string SpaceId, string SpaceName,
    string ReadPrincipal, List<ConfluencePageOutcome> Pages, int ApiRequests, List<string> Limits);

/// <summary>
/// Read-only Confluence Cloud connector (REST v2 for spaces/pages, v1 for read restrictions). It enumerates the
/// current pages of one space and maps them to a sealed snapshot spec. Pages with an own or inherited read
/// restriction, or whose ancestry cannot be resolved, are emitted with an Unknown ACL and are therefore never
/// published. Unrestricted pages get a single read grant for the space principal; the import registration decides
/// which principals stand for that space.
/// </summary>
public static class ConfluenceCloudSnapshotConnector
{
    public const string ConnectorVersion = "confluence-cloud-rest-v2/1";
    private const int MaxRequests = 512;
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private const int MaxSpacePages = 200;
    private const int MaxItemBytes = 1024 * 1024;

    public static async Task<ConfluenceSpaceSnapshot> ReadSpaceAsync(ConfluenceCloudSpaceSpec spec,
        ConfluenceCloudCredential credential, HttpMessageHandler? handler = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(credential);
        var site = ValidateSite(spec.SiteUrl);
        Wire.Require(spec.SpaceKey is { Length: >= 1 and <= 255 } && spec.SpaceKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '~'),
            "La clave de espacio de Confluence no es válida.");
        Wire.Require(spec.PageSize is >= 1 and <= 250, "El tamaño de página de Confluence debe estar entre 1 y 250.");
        Wire.Require(spec.ConfigRevision is { Length: >= 1 and <= 128 } && !spec.ConfigRevision.Any(char.IsControl),
            "La revisión de configuración no es válida.");
        Wire.Require(!string.IsNullOrWhiteSpace(credential.Email) && credential.Email.Length <= 254 && credential.Email.Contains('@')
            && !credential.Email.Any(char.IsControl) && !string.IsNullOrWhiteSpace(credential.ApiToken)
            && credential.ApiToken.Length <= 4096 && !credential.ApiToken.Any(char.IsControl),
            "Falta la credencial de Confluence Cloud (correo y token de API).");

        using var http = new ConfluenceHttp(site, handler, credential);
        var space = await FindSpaceAsync(http, spec.SpaceKey, cancellation).ConfigureAwait(false);

        // Enumerate current pages, following only same-space cursor links.
        var batches = new List<(string? Cursor, string? Next, List<PageRecord> Pages)>();
        var seen = new Dictionary<string, PageRecord>(StringComparer.Ordinal);
        var basePath = $"wiki/api/v2/spaces/{Uri.EscapeDataString(space.Id)}/pages";
        var request = $"{basePath}?body-format=storage&status=current&sort=id&limit={spec.PageSize}";
        string? cursor = null;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            using var listing = await http.JsonAsync(request, cancellation).ConfigureAwait(false);
            var root = listing.RootElement;
            if (!(root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var results)
                && results.ValueKind == JsonValueKind.Array))
                throw new InvalidOperationException("Confluence devolvió un listado de páginas inválido.");
            var batch = new List<PageRecord>();
            foreach (var item in results.EnumerateArray())
            {
                var page = ParsePage(item, space.Id);
                Wire.Require(seen.TryAdd(page.Id, page), "Confluence repitió una página en la enumeración.");
                Wire.Require(seen.Count <= MaxSpacePages, "El espacio supera el máximo de páginas admitido en esta etapa.");
                batch.Add(page);
            }
            var next = NextLink(root, basePath);
            var nextCursor = next is null ? null : CursorOf(next);
            Wire.Require(next is null || nextCursor != cursor, "Confluence repitió el cursor de la enumeración.");
            batches.Add((cursor, nextCursor, batch));
            if (next is null) break;
            Wire.Require(batch.Count > 0, "Confluence devolvió una página vacía con cursor siguiente.");
            request = next;
            cursor = nextCursor;
        }

        // Read restrictions for every page; inherited restrictions come from the parent chain inside the space.
        var restricted = new Dictionary<string, bool?>(StringComparer.Ordinal);
        foreach (var page in seen.Values.OrderBy(p => p.Id, StringComparer.Ordinal))
            restricted[page.Id] = await HasReadRestrictionAsync(http, page.Id, cancellation).ConfigureAwait(false);

        var principal = $"confluence-space:{site.Host}/{spec.SpaceKey}";
        var outcomes = new List<ConfluencePageOutcome>();
        var source = new DocumentSnapshotSourceSpec(spec.SourceId, SnapshotConnectorKind.TypedThirdParty, spec.ConfigRevision,
            ConnectorVersion, ConfluenceStorageFormat.Version, new(),
            Parameters: [new("sitio", SnapshotParameterType.String, site.Host), new("espacio", SnapshotParameterType.String, spec.SpaceKey)]);
        var watermark = Watermark(space.Id, seen.Values);
        var pages = new List<DocumentSnapshotPage>();
        foreach (var (requestCursor, nextCursor, batch) in batches)
        {
            var items = new List<DocumentSnapshotItem>();
            foreach (var page in batch)
            {
                var (access, reason) = Access(page, seen, restricted);
                var externalId = $"confluence:{site.Host}:{spec.SpaceKey}:page:{page.Id}";
                if (!access)
                {
                    // Restricted content is never written to the package: the page simply is not part of the
                    // complete enumeration, so a previously published copy is retired on import.
                    outcomes.Add(new(page.Id, page.Title, page.Version, externalId, "Excluida", reason, false));
                    continue;
                }
                var converted = ConfluenceStorageFormat.ToMarkdown(page.Storage);
                var payload = Encoding.UTF8.GetBytes("# " + page.Title + "\n\n" + converted.Markdown);
                Wire.Require(payload.Length <= MaxItemBytes, $"La página {page.Id} supera 1 MiB tras convertirla a Markdown.");
                items.Add(new(externalId, page.Title, "v" + page.Version, Convert.ToHexStringLower(SHA256.HashData(payload)),
                    "text/markdown", payload, new SnapshotAcl(SnapshotAclState.Present, [new(principal, ["read"])]), page.Modified,
                    page.WebUi is null ? null : site.GetLeftPart(UriPartial.Authority) + "/wiki" + page.WebUi));
                outcomes.Add(new(page.Id, page.Title, page.Version, externalId, "Espacio", null, converted.Simplified));
            }
            pages.Add(new(source.SourceId, source.ConfigRevision, watermark, requestCursor, nextCursor, nextCursor is null,
                items, [], source.ConnectorVersion, source.NormalizationVersion));
        }

        var export = new SealedSnapshotFixtureSpec(spec.FixtureDatasetId, source, pages);
        _ = SealedSnapshotFixture.Pack(export); // Validates ids, limits, cursors and hashes with the same rules as the CLI.
        return new(export, space.Id, space.Name, principal, outcomes, http.Requests,
        [
            "Solo lectura: GET a la API REST v2 (espacio y páginas vigentes) y v1 (restricciones de lectura).",
            "Una página con restricción de lectura propia o heredada, o con ascendencia no resoluble, se excluye: su contenido no entra en el paquete ni se publica.",
            "El grant de lectura representa al espacio completo; los permisos de espacio de Confluence no se leen ni se traducen a usuarios.",
            "Adjuntos, comentarios, blogs, carpetas y páginas archivadas no se incluyen.",
            "El formato sellado de ensayo admite hasta ocho recursos y exige identificadores fixture-."
        ]);
    }

    internal static Uri ValidateSite(string? value)
    {
        Uri? uri = null;
        Wire.Require(value is { Length: <= 200 } && Uri.TryCreate(value.TrimEnd('/'), UriKind.Absolute, out uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.AbsolutePath is "/" or "" or "/wiki" && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase)
            && uri.Host.Length > ".atlassian.net".Length
            && uri.Host[..^".atlassian.net".Length].All(c => char.IsAsciiLetterOrDigit(c) || c == '-'),
            "El sitio debe ser https://<nombre>.atlassian.net (Confluence Cloud).");
        return new Uri("https://" + uri!.Host.ToLowerInvariant() + "/");
    }

    internal sealed record SpaceRecord(string Id, string Name);
    internal sealed record PageRecord(string Id, string Title, int Version, DateTimeOffset? Modified, string? ParentId,
        string? ParentType, string Storage, string? WebUi);

    internal static async Task<SpaceRecord> FindSpaceAsync(ConfluenceHttp http, string key, CancellationToken cancellation)
    {
        using var reply = await http.JsonAsync($"wiki/api/v2/spaces?keys={Uri.EscapeDataString(key)}&limit=2", cancellation).ConfigureAwait(false);
        var root = reply.RootElement;
        if (!(root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var results)
            && results.ValueKind == JsonValueKind.Array))
            throw new InvalidOperationException("Confluence devolvió una respuesta de espacios inválida.");
        var matches = results.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.Object
            && s.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == key).ToList();
        Wire.Require(matches.Count == 1, "El espacio de Confluence no existe o no es accesible con esta credencial.");
        var space = matches[0];
        var id = Text(space, "id", 32);
        Wire.Require(id.All(char.IsAsciiDigit), "Confluence devolvió un identificador de espacio inválido.");
        return new(id, Title(Optional(space, "name") ?? key));
    }

    internal static PageRecord ParsePage(JsonElement item, string spaceId, bool requireBody = true)
    {
        Wire.Require(item.ValueKind == JsonValueKind.Object, "Confluence devolvió una página inválida.");
        var id = Text(item, "id", 32);
        Wire.Require(id.All(char.IsAsciiDigit), "Confluence devolvió un identificador de página inválido.");
        Wire.Require(Text(item, "status", 32) == "current", "La enumeración incluyó una página no vigente.");
        Wire.Require(Text(item, "spaceId", 32) == spaceId, "La enumeración incluyó una página de otro espacio.");
        if (!(item.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Object
            && version.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number
            && number.TryGetInt32(out var n) && n >= 1))
            throw new InvalidOperationException($"La página {id} no declara una versión válida.");
        DateTimeOffset? modified = version.TryGetProperty("createdAt", out var created) && created.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(created.GetString(), out var at) ? at : null;
        string storageValue = "";
        if (item.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("storage", out var storage) && storage.ValueKind == JsonValueKind.Object
            && Optional(storage, "representation") == "storage" && storage.TryGetProperty("value", out var value)
            && value.ValueKind == JsonValueKind.String)
            storageValue = value.GetString()!;
        else if (requireBody)
            throw new InvalidOperationException($"La página {id} no trae su cuerpo en formato storage.");
        string? webUi = null;
        if (item.TryGetProperty("_links", out var links) && links.ValueKind == JsonValueKind.Object
            && Optional(links, "webui") is { } ui && ui.StartsWith("/spaces/", StringComparison.Ordinal)
            && ui.Length <= 1024 && !ui.Contains("://", StringComparison.Ordinal) && !ui.Any(char.IsControl))
            webUi = ui;
        return new(id, Title(Optional(item, "title") ?? ""), n, modified, Optional(item, "parentId"), Optional(item, "parentType"),
            storageValue, webUi);
    }

    internal static string? NextLink(JsonElement root, string basePath)
    {
        if (!root.TryGetProperty("_links", out var links) || links.ValueKind != JsonValueKind.Object
            || !links.TryGetProperty("next", out var next) || next.ValueKind == JsonValueKind.Null) return null;
        Wire.Require(next.ValueKind == JsonValueKind.String && next.GetString() is { Length: > 1 and <= 4096 } link
            && link.StartsWith("/" + basePath + "?", StringComparison.Ordinal) && !link.Contains("://", StringComparison.Ordinal)
            && !link.Contains('\\') && !link.Contains('#') && !link.Any(char.IsControl) && link.Contains("cursor=", StringComparison.Ordinal),
            "Confluence devolvió un enlace siguiente fuera del espacio enumerado.");
        return next.GetString()![1..];
    }

    internal static string CursorOf(string link)
    {
        var query = link[(link.IndexOf('?') + 1)..];
        var cursors = query.Split('&').Where(p => p.StartsWith("cursor=", StringComparison.Ordinal)).ToList();
        Wire.Require(cursors.Count == 1 && cursors[0].Length is > 7 and <= 2048, "El enlace siguiente no trae un cursor único.");
        return Uri.UnescapeDataString(cursors[0][7..]);
    }

    internal static async Task<bool?> HasReadRestrictionAsync(ConfluenceHttp http, string pageId, CancellationToken cancellation)
    {
        using var reply = await http.JsonAsync(
            $"wiki/rest/api/content/{pageId}/restriction/byOperation/read?expand=restrictions.user,restrictions.group",
            cancellation).ConfigureAwait(false);
        var root = reply.RootElement;
        if (root.ValueKind != JsonValueKind.Object || Optional(root, "operation") != "read"
            || !root.TryGetProperty("restrictions", out var restrictions) || restrictions.ValueKind != JsonValueKind.Object)
            return null;
        var any = false;
        foreach (var kind in new[] { "user", "group" })
        {
            if (!restrictions.TryGetProperty(kind, out var entry) || entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("results", out var list) || list.ValueKind != JsonValueKind.Array)
                return null;
            var declared = entry.TryGetProperty("size", out var size) && size.TryGetInt32(out var n) ? n : 0;
            any |= list.GetArrayLength() > 0 || declared > 0;
        }
        return any;
    }

    internal static (bool Allowed, string? Reason) Access(PageRecord page, Dictionary<string, PageRecord> pages,
        Dictionary<string, bool?> restricted)
    {
        var current = page;
        for (var depth = 0; depth <= 64; depth++)
        {
            var own = restricted[current.Id];
            if (own is null) return (false, "No se pudo leer la restricción de lectura; se excluye por defecto.");
            if (own == true)
                return (false, current.Id == page.Id ? "La página tiene restricción de lectura propia."
                    : $"La página hereda la restricción de lectura de {current.Id}.");
            if (current.ParentId is null) return (true, null);
            if (current.ParentType is not (null or "page") || !pages.TryGetValue(current.ParentId, out var parent))
                return (false, "La ascendencia sale de las páginas vigentes enumeradas; se excluye por defecto.");
            current = parent;
        }
        return (false, "La ascendencia es demasiado profunda o cíclica.");
    }

    private static string Watermark(string spaceId, IEnumerable<PageRecord> pages)
    {
        var material = spaceId + "\n" + string.Join('\n', pages.OrderBy(p => p.Id, StringComparer.Ordinal).Select(p => p.Id + ":" + p.Version));
        return "confluence-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)))[..32];
    }

    internal static string Title(string value)
    {
        var clean = string.Join(' ', new string(value.Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length > 200) clean = clean[..200].TrimEnd();
        return clean.Length == 0 ? "Página sin título" : clean;
    }

    internal static string Text(JsonElement element, string property, int max)
    {
        Wire.Require(element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: >= 1 } text && text.Length <= max && !text.Any(char.IsControl),
            $"Confluence omitió o alteró el campo {property}.");
        return value.GetString()!;
    }

    internal static string? Optional(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal sealed class ConfluenceHttp : IDisposable
    {
        private const int Retries = 2;
        private readonly HttpClient _client;
        private readonly Uri _site;
        internal int Requests { get; private set; }

        private static TimeSpan RetryDelay(int attempt, RetryConditionHeaderValue? retryAfter)
        {
            var requested = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
            if (requested is { } value && value > TimeSpan.Zero) return value > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : value;
            return TimeSpan.FromMilliseconds(250 * (1 << attempt));
        }

        internal ConfluenceHttp(Uri site, HttpMessageHandler? handler, ConfluenceCloudCredential credential)
        {
            _site = site;
            _client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false },
                disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(60) };
            _client.DefaultRequestHeaders.UserAgent.ParseAdd("Rag-Confluence-Snapshot/1");
            _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.Email + ":" + credential.ApiToken)));
        }

        internal async Task<JsonDocument> JsonAsync(string relative, CancellationToken cancellation)
        {
            Uri? target = null;
            Wire.Require(relative is { Length: >= 1 and <= 4096 } && !relative.StartsWith('/') && !relative.Contains('\\')
                && !relative.Contains('#') && !relative.Any(char.IsControl)
                && Uri.TryCreate(_site, relative, out target) && target.Scheme == Uri.UriSchemeHttps
                && target.Host == _site.Host && target.IsDefaultPort && target.UserInfo.Length == 0
                && target.AbsolutePath.StartsWith("/wiki/", StringComparison.Ordinal),
                "Destino ajeno al sitio de Confluence configurado.");
            HttpResponseMessage response;
            for (var attempt = 0; ; attempt++)
            {
                Wire.Require(++Requests <= MaxRequests, "Se alcanzó el límite de solicitudes a Confluence.");
                try
                {
                    response = await _client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                }
                catch (HttpRequestException ex)
                {
                    if (attempt < Retries) { await Task.Delay(RetryDelay(attempt, null), cancellation).ConfigureAwait(false); continue; }
                    throw new ExternalConnectorHttpException(0, "Confluence no respondió: " + ex.Message);
                }
                var code = (int)response.StatusCode;
                if (code is 429 or 502 or 503 or 504 && attempt < Retries)
                {
                    var wait = RetryDelay(attempt, response.Headers.RetryAfter);
                    response.Dispose();
                    await Task.Delay(wait, cancellation).ConfigureAwait(false);
                    continue;
                }
                break;
            }
            using var _ = response;
            var status = (int)response.StatusCode;
            if (status is 401 or 403) throw new ExternalConnectorHttpException(status, $"Confluence rechazó la credencial o el acceso (HTTP {status}).");
            if (status == 429) throw new ExternalConnectorHttpException(429, "Confluence limitó la frecuencia de solicitudes (HTTP 429); reintenta más tarde.");
            if (status != 200) throw new ExternalConnectorHttpException(status, $"Confluence devolvió HTTP {status}; no se siguen redirecciones.");
            Wire.Require(response.Content.Headers.ContentLength is null or <= MaxResponseBytes, "La respuesta de Confluence supera el presupuesto.");
            await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
            using var copy = new MemoryStream();
            var buffer = new byte[16384];
            while (true)
            {
                var count = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false);
                if (count == 0) break;
                Wire.Require(copy.Length + count <= MaxResponseBytes, "La respuesta de Confluence supera el presupuesto.");
                copy.Write(buffer, 0, count);
            }
            try { return JsonDocument.Parse(copy.ToArray(), new JsonDocumentOptions { MaxDepth = 64 }); }
            catch (JsonException ex) { throw new InvalidDataException("Confluence devolvió JSON inválido.", ex); }
        }

        public void Dispose() => _client.Dispose();
    }
}
