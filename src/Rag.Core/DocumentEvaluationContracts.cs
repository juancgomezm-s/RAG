namespace Rag.Core;

public sealed record DocumentEvaluationProtocol(string Id, string Version, string ContextResultId, long RegisteredRevision,
    DateTimeOffset CreatedUtc, EvaluationProtocolSpec Spec);
public sealed record DocumentEvaluationRun(string Id, string ProtocolId, string VariantKey, string Outcome, string? ProposalResultId,
    string? OutputSha256, string? ReasonCode, List<EvaluationClaim> Claims, long RegisteredRevision, DateTimeOffset RecordedUtc);
public sealed record DocumentEvaluationPlan(string Id, string RunId, EvaluationSpec Spec, string TaskId, long RegisteredRevision);
public sealed record DocumentEvaluationResult(string Id, string Version, string PlanId, string RunId, string TaskId, int Attempt,
    EvaluationLimits Budget, EvaluationMeasurement Measurement);
public sealed record DocumentEvaluationRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled);
public sealed record DocumentEvaluationVariant(string Key, string Outcome, DocumentEvaluationRun? Run, bool Current,
    List<AblResultView<DocumentEvaluationResult>> Results);
public sealed record DocumentEvaluationComparison(DocumentEvaluationProtocol Protocol, bool Current,
    List<DocumentEvaluationVariant> Variants, string ScopeStatement);
