using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

/// <summary>
/// Embeddings profile for any service that implements the OpenAI-compatible routes /v1/models and /v1/embeddings
/// (an already running OmniIk/llama-server, Ollama's /v1, vLLM, LM Studio, or a hosted API).
/// ModelRevision is declared by the administrator and pins the vector space: change it whenever the weights change.
/// </summary>
public sealed record OpenAiCompatibleEmbeddingProfile(string Provider, string Endpoint, string Model, string ModelRevision,
    int Dimensions, int BatchSize = 16, int TimeoutSeconds = 120, string DocumentPrefix = "", string QueryPrefix = "",
    string? ApiKeyVariable = null, bool Remote = false, bool VerifyModel = true, bool SendDimensions = false);

/// <summary>Generation profile for OpenAI-compatible /v1/chat/completions with structured (JSON) output.</summary>
public sealed record OpenAiCompatibleGenerationProfile(string Provider, string Endpoint, string Model, string ModelRevision,
    int TimeoutSeconds = 240, int MaxOutputTokens = 512, int MaxPromptUtf8Bytes = 12288, string StructuredOutput = "json_schema",
    string? ApiKeyVariable = null, bool Remote = false, bool VerifyModel = true, bool VerifyResponseModel = true)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TraceSynthesisStages { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MultiEvidenceClaims { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisableEvidenceReviewThinking { get; init; }

}

public sealed partial class DocumentInferenceProviders
{
    public const string OpenAiCompatibleProvider = "openai-compatible";
    /// <summary>Process-level switch for non-loopback inference endpoints (policy R12: explicit, never a silent fallback).</summary>
    public const string AllowRemoteVariable = "RAG_INFERENCE_ALLOW_REMOTE";

    /// <summary>Resolves environment variables (API keys, remote switch). Replaceable in tests.</summary>
    internal Func<string, string?> ResolveVariable { get; init; } = System.Environment.GetEnvironmentVariable;
    /// <summary>HTTP transport for OpenAI-compatible endpoints. Replaceable in tests.</summary>
    internal Func<HttpMessageHandler?> OpenAiTransport { get; init; } = () => null;

    private DocumentEmbeddingConfiguration ReadOpenAiCompatibleEmbeddings(string json)
    {
        var profile = Wire.Decode<OpenAiCompatibleEmbeddingProfile>(json);
        Wire.Require(profile.Provider == OpenAiCompatibleProvider, "Proveedor de inferencia inesperado.");
        Wire.Require(profile.Dimensions is >= 1 and <= 4096 && profile.BatchSize is >= 1 and <= 128,
            "Dimensión (1-4096) o lote (1-128) de embeddings inválidos.");
        Wire.Require(Encoding.UTF8.GetByteCount(profile.DocumentPrefix ?? "") <= 4096 && Encoding.UTF8.GetByteCount(profile.QueryPrefix ?? "") <= 4096,
            "Los prefijos de documento y consulta admiten hasta 4 KiB.");
        var endpoint = OpenAiCompatibleClient.ValidateEndpoint(profile.Endpoint, profile.Remote, ResolveVariable);
        OpenAiCompatibleClient.ValidateIdentity(profile.Model, profile.ModelRevision, profile.TimeoutSeconds);
        _ = OpenAiCompatibleClient.ResolveKey(profile.ApiKeyVariable, ResolveVariable);
        var revision = Wire.Id("openai-compatible-embeddings/1", profile.Model, profile.ModelRevision, Wire.Encode(new
        {
            profile.Dimensions, DocumentPrefix = profile.DocumentPrefix ?? "", QueryPrefix = profile.QueryPrefix ?? ""
        }));
        var space = new DocumentVectorSpace(profile.Model, revision, profile.Dimensions);
        var status = OpenAiCompatibleClient.Status(profile.Model, revision, endpoint, profile.Remote, profile.ModelRevision);
        return new(space, profile.TimeoutSeconds,
            () => new OpenAiCompatibleEmbeddings(profile, space, endpoint, ResolveVariable, OpenAiTransport()), () => status);
    }

    private DocumentGenerationConfiguration ReadOpenAiCompatibleGeneration(string json)
    {
        var profile = Wire.Decode<OpenAiCompatibleGenerationProfile>(json);
        Wire.Require(profile.Provider == OpenAiCompatibleProvider, "Proveedor de inferencia inesperado.");
        Wire.Require(profile.MaxOutputTokens is >= 32 and <= 2048 && profile.MaxPromptUtf8Bytes is >= 1024 and <= 65536,
            "Presupuesto de generación inválido (salida 32-2048 tokens, entrada 1-64 KiB).");
        Wire.Require(profile.StructuredOutput is "json_schema" or "json_object",
            "structuredOutput admite json_schema (recomendado) o json_object.");
        var endpoint = OpenAiCompatibleClient.ValidateEndpoint(profile.Endpoint, profile.Remote, ResolveVariable);
        Wire.Require(!profile.DisableEvidenceReviewThinking || (profile.MultiEvidenceClaims && !profile.Remote && endpoint.IsLoopback),
            "disableEvidenceReviewThinking requiere multi-evidencia y servidor local con apply-template compatible.");
        OpenAiCompatibleClient.ValidateIdentity(profile.Model, profile.ModelRevision, profile.TimeoutSeconds);
        _ = OpenAiCompatibleClient.ResolveKey(profile.ApiKeyVariable, ResolveVariable);
        var fingerprint = Wire.Id("openai-compatible-generation/1", profile.Model, profile.ModelRevision);
        var generation = new DocumentGenerationProfile(endpoint.AbsoluteUri, profile.Model, fingerprint, profile.TimeoutSeconds,
            profile.MaxOutputTokens, profile.MaxPromptUtf8Bytes) { Provider = OpenAiCompatibleProvider, TraceSynthesisStages = profile.TraceSynthesisStages, MultiEvidenceClaims = profile.MultiEvidenceClaims, DisableEvidenceReviewThinking = profile.DisableEvidenceReviewThinking };
        var status = OpenAiCompatibleClient.Status(profile.Model, fingerprint, endpoint, profile.Remote, profile.ModelRevision);
        var environment = ResolveVariable;
        var transport = OpenAiTransport;
        return new(style => new DocumentGeneration(generation, style,
            () => new OpenAiCompatibleChatTransport(profile, endpoint, environment, transport())), () => status);
    }
}

/// <summary>Bounded client for OpenAI-compatible routes. No redirects, no cookies, no proxy; keys only in memory.</summary>
internal sealed class OpenAiCompatibleClient : IDisposable
{
    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _client;
    private readonly string _model;
    private readonly bool _verifyModel;
    private readonly int _timeoutSeconds;
    private readonly string _operation;

    internal OpenAiCompatibleClient(Uri endpoint, string model, string? apiKeyVariable, Func<string, string?> environment,
        bool verifyModel, int timeoutSeconds, string operation, HttpMessageHandler? transport)
    {
        _model = model;
        _verifyModel = verifyModel;
        _timeoutSeconds = timeoutSeconds;
        _operation = operation;
        _client = new HttpClient(transport ?? new HttpClientHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        }, disposeHandler: transport is null) { BaseAddress = endpoint, Timeout = Timeout.InfiniteTimeSpan };
        _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        if (ResolveKey(apiKeyVariable, environment) is { } key)
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    internal static Uri ValidateEndpoint(string? value, bool remote, Func<string, string?> environment)
    {
        Wire.Require(value is { Length: >= 8 and <= 300 } && Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0,
            "El endpoint debe ser una URL http(s) absoluta, sin credenciales, consulta ni fragmento.");
        var parsed = new Uri(value!);
        var path = parsed.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/v1", StringComparison.Ordinal)) path = path[..^3];
        var normalized = new Uri(parsed.GetLeftPart(UriPartial.Authority) + path + "/");
        var loopback = parsed.IsLoopback;
        if (loopback)
        {
            Wire.Require(!remote, "El endpoint es local (loopback); quita \"remote\": true del perfil.");
            return normalized;
        }
        Wire.Require(remote, "El endpoint no es local. Para usar un servicio remoto declara \"remote\": true en el perfil (política local/nube explícita).");
        Wire.Require(parsed.Scheme == Uri.UriSchemeHttps, "Un servicio de inferencia remoto requiere https.");
        Wire.Require(string.Equals(environment(DocumentInferenceProviders.AllowRemoteVariable), "true", StringComparison.OrdinalIgnoreCase),
            $"La inferencia remota está deshabilitada en este proceso. Defínela explícitamente con {DocumentInferenceProviders.AllowRemoteVariable}=true; no hay respaldo automático.");
        return normalized;
    }

    internal static void ValidateIdentity(string? model, string? revision, int timeoutSeconds)
    {
        Wire.Require(model is { Length: >= 1 and <= 200 } && !model.Any(char.IsControl) && model.Trim() == model,
            "Indica el nombre exacto del modelo en el servicio.");
        Wire.Require(revision is { Length: >= 4 and <= 200 } && !revision.Any(char.IsControl),
            "Indica modelRevision (por ejemplo la huella SHA-256 del modelo o su versión publicada); fija el espacio vectorial y la identidad del generador.");
        Wire.Require(timeoutSeconds is >= 1 and <= 900, "El tiempo límite debe estar entre 1 y 900 s.");
    }

    internal static string? ResolveKey(string? variable, Func<string, string?> environment)
    {
        if (variable is null) return null;
        Wire.Require(variable.Length is >= 1 and <= 64 && variable.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) || c == '_')
            && !char.IsAsciiDigit(variable[0]), "apiKeyVariable debe ser el NOMBRE de una variable de entorno (A-Z, 0-9, _), nunca la clave.");
        var value = environment(variable);
        Wire.Require(!string.IsNullOrWhiteSpace(value), $"La variable de entorno {variable} no está definida en este proceso.");
        return value;
    }

    internal static DocumentInferenceStatus Status(string model, string fingerprint, Uri endpoint, bool remote, string revision) =>
        new(DocumentInferenceProviders.OpenAiCompatibleProvider, model, fingerprint, "VerifiedOnUse", revision)
        {
            Backend = remote ? "Remoto" : "Local", Device = endpoint.GetLeftPart(UriPartial.Authority),
            RoutingReason = remote ? "Servicio remoto habilitado explícitamente por perfil y proceso." : "Servicio local (loopback)."
        };

    internal async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));
        try
        {
            if (_verifyModel) await RequireModelAsync(deadline.Token).ConfigureAwait(false);
            return await operation(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellation.IsCancellationRequested)
        { throw new DocumentOperationTimeoutException($"Se agotó el tiempo de la operación de {_operation}."); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new InvalidOperationException($"Se agotó el tiempo de la operación de {_operation}."); }
        catch (HttpRequestException)
        { throw new InvalidOperationException($"No se pudo conectar con el servicio de {_operation}."); }
        catch (JsonException)
        { throw new InvalidOperationException($"Respuesta JSON inválida del servicio de {_operation}."); }
    }

    private async Task RequireModelAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "v1/models");
        using var models = await SendAsync(request, token).ConfigureAwait(false);
        var ids = models.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array
            ? data.EnumerateArray().Select(m => m.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null).ToList()
            : [];
        Wire.Require(ids.Contains(_model, StringComparer.Ordinal),
            $"El servicio no anuncia el modelo «{_model}» en /v1/models. Revisa el nombre o desactiva verifyModel si el servicio no lista modelos.");
    }

    internal async Task<JsonDocument> PostAsync(string path, object body, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };
        return await SendAsync(request, token).ConfigureAwait(false);
    }

    private async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        var status = (int)response.StatusCode;
        Wire.Require(status is not (401 or 403), $"El servicio de {_operation} rechazó la credencial (HTTP {status}).");
        Wire.Require(status != 404, $"El servicio de {_operation} no implementa {request.RequestUri} (HTTP 404); ¿es compatible con OpenAI?");
        Wire.Require(status is >= 200 and < 300, $"El servicio de {_operation} devolvió HTTP {status}.");
        Wire.Require(response.Content.Headers.ContentLength is null or <= MaxResponseBytes, $"Respuesta de {_operation} fuera de presupuesto.");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var copy = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var count = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            Wire.Require(copy.Length + count <= MaxResponseBytes, $"Respuesta de {_operation} fuera de presupuesto.");
            copy.Write(buffer, 0, count);
        }
        return JsonDocument.Parse(copy.ToArray(), new JsonDocumentOptions { MaxDepth = 64 });
    }

    public void Dispose() => _client.Dispose();
}

internal sealed class OpenAiCompatibleEmbeddings : IDocumentEmbeddings
{
    private readonly OpenAiCompatibleEmbeddingProfile _profile;
    private readonly OpenAiCompatibleClient _client;
    public DocumentVectorSpace Space { get; }

    internal OpenAiCompatibleEmbeddings(OpenAiCompatibleEmbeddingProfile profile, DocumentVectorSpace space, Uri endpoint,
        Func<string, string?> environment, HttpMessageHandler? transport)
    {
        _profile = profile;
        Space = space;
        _client = new(endpoint, profile.Model, profile.ApiKeyVariable, environment, profile.VerifyModel, profile.TimeoutSeconds,
            "embeddings", transport);
    }

    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) =>
        EmbedAsync(texts, _profile.DocumentPrefix ?? "", cancellation);

    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) =>
        EmbedAsync(texts, _profile.QueryPrefix ?? "", cancellation);

    private async Task<List<double[]>> EmbedAsync(IReadOnlyList<string> texts, string prefix, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (texts.Count == 0) return [];
        return await _client.RunAsync(async token =>
        {
            var vectors = new List<double[]>(texts.Count);
            foreach (var batch in texts.Chunk(_profile.BatchSize))
            {
                var input = batch.Select(text => prefix + text).ToArray();
                using var reply = await _client.PostAsync("v1/embeddings", _profile.SendDimensions
                    ? new { model = _profile.Model, input, encoding_format = "float", dimensions = _profile.Dimensions }
                    : new { model = _profile.Model, input, encoding_format = "float" } as object, token).ConfigureAwait(false);
                var root = reply.RootElement;
                Wire.Require(root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == batch.Length,
                    "El servicio devolvió una cantidad de vectores distinta de la solicitada.");
                var ordered = new double[batch.Length][];
                foreach (var item in data.EnumerateArray())
                {
                    var index = item.TryGetProperty("index", out var i) && i.TryGetInt32(out var n) ? n : -1;
                    if (!(index >= 0 && index < batch.Length && ordered[index] is null
                        && item.TryGetProperty("embedding", out var embedding) && embedding.ValueKind == JsonValueKind.Array))
                        throw new InvalidOperationException("El servicio devolvió índices de vectores ausentes o repetidos (¿encoding_format float no admitido?).");
                    var values = embedding.EnumerateArray().Select(v => v.GetDouble()).ToArray();
                    Wire.Require(values.Length == Space.Dimensions,
                        $"El servicio devolvió vectores de {values.Length} dimensiones y el perfil declara {Space.Dimensions}.");
                    Workspace.ValidateHybridVector(values, Space.Dimensions);
                    ordered[index] = values;
                }
                vectors.AddRange(ordered);
            }
            return vectors;
        }, cancellation).ConfigureAwait(false);
    }

    public void Dispose() => _client.Dispose();
}

internal sealed class OpenAiCompatibleChatTransport : IEvidenceReviewChatTransport
{
    private readonly OpenAiCompatibleGenerationProfile _profile;
    private readonly OpenAiCompatibleClient _client;

    internal OpenAiCompatibleChatTransport(OpenAiCompatibleGenerationProfile profile, Uri endpoint,
        Func<string, string?> environment, HttpMessageHandler? transport)
    {
        _profile = profile;
        _client = new(endpoint, profile.Model, profile.ApiKeyVariable, environment, profile.VerifyModel, profile.TimeoutSeconds,
            "respuesta documental", transport);
    }

    public Task<T> RunAsync<T>(Func<DocumentChat, CancellationToken, Task<T>> operation, CancellationToken cancellation) =>
        _client.RunAsync(token => operation(ChatAsync, token), cancellation);

    public Task<T> RunWithEvidenceReviewAsync<T>(Func<DocumentChat, DocumentChat, CancellationToken, Task<T>> operation, CancellationToken cancellation) =>
        _client.RunAsync(async token =>
        {
            Wire.Require(_profile.DisableEvidenceReviewThinking, "La politica de revision no esta habilitada.");
            async Task<string> Template(bool enabled)
            {
                using var reply = await _client.PostAsync("apply-template", new {
                    model = _profile.Model,
                    messages = new[] { new { role = "user", content = "Synthetic capability check." } },
                    chat_template_kwargs = new { enable_thinking = enabled }
                }, token).ConfigureAwait(false);
                Wire.Require(reply.RootElement.TryGetProperty("prompt", out var p) && p.ValueKind == JsonValueKind.String,
                    "El servidor no acredita disableEvidenceReviewThinking mediante apply-template.");
                return p.GetString()!;
            }
            var enabled = await Template(true).ConfigureAwait(false);
            var disabled = await Template(false).ConfigureAwait(false);
            Wire.Require(enabled.TrimEnd().EndsWith("<think>", StringComparison.Ordinal)
                && disabled.TrimEnd().EndsWith("</think>", StringComparison.Ordinal) && enabled != disabled,
                "El servidor no acredita control thinking por solicitud; no se genera respuesta.");
            return await operation(ChatAsync, ReviewChatAsync, token).ConfigureAwait(false);
        }, cancellation);

    private Task<string> ChatAsync(string instructions, string input, JsonElement format, CancellationToken token) =>
        SendChatAsync(instructions, input, format, false, token);
    private Task<string> ReviewChatAsync(string instructions, string input, JsonElement format, CancellationToken token) =>
        SendChatAsync(instructions, input, format, true, token);
    private async Task<string> SendChatAsync(string instructions, string input, JsonElement format, bool disableThinking, CancellationToken token)
    {
        // json_schema constrains decoding where supported; json_object relies on the schema embedded in the instructions.
        var system = _profile.StructuredOutput == "json_schema" ? instructions
            : instructions + "\n\nDevuelve solo un objeto JSON que cumpla este esquema: " + format.GetRawText();
        object responseFormat = _profile.StructuredOutput == "json_schema"
            ? new { type = "json_schema", json_schema = new { name = "respuesta", strict = true, schema = format } }
            : new { type = "json_object" };
        var body = new Dictionary<string, object> {
            ["model"] = _profile.Model, ["stream"] = false, ["temperature"] = 0, ["max_tokens"] = _profile.MaxOutputTokens,
            ["messages"] = new[] { new { role = "system", content = system }, new { role = "user", content = input } },
            ["response_format"] = responseFormat
        };
        if (disableThinking) body["chat_template_kwargs"] = new { enable_thinking = false };
        using var reply = await _client.PostAsync("v1/chat/completions", body, token).ConfigureAwait(false);
        var root = reply.RootElement;
        if (_profile.VerifyResponseModel)
            Wire.Require(root.TryGetProperty("model", out var model) && model.GetString() == _profile.Model,
                "La respuesta proviene de otro modelo (desactiva verifyResponseModel si el servicio informa un alias).");
        Wire.Require(root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() == 1,
            "La respuesta no contiene exactamente una opción.");
        var choice = choices[0];
        var finish = choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;
        if (finish == "length" && _profile.MultiEvidenceClaims && _profile.TraceSynthesisStages)
            throw new DocumentOutputLimitException(DocumentProviderTokenUsage.Read(root));
        if (finish == "length" && choice.TryGetProperty("message", out var cut) && cut.ValueKind == JsonValueKind.Object
            && cut.TryGetProperty("content", out var written) && written.ValueKind == JsonValueKind.String && written.GetString() is { Length: >= 1 and <= 16384 } unfinished)
            throw new DocumentInferenceException("GenerationRejected", "respuesta documental", "La generación se cortó por longitud; aumenta maxOutputTokens.") { Unfinished = unfinished };
        Wire.Require(finish == "stop", finish == "length"
            ? "La generación se cortó por longitud; aumenta maxOutputTokens."
            : $"La generación terminó de forma no admitida ({finish ?? "sin motivo"}).");
        if (!(choice.TryGetProperty("message", out var message) && message.TryGetProperty("role", out var role) && role.GetString() == "assistant"
            && message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            && content.GetString() is { Length: >= 1 and <= 16384 }
            && !(message.TryGetProperty("tool_calls", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0)))
            throw new InvalidOperationException("La generación devolvió una respuesta vacía, demasiado larga o con una acción no admitida.");
        return content.GetString()!;
    }

    public void Dispose() => _client.Dispose();
}
