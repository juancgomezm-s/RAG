using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;

namespace Rag.Core;

/// <summary>
/// Read-only connector for public websites published through a sitemap. It honors robots.txt (User-agent * and
/// Rag-Connector), skips pages marked noindex, restricts every request to the sitemap host and optional path
/// prefixes, spaces requests and syncs incrementally with sitemap lastmod plus conditional GET (ETag /
/// Last-Modified). No credentials: only public content is read.
/// </summary>
public sealed class SitemapSourceConnector : IExternalSourceConnector
{
    public const string ConnectorVersion = "sitemap/1";
    private const string UserAgentToken = "Rag-Connector";
    private const int MaxSitemaps = 20;
    private const int MaxUrls = 5000;
    private const int MaxSitemapBytes = 8 * 1024 * 1024;
    private const int MaxPageBytes = 2 * 1024 * 1024;
    private const int MaxMarkdownBytes = 1024 * 1024;
    private readonly Uri _sitemap;
    private readonly List<string> _prefixes;
    private readonly ExternalConnectorHttp _http;

    public SitemapSourceConnector(ExternalConnectorSettings settings, HttpMessageHandler? handler, bool fixtureMode,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _sitemap = ValidateSitemapUrl(settings.SitemapUrl, fixtureMode);
        _prefixes = ValidatePrefixes(settings.PathPrefixes);
        Wire.Require(settings.MinDelayMilliseconds is >= 0 and <= 10000, "La pausa entre solicitudes debe estar entre 0 y 10000 ms.");
        Wire.Require(fixtureMode || settings.MinDelayMilliseconds >= 200, "Un sitio real requiere al menos 200 ms entre solicitudes.");
        _http = new ExternalConnectorHttp(_sitemap, handler, UserAgentToken + "/1 (+local RAG; solo lectura)", 2000,
            TimeSpan.FromMilliseconds(settings.MinDelayMilliseconds), delay: delay);
    }

    public int Requests => _http.Requests;

    public static Uri ValidateSitemapUrl(string? value, bool fixtureMode)
    {
        Wire.Require(value is { Length: >= 10 and <= 500 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0 && uri.IsDefaultPort,
            "El sitemap debe ser una URL https:// absoluta, sin usuario ni puerto.");
        var parsed = new Uri(value!);
        var fixtureHost = parsed.Host.EndsWith(".fixture.test", StringComparison.OrdinalIgnoreCase);
        Wire.Require(fixtureMode == fixtureHost, fixtureMode
            ? "El modo de ensayo solo admite sitios *.fixture.test."
            : "Los sitios *.fixture.test solo se admiten en el modo de ensayo.");
        if (!fixtureMode)
        {
            Wire.Require(parsed.HostNameType == UriHostNameType.Dns && !parsed.IsLoopback
                && !parsed.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                && !parsed.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                && !parsed.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) && parsed.Host.Contains('.'),
                "El sitemap debe estar en un nombre de dominio público, no en una IP ni en la red local.");
        }
        return parsed;
    }

    private static List<string> ValidatePrefixes(List<string>? prefixes)
    {
        var list = prefixes ?? [];
        Wire.Require(list.Count <= 16 && list.All(p => p is { Length: >= 1 and <= 200 } && p.StartsWith('/')
            && !p.Contains("..", StringComparison.Ordinal) && !p.Any(char.IsControl) && !p.Contains('?') && !p.Contains('#')),
            "Cada prefijo debe empezar por / (máximo 16, sin consultas ni fragmentos).");
        return list.Distinct(StringComparer.Ordinal).ToList();
    }

    public async Task<List<ExternalConnectorCheck>> TestAsync(CancellationToken cancellation)
    {
        var checks = new List<ExternalConnectorCheck> { new("configuracion", "Configuración", true, $"Sitemap {_sitemap.AbsoluteUri}.") };
        try
        {
            var robots = await RobotsAsync(cancellation).ConfigureAwait(false);
            checks.Add(new("servicio", "Servicio accesible", true, $"{_sitemap.Host} respondió."));
            checks.Add(new("robots", "robots.txt", robots.Allows(_sitemap.AbsolutePath),
                robots.Found ? robots.Allows(_sitemap.AbsolutePath) ? "Permite leer el sitemap." : "robots.txt no permite leer el sitemap." : "Sin robots.txt: se permite el acceso."));
            var urls = await ListAsync(robots, cancellation).ConfigureAwait(false);
            var allowed = urls.Count(u => robots.Allows(u.Uri.AbsolutePath));
            checks.Add(new("alcance", "Alcance legible", allowed > 0,
                $"{urls.Count} URL en alcance{(_prefixes.Count > 0 ? " (prefijos " + string.Join(", ", _prefixes) + ")" : "")}; {allowed} permitidas por robots.txt."));
            checks.Add(new("autenticacion", "Autenticación", true, "No requerida: solo contenido público."));
        }
        catch (ExternalConnectorHttpException ex)
        {
            checks.Add(new(ex.Status == 0 ? "servicio" : "alcance", ex.Status == 0 ? "Servicio accesible" : "Alcance legible", false, ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            checks.Add(new("alcance", "Alcance legible", false, ex.Message));
        }
        return checks;
    }

    public async Task<List<ExternalConnectorContainer>> DiscoverAsync(CancellationToken cancellation)
    {
        var robots = await RobotsAsync(cancellation).ConfigureAwait(false);
        var urls = await ListAsync(robots, cancellation, applyPrefixes: false).ConfigureAwait(false);
        // Group by first path segment so the administrator can choose prefixes that fit the library budget.
        return urls.GroupBy(u => "/" + (u.Uri.AbsolutePath.Trim('/').Split('/').FirstOrDefault() ?? "") + "/")
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Take(50)
            .Select(g => new ExternalConnectorContainer(g.Key, g.Key, $"{g.Count()} URL; ejemplo {g.First().Uri.AbsolutePath}"))
            .ToList();
    }

    public async Task<ExternalConnectorCollection> CollectAsync(IReadOnlyDictionary<string, ExternalConnectorKnownItem> known,
        bool full, Action<string> progress, CancellationToken cancellation)
    {
        var robots = await RobotsAsync(cancellation).ConfigureAwait(false);
        Wire.Require(robots.Allows(_sitemap.AbsolutePath), "robots.txt no permite leer el sitemap.");
        var urls = await ListAsync(robots, cancellation).ConfigureAwait(false);
        var documents = new List<ExternalConnectorDocument>();
        var excluded = new List<ExternalConnectorExclusion>();
        var errors = new List<ExternalConnectorItemError>();
        var index = 0;
        foreach (var entry in urls)
        {
            cancellation.ThrowIfCancellationRequested();
            progress($"Página {++index} de {urls.Count}");
            var externalId = ExternalId(entry.Uri);
            if (!robots.Allows(entry.Uri.AbsolutePath))
            {
                excluded.Add(new(externalId, entry.Uri.AbsolutePath, entry.Uri.AbsoluteUri, "robots.txt no permite leer esta página."));
                continue;
            }
            known.TryGetValue(externalId, out var previous);
            var active = previous is { State: ExternalItemState.Active or ExternalItemState.DeletedAtOrigin };
            if (!full && active && entry.LastModified is not null && previous!.LastModified == "sitemap:" + entry.LastModified)
            {
                documents.Add(new(externalId, "", entry.Uri.AbsoluteUri, previous.Version ?? "", null, null, previous.ETag, previous.LastModified));
                continue;
            }
            try
            {
                var response = await _http.GetAsync(entry.Uri, MaxPageBytes, cancellation,
                    ifNoneMatch: !full && active ? previous!.ETag : null,
                    ifModifiedSince: !full && active && previous!.LastModified is { } lm && !lm.StartsWith("sitemap:", StringComparison.Ordinal) ? lm : null)
                    .ConfigureAwait(false);
                var lastModified = entry.LastModified is not null ? "sitemap:" + entry.LastModified : response.LastModified;
                if (response.Status == 304)
                {
                    documents.Add(new(externalId, "", entry.Uri.AbsoluteUri, previous!.Version ?? "", null, null,
                        response.ETag ?? previous.ETag, lastModified ?? previous.LastModified));
                    continue;
                }
                var (title, markdown, noIndex, simplified) = Render(response, entry.Uri);
                if (noIndex)
                {
                    excluded.Add(new(externalId, title, entry.Uri.AbsoluteUri, "La página pide no indexarse (meta robots noindex)."));
                    continue;
                }
                if (markdown is null)
                {
                    excluded.Add(new(externalId, title, entry.Uri.AbsoluteUri, $"Tipo de contenido no admitido ({response.ContentType ?? "desconocido"})."));
                    continue;
                }
                var bytes = Encoding.UTF8.GetBytes("# " + title + "\n\n> Origen: [" + entry.Uri.AbsoluteUri + "](" + entry.Uri.AbsoluteUri + ")\n\n" + markdown);
                if (bytes.Length > MaxMarkdownBytes)
                {
                    errors.Add(new(externalId, entry.Uri.AbsoluteUri, "La página supera 1 MiB tras convertirla."));
                    continue;
                }
                var version = "sha256:" + System.Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];
                documents.Add(new(externalId, title, entry.Uri.AbsoluteUri, version, entry.LastModifiedUtc, bytes,
                    response.ETag, lastModified, simplified));
            }
            catch (ExternalConnectorHttpException ex) when (ex.Status == 404)
            {
                // Listed but gone: report it; the copy is kept until the sitemap stops listing it.
                errors.Add(new(externalId, entry.Uri.AbsoluteUri, ex.Message));
            }
            catch (ExternalConnectorHttpException ex)
            {
                errors.Add(new(externalId, entry.Uri.AbsoluteUri, ex.Message));
            }
        }
        return new(documents, excluded, errors, CompleteEnumeration: true, _http.Requests);
    }

    private static (string Title, string? Markdown, bool NoIndex, bool Simplified) Render(ExternalConnectorHttp.Response response, Uri uri)
    {
        var text = Decode(response.Body, response.Charset);
        var fallbackTitle = Uri.UnescapeDataString(uri.AbsolutePath.TrimEnd('/').Split('/').LastOrDefault() is { Length: > 0 } last ? last : uri.Host);
        switch (response.ContentType)
        {
            case "text/html" or "application/xhtml+xml" or null:
                var converted = HtmlToMarkdown.Convert(text, uri);
                return (converted.Title.Length > 0 ? converted.Title : fallbackTitle, converted.Markdown, converted.NoIndex, false);
            case "text/markdown" or "text/plain":
                return (fallbackTitle, text.Replace("\r\n", "\n"), false, false);
            default:
                return (fallbackTitle, null, false, false);
        }
    }

    private static string Decode(byte[] body, string? charset)
    {
        try
        {
            var encoding = charset is { Length: > 0 } ? Encoding.GetEncoding(charset.Trim('"')) : Encoding.UTF8;
            return encoding.GetString(body);
        }
        catch (ArgumentException) { return Encoding.UTF8.GetString(body); }
    }

    public static string ExternalId(Uri uri) => "web:" + uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped);

    internal sealed record SitemapEntry(Uri Uri, string? LastModified, DateTimeOffset? LastModifiedUtc);

    private async Task<List<SitemapEntry>> ListAsync(Robots robots, CancellationToken cancellation, bool applyPrefixes = true)
    {
        var pending = new Queue<(Uri Uri, int Depth)>();
        pending.Enqueue((_sitemap, 0));
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var urls = new Dictionary<string, SitemapEntry>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            var (sitemap, depth) = pending.Dequeue();
            if (!visited.Add(sitemap.AbsoluteUri)) continue;
            Wire.Require(visited.Count <= MaxSitemaps, "El sitemap enlaza demasiados sitemaps anidados.");
            var response = await _http.GetAsync(sitemap, MaxSitemapBytes, cancellation).ConfigureAwait(false);
            var body = response.Body;
            if (body.Length > 2 && body[0] == 0x1f && body[1] == 0x8b)
            {
                using var input = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
                using var output = new MemoryStream();
                var buffer = new byte[16384];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellation).ConfigureAwait(false)) > 0)
                {
                    Wire.Require(output.Length + read <= MaxSitemapBytes, "El sitemap descomprimido supera el tamaño permitido.");
                    output.Write(buffer, 0, read);
                }
                body = output.ToArray();
            }
            foreach (var (kind, loc, lastmod) in ParseSitemap(body))
            {
                if (!Uri.TryCreate(loc, UriKind.Absolute, out var uri) || uri.Scheme != _sitemap.Scheme
                    || !uri.Host.Equals(_sitemap.Host, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort || uri.UserInfo.Length > 0)
                    continue; // other hosts are never fetched
                uri = new Uri(uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.PathAndQuery, UriFormat.UriEscaped));
                if (kind == "sitemap")
                {
                    if (depth < 2) pending.Enqueue((uri, depth + 1));
                    continue;
                }
                if (applyPrefixes && _prefixes.Count > 0 && !_prefixes.Any(p => uri.AbsolutePath.StartsWith(p, StringComparison.Ordinal))) continue;
                DateTimeOffset? parsed = lastmod is not null && DateTimeOffset.TryParse(lastmod, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : null;
                urls.TryAdd(uri.AbsoluteUri, new(uri, lastmod?.Trim(), parsed));
                Wire.Require(urls.Count <= MaxUrls, "El sitemap supera el máximo de URL admitido.");
            }
        }
        return urls.Values.OrderBy(u => u.Uri.AbsoluteUri, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<(string Kind, string Loc, string? LastMod)> ParseSitemap(byte[] body)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true,
            IgnoreProcessingInstructions = true, MaxCharactersInDocument = MaxSitemapBytes * 2L, MaxCharactersFromEntities = 0
        };
        var items = new List<(string, string, string?)>();
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(body), settings);
            string? kind = null, loc = null, lastmod = null;
            reader.Read();
            while (!reader.EOF)
            {
                // ReadElementContentAsString already advances the reader, so only call Read() otherwise.
                if (reader.NodeType == XmlNodeType.Element && kind is not null && reader.LocalName is "loc")
                    loc = reader.ReadElementContentAsString().Trim();
                else if (reader.NodeType == XmlNodeType.Element && kind is not null && reader.LocalName is "lastmod")
                    lastmod = reader.ReadElementContentAsString().Trim();
                else
                {
                    if (reader.NodeType == XmlNodeType.Element && reader.LocalName is "url" or "sitemap")
                    {
                        kind = reader.LocalName; loc = null; lastmod = null;
                    }
                    else if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName == kind)
                    {
                        if (loc is { Length: > 0 }) items.Add((kind!, loc, lastmod));
                        kind = null;
                    }
                    reader.Read();
                }
            }
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException("El sitemap no es XML válido: " + ex.Message, ex);
        }
        return items;
    }

    private sealed class Robots(bool found, List<(bool Allow, string Path)> rules)
    {
        public bool Found { get; } = found;
        public bool Allows(string path)
        {
            // Longest matching rule wins; Allow wins ties (RFC 9309).
            var best = rules.Where(r => r.Path.Length > 0 && Matches(path, r.Path))
                .OrderByDescending(r => r.Path.Length).ThenByDescending(r => r.Allow).FirstOrDefault();
            return best.Path is null || best.Allow;
        }
        private static bool Matches(string path, string rule)
        {
            var anchored = rule.EndsWith('$');
            var pattern = "^" + System.Text.RegularExpressions.Regex.Escape(anchored ? rule[..^1] : rule).Replace("\\*", ".*") + (anchored ? "$" : "");
            return System.Text.RegularExpressions.Regex.IsMatch(path, pattern);
        }
    }

    private async Task<Robots> RobotsAsync(CancellationToken cancellation)
    {
        var response = await _http.GetAsync(new Uri(_sitemap, "/robots.txt"), 512 * 1024, cancellation, allowNotFound: true).ConfigureAwait(false);
        if (response.Status == 404) return new Robots(false, []);
        var groups = new List<(List<string> Agents, List<(bool, string)> Rules)>();
        List<string>? agents = null;
        List<(bool, string)>? rules = null;
        var lastWasAgent = false;
        foreach (var raw in Encoding.UTF8.GetString(response.Body).Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim().ToLowerInvariant();
            var value = line[(colon + 1)..].Trim();
            if (key == "user-agent")
            {
                if (!lastWasAgent) { agents = []; rules = []; groups.Add((agents, rules)); }
                agents!.Add(value.ToLowerInvariant());
                lastWasAgent = true;
            }
            else if (key is "allow" or "disallow" && rules is not null)
            {
                rules.Add((key == "allow", value));
                lastWasAgent = false;
            }
            else lastWasAgent = false;
        }
        var specific = groups.Where(g => g.Agents.Any(a => a == UserAgentToken.ToLowerInvariant())).SelectMany(g => g.Rules).ToList();
        var selected = specific.Count > 0 ? specific : groups.Where(g => g.Agents.Contains("*")).SelectMany(g => g.Rules).ToList();
        return new Robots(true, selected);
    }

    public void Dispose() => _http.Dispose();
}
