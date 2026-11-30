namespace Rag.Core;

public sealed record DataLineageSpec(string Key);
public sealed record DataLineageLimits(int MaxNodes = 50000, int MaxEdges = 200000, int MaxEvidence = 400000)
{
    public void Validate() => Wire.Require(MaxNodes is >= 1 and <= 100000 && MaxEdges is >= 1 and <= 500000
        && MaxEvidence is >= 1 and <= 400000, "Presupuestos del linaje fuera de rango.");
}
public sealed record DataLineagePlan(string Id, string Version, string TypesResultId, string ModuleMapId, DataLineageSpec Spec,
    string InputSha256, string TaskId, long RegisteredRevision);
public sealed record DataLineageNode(string Id, string Origin, string ReferenceId, string Kind, string UnitPath, string Label,
    string SourceSha256, string? TypeName, List<string> EvidenceIds, List<string> Uncertainties);
public sealed record DataLineageEdge(string Id, string From, string To, string Kind, List<string> EvidenceIds, List<string> Uncertainties);
public sealed record DataLineageReport(List<DataLineageNode> Nodes, List<DataLineageEdge> Edges, List<List<string>> Cycles,
    List<string> UnassociatedBindingIds, List<string> PendingModuleCheckIds, string Decision);
public sealed record DataLineageResult(string Id, string Version, string PlanId, string TaskId, int Attempt, DataLineageLimits Budget, DataLineageReport Report);
public sealed record DataLineageRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled, string ScopeStatement);
public sealed record DataLineageNodePage(string ResultId, int Total, List<DataLineageNode> Items, bool Truncated, string ScopeStatement);
public sealed record DataLineageVisit(string NodeId, int Depth, string? ParentNodeId, string? ViaEdgeId);
public sealed record DataLineagePending(string NodeId, int Depth, int NextEdge);
public sealed record DataLineageTrace(string ResultId, string RootId, string Direction, List<DataLineageVisit> Visits, List<DataLineageEdge> Edges,
    List<DataLineagePending> Frontier, bool Complete, List<string> StopReasons, List<List<string>> KnownCycles, string ScopeStatement);
public sealed record DataLineageRoute(string ResultId, string Direction, bool? Reachable, bool CompleteSearch, List<DataLineageNode> Nodes, List<DataLineageEdge> Edges,
    List<string> StopReasons, int FrontierCount, string ScopeStatement);
