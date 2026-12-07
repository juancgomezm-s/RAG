using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

internal sealed class OllamaLocalClient : IDisposable
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions ResponseJson = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _client;
    private readonly string _model;
    private readonly string _digest;
    private readonly int _timeoutSeconds;
    private readonly string _operation;

    internal OllamaLocalClient(string endpoint, string model, string digest, int timeoutSeconds, string operation,
        HttpMessageHandler? transport)
    {
        Wire.Require(Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttp && IPAddress.TryParse(uri.DnsSafeHost, out var address)
            && IPAddress.IsLoopback(address) && uri.AbsolutePath == "/" && uri.Query.Length == 0
            && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0 && uri.Port > 0,
            "El proveedor requiere una URL HTTP raíz con IP de loopback y sin credenciales.");
        var parts = model?.Split(':');
        Wire.Require(parts is { Length: 2 } && model is { Length: <= 128 }
            && parts.All(p => p.Length > 0 && p.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
            && !parts[0].EndsWith("-cloud", StringComparison.OrdinalIgnoreCase)
            && !parts[1].EndsWith("cloud", StringComparison.OrdinalIgnoreCase),
            "Use un modelo local con nombre y etiqueta explícitos, sin destino cloud.");
        Wire.Require(digest is { Length: 64 } && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            && timeoutSeconds is >= 1 and <= 300, "Huella o tiempo de proveedor inválidos.");
        _model = model;
        _digest = digest;
        _timeoutSeconds = timeoutSeconds;
        _operation = operation;
        _client = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false })
        {
            BaseAddress = uri, Timeout = Timeout.InfiniteTimeSpan
        };
    }

    internal async Task<T> RunVerifiedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));
        var token = deadline.Token;
        try
        {
            await RequireModelAsync(token).ConfigureAwait(false);
            var result = await operation(token).ConfigureAwait(false);
            await RequireModelAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return result;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new DocumentInferenceException("ProviderTimeout",_operation,$"Se agotó el tiempo de la operación de {_operation}."); }
        catch (HttpRequestException)
        { throw new DocumentInferenceException("ProviderUnavailable",_operation,$"No se pudo completar la solicitud al proveedor local de {_operation}."); }
        catch (IOException ex) when (ex is not WorkspaceWriteException)
        { throw new InvalidOperationException($"No se pudo leer la respuesta del proveedor de {_operation}."); }
        catch (JsonException)
        { throw new DocumentInferenceException("InvalidProviderResponse",_operation,$"Respuesta JSON inválida del proveedor de {_operation}."); }
    }

    private async Task RequireModelAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "api/tags");
        var reply = await SendAsync<ModelList>(request, token).ConfigureAwait(false);
        var matches = reply.Models?.Where(m => m?.Model == _model).ToList();
        if (!(matches is { Count: 1 } && matches[0].Digest == _digest
            && string.IsNullOrEmpty(matches[0].RemoteModel) && string.IsNullOrEmpty(matches[0].RemoteHost)))
            throw new DocumentInferenceException("ModelIdentityRejected",_operation,"El proveedor no declara un modelo local único con la huella fijada.");
    }

    internal async Task<T> SendAsync<T>(HttpRequestMessage request, CancellationToken token) where T : class
    {
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new DocumentInferenceException(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden ? "ProviderAccessRejected" : "ProviderHttpError",
                _operation,$"El proveedor de {_operation} devolvió HTTP {(int)response.StatusCode}.");
        Wire.Require(response.Content.Headers.ContentLength is null or <= MaxResponseBytes, $"Respuesta de {_operation} fuera de presupuesto.");
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var body = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0) break;
            Wire.Require(body.Length + count <= MaxResponseBytes, $"Respuesta de {_operation} fuera de presupuesto.");
            body.Write(buffer, 0, count);
        }
        var value = JsonSerializer.Deserialize<T>(body.GetBuffer().AsSpan(0, (int)body.Length), ResponseJson);
        Wire.Require(value is not null, $"Respuesta de {_operation} vacía.");
        return value;
    }

    public void Dispose() => _client.Dispose();

    private sealed record ModelList(ModelRow[]? Models);
    private sealed record ModelRow(string Model, string Digest,
        [property: JsonPropertyName("remote_model")] string? RemoteModel,
        [property: JsonPropertyName("remote_host")] string? RemoteHost);
}
