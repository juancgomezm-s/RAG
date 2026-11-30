namespace Rag.Core;

internal static class AblExploreWalker
{
    internal static AblExploreWalk Advance(AblExploreGraph graph, string rootPath, string direction, AblExploreWalkLimits limits,
        AblExploreResult? previous = null, CancellationToken cancellation = default)
    {
        limits.Validate(); Wire.Require(direction is "incoming" or "outgoing" or "both", "Dirección de exploración inválida.");
        Wire.Require(previous is null || previous.GraphId == graph.Id && previous.RootPath == rootPath && limits.MaxDepth >= previous.Limits.MaxDepth,
            "Checkpoint de otro mapa/entrada o profundidad reducida.");
        var root = AblExploreGraphBuilder.UnitId(graph.SnapshotId, rootPath); Wire.Require(graph.Graph.Nodes.Any(n => n.Id == root && n.Kind == "Unit"), "Entrada fuera del mapa de exploración.");
        var visits = previous?.Analysis.Visits.ToList() ?? []; var arcs = previous?.Analysis.Arcs.ToList() ?? [];
        var frontier = previous?.Analysis.Frontier.ToList() ?? [new AblExplorePending(root, 0, null, null, 0)];
        var seen = visits.Select(v => v.NodeId).ToHashSet(StringComparer.Ordinal); var pending = frontier.Select(f => f.NodeId).ToHashSet(StringComparer.Ordinal);
        var adjacency = graph.Graph.Nodes.ToDictionary(n => n.Id, _ => new List<(AblExploreEdge Edge, string To)>(), StringComparer.Ordinal);
        foreach (var edge in graph.Graph.Edges)
        {
            if (direction is "outgoing" or "both") adjacency[edge.From].Add((edge, edge.To));
            if (direction is "incoming" or "both" && edge.From != edge.To) adjacency[edge.To].Add((edge, edge.From));
        }
        foreach (var list in adjacency.Values) list.Sort((a, b) => StringComparer.Ordinal.Compare(a.Edge.Id, b.Edge.Id));
        var priorities = graph.Graph.Needs.Where(n => n.NodeId is not null).GroupBy(n => n.NodeId!).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var newVisits = 0; var newEdges = 0; var reasons = new List<string>();
        while (frontier.Count > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            frontier = frontier.OrderBy(f => f.Depth).ThenByDescending(f => priorities.GetValueOrDefault(f.NodeId)).ThenBy(f => f.NodeId, StringComparer.Ordinal).ToList();
            var frame = frontier[0];
            if (frame.Depth > limits.MaxDepth) { reasons.Add("DEPTH_LIMIT"); break; }
            if (!seen.Contains(frame.NodeId))
            {
                if (newVisits >= limits.MaxVisits) { reasons.Add("VISIT_BUDGET"); break; }
                seen.Add(frame.NodeId); newVisits++; visits.Add(new(frame.NodeId, frame.Depth, frame.ParentNodeId, frame.ViaEdgeId));
            }
            var neighbors = adjacency[frame.NodeId]; var next = frame.NextEdge;
            for (; next < neighbors.Count; next++)
            {
                cancellation.ThrowIfCancellationRequested(); if (newEdges >= limits.MaxEdges) break;
                var neighbor = neighbors[next]; var disposition = seen.Contains(neighbor.To) ? "AlreadyVisited" : pending.Contains(neighbor.To) ? "AlreadyScheduled" : "Queued";
                arcs.Add(new(Wire.Id(root, frame.NodeId, neighbor.Edge.Id, neighbor.To), frame.NodeId, neighbor.To, neighbor.Edge.Id, disposition)); newEdges++;
                if (disposition == "Queued") { pending.Add(neighbor.To); frontier.Add(new(neighbor.To, frame.Depth + 1, frame.NodeId, neighbor.Edge.Id, 0)); }
            }
            if (next < neighbors.Count) { frontier[0] = frame with { NextEdge = next }; reasons.Add("EDGE_BUDGET"); break; }
            frontier.RemoveAt(0); pending.Remove(frame.NodeId);
        }
        var needs = graph.Graph.Needs.Where(n => n.NodeId is null || seen.Contains(n.NodeId)).Select(n => n.Id).Order(StringComparer.Ordinal).ToList();
        var cycles = graph.Graph.Cycles.Where(c => c.Any(seen.Contains)).Select(c => Wire.Id(Wire.Encode(c))).Order(StringComparer.Ordinal).ToList();
        return new(visits, arcs, frontier, needs, cycles, newVisits, newEdges, frontier.Count == 0, reasons);
    }
}
