namespace Rag.Core;

public sealed record AblObjectBaseResolution(string Status, string? TargetUnitPath, List<string> CandidateUnitPaths);
public sealed record AblObjectClass(string Name, string? BaseName, EvidenceLocation Header, EvidenceLocation? BaseLocation,
    string HeaderEvidenceId, string? BaseEvidenceId, AblObjectBaseResolution Resolution);
public sealed record AblObjectSuperSite(string MethodName, string CallerRoutineId, string CallerName, string CallerEvidenceId,
    EvidenceLocation Location, string EvidenceId, string DispatchStatus);
public sealed record AblObjectUnit(string UnitPath, string SourceSha256, string? StructureResultId, bool Complete,
    AblObjectClass? Class, List<AblObjectSuperSite> Sites, List<AblDiagnostic> Diagnostics);
public sealed record AblExploreObjectRelations(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string Version, DateTimeOffset CreatedUtc, string GraphId, string StructureMapId, string ScopeStatement, List<AblObjectUnit> Units);
public sealed record AblObjectRelationRunReport(string GraphId, string TaskState, string? ResultId, bool Cancelled, int Units,
    string ScopeStatement);

internal static class AblObjectRelationEvidence
{
    internal static IEnumerable<string> Ids(AblObjectUnit unit, bool includeCallers = false)
    {
        if (unit.Class is { } cls)
        {
            yield return cls.HeaderEvidenceId;
            if (cls.BaseEvidenceId is { } baseId) yield return baseId;
        }
        foreach (var site in unit.Sites)
        {
            yield return site.EvidenceId;
            if (includeCallers) yield return site.CallerEvidenceId;
        }
    }
}
