namespace Rag.Core;

/// <summary>Read-only projection over a current, explicitly selected control map.</summary>
public sealed record AblErrorFlowReference(string NodeId, string Kind, string Role, string? Symbol, string? BlockLabel,
    bool TransactionDeclared, string? EvidenceId, EvidenceLocation? Location);

public sealed record AblErrorFlowItem(string Id, string UnitResultId, string UnitPath, string NodeKind, string? NodeSymbol,
    string EntryKind, bool DeclarationOnly, string Action, string? Label, string LabelAssociation, bool UniqueEnclosingLabelCandidate,
    List<AblErrorFlowReference> LabelCandidates, List<string> ActionTokensInNode, string? CompositeForm,
    bool NoErrorObserved, string? TransferEvidenceId, EvidenceLocation? TransferLocation,
    List<AblErrorFlowReference> EnclosingBlocks, List<AblErrorFlowReference> DeclaredTransactions,
    List<AblErrorFlowReference> EnclosingHandlerDeclarations, List<string> Unknowns);

public sealed record AblErrorFlowPage(string ControlMapId, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, bool Current, bool ContextUnknown, List<AblErrorFlowItem> Items, int Total, int Offset,
    int PageSize, bool HasMore, bool SourceComplete, bool Partial, string ScopeStatement);
