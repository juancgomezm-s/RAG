namespace Rag.Core;

/// <summary>Contrato separado de includes con sustituciones acotadas; no cambia los resultados históricos v1.</summary>
public sealed record AblProfileIncludeArgument(string Kind, int? Ordinal, string? Name, EvidenceLocation ValueLocation);
public sealed record AblProfileIncludeMarker(string Id, string Kind, string? Target, string? Name, int? Ordinal,
    List<AblProfileIncludeArgument> Arguments, EvidenceLocation Location);
public sealed record AblProfileIncludeDraft(bool Complete, bool ContentKnown, bool ContextUnknown, long ContentOffset,
    long ContentLength, int SpaceBytes, int RemainingTokens, List<AblProfileIncludeMarker> Markers,
    List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblIncludeLimits Limits, string ProfileFingerprint);
public sealed record AblProfileIncludeResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId,
    long Generation, string UnitPath, string SourceSha256, string AdapterVersion, string LexicalResultId,
    DateTimeOffset CreatedUtc, AblProfileIncludeDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblProfileIncludeSegment(string Id, string RootId, int Ordinal, long VirtualOffset, long VirtualLength,
    string Kind, string? SourceUnitResultId, EvidenceLocation? SourceLocation, string AnchorUnitResultId,
    EvidenceLocation AnchorLocation, string? OccurrenceId, string? SourceEvidenceId, string EvidenceId);
public sealed record AblProfileIncludeOccurrence(string Id, string RootId, string UnitResultId, string MarkerId,
    string? ParentId, string? TargetUnitResultId, string Binding, long VirtualOffset, long VirtualLength,
    string MarkerEvidenceId, string? TargetEvidenceId, string EvidenceId);
public sealed record AblProfileIncludeRoot(string Id, string UnitResultId, string UnitPath, long VirtualLength,
    bool Complete, bool Truncated, List<AblIncludeIssue> Issues);
public sealed record AblProfileIncludeProjectionDraft(List<AblProfileIncludeRoot> Roots,
    List<AblProfileIncludeSegment> Segments, List<AblProfileIncludeOccurrence> Occurrences, bool Complete, bool BudgetExhausted);
public sealed record AblProfileIncludeMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId,
    long Generation, string AdapterVersion, DateTimeOffset CreatedUtc, string LexicalGraphId,
    List<string> UnitResultIds, AblProfileIncludeProjectionDraft Projection, AblIncludeLimits Limits);
public sealed record AblProfileIncludePlan(AblPlan Lexical, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblProfileIncludeRunReport(AblProfileIncludePlan Plan, int Processed, int RemainingUnits,
    string MapState, bool Cancelled, bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblProfileIncludeLocation(string MapId, AblProfileIncludeRoot Root, long VirtualOffset,
    AblProfileIncludeSegment? Segment, string? SourceUnitPath, string? SourceSha256, long? SourceByteOffset,
    List<AblProfileIncludeOccurrence> InvocationChain, string ScopeStatement);
public sealed record AblProfileIncludeOrigin(string RootPath, string SegmentId, long VirtualOffset, string Kind,
    string? OccurrenceId, string? SourceEvidenceId, string EvidenceId);
public sealed record AblProfileIncludeSourceQuery(string MapId, string UnitPath, long SourceOffset,
    List<AblProfileIncludeOrigin> Mappings, List<AblProfileIncludeOccurrence> Invocations,
    bool ProjectionComplete, bool Truncated, string ScopeStatement);

/// <summary>Nullable para que workspaces históricos mantengan su JSON hasta que se use este adaptador.</summary>
public sealed class AblProfileIncludeState
{
    public Dictionary<string, AblProfileIncludeResult> Units { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblProfileIncludeMap> Maps { get; set; } = new(StringComparer.Ordinal);
}
