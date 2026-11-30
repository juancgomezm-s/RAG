namespace Rag.Core;

internal sealed class AblExploreBudgetException(string message) : Exception(message);
internal static class AblExploreGraphBuilder
{
    internal const string Version = "abl-exploration/1", GraphKind = "abl.explore-graph.v1", WalkKind = "abl.explore.v1";
    internal static string UnitId(string snapshotId, string path) => Wire.Id("explore-unit", snapshotId, path);
    internal static int Priority(WorkspaceState state, AblDynamicMap dynamic, AblDataMap data, string path)
        => 10 + Math.Min(90, dynamic.Graph.Resolutions.Count(r => state.DynamicUnits[r.UnitResultId].UnitPath == path) * 2
            + data.Graph.Bindings.Count(b => state.DataUnits[b.UnitResultId].UnitPath == path && b.Status is not ("NominalCandidate" or "LocalDeclaration")));
    internal static AblExploreGraphDraft Build(WorkspaceState state, AblDynamicMap dynamic, AblDataMap data, AblExploreLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate(); var snapshot = state.Snapshots[dynamic.SnapshotId];
        var module = state.ModuleMaps[dynamic.ModuleMapId]; var value = state.ValueMaps[module.ValueMapId];
        var structure = state.StructureMaps[state.ContractMaps[value.ContractMapId].StructureMapId]; var lexical = state.AblGraphs[structure.LexicalGraphId];
        var schema = state.SchemaMaps[data.SchemaMapId]; var nodes = new List<AblExploreNode>(); var edges = new List<AblExploreEdge>(); var needs = new List<AblExploreNeed>();
        void Node(AblExploreNode node) { cancellation.ThrowIfCancellationRequested(); if (nodes.Count >= limits.MaxNodes) throw new AblExploreBudgetException("Presupuesto de nodos de exploración agotado."); nodes.Add(node); }
        void Need(string? nodeId, string code, string sourceKey, params string[] evidence)
        {
            cancellation.ThrowIfCancellationRequested(); if (needs.Count >= limits.MaxNeeds) throw new AblExploreBudgetException("Presupuesto de preguntas/huecos agotado.");
            needs.Add(new(Wire.Id(nodeId ?? "scope", code, sourceKey), nodeId, code, evidence.Distinct().Order(StringComparer.Ordinal).ToList(), null));
        }
        void Edge(string from, string to, string kind, string sourceKey, string evidence)
        {
            cancellation.ThrowIfCancellationRequested(); if (edges.Count >= limits.MaxEdges) throw new AblExploreBudgetException("Presupuesto de relaciones de exploración agotado.");
            edges.Add(new(Wire.Id(from, to, kind, sourceKey), from, to, kind, evidence, ""));
        }
        var unitIds = lexical.Nodes.ToDictionary(path => path, path => UnitId(snapshot.Id, path), StringComparer.Ordinal);
        foreach (var path in lexical.Nodes.Order(StringComparer.Ordinal))
        {
            var entry = snapshot.Entries.Single(e => e.Path == path); Node(new(unitIds[path], "Unit", path, path, entry.Sha256!, null));
        }
        var objects = schema.Objects.Where(o => o.Definition.Kind is "Table" or "Field").ToList();
        var objectIds = objects.ToDictionary(o => o.Id, o => Wire.Id("explore-schema", schema.Id, o.Id), StringComparer.Ordinal);
        foreach (var obj in objects)
        {
            var unit = state.Schemas[obj.UnitResultId]; Node(new(objectIds[obj.Id], obj.Definition.Kind, obj.Definition.Name, unit.UnitPath, unit.SourceSha256, obj.EvidenceId));
        }
        foreach (var field in objects.Where(o => o.Definition.Kind == "Field"))
        {
            var table = objects.Single(o => o.Definition.Kind == "Table" && o.UnitResultId == field.UnitResultId && o.LocalId == field.Definition.ParentId);
            Edge(objectIds[field.Id], objectIds[table.Id], "FieldOfCandidate", field.Id, field.EvidenceId);
        }
        foreach (var edge in lexical.Edges)
        {
            if (edge.To is not null && edge.Binding == AblBinding.CandidateInInventory && edge.Kind is AblReferenceKind.Include or AblReferenceKind.RunExternal)
                Edge(unitIds[edge.From], unitIds[edge.To], edge.Kind == AblReferenceKind.Include ? "IncludeCandidate" : "CallCandidate", edge.EvidenceId, edge.EvidenceId);
            if (edge.To is null || edge.ContextDependent) Need(unitIds[edge.From], "LEXICAL_" + edge.Binding, edge.EvidenceId, edge.EvidenceId);
        }
        foreach (var call in dynamic.Graph.Resolutions)
        {
            var path = state.DynamicUnits[call.UnitResultId].UnitPath; var from = unitIds[path];
            foreach (var candidate in call.Candidates.Where(c => c.TargetUnitPath is not null && unitIds.ContainsKey(c.TargetUnitPath)))
                Edge(from, unitIds[candidate.TargetUnitPath!], "DynamicTargetCandidate", candidate.Id, candidate.EvidenceId);
            Need(from, "DYNAMIC_" + call.State, call.Id, call.CallEvidenceId, call.EvidenceId);
        }
        foreach (var binding in data.Graph.Bindings)
        {
            var unit = unitIds[state.DataUnits[binding.UnitResultId].UnitPath];
            foreach (var candidate in binding.CandidateIds.Where(objectIds.ContainsKey))
            {
                var writes = binding.Role is "WriteField" or "WriteName" or "CreateRecord" or "DeleteRecord";
                Edge(writes ? unit : objectIds[candidate], writes ? objectIds[candidate] : unit,
                    writes ? "WriteUseCandidate" : "ReadUseCandidate", binding.Id + ":" + candidate, binding.EvidenceId);
            }
            if (binding.Status != "LocalDeclaration") Need(unit, "DATA_" + binding.Status, binding.Id, binding.SourceEvidenceId, binding.EvidenceId);
        }
        Need(null, "BUSINESS_REFERENCE_AND_RUNTIME_NOT_VALIDATED", snapshot.Id);
        if (snapshot.IsPartial) Need(null, "INVENTORY_PARTIAL", snapshot.Id);
        if (snapshot.Profile.Unknowns().Count > 0) Need(null, "PROFILE_UNKNOWN", snapshot.Id);
        var cycleTasks = nodes.ToDictionary(n => n.Id, n => new WorkItem { Id = n.Id }, StringComparer.Ordinal);
        foreach (var e in edges) cycleTasks[e.From].DependsOn.Add(e.To);
        return new(nodes, edges, needs, DependencyGraph.Cycles(cycleTasks));
    }
}
