namespace Rag.Core;

public sealed record AblDataOriginPropagationLimits(int MaxStates = 10000, int MaxRelations = 50000)
{
    public void Validate() => Wire.Require(MaxStates is >= 1 and <= 100000 && MaxRelations is >= 1 and <= 500000,
        "Presupuesto de propagacion de origenes fuera de rango.");
}

public sealed record AblDataOriginInputCoverage(bool SnapshotPartial, bool ValueUnitsComplete, bool ModuleUnitsComplete, List<string> ProfileUnknowns);
public sealed record AblDataOriginSeed(string OriginId, string NodeId, string EvidenceId, string NodeKind, string? Symbol);
public sealed record AblDataOriginExcludedSeed(string NodeId, string NodeKind, string? Symbol, string Reason);

public sealed record AblDataOriginState(
    string StateId,
    string OriginId,
    string NodeId,
    string OriginEvidenceId,
    string NodeEvidenceId,
    string? ParentStateId,
    string? ViaRelationId,
    string? ViaRelationType,
    string? ViaRelationKind,
    string? RelationSourceEvidenceId,
    string? RelationTargetEvidenceId,
    string? RelationEvidenceId,
    string? PriorEvidenceId,
    string WitnessId,
    int Hops,
    bool ContextDependent,
    string Classification);

public sealed record AblDataOriginBoundary(
    string Id,
    string OriginId,
    string FromNodeId,
    string ToNodeId,
    string RelationId,
    string RelationType,
    string RelationKind,
    string Reason,
    string? SourceEvidenceId,
    string? TargetEvidenceId,
    string? RelationEvidenceId,
    string? PriorEvidenceId,
    bool ContextDependent);

public sealed record AblDataOriginFrontier(
    string OriginId,
    string NodeId,
    int NextRelationIndex,
    string? NextRelationId,
    string? NextNodeId,
    string? NextRelationType,
    string? NextRelationKind,
    string? NextRelationUnsupportedReason,
    string Reason);

public sealed record AblDataOriginWitness(string PropagationId, string OriginId, string TargetNodeId, bool ClosureStable, List<string> StopReasons, List<AblDataOriginState> States, string ScopeStatement);

public sealed record AblDataOriginPropagationResult(
    string Id,
    string ValueMapId,
    string ModuleMapId,
    string SnapshotId,
    string ProfileId,
    long Generation,
    string InputSha256,
    AblDataOriginPropagationLimits Limits,
    AblDataOriginInputCoverage InputCoverage,
    int UnsupportedRelationCount,
    int UnmatchedModuleCheckCount,
    List<string> CoverageLimitations,
    List<AblDataOriginSeed> Seeds,
    List<AblDataOriginExcludedSeed> ExcludedSeeds,
    List<AblDataOriginState> States,
    List<AblDataOriginBoundary> Boundaries,
    List<AblDataOriginFrontier> Frontier,
    bool Stable,
    List<string> StopReasons,
    int RelationsExamined,
    bool RecomputeRequired,
    string ContinuationStatement,
    string ScopeStatement);