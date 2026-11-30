namespace Rag.Core;

internal static class DataLineageWalker
{
    internal static DataLineageTrace Trace(DataLineageResult result, string root, string direction, int maxDepth, int maxNodes, int maxEdges, CancellationToken cancellation)
    {
        Wire.Require(direction is "incoming" or "outgoing" && maxDepth is >= 0 and <= 256 && maxNodes is >= 1 and <= 100000 && maxEdges is >= 1 and <= 500000, "Dirección/presupuestos de traza inválidos.");
        Wire.Require(result.Report.Nodes.Any(n => n.Id == root), "Nodo ajeno al resultado de linaje.");
        var index = result.Report.Edges.GroupBy(e => direction == "outgoing" ? e.From : e.To).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var visits = new Dictionary<string, DataLineageVisit>(StringComparer.Ordinal) { [root] = new(root, 0, null, null) }; var included = new Dictionary<string, DataLineageEdge>(StringComparer.Ordinal);
        var pending = new List<DataLineagePending>(); var reasons = new HashSet<string>(StringComparer.Ordinal); var queue = new Queue<string>(); queue.Enqueue(root); var stopped = false;
        while (queue.TryDequeue(out var id))
        {
            var visit = visits[id]; var edges = index.GetValueOrDefault(id) ?? [];
            if (cancellation.IsCancellationRequested) { reasons.Add("CANCELLED"); pending.Add(new(id, visit.Depth, 0)); stopped = true; break; }
            if (visit.Depth >= maxDepth && edges.Count > 0) { reasons.Add("DEPTH_BUDGET"); pending.Add(new(id, visit.Depth, 0)); continue; }
            for (var i = 0; i < edges.Count; i++)
            {
                var edge = edges[i]; var next = direction == "outgoing" ? edge.To : edge.From;
                if (cancellation.IsCancellationRequested) { reasons.Add("CANCELLED"); pending.Add(new(id, visit.Depth, i)); stopped = true; break; }
                if (!visits.ContainsKey(next) && visits.Count >= maxNodes) { reasons.Add("NODE_BUDGET"); pending.Add(new(id, visit.Depth, i)); stopped = true; break; }
                if (!included.ContainsKey(edge.Id) && included.Count >= maxEdges) { reasons.Add("EDGE_BUDGET"); pending.Add(new(id, visit.Depth, i)); stopped = true; break; }
                included.TryAdd(edge.Id, edge);
                if (visits.TryAdd(next, new(next, visit.Depth + 1, id, edge.Id))) queue.Enqueue(next);
            }
            if (stopped) break;
        }
        if (stopped) foreach (var id in queue) pending.Add(new(id, visits[id].Depth, 0));
        var selected = visits.Keys.ToHashSet(StringComparer.Ordinal);
        return new(result.Id, root, direction, visits.Values.ToList(), included.Values.ToList(), pending, pending.Count == 0 && !cancellation.IsCancellationRequested,
            reasons.Order(StringComparer.Ordinal).ToList(), result.Report.Cycles.Where(c => c.Any(selected.Contains)).ToList(), DataLineageProjection.Scope);
    }
    internal static DataLineageRoute Route(DataLineageResult result, string from, string to, string direction, int maxDepth, int maxNodes, int maxEdges, CancellationToken cancellation)
    {
        Wire.Require(result.Report.Nodes.Any(n => n.Id == to), "Destino ajeno al resultado de linaje.");
        var trace = Trace(result, from, direction, maxDepth, maxNodes, maxEdges, cancellation); var visits = trace.Visits.ToDictionary(v => v.NodeId, StringComparer.Ordinal);
        if (!visits.TryGetValue(to, out var current)) return new(result.Id, direction, trace.Complete ? false : null, trace.Complete, [], [], trace.StopReasons, trace.Frontier.Count, DataLineageProjection.Scope);
        var nodes = new List<string>(); var edges = new List<string>();
        while (current is not null) { nodes.Add(current.NodeId); if (current.ViaEdgeId is not null) edges.Add(current.ViaEdgeId); current = current.ParentNodeId is null ? null : visits[current.ParentNodeId]; }
        nodes.Reverse(); edges.Reverse(); var nodeIndex = result.Report.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal); var edgeIndex = result.Report.Edges.ToDictionary(e => e.Id, StringComparer.Ordinal);
        return new(result.Id, direction, true, trace.Complete, nodes.Select(id => nodeIndex[id]).ToList(), edges.Select(id => edgeIndex[id]).ToList(), trace.StopReasons, trace.Frontier.Count, DataLineageProjection.Scope);
    }
}
