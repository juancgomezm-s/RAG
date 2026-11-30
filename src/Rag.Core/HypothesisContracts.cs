using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record HypothesisAspect(string Key, string Kind, string? Proposal, List<string> EvidenceIds);
public sealed record HypothesisProposal(string Key, string Concept, List<string> Aliases, string Summary, List<HypothesisAspect> Aspects, List<string> DependsOn);
public sealed record HypothesisSpec(List<HypothesisProposal> Candidates);
public sealed record HypothesisLimits(int MaxCandidates = 1000, int MaxAspects = 10000, int MaxReferences = 40000)
{
    public void Validate() => Wire.Require(MaxCandidates is >= 1 and <= 10000 && MaxAspects is >= 1 and <= 100000
        && MaxReferences is >= 1 and <= 400000, "Presupuesto de hipótesis fuera de rango.");
}
public sealed record HypothesisPlan(string Id, string ExploreResultId, string InputSha256, HypothesisSpec Spec, string? SupersedesPackageId, string TaskId,
    HypothesisSuggestionOrigin? SuggestedBy = null, long CreatedRevision = 0)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HypothesisGeneratedBy? GeneratedBy { get; init; }
}
public sealed record HypothesisField(string Id, string Key, string Kind, string? Proposal, string State, List<string> SourceEvidenceIds, string? EvidenceId);
public sealed record HypothesisCandidate(string Id, string Key, string Concept, List<string> Aliases, string Summary, string Support,
    List<HypothesisField> Fields, List<string> DependsOnCandidateIds, string? EvidenceId);
public sealed record HypothesisDraft(List<HypothesisCandidate> Candidates, List<List<string>> DependencyCycles, List<string> OpenQuestionIds);
public sealed record HypothesisPackage(string Id, string TaskId, int Attempt, string PlanId, string ExploreResultId, string Version,
    DateTimeOffset CreatedUtc, string? SupersedesPackageId, HypothesisDraft Model, HypothesisLimits Limits, long CreatedRevision = 0);
public sealed record HypothesisContrastSpec(string LeftKey, string RightKey, string Category, string Note, string TechnicalReviewer, List<string> EvidenceIds);
public sealed record HypothesisContrastPlan(string Id, string PackageId, string InputSha256, HypothesisContrastSpec Spec, string TaskId);
public sealed record HypothesisContrast(string Id, string TaskId, int Attempt, string PlanId, string PackageId, string LeftCandidateId, string RightCandidateId,
    string Category, string Note, string TechnicalReviewer, DateTimeOffset CreatedUtc, List<string> SourceEvidenceIds, string? EvidenceId, string State);
public sealed record HypothesisRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled, string ScopeStatement);
public sealed record HypothesisConcept(string Name, List<string> CandidateIds, List<string> Aliases);
public sealed record HypothesisGraph(string PackageId, List<HypothesisCandidate> Candidates, List<HypothesisContrast> Contrasts,
    List<List<string>> DependencyCycles, List<string> OpenQuestionIds, string ScopeStatement);
