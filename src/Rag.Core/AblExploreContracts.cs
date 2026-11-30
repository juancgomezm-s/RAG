namespace Rag.Core;

public sealed record AblExploreLimits(int MaxNodes = 20000, int MaxEdges = 100000, int MaxNeeds = 40000)
{
    public void Validate() => Wire.Require(MaxNodes is >= 1 and <= 100000 && MaxEdges is >= 1 and <= 500000
        && MaxNeeds is >= 1 and <= 200000, "Límites del mapa de exploración fuera de rango.");
}
public sealed record AblExploreWalkLimits(int MaxVisits = 1000, int MaxEdges = 10000, int MaxDepth = 20)
{
    public void Validate() => Wire.Require(MaxVisits is >= 1 and <= 100000 && MaxEdges is >= 1 and <= 500000
        && MaxDepth is >= 0 and <= 256, "Límites de recorrido fuera de rango.");
}
public sealed record AblExplorePlan(string Id, string SnapshotId, string ProfileId, long Generation, string DynamicMapId, string DataMapId,
    string Direction, List<string> Roots, string GraphTaskId, List<string> RootTaskIds);
public sealed record AblExploreNode(string Id, string Kind, string Label, string UnitPath, string SourceSha256, string? SourceEvidenceId);
public sealed record AblExploreEdge(string Id, string From, string To, string Kind, string SourceEvidenceId, string EvidenceId);
public sealed record AblExploreNeed(string Id, string? NodeId, string Code, List<string> SourceEvidenceIds, string? EvidenceId);
public sealed record AblExploreGraphDraft(List<AblExploreNode> Nodes, List<AblExploreEdge> Edges, List<AblExploreNeed> Needs, List<List<string>> Cycles);
public sealed record AblExploreGraph(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string Version, DateTimeOffset CreatedUtc, string DynamicMapId, string DataMapId, AblExploreGraphDraft Graph, AblExploreLimits Limits);
public sealed record AblExplorePending(string NodeId, int Depth, string? ParentNodeId, string? ViaEdgeId, int NextEdge);
public sealed record AblExploreVisit(string NodeId, int Depth, string? ParentNodeId, string? ViaEdgeId);
public sealed record AblExploreArc(string Id, string From, string To, string EdgeId, string Disposition);
public sealed record AblExploreWalk(List<AblExploreVisit> Visits, List<AblExploreArc> Arcs, List<AblExplorePending> Frontier,
    List<string> NeedIds, List<string> CycleIds, int NewVisits, int NewEdges, bool Complete, List<string> StopReasons);
public sealed record AblExploreResult(string Id, string TaskId, int Attempt, string PlanId, string GraphId, string RootPath,
    string? PreviousResultId, DateTimeOffset CreatedUtc, AblExploreWalk Analysis, AblExploreWalkLimits Limits, Dictionary<string, string> EvidenceByArc);
public sealed record AblExploreRunReport(AblExplorePlan Plan, int Processed, string GraphState, int RemainingRoots,
    bool Cancelled, bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblExploreFrontier(string ResultId, string GraphId, string RootPath, bool KnownGraphTraversed,
    List<AblExplorePending> Frontier, List<AblExploreNeed> Needs, int FrontierCount, int NeedCount, bool Truncated, List<string> StopReasons, string ScopeStatement);
public sealed record AblExploreRoute(string ResultId, List<AblExploreNode> Nodes, List<AblExploreEdge> Edges, string ScopeStatement);
