namespace Rag.Core;

public sealed record AblDynamicLimits(int MaxCalls = 10000, int MaxExpressions = 20000, int MaxHints = 10000,
    int MaxVisits = 40000, int MaxCandidates = 20000, int MaxDepth = 128)
{
    public void Validate() => Wire.Require(MaxCalls is >= 1 and <= 100000 && MaxExpressions is >= 1 and <= 200000
        && MaxHints is >= 1 and <= 100000 && MaxVisits is >= 1 and <= 400000 && MaxCandidates is >= 1 and <= 200000 && MaxDepth is >= 1 and <= 256,
        "Presupuestos de dinámica fuera de rango.");
}
public sealed record AblDynamicExpression(string Id, string Kind, string? Symbol, string? ReferenceKind, string? ScopeId,
    EvidenceLocation Location, List<string> Children, string? DeclarationId, string? BaseExpressionId);
public sealed record AblDynamicHint(string Id, string ValueExpressionId, string ReferenceName, string ReferenceKind, EvidenceLocation Location);
public sealed record AblDynamicCall(string Id, string Kind, EvidenceLocation Location, string TargetExpressionId, string? ReceiverExpressionId, bool ContextUnknown);
public sealed record AblDynamicDraft(bool Complete, int RemainingCalls, List<AblDynamicExpression> Expressions, List<AblDynamicHint> Hints,
    List<AblDynamicCall> Calls, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblDynamicLimits Limits)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblInstanceHandleFlow? InstanceHandleFlow {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblReceiverScopeInput? ReceiverScopes {get;init;}
}
public sealed record AblDynamicResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string ModuleResultId, string ModuleMapId, DateTimeOffset CreatedUtc,
    AblDynamicDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblDynamicNode(string Id, string Kind, string? Symbol, string UnitPath, string? EvidenceId);
public sealed record AblDynamicLink(string Id, string From, string To, string Kind, string EvidenceId, string? AnchorExpressionId = null, string? UnitResultId = null, bool NameTransfer = true);
public sealed record AblDynamicOrigin(string NodeId, bool EligibleAsName, string? ReferenceName, string? ReferenceKind, string UnitPath, string? EvidenceId);
public sealed record AblDynamicWalk(int Visits, List<string> NodeIds, List<AblDynamicLink> Links, List<AblDynamicOrigin> Origins, bool Truncated, List<string> Reasons);
public sealed record AblDynamicCandidate(string Id, string ReferenceName, string ReferenceKind, string? TargetUnitPath, string? TargetSymbolId,
    string Binding, List<string> OriginNodeIds, List<string> OriginEvidenceIds, string? TargetEvidenceId, string EvidenceId);
public sealed record AblDynamicResolution(string Id, string UnitResultId, string LocalCallId, string Kind, string TargetNodeId, string? ReceiverNodeId,
    string State, bool Truncated, List<AblDynamicOrigin> TargetOrigins, List<AblDynamicOrigin> ReceiverOrigins,
    List<AblDynamicCandidate> Candidates, List<string> UnresolvedReasons, string CallEvidenceId, string EvidenceId);
public sealed record AblDynamicGraphDraft(List<AblDynamicNode> Nodes, List<AblDynamicLink> Links, List<AblDynamicResolution> Resolutions, bool Complete);
public sealed record AblDynamicMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string ModuleMapId, List<string> UnitResultIds, AblDynamicGraphDraft Graph, AblDynamicLimits Limits);
public sealed record AblDynamicPlan(AblModulePlan Modules, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblDynamicRunReport(AblDynamicPlan Plan, int Processed, int RemainingUnits, string MapState, bool Cancelled,
    bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblDynamicTrace(string MapId, string ResolutionId, string Role, List<AblDynamicNode> Nodes, List<AblDynamicLink> Links,
    List<AblDynamicOrigin> Origins, bool Truncated, List<string> Reasons, string ScopeStatement);
