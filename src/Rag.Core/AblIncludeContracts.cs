namespace Rag.Core;

public sealed record AblIncludeLimits(int MaxMarkers = 10000, int MaxSegments = 20000, int MaxOccurrences = 10000, int MaxDepth = 128,
    long MaxProjectedBytes = 16 * 1024 * 1024)
{
    public void Validate() => Wire.Require(MaxMarkers is >= 1 and <= 100000 && MaxSegments is >= 1 and <= 200000
        && MaxOccurrences is >= 1 and <= 100000 && MaxDepth is >= 1 and <= 256 && MaxProjectedBytes is >= 1 and <= 512L * 1024 * 1024,
        "Presupuestos de procedencia de includes fuera de rango.");
}
public sealed record AblIncludeMarker(string Id, string Kind, string? Target, EvidenceLocation Location);
public sealed record AblIncludeDraft(bool Complete, bool ContentKnown, bool ContextUnknown, long ContentOffset, long ContentLength,
    int SpaceBytes, int RemainingTokens, List<AblIncludeMarker> Markers, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblIncludeLimits Limits);
public sealed record AblIncludeResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string LexicalResultId, DateTimeOffset CreatedUtc,
    AblIncludeDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblIncludeSegment(string Id, string RootId, int Ordinal, long VirtualOffset, long VirtualLength, string Kind,
    string UnitResultId, EvidenceLocation? SourceLocation, EvidenceLocation AnchorLocation, string? OccurrenceId, string? SourceEvidenceId, string EvidenceId);
public sealed record AblIncludeOccurrence(string Id, string RootId, string UnitResultId, string MarkerId, string? ParentId,
    string? TargetUnitResultId, string Binding, long VirtualOffset, long VirtualLength, string MarkerEvidenceId, string? TargetEvidenceId, string EvidenceId);
public sealed record AblIncludeIssue(string Code, string Message, string UnitResultId, EvidenceLocation? Location, string? OccurrenceId);
public sealed record AblIncludeRoot(string Id, string UnitResultId, string UnitPath, long VirtualLength, bool Complete, bool Truncated,
    List<AblIncludeIssue> Issues);
public sealed record AblIncludeProjectionDraft(List<AblIncludeRoot> Roots, List<AblIncludeSegment> Segments, List<AblIncludeOccurrence> Occurrences,
    bool Complete, bool BudgetExhausted);
public sealed record AblIncludeMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string LexicalGraphId, List<string> UnitResultIds, AblIncludeProjectionDraft Projection, AblIncludeLimits Limits);
public sealed record AblIncludePlan(AblPlan Lexical, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblIncludeRunReport(AblIncludePlan Plan, int Processed, int RemainingUnits, string MapState, bool Cancelled,
    bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblIncludeLocation(string MapId, AblIncludeRoot Root, long VirtualOffset, AblIncludeSegment? Segment,
    string? SourceUnitPath, string? SourceSha256, long? SourceByteOffset, List<AblIncludeOccurrence> InvocationChain, string ScopeStatement);
public sealed record AblIncludeOrigin(string RootPath, string SegmentId, long VirtualOffset, string Kind, string? OccurrenceId, string? SourceEvidenceId, string EvidenceId);
public sealed record AblIncludeSourceQuery(string MapId, string UnitPath, long SourceOffset, List<AblIncludeOrigin> Mappings,
    List<AblIncludeOccurrence> Invocations, bool ProjectionComplete, bool Truncated, string ScopeStatement);
