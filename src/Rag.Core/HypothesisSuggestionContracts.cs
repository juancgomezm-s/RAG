using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record HypothesisSuggestionLimits(int MaxBindings = 20000, int MaxCandidates = 1000, int MaxReferences = 40000, int MaxParents = 128)
{
    public void Validate() => Wire.Require(MaxBindings is >= 1 and <= 200000 && MaxCandidates is >= 1 and <= 10000
        && MaxReferences is >= 1 and <= 400000 && MaxParents is >= 1 and <= 512, "Presupuesto de sugerencias fuera de rango.");
}
public sealed record HypothesisSuggestionOrigin(string Version, string ReportId, HypothesisSuggestionLimits Limits, List<string> SelectedKeys)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemberAssignmentMapId { get; init; }
}
public sealed record HypothesisSuggestionItem(string Key, string UnitPath, string DataResultId, string BindingId, string StatementId,
    string Role, string BindingStatus, bool ContextUnknown, bool ContextTruncated, List<AblGuardContext> Guards,
    List<string> DeclaredHandlerIds, List<string> Warnings, HypothesisProposal Proposal);
public sealed record HypothesisSuggestionSkip(string BindingId, string UnitPath, string Reason);
public sealed record HypothesisSuggestionRelation(string FromKey, string ToKey, string Kind, string SourceDependencyId);
public sealed record HypothesisSuggestionReport(string Id, string Version, string ExploreResultId, string DataMapId, string ControlMapId,
    HypothesisSuggestionLimits Limits, bool Complete, int ExaminedBindings, int RemainingBindings, List<HypothesisSuggestionItem> Items,
    List<HypothesisSuggestionSkip> Skipped, List<HypothesisSuggestionRelation> Relations, HypothesisSpec Spec,
    List<string> OpenQuestionIds, List<string> StopReasons, string ScopeStatement);
