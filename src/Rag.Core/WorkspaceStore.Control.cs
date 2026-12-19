namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateControlState(WorkspaceState state)
    {
        foreach (var (id, result) in state.Controls)
        {
            Wire.Require(id == result.Id && state.Tasks.ContainsKey(result.TaskId) && state.AblUnits.ContainsKey(result.LexicalResultId), "Control sin productor/entrada léxica.");
            var task = state.Tasks[result.TaskId]; var input = state.AblUnits[result.LexicalResultId];
            var legacy = result.AdapterVersion == AblControlAnalyzer.LegacyVersion;
            Wire.Require((legacy ? task.Kind == AblControlAnalyzer.LegacyExtractKind
                : result.AdapterVersion == AblControlAnalyzer.ObjectScopesVersion ? task.Kind == AblControlAnalyzer.ObjectScopesExtractKind
                : result.AdapterVersion == AblControlAnalyzer.Version && task.Kind == AblControlAnalyzer.ExtractKind)
                && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId && task.Generation == result.Generation
                && task.UnitPath == result.UnitPath && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && task.DependsOn.SequenceEqual([input.TaskId]) && input.SnapshotId == result.SnapshotId && input.ProfileId == result.ProfileId && input.Generation == result.Generation
                && input.UnitPath == result.UnitPath && input.SourceSha256 == result.SourceSha256 && input.Analysis.Complete, "Control mezcla procedencia o entrada parcial.");
            var unit = state.Snapshots[result.SnapshotId].Entries.Single(e => e.Path == result.UnitPath);
            Workspace.ValidateControlDraft(result.Analysis, unit, !legacy, result.AdapterVersion == AblControlAnalyzer.Version);
            foreach (var item in Workspace.ControlItems(result.Analysis)) Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId)
                && state.Evidence.ContainsKey(evidenceId) && state.Evidence[evidenceId].Location == item.Location && state.Evidence[evidenceId].Support == item.Support,
                "Nodo/rama/condición sin evidencia de control exacta.");
            foreach (var evidenceId in result.EvidenceByItem.Values)
            {
                Wire.Require(state.Evidence.ContainsKey(evidenceId), "Evidencia de control inexistente."); var e = state.Evidence[evidenceId];
                Wire.Require(e.ProducerTaskId == result.TaskId && e.ProducerAttempt == result.Attempt && e.UnitPath == result.UnitPath, "Evidencia de control de otro productor/intento.");
            }
        }
        foreach (var (id, map) in state.ControlMaps)
        {
            Wire.Require(id == map.Id && state.Tasks.ContainsKey(map.TaskId) && state.AblGraphs.ContainsKey(map.LexicalMapId), "Mapa de control sin productor/entrada.");
            var task = state.Tasks[map.TaskId]; var input = state.AblGraphs[map.LexicalMapId]; map.Limits.Validate();
            var legacy = map.AdapterVersion == AblControlAnalyzer.LegacyVersion;
            Wire.Require((legacy ? task.Kind == AblControlAnalyzer.LegacyMapKind
                : map.AdapterVersion == AblControlAnalyzer.ObjectScopesVersion ? task.Kind == AblControlAnalyzer.ObjectScopesMapKind
                : map.AdapterVersion == AblControlAnalyzer.Version && task.Kind == AblControlAnalyzer.MapKind)
                && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts && task.DependsOn.Contains(input.TaskId)
                && input.SnapshotId == map.SnapshotId && input.ProfileId == map.ProfileId && input.Generation == map.Generation && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count,
                "Mapa de control sin procedencia válida.");
            var unitIds = map.UnitResultIds.ToHashSet(StringComparer.Ordinal);
            foreach (var unitId in unitIds) Wire.Require(state.Controls.TryGetValue(unitId, out var unit) && unit.Analysis.Complete && task.DependsOn.Contains(unit.TaskId)
                && unit.AdapterVersion == map.AdapterVersion && unit.SnapshotId == map.SnapshotId && unit.ProfileId == map.ProfileId
                && unit.Generation == map.Generation, "Mapa mezcla control parcial/versiones.");
            Wire.Require(task.DependsOn.Count == unitIds.Count + 1 && unitIds.Select(unitId => state.Controls[unitId].TaskId).Distinct().Count() == unitIds.Count,
                "Mapa de control con dependencias ajenas o productores duplicados.");
            Wire.Require(map.Nodes.Count <= map.Limits.MaxGraphNodes && map.Edges.Count <= map.Limits.MaxGraphEdges
                && map.Nodes.Count == unitIds.Sum(unitId => state.Controls[unitId].Analysis.Nodes.Count) && map.Edges.Count == unitIds.Sum(unitId => state.Controls[unitId].Analysis.Edges.Count),
                "Mapa de control incompleto/fuera de presupuesto.");
            var nodes = map.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
            var nodeIndex = unitIds.ToDictionary(unitId => unitId, unitId => state.Controls[unitId].Analysis.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal));
            var edgeIndex = unitIds.ToDictionary(unitId => unitId, unitId => state.Controls[unitId].Analysis.Edges.ToDictionary(e => Wire.Id(unitId, e.Id), StringComparer.Ordinal));
            foreach (var node in map.Nodes)
            {
                Wire.Require(unitIds.Contains(node.UnitResultId) && node.Id == Wire.Id(node.UnitResultId, node.LocalId) && nodeIndex[node.UnitResultId].ContainsKey(node.LocalId), "Nodo de control sin identidad/unidad.");
                var unit = state.Controls[node.UnitResultId];
                Wire.Require(Wire.Encode(node.Node) == Wire.Encode(nodeIndex[unit.Id][node.LocalId]) && node.EvidenceId == unit.EvidenceByItem.GetValueOrDefault(node.LocalId)
                    && node.GuardEvidenceId == unit.EvidenceByItem.GetValueOrDefault("guard:" + node.LocalId), "Nodo de mapa alteró control/evidencia.");
            }
            Wire.Require(map.Edges.Select(e => e.Id).Distinct().Count() == map.Edges.Count, "Aristas de control duplicadas.");
            foreach (var edge in map.Edges)
            {
                Wire.Require(unitIds.Contains(edge.UnitResultId) && nodes.ContainsKey(edge.From) && nodes.ContainsKey(edge.To), "Arista de control sin nodos.");
                Wire.Require(edgeIndex[edge.UnitResultId].TryGetValue(edge.Id, out var source), "Arista de control sin origen."); var unit = state.Controls[edge.UnitResultId];
                Wire.Require(edge.From == Wire.Id(unit.Id, source.From) && edge.To == Wire.Id(unit.Id, source.To) && edge.Kind == source.Kind
                    && edge.EvidenceId == unit.EvidenceByItem.GetValueOrDefault(source.Id), "Arista de control alteró extremos/evidencia.");
            }
            Wire.Require(map.Cycles.All(c => c.Count > 0 && c.All(nodes.ContainsKey)), "Ciclo de control sin nodos.");
        }
    }
}
