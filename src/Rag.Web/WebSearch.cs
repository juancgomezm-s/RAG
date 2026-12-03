using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Web;

// F8-W: búsqueda en la web como respaldo de «Preguntar». Un proveedor interno (SearXNG en la red de la organización, sin clave)
// y compatibilidad con proveedores externos (Brave Search API y Google Programmable Search). La web solo se consulta cuando los
// documentos no tienen coincidencias o no sostienen una respuesta, o cuando la persona lo pide. Lo que devuelve la web es dato
// sin autoridad: se presenta aparte de los documentos, con su enlace, y nunca se mezcla con las citas documentales.
internal sealed record WebSearchItem(int N, string Title, string Url, string Host, string Snippet, string? Published);

/// <summary>Resultado de una consulta web. <c>Status</c>: results, empty, failed.</summary>
internal sealed record WebSearchOutcome(string Provider, string ProviderLabel, string Host, string Status, string Message,
    DateTimeOffset RetrievedUtc, string Trigger, List<WebSearchItem> Results);

internal sealed partial class WebSearchConfiguration
{
    public const int DefaultMaxResults = 5, MaxResultsLimit = 10, MaxDomains = 20;
    public static readonly string[] Providers = ["searxng", "brave", "google"];
    public static readonly string[] Freshnesses = ["day", "week", "month", "year"];
    public static readonly string[] OptionNames = ["--web-search", "--web-search-endpoint", "--web-search-key-env", "--web-search-engine-env",
        "--web-search-allowed-domains", "--web-search-excluded-domains", "--web-search-freshness", "--web-search-max-results", "--web-search-libraries"];

    public required string Provider { get; init; }
    public required Uri Endpoint { get; init; }
    public string? KeyEnv { get; init; }
    public string? EngineEnv { get; init; }
    public IReadOnlyList<string> AllowedDomains { get; init; } = [];
    public IReadOnlyList<string> ExcludedDomains { get; init; } = [];
    public string? Freshness { get; init; }
    public int MaxResults { get; init; } = DefaultMaxResults;
    // null preserves an existing global configuration; an explicit empty list denies every library.
    public IReadOnlyList<string>? AllowedLibraries { get; init; }
    public bool AllowsLibrary(string? library) => AllowedLibraries is null
        || library is not null && AllowedLibraries.Contains(library, StringComparer.Ordinal);

    public static string[]? ValidateLibraries(IReadOnlyList<string>? libraries)
    {
        if (libraries is null) return null;
        if (libraries.Count > 32 || libraries.Any(id => id is not { Length: >= 1 and <= 64 }
            || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            || libraries.Distinct(StringComparer.Ordinal).Count() != libraries.Count)
            throw new ArgumentException("Indica hasta 32 IDs de bibliotecas distintos, de 1 a 64 letras ASCII, dígitos, - o _. No se admiten comodines.");
        return libraries.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Externo: la pregunta sale de la organización hacia el proveedor.</summary>
    public bool External => Provider != "searxng";
    public string Label => LabelFor(Provider);
    public static string LabelFor(string provider) => provider switch
    {
        "searxng" => "SearXNG interno", "brave" => "Brave Search", "google" => "Google Programmable Search", _ => provider
    };

    private static Uri DefaultEndpoint(string provider) => provider switch
    {
        "brave" => new("https://api.search.brave.com/res/v1/web/search"),
        "google" => new("https://www.googleapis.com/customsearch/v1"),
        _ => throw new ArgumentException("SearXNG necesita la dirección del servidor interno.")
    };

    /// <summary>Lee las opciones de arranque. Devuelve null si la búsqueda web está desactivada. Lanza ArgumentException con el motivo.</summary>
    public static WebSearchConfiguration? FromOptions(IReadOnlyDictionary<string, string> options, bool requireSecrets = true)
    {
        var provider = options.GetValueOrDefault("--web-search", "off");
        if (provider == "off")
        {
            if (OptionNames.Skip(1).Any(options.ContainsKey)) throw new ArgumentException("Las opciones de búsqueda web necesitan --web-search searxng, brave o google.");
            return null;
        }
        return Create(provider, options.GetValueOrDefault("--web-search-endpoint"), options.GetValueOrDefault("--web-search-key-env"),
            options.GetValueOrDefault("--web-search-engine-env"), options.GetValueOrDefault("--web-search-allowed-domains"),
            options.GetValueOrDefault("--web-search-excluded-domains"), options.GetValueOrDefault("--web-search-freshness"),
            options.TryGetValue("--web-search-max-results", out var max) ? ParseMax(max) : null, requireSecrets,
            options.TryGetValue("--web-search-libraries", out var libraries)
                ? libraries == "[]" ? [] : libraries.Split(',', StringSplitOptions.TrimEntries) : null);
    }

    private static int ParseMax(string value) =>
        int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n
            : throw new ArgumentException("El número de resultados web debe ser un entero entre 1 y 10.");

    public static WebSearchConfiguration Create(string? provider, string? endpoint, string? keyEnv, string? engineEnv, string? allowed,
        string? excluded, string? freshness, int? maxResults, bool requireSecrets = true, IReadOnlyList<string>? allowedLibraries = null)
    {
        if (provider is null || !Providers.Contains(provider)) throw new ArgumentException("El proveedor de búsqueda web admite searxng, brave o google.");
        Uri uri;
        if (string.IsNullOrWhiteSpace(endpoint)) uri = DefaultEndpoint(provider);
        else if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out uri!) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("La dirección del proveedor web debe ser http o https, sin usuario, consulta ni fragmento.");
        // Un proveedor externo siempre viaja cifrado; solo el interno y los de prueba en este equipo pueden usar http.
        if (provider != "searxng" && uri.Scheme != "https" && !uri.IsLoopback)
            throw new ArgumentException("Un proveedor web externo debe usar https.");
        if (provider != "searxng")
        {
            CheckEnv(keyEnv, "la clave del proveedor", requireSecrets);
            if (provider == "google") CheckEnv(engineEnv, "el identificador del motor de búsqueda (cx)", requireSecrets);
        }
        else if (keyEnv is not null || engineEnv is not null) throw new ArgumentException("SearXNG no usa clave ni identificador de motor.");
        if (freshness is not null && !Freshnesses.Contains(freshness)) throw new ArgumentException("La antigüedad de los resultados admite day, week, month o year.");
        var max = maxResults ?? DefaultMaxResults;
        if (max is < 1 or > MaxResultsLimit) throw new ArgumentException("El número de resultados web debe estar entre 1 y 10.");
        var allow = Domains(allowed, "permitidos");
        var deny = Domains(excluded, "excluidos");
        if (allow.Intersect(deny, StringComparer.OrdinalIgnoreCase).Any()) throw new ArgumentException("Un dominio no puede estar a la vez permitido y excluido.");
        return new()
        {
            Provider = provider, Endpoint = uri, KeyEnv = provider == "searxng" ? null : keyEnv, EngineEnv = provider == "google" ? engineEnv : null,
            AllowedDomains = allow, ExcludedDomains = deny, Freshness = freshness, MaxResults = max,
            AllowedLibraries = ValidateLibraries(allowedLibraries)
        };
    }

    /// <summary>Nombre válido de variable de entorno: letras ASCII, dígitos y «_», hasta 128 caracteres.</summary>
    public static bool IsVariableName([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] string? name) => name is { Length: >= 1 and <= 128 } && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private static void CheckEnv(string? name, string what, bool requireValue)
    {
        if (!IsVariableName(name))
            throw new ArgumentException($"Indica el NOMBRE de la variable de entorno que guarda {what}; nunca el valor.");
        if (requireValue && string.IsNullOrEmpty(Environment.GetEnvironmentVariable(name)))
            throw new ArgumentException($"La variable de entorno {name} ({what}) no está definida para este servidor.");
    }

    public static List<string> Domains(string? value, string what)
    {
        var list = (value ?? "").Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.ToLowerInvariant().TrimStart('.')).Distinct(StringComparer.Ordinal).ToList();
        if (list.Count > MaxDomains) throw new ArgumentException($"Indica como máximo {MaxDomains} dominios {what}.");
        foreach (var d in list)
            if (d.Length > 253 || !DomainPattern().IsMatch(d)) throw new ArgumentException($"«{d}» no es un dominio válido (por ejemplo, ejemplo.com).");
        return list;
    }

    [GeneratedRegex(@"^(?=.{1,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9-]{2,63}$")]
    private static partial Regex DomainPattern();

    /// <summary>¿Admite la política de dominios este host?</summary>
    public bool Admits(string host)
    {
        static bool Under(string host, string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        host = host.ToLowerInvariant();
        if (ExcludedDomains.Any(d => Under(host, d))) return false;
        return AllowedDomains.Count == 0 || AllowedDomains.Any(d => Under(host, d));
    }

    public string Describe()
    {
        var parts = new List<string> { Label };
        if (Provider == "searxng") parts.Add(Endpoint.GetLeftPart(UriPartial.Authority));
        if (AllowedDomains.Count > 0) parts.Add("solo " + string.Join(", ", AllowedDomains));
        if (ExcludedDomains.Count > 0) parts.Add("sin " + string.Join(", ", ExcludedDomains));
        if (Freshness is not null) parts.Add(Freshness switch { "day" => "último día", "week" => "última semana", "month" => "último mes", _ => "último año" });
        parts.Add($"{MaxResults} resultados");
        if (AllowedLibraries is not null) parts.Add(AllowedLibraries.Count == 0 ? "ninguna biblioteca autorizada" : "bibliotecas: " + string.Join(", ", AllowedLibraries));
        return string.Join(" · ", parts);
    }
}

internal sealed partial class WebSearchClient : IDisposable
{
    public const int MaxQuestionChars = 400, MaxResponseBytes = 2 * 1024 * 1024, MaxTitle = 300, MaxSnippet = 800;
    private readonly HttpClient _client;
    public WebSearchConfiguration Configuration { get; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    public WebSearchClient(WebSearchConfiguration configuration, HttpMessageHandler? handler = null)
    {
        Configuration = configuration;
        // Sin redirecciones (otro host recibiría la clave o la pregunta) ni cookies. El proxy del sistema solo para proveedores externos.
        _client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = configuration.External })
        { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd("RAG-local/1.0");
    }

    public void Dispose() => _client.Dispose();

    public async Task<WebSearchOutcome> SearchAsync(string question, string trigger, CancellationToken cancellation)
    {
        var config = Configuration;
        var started = DateTimeOffset.UtcNow;
        WebSearchOutcome Outcome(string status, string message, List<WebSearchItem>? items = null) =>
            new(config.Provider, config.Label, config.Endpoint.Host, status, message, started, trigger, items ?? []);
        var query = Collapse(question);
        if (query.Length > MaxQuestionChars) query = query[..MaxQuestionChars];
        if (config.AllowedDomains.Count is > 0 and <= 5) query += " (" + string.Join(" OR ", config.AllowedDomains.Select(d => "site:" + d)) + ")";
        using var request = Build(query);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(Timeout);
        try
        {
            using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode)
                return Outcome("failed", response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => $"{config.Label} rechazó la clave o el acceso ({(int)response.StatusCode}).",
                    HttpStatusCode.TooManyRequests => $"{config.Label} alcanzó su límite de consultas. Inténtalo más tarde.",
                    _ when (int)response.StatusCode is >= 300 and < 400 => $"{config.Label} intentó redirigir la consulta a otra dirección; no se siguió.",
                    _ => $"{config.Label} respondió con un error ({(int)response.StatusCode})."
                });
            var body = await ReadLimitedAsync(response.Content, timeout.Token);
            if (body is null) return Outcome("failed", $"La respuesta de {config.Label} supera 2 MiB; no se leyó.");
            List<WebSearchItem> items;
            try { items = Parse(body); }
            catch (JsonException) { return Outcome("failed", $"{config.Label} no devolvió JSON válido. En SearXNG hay que habilitar el formato json."); }
            return items.Count == 0
                ? Outcome("empty", $"{config.Label} no encontró resultados" + (config.AllowedDomains.Count > 0 || config.ExcludedDomains.Count > 0 ? " dentro de los dominios permitidos." : "."))
                : Outcome("results", $"Resultados de {config.Label}. No proceden de tus documentos: comprueba la fuente antes de usarlos.", items);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { return Outcome("failed", $"{config.Label} no respondió en {Timeout.TotalSeconds:0} segundos."); }
        catch (HttpRequestException)
        { return Outcome("failed", $"No se pudo conectar con {config.Label} ({config.Endpoint.Host})."); }
    }

    private HttpRequestMessage Build(string query)
    {
        var c = Configuration;
        var q = new List<(string, string)>();
        HttpRequestMessage request;
        switch (c.Provider)
        {
            case "searxng":
                q.Add(("q", query)); q.Add(("format", "json")); q.Add(("safesearch", "1"));
                if (c.Freshness is not null) q.Add(("time_range", c.Freshness));
                request = new(HttpMethod.Get, Url(new Uri(c.Endpoint, c.Endpoint.AbsolutePath.TrimEnd('/') + "/search"), q));
                break;
            case "brave":
                q.Add(("q", query)); q.Add(("count", c.MaxResults.ToString(System.Globalization.CultureInfo.InvariantCulture))); q.Add(("safesearch", "moderate"));
                if (c.Freshness is not null) q.Add(("freshness", c.Freshness switch { "day" => "pd", "week" => "pw", "month" => "pm", _ => "py" }));
                request = new(HttpMethod.Get, Url(c.Endpoint, q));
                request.Headers.Add("X-Subscription-Token", Environment.GetEnvironmentVariable(c.KeyEnv!) ?? "");
                break;
            default: // google
                q.Add(("key", Environment.GetEnvironmentVariable(c.KeyEnv!) ?? "")); q.Add(("cx", Environment.GetEnvironmentVariable(c.EngineEnv!) ?? ""));
                q.Add(("q", query)); q.Add(("num", c.MaxResults.ToString(System.Globalization.CultureInfo.InvariantCulture))); q.Add(("safe", "active"));
                if (c.Freshness is not null) q.Add(("dateRestrict", c.Freshness switch { "day" => "d1", "week" => "w1", "month" => "m1", _ => "y1" }));
                request = new(HttpMethod.Get, Url(c.Endpoint, q));
                break;
        }
        request.Headers.Accept.ParseAdd("application/json");
        return request;
    }

    private static Uri Url(Uri baseUri, List<(string Key, string Value)> query) =>
        new(baseUri.GetLeftPart(UriPartial.Path) + "?" + string.Join("&", query.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))));

    private static async Task<byte[]?> ReadLimitedAsync(HttpContent content, CancellationToken token)
    {
        if (content.Headers.ContentLength > MaxResponseBytes) return null;
        await using var stream = await content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes) return null;
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }

    internal List<WebSearchItem> Parse(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        IEnumerable<JsonElement> rows = [];
        (string Url, string Title, string Snippet, string? Date) Read(JsonElement e) => Configuration.Provider switch
        {
            "searxng" => (Str(e, "url"), Str(e, "title"), Str(e, "content"), Opt(e, "publishedDate")),
            "brave" => (Str(e, "url"), Str(e, "title"), Str(e, "description"), Opt(e, "page_age") ?? Opt(e, "age")),
            _ => (Str(e, "link"), Str(e, "title"), Str(e, "snippet"), null)
        };
        if (Configuration.Provider == "searxng" && root.TryGetProperty("results", out var r) && r.ValueKind == JsonValueKind.Array) rows = r.EnumerateArray();
        else if (Configuration.Provider == "brave" && root.TryGetProperty("web", out var w) && w.TryGetProperty("results", out var br) && br.ValueKind == JsonValueKind.Array) rows = br.EnumerateArray();
        else if (Configuration.Provider == "google" && root.TryGetProperty("items", out var g) && g.ValueKind == JsonValueKind.Array) rows = g.EnumerateArray();
        else if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        var items = new List<WebSearchItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            var (url, title, snippet, date) = Read(row);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo)) continue;
            if (!Configuration.Admits(uri.IdnHost) || !seen.Add(uri.AbsoluteUri)) continue;
            title = Clean(title, MaxTitle);
            items.Add(new(items.Count + 1, title.Length > 0 ? title : uri.IdnHost, uri.AbsoluteUri, uri.IdnHost, Clean(snippet, MaxSnippet),
                date is null ? null : Clean(date, 40)));
            if (items.Count == Configuration.MaxResults) break;
        }
        return items;
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static string? Opt(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    /// <summary>Texto plano: sin etiquetas HTML ni caracteres de control, espacios colapsados y longitud acotada.</summary>
    internal static string Clean(string value, int max)
    {
        var text = Collapse(WebUtility.HtmlDecode(Tags().Replace(value, " ")));
        text = new string(text.Where(c => !char.IsControl(c)).ToArray());
        return text.Length > max ? text[..max].TrimEnd() + "…" : text;
    }

    private static string Collapse(string value) => Spaces().Replace(value, " ").Trim();

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    /// <summary>Texto para clientes MCP y registros: la web como dato, numerada aparte de las fuentes documentales.</summary>
    public static IEnumerable<string> TextLines(WebSearchOutcome web)
    {
        yield return web.Status == "results"
            ? $"Resultados de la web ({web.ProviderLabel}). No proceden de los documentos: son datos sin autoridad, verifica la fuente:"
            : web.Message;
        foreach (var item in web.Results)
            yield return $"[W{item.N}] {item.Title} — {item.Url}{(item.Published is null ? "" : $" ({item.Published})")}: «{item.Snippet}»";
    }
}
