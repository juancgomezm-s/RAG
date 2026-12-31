using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record DocumentGenerationProfile(string Endpoint, string Model, string Digest, int TimeoutSeconds = 60,
    int MaxOutputTokens = 256, int MaxPromptUtf8Bytes = 32768)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Provider { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TraceSynthesisStages { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MultiEvidenceClaims { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DisableEvidenceReviewThinking { get; init; }

}
public enum DocumentAnswerStatus { Answered = 1, Partial, InsufficientEvidence }
public enum DocumentAnswerStyle { Extractive = 0, Synthesis }
public enum DocumentAnswerReason
{
    SelectedEvidence = 1, LimitedContext, ModelPartial, ModelAbstained, NoRetrievedEvidence,
    ContextBudgetExhausted, PromptBudgetExhausted, UnverifiedSynthesis
}
public sealed record DocumentClaimEvidence(string Citation, string Quote);
public sealed record DocumentAnswerClaim(string Text, string Citation, string Quote)
{
    [JsonIgnore]
    internal DocumentPdfLiteralBinding.Binding? PdfSourceBinding { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DocumentClaimEvidence>? Evidence { get; init; }
}
public sealed record DocumentAnswerGeneration(string Model, string Digest, string PromptSha256, string InputSha256)
{
    [JsonIgnore]
    internal DocumentSynthesisTrace? SynthesisTrace { get; init; }
    [JsonIgnore]
    internal DocumentGroundingBudgetRecovery? GroundingBudgetRecovery { get; init; }
}
public sealed record DocumentAnswerGeneratorIdentity(string Model, string Digest, string PromptSha256,
    int TimeoutSeconds, int MaxOutputTokens, int MaxPromptUtf8Bytes);
public sealed record DocumentAnswerScope(bool RankingLimited, bool PartialCorpus, int ContextOmissions,
    int PromptOmissions, int PromptUtf8Bytes, int MaxPromptUtf8Bytes, List<string> PromptEvidenceIds);
public sealed record DocumentAnswerReport(string Version, string Question, string IndexSha256, string ContextRequestSha256,
    DocumentAnswerStatus Status, DocumentAnswerReason Reason, bool ContextLimited, string Answer,
    DocumentAnswerGeneration? Generation, List<DocumentContextCitation> Citations)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentAnswerScope? Scope { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentSynthesisTrace? SynthesisTrace { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DocumentAnswerClaim>? Claims { get; init; }
    /// <summary>What was asked about, when no passage says it with that word: the answer, if any, goes by its meaning.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AbsentSubject { get; init; }
    /// <summary>The name in the question when it is the passages about it that do not say <see cref="AbsentSubject"/>; other documents may.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AbsentFrom { get; init; }
    /// <summary>The unit whose price was asked for, when the cited passages give a price but not for that unit.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UnpricedUnit { get; init; }
}
