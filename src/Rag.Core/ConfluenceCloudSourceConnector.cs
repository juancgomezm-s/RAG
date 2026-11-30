using System.Text;
using System.Text.Json;

namespace Rag.Core;

/// <summary>
/// Confluence Cloud behind the common connector contract. It reuses the validated helpers of
/// <see cref="ConfluenceCloudSnapshotConnector"/> (site rules, pagination, restrictions, storage conversion) and adds
/// connection tests, space discovery and incremental reads: pages are listed without bodies and a body is downloaded
/// only when its version changed or a full sync was requested. Restrictions are re-read on every run because a
/// permission change does not bump the page version.
/// </summary>
public sealed class ConfluenceCloudSourceConnector : IExternalSourceConnector
{
    private readonly Uri _site;
    private readonly string _spaceKey;
    private readonly int _pageSize;
    private readonly ConfluenceCloudSnapshotConnector.ConfluenceHttp _http;

    public ConfluenceCloudSourceConnector(ExternalConnectorSettings settings, ConfluenceCloudCredential credential,
        HttpMessageHandler? handler, bool fixtureMode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(credential);
        _site = ConfluenceCloudSnapshotConnector.ValidateSite(settings.SiteUrl);
        Wire.Require(fixtureMode == _site.Host.StartsWith("fixture-", StringComparison.OrdinalIgnoreCase),
            fixtureMode ? "El modo de ensayo solo admite sitios fixture-*.atlassian.net."
                : "Los sitios fixture-* solo se admiten en el modo de ensayo.");
        Wire.Require(settings.SpaceKey is { Length: >= 1 and <= 255 } && settings.SpaceKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '~'),
            "La clave de espacio de Confluence no es válida.");
        Wire.Require(settings.PageSize is >= 1 and <= 250, "El tamaño de página de Confluence debe estar entre 1 y 250.");
        Wire.Require(!string.IsNullOrWhiteSpace(credential.Email) && credential.Email.Contains('@') && !string.IsNullOrWhiteSpace(credential.ApiToken),
            "Falta la credencial de Confluence Cloud (correo y token de API).");
        _spaceKey = settings.SpaceKey!;
        _pageSize = settings.PageSize;
        _http = new(_site, handler, credential);
    }

    public int Requests => _http.Requests;

    public async Task<List<ExternalConnectorCheck>> TestAsync(CancellationToken cancellation)
    {
        var checks = new List<ExternalConnectorCheck> { new("configuracion", "Configuración", true, $"Sitio {_site.Host}, espacio {_spaceKey}.") };
        try
        {
            using (await _http.JsonAsync("wiki/api/v2/spaces?limit=1", cancellation).ConfigureAwait(false)) { }
            checks.Add(new("servicio", "Servicio accesible", true, $"{_site.Host} respondió."));
            checks.Add(new("autenticacion", "Autenticación", true, "La credencial fue aceptada."));
        }
        catch (ExternalConnectorHttpException ex)
        {
            checks.Add(ex.Status == 0
                ? new("servicio", "Servicio accesible", false, ex.Message)
                : ex.Status is 401 or 403 ? new("autenticacion", "Autenticación", false, ex.Message)
                : new("servicio", "Servicio accesible", false, ex.Message));
            return checks;
        }
        try
        {
            var space = await ConfluenceCloudSnapshotConnector.FindSpaceAsync(_http, _spaceKey, cancellation).ConfigureAwait(false);
            checks.Add(new("alcance", "Alcance legible", true, $"Espacio «{space.Name}» ({_spaceKey})."));
            using var pages = await _http.JsonAsync($"wiki/api/v2/spaces/{space.Id}/pages?status=current&limit=1", cancellation).ConfigureAwait(false);
            var first = pages.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array
                ? results.EnumerateArray().FirstOrDefault() : default;
            if (first.ValueKind != JsonValueKind.Object)
            {
                checks.Add(new("permisos", "Permisos de lectura", true, "El espacio no tiene páginas vigentes."));
                return checks;
            }
            var pageId = ConfluenceCloudSnapshotConnector.Text(first, "id", 32);
            var restriction = await ConfluenceCloudSnapshotConnector.HasReadRestrictionAsync(_http, pageId, cancellation).ConfigureAwait(false);
            checks.Add(new("permisos", "Permisos de lectura", restriction is not null, restriction is null
                ? "No se pudieron leer las restricciones; esas páginas se excluirán."
                : "Se pueden leer páginas y restricciones."));
        }
        catch (ExternalConnectorHttpException ex)
        {
            checks.Add(new("permisos", "Permisos de lectura", false, ex.Message));
        }
        catch (InvalidOperationException ex)
        {
            checks.Add(new("alcance", "Alcance legible", false, ex.Message));
        }
        return checks;
    }

    public async Task<List<ExternalConnectorContainer>> DiscoverAsync(CancellationToken cancellation)
    {
        var spaces = new List<ExternalConnectorContainer>();
        var request = "wiki/api/v2/spaces?status=current&limit=50&sort=key";
        for (var page = 0; page < 4; page++)
        {
            using var reply = await _http.JsonAsync(request, cancellation).ConfigureAwait(false);
            var root = reply.RootElement;
            if (root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                foreach (var space in results.EnumerateArray())
                {
                    var key = ConfluenceCloudSnapshotConnector.Optional(space, "key");
                    if (key is null) continue;
                    spaces.Add(new(key, ConfluenceCloudSnapshotConnector.Title(ConfluenceCloudSnapshotConnector.Optional(space, "name") ?? key),
                        ConfluenceCloudSnapshotConnector.Optional(space, "type")));
                }
            var next = root.TryGetProperty("_links", out var links) && links.TryGetProperty("next", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString() : null;
            if (next is null || !next.StartsWith("/wiki/api/v2/spaces?", StringComparison.Ordinal) || next.Contains("://", StringComparison.Ordinal)) break;
            request = next[1..];
        }
        return spaces;
    }

    public async Task<ExternalConnectorCollection> CollectAsync(IReadOnlyDictionary<string, ExternalConnectorKnownItem> known,
        bool full, Action<string> progress, CancellationToken cancellation)
    {
        var space = await ConfluenceCloudSnapshotConnector.FindSpaceAsync(_http, _spaceKey, cancellation).ConfigureAwait(false);
        var basePath = $"wiki/api/v2/spaces/{Uri.EscapeDataString(space.Id)}/pages";
        var request = $"{basePath}?status=current&sort=id&limit={_pageSize}";
        var pages = new Dictionary<string, ConfluenceCloudSnapshotConnector.PageRecord>(StringComparer.Ordinal);
        string? cursor = null;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            progress($"Listando páginas ({pages.Count})");
            using var listing = await _http.JsonAsync(request, cancellation).ConfigureAwait(false);
            var root = listing.RootElement;
            if (!(root.ValueKind == JsonValueKind.Object && root.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array))
                throw new InvalidOperationException("Confluence devolvió un listado de páginas inválido.");
            var batch = 0;
            foreach (var item in results.EnumerateArray())
            {
                var page = ConfluenceCloudSnapshotConnector.ParsePage(item, space.Id, requireBody: false);
                Wire.Require(pages.TryAdd(page.Id, page), "Confluence repitió una página en la enumeración.");
                Wire.Require(pages.Count <= 200, "El espacio supera el máximo de páginas admitido.");
                batch++;
            }
            var next = ConfluenceCloudSnapshotConnector.NextLink(root, basePath);
            if (next is null) break;
            var nextCursor = ConfluenceCloudSnapshotConnector.CursorOf(next);
            Wire.Require(nextCursor != cursor && batch > 0, "Confluence repitió el cursor de la enumeración.");
            cursor = nextCursor;
            request = next;
        }

        var restricted = new Dictionary<string, bool?>(StringComparer.Ordinal);
        foreach (var id in pages.Keys.Order(StringComparer.Ordinal))
        {
            progress($"Revisando permisos ({restricted.Count + 1} de {pages.Count})");
            restricted[id] = await ConfluenceCloudSnapshotConnector.HasReadRestrictionAsync(_http, id, cancellation).ConfigureAwait(false);
        }

        var documents = new List<ExternalConnectorDocument>();
        var excluded = new List<ExternalConnectorExclusion>();
        var errors = new List<ExternalConnectorItemError>();
        foreach (var page in pages.Values.OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var externalId = $"confluence:{_site.Host}:{_spaceKey}:page:{page.Id}";
            var origin = page.WebUi is null ? $"https://{_site.Host}/wiki/pages/viewpage.action?pageId={page.Id}" : $"https://{_site.Host}/wiki{page.WebUi}";
            var (allowed, reason) = ConfluenceCloudSnapshotConnector.Access(page, pages, restricted);
            if (!allowed)
            {
                excluded.Add(new(externalId, page.Title, origin, reason ?? "Restringida."));
                continue;
            }
            var version = "v" + page.Version;
            if (!full && known.TryGetValue(externalId, out var previous) && previous.Version == version
                && previous.State is ExternalItemState.Active or ExternalItemState.DeletedAtOrigin)
            {
                documents.Add(new(externalId, page.Title, origin, version, page.Modified, null));
                continue;
            }
            try
            {
                progress($"Descargando «{page.Title}»");
                using var detail = await _http.JsonAsync($"wiki/api/v2/pages/{page.Id}?body-format=storage", cancellation).ConfigureAwait(false);
                var withBody = ConfluenceCloudSnapshotConnector.ParsePage(detail.RootElement, space.Id);
                Wire.Require(withBody.Id == page.Id, "Confluence devolvió otra página.");
                var converted = ConfluenceStorageFormat.ToMarkdown(withBody.Storage);
                var markdown = "# " + withBody.Title + "\n\n> Origen: [Confluence · " + _spaceKey + " · " + withBody.Title + "](" + origin + ")\n\n" + converted.Markdown;
                var bytes = Encoding.UTF8.GetBytes(markdown);
                if (bytes.Length > 1024 * 1024) { errors.Add(new(externalId, origin, "La página supera 1 MiB tras convertirla.")); continue; }
                documents.Add(new(externalId, withBody.Title, origin, "v" + withBody.Version, withBody.Modified, bytes, Simplified: converted.Simplified));
            }
            catch (ExternalConnectorHttpException ex)
            {
                errors.Add(new(externalId, origin, ex.Message));
            }
            catch (InvalidOperationException ex)
            {
                errors.Add(new(externalId, origin, ex.Message));
            }
        }
        return new(documents, excluded, errors, CompleteEnumeration: true, _http.Requests);
    }

    public void Dispose() => _http.Dispose();
}
