using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record DocumentAnswerBenchmarkCriteria(double MinMeanAnswerCitationRecall, double MinNoEvidenceAbstention,
    bool RequireAllExceptions = false);
public sealed record DocumentAnswerBenchmarkSpec(DocumentEmbeddingBenchmarkSpec Reference,
    DocumentHybridMode Mode, DocumentAnswerBenchmarkCriteria? Criteria = null);
public sealed record DocumentAnswerBenchmarkProtocol(string Version, string Sha256, string IndexSha256,
    DocumentVectorSpace EmbeddingSpace, DocumentAnswerGeneratorIdentity Generator, DocumentAnswerBenchmarkSpec Spec,
    List<List<DocumentBenchmarkTarget>> Targets);

public enum DocumentAnswerBenchmarkOutcome { Completed = 1, EmbeddingFailed, GenerationFailed }
public sealed record DocumentAnswerBenchmarkEvidence(DocumentBenchmarkTarget Target, bool Recovered, bool InContext, bool Cited)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? InPrompt { get; init; }
}
public sealed record DocumentAnswerBenchmarkCase(string Key, DocumentAnswerBenchmarkOutcome Outcome,
    DocumentBenchmarkModeResult? Retrieval, DocumentAnswerReport? Answer,
    List<DocumentAnswerBenchmarkEvidence> Evidence, List<string> CitedOutsideReference, double? AnswerCitationRecall);
public sealed record DocumentAnswerBenchmarkSummary(int Answerable, int WithoutEvidence, int Failed, int CorrectAbstentions,
    int UnexpectedAbstentions, int WithoutEvidenceAnswered, double? MeanAnswerCitationRecall, double? NoEvidenceAbstentionRate,
    int ExpectedExceptions, int CitedExceptions, bool? MeetsCriteria);
public sealed record DocumentAnswerBenchmarkReport(DocumentAnswerBenchmarkProtocol Protocol, List<DocumentAnswerBenchmarkCase> Cases,
    DocumentAnswerBenchmarkSummary Summary);
