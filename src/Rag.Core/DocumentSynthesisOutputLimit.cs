using System.Text.Json;
namespace Rag.Core;

// Only aggregate numeric counters explicitly reported by provider, not independently verified.
// Missing/malformed/out-of-range fields become null; no text or nested detail is copied.
public sealed record DocumentProviderTokenUsage(long? PromptTokens, long? CompletionTokens, long? TotalTokens)
{
    public string Source => "provider-reported-unverified";
    internal static DocumentProviderTokenUsage? Read(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object) return null;
        long? ReadCounter(string name) => usage.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out var n) && n is >= 0 and <= 1000000000 ? n : null;
        var result = new DocumentProviderTokenUsage(ReadCounter("prompt_tokens"), ReadCounter("completion_tokens"), ReadCounter("total_tokens"));
        return result.PromptTokens is null && result.CompletionTokens is null && result.TotalTokens is null ? null : result;
    }
}
public sealed record DocumentSynthesisOutputLimitDiagnostic(string Version, DocumentSynthesisTimeoutStage Stage,
    string FinishReason, int MaxOutputTokens, int StartedCalls, int CompletedCalls,
    long ElapsedMilliseconds, long ActiveStageMilliseconds, DocumentProviderTokenUsage? Usage);
public sealed class DocumentSynthesisOutputLimitException : InvalidOperationException
{
    public DocumentSynthesisOutputLimitDiagnostic Diagnostic { get; }
    internal DocumentSynthesisOutputLimitException(DocumentSynthesisOutputLimitDiagnostic diagnostic)
        : base(DocumentOutputLimitException.SafeMessage) => Diagnostic = diagnostic;
}
internal sealed class DocumentOutputLimitException(DocumentProviderTokenUsage? usage) : InvalidOperationException(SafeMessage)
{
    internal const string SafeMessage = "La generación se cortó por longitud; aumenta maxOutputTokens.";
    internal DocumentProviderTokenUsage? Usage { get; } = usage;
}
