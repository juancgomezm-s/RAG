using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed class OllamaDocumentGeneration : DocumentGeneration
{
    public OllamaDocumentGeneration(DocumentGenerationProfile profile, HttpMessageHandler? transport = null,
        DocumentAnswerStyle style = DocumentAnswerStyle.Extractive)
        : base(profile, style, () => CreateTransport(profile, transport)) { }

    private static ChatTransport CreateTransport(DocumentGenerationProfile profile, HttpMessageHandler? transport)
    {
        Wire.Require(profile.Provider is null or "ollama", "El perfil no pertenece al proveedor Ollama.");
        return new(profile, transport);
    }

    private sealed class ChatTransport(DocumentGenerationProfile profile, HttpMessageHandler? transport) : IDocumentChatTransport
    {
        private readonly OllamaLocalClient _client = new(profile.Endpoint, profile.Model, profile.Digest,
            profile.TimeoutSeconds, "respuesta documental", transport);

        public Task<T> RunAsync<T>(Func<DocumentChat, CancellationToken, Task<T>> operation, CancellationToken cancellation) =>
            _client.RunVerifiedAsync(token => operation(ChatAsync, token), cancellation);

        private async Task<string> ChatAsync(string instructions, string input, JsonElement format, CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/chat")
            {
                Content = JsonContent.Create(new
                {
                    model = profile.Model, stream = false, think = false, format,
                    messages = new[] { new { role = "system", content = instructions }, new { role = "user", content = input } },
                    options = new { temperature = 0, num_predict = profile.MaxOutputTokens }
                })
            };
            var response = await _client.SendAsync<ChatReply>(request, token).ConfigureAwait(false);
            var message = response.Message;
            if (!(response.Model == profile.Model && response.Done && response.DoneReason == "stop"
                && message is { Role: "assistant", Content.Length: >= 1 and <= 4096 }
                && (message.ToolCalls.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                    || message.ToolCalls.ValueKind == JsonValueKind.Array && message.ToolCalls.GetArrayLength() == 0)))
                throw new DocumentInferenceException("GenerationRejected","respuesta documental","La generación devolvió una respuesta incompleta, de otro modelo o con una acción no admitida.")
                {
                    Unfinished = response.Model == profile.Model && response.Done && response.DoneReason == "length"
                        && message is { Role: "assistant", Content.Length: >= 1 and <= 16384 } ? message.Content : null
                };
            return message.Content;
        }

        public void Dispose() => _client.Dispose();
    }

    private sealed record ChatReply(string Model, bool Done, [property: JsonPropertyName("done_reason")] string? DoneReason, ChatMessage? Message);
    private sealed record ChatMessage(string Role, string Content, [property: JsonPropertyName("tool_calls")] JsonElement ToolCalls);
}
