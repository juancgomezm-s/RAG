namespace Rag.Core;

public sealed record AblLimits(int MaxFileBytes = 4 * 1024 * 1024, int MaxTokens = 100000, int MaxReferences = 10000,
    int MaxGraphNodes = 20000, int MaxGraphEdges = 100000)
{
    public void Validate()
    {
        Wire.Require(MaxFileBytes is >= 1 and <= 16 * 1024 * 1024, "Límite de bytes fuera de 1..16777216.");
        Wire.Require(MaxTokens is >= 1 and <= 500000 && MaxReferences is >= 1 and <= 50000, "Límite de tokens/referencias no soportado.");
        Wire.Require(MaxGraphNodes is >= 1 and <= 100000 && MaxGraphEdges is >= 1 and <= 500000, "Presupuesto del mapa no soportado.");
    }
}

public enum AblReferenceKind { Include, RunExternal, RunUnbound, Dynamic, Preprocessor }
public enum AblBinding { CandidateInInventory, Missing, UnknownProPath, OutsideScope, Unsupported, Dynamic, Ambiguous }
public sealed record AblDiagnostic(string Code, string Message, EvidenceLocation? Location = null);
public sealed record AblReference(AblReferenceKind Kind, string? Target, EvidenceLocation Location, bool ContextDependent);
public sealed record AblDraft(bool Complete, string? Encoding, int Tokens, List<AblReference> References,
    List<AblDiagnostic> Diagnostics, AblLimits Limits);
public sealed record AblUnitResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId,
    long Generation, string UnitPath, string SourceSha256, string AdapterVersion, DateTimeOffset CreatedUtc,
    AblDraft Analysis, List<string> EvidenceIds);
public sealed record AblEdge(string From, string? To, AblReferenceKind Kind, string? Target, AblBinding Binding,
    EvidenceLocation Location, string UnitResultId, string EvidenceId, bool ContextDependent);
public sealed record AblGraphResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId,
    long Generation, string AdapterVersion, DateTimeOffset CreatedUtc, List<string> UnitResultIds,
    List<string> Nodes, List<AblEdge> Edges, List<List<string>> Cycles, AblLimits Limits);
public sealed record AblResultView<T>(T Result, bool Current);
public sealed record AblPlan(string SourceId, string SnapshotId, long Generation, List<string> UnitTaskIds, string GraphTaskId);
public sealed record AblRunReport(AblPlan Plan, int Processed, bool Cancelled, bool BudgetExhausted,
    int RemainingUnits, string GraphState, List<string> Results, string ScopeStatement);
