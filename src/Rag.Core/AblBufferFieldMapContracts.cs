namespace Rag.Core;

public sealed record AblBufferFieldEvidenceAnchor(string Role, string UnitPath, EvidenceLocation Location, string Kind, string EvidenceId);
public sealed record AblExploreBufferFieldAccess(string Id, AblBufferFieldAccess Access, List<AblBufferFieldEvidenceAnchor> Anchors);
public sealed record AblExploreBufferFieldUnit(string UnitPath, string SourceSha256, string? StructureResultId, bool Complete,
    List<AblExploreBufferFieldAccess> Accesses, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblBufferFieldLimits Limits);
public sealed record AblExploreBufferFieldMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string Version, DateTimeOffset CreatedUtc, string GraphId, string StructureMapId, string? IncludeMapId, string DataMapId,
    string SchemaMapId, string ScopeStatement, List<AblExploreBufferFieldUnit> Units);
public sealed record AblBufferFieldRunReport(string GraphId, string TaskState, string? ResultId, bool Cancelled, int Units,
    string ScopeStatement);
