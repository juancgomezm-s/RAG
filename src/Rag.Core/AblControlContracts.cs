namespace Rag.Core;

public sealed record AblControlLimits(int MaxNodes = 10000, int MaxEdges = 20000, int MaxDepth = 128)
{
    public void Validate() => Wire.Require(MaxNodes is >= 1 and <= 100000 && MaxEdges is >= 1 and <= 200000 && MaxDepth is >= 1 and <= 256,
        "Presupuesto de control fuera de rango.");
}
public sealed record AblDeclaredTransfer(string Action, string? Label);
public sealed record AblControlNode(string Id, string Kind, string? Symbol, string? BlockLabel, string? ParentId, string Role,
    string? ScopeId, EvidenceLocation? Header, EvidenceLocation? Extent, EvidenceLocation? Predicate,
    bool TransactionDeclared, bool NoErrorObserved, List<string> Effects, List<AblDeclaredTransfer> Transfers, bool Synthetic);
public sealed record AblControlEdge(string Id, string From, string To, string Kind, string EvidenceItemId);
public sealed record AblControlDraft(bool Complete, bool ContextUnknown, int RemainingTokens, List<AblControlNode> Nodes,
    List<AblControlEdge> Edges, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblControlLimits Limits);
public sealed record AblControlResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string LexicalResultId, DateTimeOffset CreatedUtc,
    AblControlDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblControlMapNode(string Id, string LocalId, string UnitResultId, AblControlNode Node,
    string? EvidenceId, string? GuardEvidenceId);
public sealed record AblControlMapEdge(string Id, string From, string To, string Kind, string UnitResultId, string? EvidenceId);
public sealed record AblControlMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string LexicalMapId, List<string> UnitResultIds,
    List<AblControlMapNode> Nodes, List<AblControlMapEdge> Edges, List<List<string>> Cycles, AblLimits Limits);
public sealed record AblControlPlan(AblPlan Lexical, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblControlRunReport(AblControlPlan Plan, int Processed, int RemainingUnits, string MapState, bool Cancelled,
    bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblGuardContext(string IfNodeId, string Branch, string? EvidenceId);
public sealed record AblControlContext(string MapId, string UnitPath, long ByteOffset, string? SelectedNodeId,
    List<AblControlMapNode> Ancestors, List<AblGuardContext> Guards, List<AblControlMapNode> Transactions,
    List<AblControlMapNode> DeclaredHandlers, bool ContextUnknown, bool Truncated, string ScopeStatement);
public sealed record AblControlOverlay(string ControlMapId, string ValueMapId, string ValueNodeId, string EvidenceId, AblControlContext Context);
