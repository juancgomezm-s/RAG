using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record RuleCandidateLimits(int MaxBindings = 20000, int MaxCandidates = 1000,
    int MaxEvidenceReferences = 20000, int MaxParents = 128)
{
    public void Validate() => Wire.Require(MaxBindings is >= 1 and <= 200000
        && MaxCandidates is >= 1 and <= 10000 && MaxEvidenceReferences is >= 1 and <= 200000
        && MaxParents is >= 1 and <= 128, "Presupuesto de candidatos de regla fuera de rango.");
}

public sealed record RuleCandidateCitation(string EvidenceId, string UnitPath, string SourceSha256,
    long ByteOffset, long ByteLength, string RangeSha256, string? Text);

public sealed record RuleCandidateNominalSchemaCandidate(string SchemaObjectId, string Kind, string Name,
    RuleCandidateCitation Citation);

public sealed record RuleCandidateMemberAssignment(string Receiver, string Member, bool ExplicitAssign,
    RuleCandidateCitation Statement, RuleCandidateCitation Lhs, RuleCandidateCitation Operator, RuleCandidateCitation Rhs);

public sealed record RuleCandidateFact(string State, string? Summary, List<RuleCandidateCitation> Citations);

public sealed record RuleCandidateGuard(string IfNodeId, string Branch, string? EvidenceId);

public sealed record RuleCandidateLocalGuardLink(string IfNodeId, string BranchNodeId, string Branch,
    string ScopeId, string GuardEvidenceId, string StatementEvidenceId);

public sealed record RuleCandidateControlAssessment(string Version, string ControlMapId, string UnitResultId,
    string? SelectedNodeId, string LocalConditionState, bool GlobalContextUnknown, bool SourceComplete,
    bool RuntimeVerified, List<string> MissingProfileFields, List<string> GlobalReasons,
    List<string> LocalReasons, List<RuleCandidateLocalGuardLink> GuardLinks);

public sealed record RuleCandidate(string Key, string UnitPath, string? DataBindingId, string State,
    RuleCandidateFact Condition, List<RuleCandidateGuard> Guards, RuleCandidateFact Action, List<RuleCandidateFact> Alternatives,
    List<RuleCandidateFact> Exceptions, RuleCandidateFact Scope, RuleCandidateFact Validity,
    List<string> Warnings)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleCandidateControlAssessment? ControlAssessment { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RuleCandidateFact>? Finalizations { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RuleCandidateNominalSchemaCandidate>? NominalSchemaCandidates { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleCandidateMemberAssignment? MemberAssignment { get; init; }
}

public sealed record RuleCandidateSkip(string BindingId, string UnitPath, string Reason);

public sealed record RuleCandidateDeclaration(string Kind, string OwnerId, string Text, string UnitPath,
    string SourceSha256, string EvidenceId, long ByteOffset, long ByteLength, string RangeSha256, string? CandidateKey, string State, string Warning);

public sealed record RuleCandidateReport(string Id, string Version, string ExploreResultId, string ControlMapId,
    string DataMapId, string SnapshotId, string ProfileId, long Generation, RuleCandidateLimits Limits,
    bool Complete, int ExaminedBindings, int RemainingBindings, List<RuleCandidate> Candidates,
    List<RuleCandidateSkip> Skipped, List<RuleCandidateDeclaration> Declarations,
    List<string> StopReasons, List<string> OpenQuestionIds, List<string> Warnings, string ScopeStatement)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemberAssignmentMapId { get; init; }
}
