namespace Rag.Core;

public sealed record AblModuleLimits(int MaxParameters = 10000, int MaxCalls = 10000, int MaxBridges = 20000, int MaxMatches = 20000)
{
    public void Validate() => Wire.Require(MaxParameters is >= 1 and <= 100000 && MaxCalls is >= 1 and <= 100000
        && MaxBridges is >= 1 and <= 200000 && MaxMatches is >= 1 and <= 200000, "Presupuestos entre módulos fuera de rango.");
}
public sealed record AblModuleDraft(bool Complete, bool EntrySupported, EvidenceLocation? EntryLocation, List<string> ParameterIds,
    List<string> CallCheckIds, int RemainingParameters, int RemainingCalls, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblModuleLimits Limits);
public sealed record AblModuleResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string ValueResultId, DateTimeOffset CreatedUtc,
    AblModuleDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblModuleMatch(int Position, string? ArgumentId, string? ParameterId, AblComparison Mode, AblComparison Type,
    AblComparison Writable, string? InputNodeId, string? ParameterNodeId, string? OutputNodeId, string? ArgumentEvidenceId, string? ParameterEvidenceId);
public sealed record AblModuleCheck(string Id, string UnitResultId, string CallCheckId, string? TargetUnitResultId, string Binding,
    string Reason, AblComparison Count, AblCallStatus Status, List<AblModuleMatch> Matches, string CallEvidenceId, string? EntryEvidenceId, string EvidenceId);
public sealed record AblModuleBridge(string Id, string From, string To, string Kind, string CheckId, int Position,
    string SourceEvidenceId, string TargetEvidenceId, string EvidenceId);
public sealed record AblModuleGraphDraft(List<AblModuleCheck> Checks, List<AblModuleBridge> Bridges, List<List<string>> Cycles);
public sealed record AblModuleMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string ValueMapId, List<string> UnitResultIds, List<AblModuleCheck> Checks,
    List<AblModuleBridge> Bridges, List<List<string>> Cycles, AblModuleLimits Limits);
public sealed record AblModulePlan(AblValuePlan Values, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblModuleRunReport(AblModulePlan Plan, int Processed, int RemainingUnits, string MapState, bool Cancelled,
    bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblModuleTraceLink(string Id, string From, string To, string Kind, string EvidenceId, bool ContextDependent);
public sealed record AblModuleTrace(string MapId, string ValueMapId, string Root, string Direction, List<AblValueGraphNode> Nodes,
    List<AblModuleTraceLink> Links, bool Truncated, List<string> StopReasons, List<string> KnownCycleNodes, string ScopeStatement);
