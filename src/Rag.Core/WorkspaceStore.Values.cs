namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateValueState(WorkspaceState state)
    {
        foreach (var (id, result) in state.Values)
        {
            Wire.Require(id == result.Id && state.Tasks.ContainsKey(result.TaskId) && state.CallContracts.ContainsKey(result.ContractResultId), "Modelo simbólico sin productor/contratos.");
            var task = state.Tasks[result.TaskId]; var input = state.CallContracts[result.ContractResultId]; var structure = state.StructureUnits[input.StructureResultId];
            var legacyStructure = structure.AdapterVersion == AblStructureAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == AblValueAnalyzer.ExtractKind && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId && task.Generation == result.Generation
                && task.UnitPath == result.UnitPath && result.Attempt >= 1 && result.Attempt <= task.Attempts && result.AdapterVersion is AblValueAnalyzer.Version or AblValueAnalyzer.LegacyVersion
                && Workspace.ValueDependencyIdentity(task, [input.TaskId], result.AdapterVersion, legacyStructure, input.UnitPath)
                && input.SnapshotId == result.SnapshotId && input.ProfileId == result.ProfileId && input.Generation == result.Generation
                && input.UnitPath == result.UnitPath && input.SourceSha256 == result.SourceSha256 && input.Analysis.Complete, "Modelo simbólico mezcla versiones/entrada parcial.");
            var unit = state.Snapshots[result.SnapshotId].Entries.Single(u => u.Path == result.UnitPath); Workspace.ValidateValueDraft(result.Analysis, structure, input, unit);
            foreach (var item in Workspace.ValueItems(result.Analysis))
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId) && state.Evidence.ContainsKey(evidenceId)
                    && state.Evidence[evidenceId].Location == item.Location && state.Evidence[evidenceId].Support == item.Support, "Hecho/paso/enlace sin evidencia simbólica exacta.");
            foreach (var evidenceId in result.EvidenceByItem.Values)
            {
                Wire.Require(state.Evidence.ContainsKey(evidenceId), "Evidencia simbólica inexistente."); var e = state.Evidence[evidenceId];
                Wire.Require(e.ProducerTaskId == result.TaskId && e.ProducerAttempt == result.Attempt && e.UnitPath == result.UnitPath, "Evidencia simbólica de otro productor/intento.");
            }
        }
        foreach (var (id, map) in state.ValueMaps)
        {
            Wire.Require(id == map.Id && state.Tasks.ContainsKey(map.TaskId) && state.ContractMaps.ContainsKey(map.ContractMapId), "Mapa simbólico sin productor/contratos.");
            Wire.Require(map.UnitResultIds is not null && map.UnitResultIds.All(state.Values.ContainsKey), "Mapa simbólico referencia unidades inexistentes.");
            var task = state.Tasks[map.TaskId]; var input = state.ContractMaps[map.ContractMapId]; map.Limits.Validate();
            Wire.Require(state.StructureMaps.TryGetValue(input.StructureMapId, out var structureMap), "Mapa simbólico sin mapa estructural base.");
            var expectedDependencies = map.UnitResultIds.Select(unitId => state.Values[unitId].TaskId).Append(input.TaskId).ToArray();
            var legacyStructure = structureMap.AdapterVersion == AblStructureAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == AblValueAnalyzer.MapKind && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts && map.AdapterVersion is AblValueAnalyzer.Version or AblValueAnalyzer.LegacyVersion
                && Workspace.ValueDependencyIdentity(task, expectedDependencies, map.AdapterVersion, legacyStructure, "inventario")
                && input.SnapshotId == map.SnapshotId && input.ProfileId == map.ProfileId && input.Generation == map.Generation
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count, "Mapa simbólico sin procedencia válida.");
            foreach (var unitId in map.UnitResultIds)
            {
                Wire.Require(state.Values.TryGetValue(unitId, out var unit) && unit.SnapshotId == map.SnapshotId && unit.ProfileId == map.ProfileId && unit.Generation == map.Generation
                    && unit.AdapterVersion == map.AdapterVersion && unit.Analysis.Complete && task.DependsOn.Contains(unit.TaskId), "Mapa simbólico mezcla entrada parcial o versión.");
            }
            var nodes = map.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal); var unitIds = map.UnitResultIds.ToHashSet(StringComparer.Ordinal);
            Wire.Require(map.Nodes.Count <= map.Limits.MaxGraphNodes && map.Links.Count <= map.Limits.MaxGraphEdges && map.Links.Select(l => l.Id).Distinct().Count() == map.Links.Count, "Mapa simbólico duplicado/fuera de presupuesto.");
            foreach (var node in map.Nodes)
            {
                Wire.Require(unitIds.Contains(node.UnitResultId) && node.Id == Wire.Id(node.UnitResultId, node.LocalId), "Nodo simbólico sin unidad/identidad.");
                var unit = state.Values[node.UnitResultId]; var source = state.StructureUnits[state.CallContracts[unit.ContractResultId].StructureResultId];
                var expected = unit.EvidenceByItem.GetValueOrDefault(node.LocalId) ?? source.EvidenceByItem.GetValueOrDefault(node.LocalId);
                Wire.Require(node.LocalId == AblStructureAnalyzer.MainScope ? node.EvidenceId is null : node.EvidenceId is not null && node.EvidenceId == expected,
                    "Nodo sin evidencia del mismo productor/entrada.");
            }
            var linkIndex = map.UnitResultIds.ToDictionary(unitId => unitId, unitId => state.Values[unitId].Analysis.Links.ToDictionary(l => Wire.Id(unitId, l.Id), StringComparer.Ordinal));
            Wire.Require(map.Links.Count == map.UnitResultIds.Sum(unitId => state.Values[unitId].Analysis.Links.Count), "Mapa simbólico con enlaces faltantes.");
            foreach (var link in map.Links)
            {
                Wire.Require(unitIds.Contains(link.UnitResultId) && nodes.ContainsKey(link.From) && nodes.ContainsKey(link.To), "Enlace simbólico sin nodos/unidad.");
                Wire.Require(linkIndex[link.UnitResultId].TryGetValue(link.Id, out var source), "Enlace simbólico sin origen.");
                var unit = state.Values[link.UnitResultId];
                Wire.Require(link.From == Wire.Id(unit.Id, source.From) && link.To == Wire.Id(unit.Id, source.To) && link.Kind == source.Kind
                    && link.EvidenceId == unit.EvidenceByItem[source.Id] && link.PriorEvidenceId == source.PriorEvidenceId && link.ContractStatus == source.ContractStatus
                    && link.ContextDependent == source.ContextDependent, "Mapa simbólico alteró extremos/evidencia/status.");
            }
            Wire.Require(map.Cycles.All(c => c.Count > 0 && c.All(nodes.ContainsKey)), "Ciclo simbólico sin nodos.");
        }
    }
}
