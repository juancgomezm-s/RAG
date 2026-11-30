namespace Rag.Core;

public sealed record AblCallLimits(int MaxChecks = 10000, int MaxArguments = 10000, int MaxParameters = 10000)
{
    public void Validate() => Wire.Require(MaxChecks is >= 1 and <= 100000 && MaxArguments is >= 1 and <= 100000
        && MaxParameters is >= 1 and <= 100000, "Presupuestos de contratos fuera de 1..100000.");
}
public enum AblComparison { Same, Different, Unknown, NotRequired }
public enum AblCallStatus { MatchedSubset, ContradictedSubset, Pending }
public sealed record AblProcedureSignature(string RoutineId, List<string> ParameterIds, bool Supported);
public sealed record AblActualArgument(string Id, int Position, string Mode, EvidenceLocation Location, string ValueKind,
    string? DeclarationId, string? TypeName, bool? Writable, bool SupportedForm);
public sealed record AblArgumentMatch(int Position, string? ArgumentId, string? ParameterId,
    AblComparison Mode, AblComparison Type, AblComparison Writable);
public sealed record AblCallCheck(string Id, string CallId, string? RoutineId, bool ArgumentsComplete,
    List<AblActualArgument> Arguments, AblComparison Count, List<AblArgumentMatch> Matches, AblCallStatus Status);
public sealed record AblCallDraft(bool Complete, List<AblProcedureSignature> Signatures, List<AblCallCheck> Checks,
    int RemainingCalls, int ExcludedCalls, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblCallLimits Limits);
public sealed record AblCallResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string StructureResultId, DateTimeOffset CreatedUtc,
    AblCallDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblContractRelation(string UnitResultId, string CheckId, AblCallStatus Status, int Position,
    string? ArgumentId, string? ParameterId, string CallEvidenceId, string? ArgumentEvidenceId,
    string? ParameterEvidenceId, string? TypeDeclarationEvidenceId, string? SignatureEvidenceId, string? SignatureBodyEvidenceId, string CheckEvidenceId,
    AblComparison Mode, AblComparison Type, AblComparison Writable);
public sealed record AblContractMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string StructureMapId, List<string> UnitResultIds,
    Dictionary<AblCallStatus, int> ChecksByStatus, List<AblContractRelation> Relations, AblLimits Limits);
public sealed record AblContractPlan(AblStructurePlan Structure, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblContractRunReport(AblContractPlan Plan, int Processed, int RemainingUnits, string MapState,
    bool Cancelled, bool BudgetExhausted, List<string> Results, string ScopeStatement);
