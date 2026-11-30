namespace Rag.Core;

/// <summary>
/// MaxStatements and MaxAssignments apply independently to each source unit. MaxMapAssignments
/// caps the aggregate assignments in one persisted map; exceeding it must leave the map partial
/// and unpublished rather than silently truncating units or assignments.
/// </summary>
public sealed record AblMemberAssignmentLimits(
    int MaxStatements = 10000,
    int MaxAssignments = 10000,
    int MaxMapAssignments = 100000)
{
    public void Validate() => Wire.Require(MaxStatements is >= 1 and <= 100000
        && MaxAssignments is >= 1 and <= 100000
        && MaxMapAssignments is >= 1 and <= 1000000,
        "Presupuestos de asignaciones a miembros fuera de rango.");
}

public sealed record AblMemberAssignmentSkip(string ControlNodeId, string Reason, EvidenceLocation? Location);

/// <summary>
/// Receiver is the opaque lexical prefix of a 2..16 identifier colon-chain (each segment at most 512 chars,
/// Receiver at most 8192 UTF-8 bytes), never a resolved handle or dispatch target.
/// </summary>
public sealed record AblMemberAssignment(
    string Id,
    string ControlUnitResultId,
    string ControlNodeId,
    string? ScopeId,
    string Receiver,
    string Member,
    bool ExplicitAssign,
    EvidenceLocation Statement,
    EvidenceLocation Lhs,
    EvidenceLocation Operator,
    EvidenceLocation Rhs);

public sealed record AblMemberAssignmentDraft(
    bool Complete,
    int RemainingTokens,
    List<AblMemberAssignment> Assignments,
    List<AblMemberAssignmentSkip> Skipped,
    List<AblDiagnostic> Diagnostics,
    AblLimits TextLimits,
    AblMemberAssignmentLimits Limits);

public sealed record AblMemberAssignmentResult(
    string Id,
    string TaskId,
    int Attempt,
    string SnapshotId,
    string ProfileId,
    long Generation,
    string UnitPath,
    string SourceSha256,
    string AdapterVersion,
    string ControlMapId,
    string ControlUnitResultId,
    DateTimeOffset CreatedUtc,
    AblMemberAssignmentDraft Analysis,
    Dictionary<string, string> EvidenceByItem);

public sealed record AblMemberAssignmentMap(
    string Id,
    string TaskId,
    int Attempt,
    string SnapshotId,
    string ProfileId,
    long Generation,
    string AdapterVersion,
    string ControlMapId,
    DateTimeOffset CreatedUtc,
    List<string> ControlUnitResultIds,
    List<string> UnitResultIds,
    List<AblMemberAssignment> Assignments,
    List<AblMemberAssignmentSkip> Skipped,
    List<AblDiagnostic> Diagnostics,
    AblMemberAssignmentLimits Limits);

public sealed record AblMemberAssignmentPlan(AblControlPlan Control, string ControlMapId, List<string> UnitTaskIds, string MapTaskId);

public sealed record AblMemberAssignmentRunReport(
    AblMemberAssignmentPlan Plan,
    int Processed,
    int RemainingUnits,
    string MapState,
    bool Cancelled,
    bool BudgetExhausted,
    List<string> Results,
    string ScopeStatement,
    List<AblDiagnostic> Diagnostics);
