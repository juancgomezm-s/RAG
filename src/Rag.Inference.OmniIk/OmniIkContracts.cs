using System.Net;
using System.Text.Json;

namespace Rag.Inference.OmniIk;

/// <summary>One process-environment value captured for a verified backend/device inventory.</summary>
public sealed record OmniIkEnvironmentVariableSnapshot(string Name, bool WasSet, string? Value);

/// <summary>
/// Exact backend-specific environment observed while mapping a stable device identity to the
/// native selector. Presence is explicit so an unset variable cannot be confused with an empty one.
/// </summary>
public sealed record OmniIkBackendEnvironmentSnapshot(IReadOnlyList<OmniIkEnvironmentVariableSnapshot> Variables);

/// <summary>A single, profile-selected model invocation for embedding input text.</summary>
public sealed record OmniIkEmbeddingRequest(string Model, IReadOnlyList<string> Inputs);

/// <summary>Embeddings returned in request order, with their server-declared indices.</summary>
public sealed record OmniIkEmbeddingResponse(
    string Model,
    IReadOnlyList<OmniIkEmbeddingVector> Embeddings,
    int Dimensions,
    OmniIkTokenUsage? Usage = null);

public sealed record OmniIkEmbeddingVector(int Index, IReadOnlyList<float> Values);

/// <summary>A non-streaming chat-completion request. The default output cap is 1024 tokens.</summary>
public sealed record OmniIkChatRequest(
    string Model,
    IReadOnlyList<OmniIkChatMessage> Messages,
    int MaxTokens = 1024,
    double? Temperature = null,
    bool? EnableThinking = null,
    OmniIkJsonSchemaResponseFormat? JsonSchema = null);

/// <summary>
/// A non-empty JSON Schema applied by the pinned server's native JSON-schema-to-grammar path.
/// The converter supports a documented subset of JSON Schema; callers should validate important
/// application invariants after parsing the returned JSON as well.
/// </summary>
public sealed record OmniIkJsonSchemaResponseFormat(JsonElement Schema);

public sealed record OmniIkChatMessage(OmniIkChatRole Role, string Content);

public enum OmniIkChatRole
{
    System,
    User,
    Assistant
}

/// <summary>The sole completion choice; finish_reason is kept verbatim for callers to inspect.</summary>
public sealed record OmniIkChatResponse(
    string Id,
    string Model,
    OmniIkChatMessage Message,
    string FinishReason,
    OmniIkTokenUsage? Usage = null,
    OmniIkChatPreflight? Preflight = null);

/// <summary>Sanitized completion metadata. It never contains the completion text.</summary>
public sealed record OmniIkChatObservation(
    string FinishReason,
    int? PromptTokens,
    int? CompletionTokens,
    int? TotalTokens,
    int ContentUtf8Bytes,
    string ContentSha256,
    bool JsonValid,
    string? RootKind,
    int? CandidateCount,
    int LeadingWhitespaceCount,
    int TrailingWhitespaceCount);

/// <summary>The server-tokenized prompt and reserved completion budget for a chat request.</summary>
public sealed record OmniIkChatPreflight(int PromptTokens, int ReservedOutputTokens, int ContextTokenLimit)
{
    public int RemainingContextTokens => ContextTokenLimit - PromptTokens;
}

public sealed record OmniIkTokenUsage(int? PromptTokens, int? CompletionTokens, int? TotalTokens);

public sealed record OmniIkApiClientOptions
{
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(15);
    public int MaxRequestBodyBytes { get; init; } = OmniIkApiClient.DefaultMaxJsonBodyBytes;
    public int MaxResponseBodyBytes { get; init; } = OmniIkApiClient.DefaultMaxJsonBodyBytes;
    /// <summary>Per-slot context from the matching verified runtime lease; required for generation.</summary>
    public int? ContextTokenLimit { get; init; }
    /// <summary>Optional callback for sanitized chat completion metadata only.</summary>
    public Action<OmniIkChatObservation>? ChatObservation { get; init; }
}

/// <summary>Base exception for sanitized errors reported by the OmniIk HTTP client.</summary>
public class OmniIkApiException : Exception
{
    public OmniIkApiException(string message) : base(message) { }

    public OmniIkApiException(string message, Exception innerException) : base(message, innerException) { }
}

public sealed class OmniIkApiTimeoutException : OmniIkApiException
{
    public OmniIkApiTimeoutException(string operation)
        : base($"OmniIk {operation} exceeded its configured request timeout.") { }
}

public sealed class OmniIkApiTransportException : OmniIkApiException
{
    public OmniIkApiTransportException(string operation, Exception innerException)
        : base($"OmniIk {operation} could not reach the local inference server.", innerException) { }
}

public sealed class OmniIkApiHttpException : OmniIkApiException
{
    public OmniIkApiHttpException(string operation, HttpStatusCode statusCode)
        : base($"OmniIk {operation} returned HTTP {(int)statusCode}.")
    {
        StatusCode = statusCode;
    }

    public HttpStatusCode StatusCode { get; }
}

public sealed class OmniIkApiProtocolException : OmniIkApiException
{
    public OmniIkApiProtocolException(string operation, string reason)
        : base($"OmniIk {operation} returned an incompatible response: {reason}") { }

    public OmniIkApiProtocolException(string operation, string reason, string outputCode,
        string? outputSha256)
        : base($"OmniIk {operation} returned an incompatible response: {reason}")
    {
        if (outputCode is not ("INCOMPLETE_MODEL_OUTPUT" or "INVALID_MODEL_RESPONSE" or "OUTPUT_BUDGET_EXCEEDED"))
            throw new ArgumentOutOfRangeException(nameof(outputCode));
        if (outputSha256 is not null && (outputSha256.Length != 64 || outputSha256.Any(ch => !Uri.IsHexDigit(ch))))
            throw new ArgumentException("Invalid output digest.", nameof(outputSha256));
        OutputCode = outputCode;
        OutputSha256 = outputSha256?.ToLowerInvariant();
    }

    public string? OutputCode { get; }
    public string? OutputSha256 { get; }
}

public sealed class OmniIkApiContextLimitException : OmniIkApiException
{
    public OmniIkApiContextLimitException(int promptTokens, int reservedOutputTokens, int contextTokenLimit)
        : base($"The rendered prompt ({promptTokens} tokens) plus the reserved output ({reservedOutputTokens} tokens) does not fit the verified per-slot context ({contextTokenLimit} tokens).")
    {
        PromptTokens = promptTokens;
        ReservedOutputTokens = reservedOutputTokens;
        ContextTokenLimit = contextTokenLimit;
    }

    public int PromptTokens { get; }
    public int ReservedOutputTokens { get; }
    public int ContextTokenLimit { get; }
}

public sealed class OmniIkApiTemplateControlException : OmniIkApiException
{
    public OmniIkApiTemplateControlException(string control)
        : base($"The selected chat template did not demonstrably apply the requested '{control}' control to this rendered prompt.") { }
}
