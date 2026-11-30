using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;

namespace Rag.Core;

public sealed record InferenceProbeResult(bool Ok, string Provider, string Model, string Summary, long ElapsedMs,
    int? Dimensions = null, DocumentInferenceStatus? Status = null, DocumentVectorSpace? Space = null);

/// <summary>
/// Tests a profile before it is applied. Embeddings: one real vector. Generation: a minimal structured call for
/// openai-compatible and ollama; supervised OmniIk is validated only (its runtime starts on first use).
/// </summary>
public sealed partial class DocumentInferenceProviders
{
    private const string ProbeText = "prueba de conexión del RAG";

    public async Task<InferenceProbeResult> ProbeEmbeddingsAsync(string json, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        var configuration = ReadEmbeddings(json);
        var status = configuration.Status;
        try
        {
            using var embeddings = configuration.Create();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            deadline.CancelAfter(TimeSpan.FromSeconds(Math.Min(300, configuration.TimeoutSeconds + 30)));
            var batch = await DocumentEmbeddingRouting.EmbedAsync(embeddings, [ProbeText], query: true, expected: null, deadline.Token).ConfigureAwait(false);
            var vector = batch.Vectors.Single();
            return new(true, status.Provider, status.Model,
                $"Vector de {vector.Length} dimensiones en {watch.ElapsedMilliseconds} ms.", watch.ElapsedMilliseconds, vector.Length, configuration.Status, batch.Space);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or HttpRequestException or IOException
            or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return new(false, status.Provider, status.Model, ex.Message, watch.ElapsedMilliseconds, Status: status);
        }
    }

    public async Task<InferenceProbeResult> ProbeGenerationAsync(string json, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        var configuration = ReadGeneration(json);
        var status = configuration.Status;
        var provider = Provider(json);
        if (provider is "omniik")
            return new(true, status.Provider, status.Model,
                "Perfil OmniIk válido. El motor supervisado se inicia y verifica en la primera consulta; no se arrancó para la prueba.",
                watch.ElapsedMilliseconds, Status: status);
        using var schema = JsonDocument.Parse("""{"type":"object","required":["ok"],"additionalProperties":false,"properties":{"ok":{"type":"boolean"}}}""");
        const string instructions = "Responde únicamente con el JSON {\"ok\": true}.";
        try
        {
            string content;
            if (provider == OpenAiCompatibleProvider)
            {
                var profile = Wire.Decode<OpenAiCompatibleGenerationProfile>(json);
                var endpoint = OpenAiCompatibleClient.ValidateEndpoint(profile.Endpoint, profile.Remote, ResolveVariable);
                using var transport = new OpenAiCompatibleChatTransport(profile, endpoint, ResolveVariable, OpenAiTransport()); // same output budget as real use (reasoning models need it)
                content = await transport.RunAsync((chat, token) => chat(instructions, "{}", schema.RootElement, token), cancellation).ConfigureAwait(false);
            }
            else
            {
                var profile = Wire.Decode<DocumentGenerationProfile>(json);
                using var client = new OllamaLocalClient(profile.Endpoint, profile.Model, profile.Digest, profile.TimeoutSeconds, "prueba de generación", null);
                content = await client.RunVerifiedAsync(async token =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
                    {
                        Content = JsonContent.Create(new
                        {
                            model = profile.Model, stream = false, think = false, format = schema.RootElement,
                            messages = new[] { new { role = "system", content = instructions }, new { role = "user", content = "{}" } },
                            options = new { temperature = 0, num_predict = profile.MaxOutputTokens }
                        })
                    };
                    var reply = await client.SendAsync<ProbeChatReply>(request, token).ConfigureAwait(false);
                    return reply.Message?.Content ?? "";
                }, cancellation).ConfigureAwait(false);
            }
            using var parsed = JsonDocument.Parse(content);
            var ok = parsed.RootElement.ValueKind == JsonValueKind.Object && parsed.RootElement.TryGetProperty("ok", out var value)
                && value.ValueKind is JsonValueKind.True or JsonValueKind.False;
            return new(ok, status.Provider, status.Model, ok
                ? $"Generación estructurada correcta en {watch.ElapsedMilliseconds} ms."
                : "El servicio respondió, pero no con el JSON del esquema pedido.", watch.ElapsedMilliseconds, Status: status);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or HttpRequestException or IOException or JsonException
            or OperationCanceledException && !cancellation.IsCancellationRequested)
        {
            return new(false, status.Provider, status.Model, ex is JsonException ? "La respuesta no es JSON válido." : ex.Message,
                watch.ElapsedMilliseconds, Status: status);
        }
    }

    private sealed record ProbeChatReply(ProbeChatMessage? Message);
    private sealed record ProbeChatMessage(string Role, string Content);
}
