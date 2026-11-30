using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record CampaignRequirement(string Dimension, bool Precision, bool Recall, bool MinimumSample);
public sealed record CampaignSampleSpec(string Key, string ProtocolId, string Role, List<string> AfterSampleKeys);
public sealed record CampaignSpec(string Key, List<CampaignSampleSpec> Samples, List<CampaignRequirement> Requirements);
public sealed record CampaignSampleManifest(string Key, string ProtocolId, string SnapshotId, string ProfileId, long Generation,
    string CorpusSha256, string ReferenceSha256, int IncludedUnits, bool InventoryPartial, List<string> ProfileUnknowns);
public sealed record EvaluationCampaign(string Id, string Version, string InputSha256, CampaignSpec Spec, List<CampaignSampleManifest> Samples,
    long RegisteredRevision, DateTimeOffset CreatedUtc);
public sealed record CampaignIncidentSpec(string? SampleKey, string? VariantKey, string Category, string ReporterDeclaration, string ReasonCode);
public sealed record CampaignIncident(string Id, string CampaignId, string InputSha256, CampaignIncidentSpec Spec, long RegisteredRevision, DateTimeOffset CreatedUtc);
public sealed record CampaignSharedFileDecisionSpec(string HeldSampleKey, string PreviousSampleKey, string Sha256, long Bytes,
    string Decision, string ReviewerDeclaration, string ReasonCode, string EvidenceReference);
public sealed record CampaignSharedFileDecision(string Id, string CampaignId, string InputSha256, CampaignSharedFileDecisionSpec Spec, long RegisteredRevision, DateTimeOffset CreatedUtc);
public sealed record CampaignSharedFileMatch(string HeldSampleKey, string PreviousSampleKey, string Sha256, long Bytes);
public sealed record CampaignSharedReview(string CampaignId, string DecisionToken, List<CampaignSharedFileMatch> Matches, List<CampaignSharedFileDecision> History);
public sealed record CampaignSelection(string SampleKey, string VariantKey, string SourceResultId, string? ReferenceResultId = null);
public sealed record CampaignAssessmentSpec(string ReviewerDeclaration, List<CampaignSelection> Selections);
public sealed record CampaignMeasurementOption(string SampleKey, string VariantKey, string SourceResultId, bool Complete, int PendingClaims, List<string> ReferenceResultIds);
public sealed record CampaignPlanSummary(string Id, bool Current, bool CanRun, string TaskState, int Selections);
public sealed record CampaignResultSummary(string Id, string PlanId, bool Current, string Status, int PlannedSlots, int SelectedSlots, List<CampaignIssue> Issues);
public sealed record CampaignAssessmentInputs(string CampaignId, string StateToken, List<CampaignMeasurementOption> Options, List<CampaignPlanSummary> Plans, List<CampaignResultSummary> Results);
public sealed record CampaignAssessmentPlan(string Id, string CampaignId, string InputSha256, CampaignAssessmentSpec Spec,
    List<string> IncidentIds, List<string> ObservedRunIds, long RegisteredRevision, string TaskId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<string>? SharedDecisionIds = null);
public sealed record CampaignBudget(int MaxSlots = 512, int MaxIncidents = 1000)
{
    public void Validate() => Wire.Require(MaxSlots is >= 1 and <= 1024 && MaxIncidents is >= 1 and <= 100000, "Presupuesto de campaña fuera de rango.");
}
public sealed record CampaignIssue(string Code, string Severity, string? SampleKey = null, string? VariantKey = null, string? Dimension = null, string? IncidentId = null);
public sealed record CampaignSlot(string SampleKey, string Role, string VariantKey, string Outcome, string? SourceResultId,
    EvaluationMeasurement? Original, EvaluationReferenceMeasurement? ReferenceComparison);
public sealed record CampaignAssessment(string Status, int PlannedSlots, int SelectedSlots, List<CampaignSlot> Slots,
    List<CampaignIssue> Issues, List<string> IncidentIds, string Decision, List<string> Limits);
public sealed record CampaignAssessmentResult(string Id, string TaskId, int Attempt, string PlanId, string CampaignId, string Version,
    DateTimeOffset CreatedUtc, CampaignBudget Budget, CampaignAssessment Assessment);
public sealed record CampaignOverview(EvaluationCampaign Campaign, bool Current, List<CampaignIncident> RelevantIncidents,
    List<AblResultView<CampaignAssessmentResult>> Assessments, List<EvaluationRun> Runs,
    List<AblResultView<EvaluationResult>> Measurements, List<AblResultView<EvaluationReferenceResult>> ReferenceMeasurements, string ScopeStatement,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] List<CampaignSharedFileDecision>? SharedFileDecisions = null);
