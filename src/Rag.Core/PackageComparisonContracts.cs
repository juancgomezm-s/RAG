namespace Rag.Core;

public sealed record PackageCandidatePair(string BeforeKey, string AfterKey);
public sealed record PackageComparisonSpec
{
    public string Key { get; init; } = "";
    public List<PackageCandidatePair> Pairs { get; init; } = [];
    public bool MatchUniqueConcepts { get; init; } = true;
    public bool AllowProfileChange { get; init; }
    public string? BeforeAuditId { get; init; }
    public string? AfterAuditId { get; init; }
}
public sealed record PackageComparisonLimits(int MaxCandidates = 20000, int MaxFields = 100000, int MaxAnchors = 200000)
{
    public void Validate() => Wire.Require(MaxCandidates is >= 1 and <= 20000 && MaxFields is >= 1 and <= 200000
        && MaxAnchors is >= 1 and <= 400000, "Presupuestos de comparación fuera de rango.");
}
public sealed record PackageComparisonPlan(string Id, string Version, string BeforePackageId, string AfterPackageId,
    PackageComparisonSpec Spec, string InputSha256, string TaskId, long RegisteredRevision);
public sealed record PackageComparisonAnchor(string LocatorId, string UnitPath, long ByteOffset, long ByteLength, List<string> Symbols,
    string SourceSha256, List<string> EvidenceIds, List<string> Supports, string PhysicalStatus, string? ObservedRangeSha256);
public sealed record PackageEvidenceDelta(string LocatorId, PackageComparisonAnchor? Before, PackageComparisonAnchor? After,
    string Status, bool SourceFileChanged, bool ProvenanceChanged);
public sealed record PackageFieldDelta(string Key, string Kind, HypothesisField? Before, HypothesisField? After,
    string Status, List<PackageEvidenceDelta> Evidence);
public sealed record PackageCandidateDelta(string BeforeKey, string AfterKey, string MatchKind, List<string> MetadataChanges,
    List<PackageFieldDelta> Fields, List<string> BeforeDependencies, List<string> AfterDependencies, bool MappedDependenciesSame, string DependencyStatus,
    List<PackageEvidenceDelta> RuleEvidence);
public sealed record PackageComparisonAmbiguity(string Concept, List<string> BeforeKeys, List<string> AfterKeys, string Reason);
public sealed record PackageComparisonAudit(string Id, DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc, bool Complete, int VerifiedUnits);
public sealed record PackageComparisonReport(bool ProfileChanged, string OrderBasis, PackageComparisonAudit? BeforeAudit, PackageComparisonAudit? AfterAudit,
    List<PackageCandidateDelta> Pairs, List<string> AddedCandidateKeys, List<string> RemovedCandidateKeys, List<PackageComparisonAmbiguity> Ambiguities,
    List<List<string>> BeforeCycles, List<List<string>> AfterCycles, List<string> BeforeQuestionIds, List<string> AfterQuestionIds, string Decision);
public sealed record PackageComparisonResult(string Id, string Version, string PlanId, string TaskId, int Attempt,
    PackageComparisonLimits Budget, PackageComparisonReport Report);
public sealed record PackageComparisonRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled, string ScopeStatement);
