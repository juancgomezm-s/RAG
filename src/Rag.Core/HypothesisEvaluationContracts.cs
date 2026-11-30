namespace Rag.Core;

public sealed record EvaluationDimension(string Kind, int? ReferenceCount, decimal? MinimumPrecision = null, decimal? MinimumRecall = null, int? MinimumAdjudicated = null);
public sealed record EvaluationVariant(string Key, string SystemVersion, string InstructionsSha256, string? ModelVersion);
public sealed record EvaluationProtocolSpec(string SampleKey, string ReferenceSha256, string MatchingVersion, string VisibilityDeclaration,
    List<EvaluationDimension> Dimensions, List<EvaluationVariant> Variants);
public sealed record EvaluationProtocol(string Id, string SnapshotId, string ProfileId, long Generation, long RegisteredRevision,
    DateTimeOffset CreatedUtc, string InputSha256, EvaluationProtocolSpec Spec);
public sealed record EvaluationClaim(string Id, string CandidateKey, string Dimension, string? FieldKey, bool Unknown, List<string> EvidenceIds);
public sealed record EvaluationRun(string Id, string ProtocolId, string VariantKey, string Outcome, string? PackageId, string? OutputSha256,
    DateTimeOffset RecordedUtc, string? ReasonCode, List<EvaluationClaim> Claims, long RegisteredRevision = 0);
public sealed record EvaluationJudgment(string ClaimId, string Outcome, string? ReferenceKey, string? DuplicateOfClaimId, List<string> EvidenceIds, string ReasonCode);
public sealed record EvaluationSpec(string ReviewerDeclaration, List<EvaluationJudgment> Judgments);
public sealed record EvaluationPlan(string Id, string RunId, string InputSha256, EvaluationSpec Spec, string TaskId);
public sealed record EvaluationLimits(int MaxClaims = 20000, int MaxJudgments = 40000)
{
    public void Validate() => Wire.Require(MaxClaims is >= 1 and <= 100000 && MaxJudgments is >= 1 and <= 200000, "Presupuesto de evaluación fuera de rango.");
}
public sealed record EvaluationFraction(int Numerator, int? Denominator, decimal? Value);
public sealed record EvaluationMetric(string Dimension, int Claims, int Unknown, int Pending, int CorrectSupported, int Incorrect,
    int InsufficientEvidence, int NotAdjudicable, int Duplicates, int UnmatchedCorrect, int? UnmatchedReference,
    EvaluationFraction Precision, EvaluationFraction Recall, string CriterionState);
public sealed record EvaluationMeasurement(bool Complete, int PendingClaims, List<EvaluationMetric> Metrics, List<string> Limits, string Decision);
public sealed record EvaluationResult(string Id, string TaskId, int Attempt, string PlanId, string RunId, string Version,
    DateTimeOffset CreatedUtc, EvaluationLimits Budget, EvaluationMeasurement Measurement);
public sealed record EvaluationRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled);
public sealed record EvaluationVariantView(string VariantKey, string Outcome, EvaluationRun? Run, bool Current,
    List<AblResultView<EvaluationResult>> Results, List<AblResultView<EvaluationReferenceResult>>? ReferenceResults = null);
public sealed record EvaluationComparison(EvaluationProtocol Protocol, List<EvaluationVariantView> Variants, string ScopeStatement,
    List<EvaluationReferenceRevision>? References = null);
