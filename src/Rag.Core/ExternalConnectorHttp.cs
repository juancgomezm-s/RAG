using System.Net;
using System.Net.Http.Headers;

namespace Rag.Core;

/// <summary>
/// Read-only HTTP client shared by external connectors: GET only, one allowed host, redirects only within that
/// host over the same scheme, response size budget, polite spacing between requests and bounded retries for
/// 429/502/503/504 and transient network errors (honoring Retry-After up to 30 s).
/// </summary>
internal sealed class ExternalConnectorHttp : IDisposable
{
    internal const int MaxRedirects = 3;
    private readonly HttpClient _client;
    private readonly Uri _origin;
    private readonly int _maxRequests;
    private readonly TimeSpan _spacing;
    private readonly int _retries;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;
    internal int Requests { get; private set; }

    internal ExternalConnectorHttp(Uri origin, HttpMessageHandler? handler, string userAgent, int maxRequests,
        TimeSpan spacing, int retries = 2, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _origin = new Uri(origin.GetLeftPart(UriPartial.Authority) + "/");
        _maxRequests = maxRequests;
        _spacing = spacing;
        _retries = retries;
        _delay = delay ?? ((wait, token) => Task.Delay(wait, token));
        _client = new(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        }, disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(60) };
        _client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    internal sealed record Response(int Status, Uri FinalUri, byte[] Body, string? ContentType, string? ETag,
        string? LastModified, string? Charset);

    /// <summary>GET with optional conditional headers. Returns 200 or 304; any other status throws.</summary>
    internal async Task<Response> GetAsync(Uri target, int maxBytes, CancellationToken cancellation,
        string? ifNoneMatch = null, string? ifModifiedSince = null, bool allowNotFound = false)
    {
        var current = target;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            RequireSameOrigin(current);
            for (var attempt = 0; ; attempt++)
            {
                cancellation.ThrowIfCancellationRequested();
                Wire.Require(++Requests <= _maxRequests, "Se alcanzó el límite de solicitudes de esta ejecución.");
                var wait = _lastRequest + _spacing - DateTimeOffset.UtcNow;
                if (wait > TimeSpan.Zero) await _delay(wait, cancellation).ConfigureAwait(false);
                _lastRequest = DateTimeOffset.UtcNow;
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
                if (ifModifiedSince is not null) request.Headers.TryAddWithoutValidation("If-Modified-Since", ifModifiedSince);
                HttpResponseMessage response;
                try
                {
                    response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
                }
                catch (HttpRequestException ex) when (attempt < _retries)
                {
                    _ = ex;
                    await _delay(Backoff(attempt, null), cancellation).ConfigureAwait(false);
                    continue;
                }
                catch (HttpRequestException ex)
                {
                    throw new ExternalConnectorHttpException(0, "El servicio no respondió: " + ex.Message);
                }
                catch (TaskCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    if (attempt < _retries) { await _delay(Backoff(attempt, null), cancellation).ConfigureAwait(false); continue; }
                    throw new ExternalConnectorHttpException(0, "El servicio no respondió dentro del tiempo límite.");
                }
                using (response)
                {
                    var status = (int)response.StatusCode;
                    if (status is 429 or 502 or 503 or 504 && attempt < _retries)
                    {
                        await _delay(Backoff(attempt, response.Headers.RetryAfter), cancellation).ConfigureAwait(false);
                        continue;
                    }
                    if (status is 301 or 302 or 303 or 307 or 308)
                    {
                        var location = response.Headers.Location;
                        Wire.Require(location is not null, "Redirección sin destino.");
                        current = location!.IsAbsoluteUri ? location : new Uri(current, location);
                        // Some servers redirect https → http on the same host (e.g. to add a trailing slash).
                        // Never downgrade: follow the same path over the configured https origin instead.
                        if (_origin.Scheme == Uri.UriSchemeHttps && current.Scheme == Uri.UriSchemeHttp
                            && current.Host.Equals(_origin.Host, StringComparison.OrdinalIgnoreCase) && current.IsDefaultPort && current.UserInfo.Length == 0)
                            current = new UriBuilder(current) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
                        if (!SameOrigin(current))
                            throw new ExternalConnectorHttpException(status, $"El origen redirigió fuera del sitio configurado ({current.GetLeftPart(UriPartial.Authority)}).");
                        break;
                    }
                    if (status == 304) return new(304, current, [], null, ETag(response), LastModified(response), null);
                    if (status == 404 && allowNotFound) return new(404, current, [], null, null, null, null);
                    if (status != 200) throw new ExternalConnectorHttpException(status, Describe(status));
                    var length = response.Content.Headers.ContentLength;
                    if (length > maxBytes) throw new ExternalConnectorHttpException(200, "La respuesta supera el tamaño permitido.");
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
                    using var copy = new MemoryStream();
                    var buffer = new byte[16384];
                    while (true)
                    {
                        var count = await stream.ReadAsync(buffer, cancellation).ConfigureAwait(false);
                        if (count == 0) break;
                        if (copy.Length + count > maxBytes) throw new ExternalConnectorHttpException(200, "La respuesta supera el tamaño permitido.");
                        copy.Write(buffer, 0, count);
                    }
                    return new(200, current, copy.ToArray(), response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant(),
                        ETag(response), LastModified(response), response.Content.Headers.ContentType?.CharSet);
                }
            }
        }
        throw new ExternalConnectorHttpException(310, "Demasiadas redirecciones.");
    }

    internal static string Describe(int status) => status switch
    {
        401 => "El origen rechazó la autenticación (HTTP 401).",
        403 => "La credencial no tiene permiso para este recurso (HTTP 403).",
        404 => "El recurso no existe en el origen (HTTP 404).",
        429 => "El origen limitó la frecuencia de solicitudes (HTTP 429); reintenta más tarde.",
        >= 500 => $"El origen falló (HTTP {status}).",
        _ => $"El origen devolvió HTTP {status}."
    };

    private static TimeSpan Backoff(int attempt, RetryConditionHeaderValue? retryAfter)
    {
        var requested = retryAfter?.Delta ?? (retryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : null);
        if (requested is { } value && value > TimeSpan.Zero) return value > TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : value;
        return TimeSpan.FromMilliseconds(500 * (1 << attempt));
    }

    private static string? ETag(HttpResponseMessage response) => response.Headers.ETag?.ToString();
    private static string? LastModified(HttpResponseMessage response) => response.Content.Headers.LastModified?.ToString("R");

    private bool SameOrigin(Uri uri) => uri.Scheme == _origin.Scheme && uri.Host.Equals(_origin.Host, StringComparison.OrdinalIgnoreCase)
        && uri.Port == _origin.Port && uri.UserInfo.Length == 0;

    private void RequireSameOrigin(Uri uri) => Wire.Require(SameOrigin(uri), "Destino ajeno al sitio configurado.");

    public void Dispose() => _client.Dispose();
}
