namespace Rag.Core;

public sealed record EvaluationReferenceDimension(string Kind, int? ReferenceCount, string CountBasis,
    List<string> AddedKeys, List<string> RetiredKeys, List<string> ConfirmedKeys);
public sealed record EvaluationReferenceSpec(string ReferenceSha256, string ReviewerDeclaration, string ReasonCode, List<EvaluationReferenceDimension> Dimensions);
public sealed record EvaluationReferenceRevision(string Id, string ProtocolId, string BasisResultId, string? ParentId, string Version,
    long RegisteredRevision, DateTimeOffset CreatedUtc, string InputSha256, EvaluationReferenceSpec Spec);
public sealed record EvaluationReferenceMatch(string ClaimId, string? ReferenceKey);
public sealed record EvaluationReferenceMatchSpec(string ReviewerDeclaration, string ReasonCode, List<EvaluationReferenceMatch> Matches);
public sealed record EvaluationReferencePlan(string Id, string SourceResultId, string ReferenceId, string InputSha256, EvaluationReferenceMatchSpec Spec, string TaskId);
public sealed record EvaluationReferenceBudget(int MaxClaims = 20000, int MaxJudgments = 40000, int MaxMatches = 20000)
{
    public void Validate() { new EvaluationLimits(MaxClaims, MaxJudgments).Validate(); Wire.Require(MaxMatches is >= 1 and <= 100000, "Presupuesto de correspondencias fuera de rango."); }
}
public sealed record EvaluationReferenceMeasurement(string SourceResultId, string ReferenceId, string OriginalReferenceSha256, string AdjustedReferenceSha256,
    List<string> Lineage, EvaluationMeasurement Original, EvaluationMeasurement Adjusted, List<string> Limits, string Decision);
public sealed record EvaluationReferenceResult(string Id, string TaskId, int Attempt, string PlanId, string SourceResultId, string ReferenceId,
    string Version, DateTimeOffset CreatedUtc, EvaluationReferenceBudget Budget, EvaluationReferenceMeasurement Measurement);
