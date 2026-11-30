namespace Rag.Core;

public sealed record AblValueLimits(int MaxNodes = 10000, int MaxLinks = 20000, int MaxChecks = 10000, int MaxDepth = 64)
{
    public void Validate() => Wire.Require(MaxNodes is >= 1 and <= 100000 && MaxLinks is >= 1 and <= 200000
        && MaxChecks is >= 1 and <= 100000 && MaxDepth is >= 1 and <= 256, "Presupuestos simbólicos fuera de rango.");
}
public sealed record AblFunctionSignature(string RoutineId, List<string> ParameterIds, List<string> ForwardIds,
    string? ReturnType, bool Supported, bool PrototypesAgree);
public sealed record AblExpression(string Id, string Kind, string? Symbol, string? ScopeId, EvidenceLocation Location,
    List<string> Children, string? DeclarationId, string? TypeName, bool? Writable);
public sealed record AblFunctionArgument(int Position, string ExpressionId, string? ParameterId, string Mode,
    AblComparison ModeProof, AblComparison TypeProof, AblComparison WritableProof);
public sealed record AblFunctionCheck(string Id, string ExpressionId, string? RoutineId, bool AvailableBeforeCall,
    AblComparison Count, List<AblFunctionArgument> Arguments, AblCallStatus Status);
public sealed record AblValueStep(string Id, string Kind, string? ScopeId, string? DeclarationId, string ExpressionId,
    EvidenceLocation Location, AblComparison TypeProof, bool ContextDependent);
public sealed record AblValueLink(string Id, string From, string To, string Kind, string EvidenceItemId,
    string? PriorEvidenceId, AblCallStatus? ContractStatus, bool ContextDependent);
public sealed record AblValueDraft(bool Complete, List<AblFunctionSignature> Signatures, List<AblExpression> Expressions,
    List<AblFunctionCheck> Checks, List<AblValueStep> Steps, List<AblValueLink> Links, List<AblDiagnostic> Diagnostics,
    AblLimits TextLimits, AblValueLimits Limits);
public sealed record AblValueResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string ContractResultId, DateTimeOffset CreatedUtc,
    AblValueDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblValueGraphNode(string Id, string LocalId, string UnitResultId, string Kind, string? Symbol,
    string? TypeName, string? EvidenceId);
public sealed record AblValueGraphLink(string Id, string From, string To, string Kind, string UnitResultId,
    string EvidenceId, string? PriorEvidenceId, AblCallStatus? ContractStatus, bool ContextDependent);
public sealed record AblValueMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string ContractMapId, List<string> UnitResultIds,
    List<AblValueGraphNode> Nodes, List<AblValueGraphLink> Links, List<List<string>> Cycles, AblLimits Limits);
public sealed record AblValuePlan(AblContractPlan Contracts, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblValueRunReport(AblValuePlan Plan, int Processed, int RemainingUnits, string MapState,
    bool Cancelled, bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblValueTrace(string MapId, string Root, List<AblValueGraphNode> Nodes, List<AblValueGraphLink> Links,
    bool Truncated, List<string> StopReasons, List<string> KnownCycleNodes, string ScopeStatement);
