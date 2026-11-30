namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateCallState(WorkspaceState state)
    {
        foreach (var (id, result) in state.CallContracts)
        {
            Wire.Require(id == result.Id && state.Tasks.ContainsKey(result.TaskId) && state.StructureUnits.ContainsKey(result.StructureResultId), "Contrato sin productor/estructura.");
            var task = state.Tasks[result.TaskId]; var input = state.StructureUnits[result.StructureResultId];
            var legacyStructure = input.AdapterVersion == AblStructureAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == AblCallAnalyzer.ExtractKind && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId
                && task.Generation == result.Generation && task.UnitPath == result.UnitPath && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && result.AdapterVersion == AblCallAnalyzer.Version
                && Workspace.DependencyIdentity(task, [input.TaskId], legacyStructure, input.UnitPath)
                && input.SnapshotId == result.SnapshotId && input.ProfileId == result.ProfileId && input.Generation == result.Generation
                && input.UnitPath == result.UnitPath && input.SourceSha256 == result.SourceSha256 && input.Analysis.Complete, "Contrato mezcla procedencia/entrada parcial.");
            var unit = state.Snapshots[result.SnapshotId].Entries.Single(x => x.Path == result.UnitPath);
            Workspace.ValidateCallDraft(result.Analysis, input, unit);
            var calls = input.Analysis.Calls.ToDictionary(x => x.Id, StringComparer.Ordinal);
            foreach (var check in result.Analysis.Checks)
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(check.Id, out var checkId) && state.Evidence.ContainsKey(checkId)
                    && state.Evidence[checkId].Support == Support.Inferido && state.Evidence[checkId].Location == calls[check.CallId].Location, "Comparación sin evidencia derivada de su llamada.");
                foreach (var actual in check.Arguments)
                    Wire.Require(result.EvidenceByItem.TryGetValue(actual.Id, out var actualId) && state.Evidence.ContainsKey(actualId)
                        && state.Evidence[actualId].Support == Support.Extraido && state.Evidence[actualId].Location == actual.Location, "Argumento sin evidencia extraída exacta.");
            }
            foreach (var evidenceId in result.EvidenceByItem.Values)
            {
                Wire.Require(state.Evidence.ContainsKey(evidenceId), "Contrato sin evidencia."); var evidence = state.Evidence[evidenceId];
                Wire.Require(evidence.ProducerTaskId == result.TaskId && evidence.ProducerAttempt == result.Attempt && evidence.UnitPath == result.UnitPath,
                    "Evidencia de contrato de otro productor/intento.");
            }
        }
        foreach (var (id, map) in state.ContractMaps)
        {
            Wire.Require(id == map.Id && state.Tasks.ContainsKey(map.TaskId) && state.StructureMaps.ContainsKey(map.StructureMapId), "Mapa de contratos sin productor/estructura.");
            Wire.Require(map.UnitResultIds is not null && map.UnitResultIds.All(state.CallContracts.ContainsKey), "Mapa de contratos referencia unidades inexistentes.");
            var task = state.Tasks[map.TaskId]; var structureMap = state.StructureMaps[map.StructureMapId]; map.Limits.Validate();
            var expectedDependencies = map.UnitResultIds.Select(unitId => state.CallContracts[unitId].TaskId).Append(structureMap.TaskId).ToArray();
            var legacyStructure = structureMap.AdapterVersion == AblStructureAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == AblCallAnalyzer.MapKind && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts && map.AdapterVersion == AblCallAnalyzer.Version
                && Workspace.DependencyIdentity(task, expectedDependencies, legacyStructure, "inventario")
                && structureMap.SnapshotId == map.SnapshotId && structureMap.ProfileId == map.ProfileId && structureMap.Generation == map.Generation
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count, "Mapa de contratos sin procedencia válida.");
            var rows = 0L; var nodes = 0L; var allChecks = new List<AblCallCheck>();
            foreach (var unitId in map.UnitResultIds)
            {
                Wire.Require(state.CallContracts.ContainsKey(unitId), "Mapa de contratos sin unidad."); var unit = state.CallContracts[unitId];
                Wire.Require(unit.SnapshotId == map.SnapshotId && unit.ProfileId == map.ProfileId && unit.Generation == map.Generation
                    && unit.Analysis.Complete && task.DependsOn.Contains(unit.TaskId), "Mapa mezcla contratos parciales/versiones.");
                nodes += unit.Analysis.Signatures.Count + unit.Analysis.Checks.Sum(c => 1L + c.Arguments.Count);
                rows += unit.Analysis.Checks.Sum(c => Math.Max(1L, c.Matches.Count)); allChecks.AddRange(unit.Analysis.Checks);
            }
            Wire.Require(nodes <= map.Limits.MaxGraphNodes && rows <= map.Limits.MaxGraphEdges && rows == map.Relations.Count, "Mapa de contratos fuera de presupuesto/incompleto.");
            var counts = allChecks.GroupBy(x => x.Status).ToDictionary(x => x.Key, x => x.Count());
            Wire.Require(counts.Count == map.ChecksByStatus.Count && counts.All(x => map.ChecksByStatus.GetValueOrDefault(x.Key) == x.Value), "Resumen de contratos inconsistente.");
            var rowIds = new HashSet<string>(StringComparer.Ordinal);
            var unitIds = map.UnitResultIds.ToHashSet(StringComparer.Ordinal);
            var checkIndex = map.UnitResultIds.ToDictionary(unitId => unitId, unitId => state.CallContracts[unitId].Analysis.Checks.ToDictionary(c => c.Id, StringComparer.Ordinal));
            foreach (var row in map.Relations)
            {
                Wire.Require(unitIds.Contains(row.UnitResultId) && rowIds.Add(row.UnitResultId + ":" + row.CheckId + ":" + row.Position), "Fila duplicada/de otra unidad.");
                var unit = state.CallContracts[row.UnitResultId]; var input = state.StructureUnits[unit.StructureResultId];
                Wire.Require(checkIndex[row.UnitResultId].TryGetValue(row.CheckId, out var check), "Fila sin comprobación.");
                var match = row.Position > 0 && row.Position <= check.Matches.Count ? check.Matches[row.Position - 1] : null;
                var actual = row.ArgumentId is null ? null : row.Position > 0 && row.Position <= check.Arguments.Count ? check.Arguments[row.Position - 1] : null;
                Wire.Require(row.Status == check.Status && row.CallEvidenceId == input.EvidenceByItem[check.CallId] && row.CheckEvidenceId == unit.EvidenceByItem[check.Id]
                    && row.SignatureEvidenceId == (check.RoutineId is null ? null : input.EvidenceByItem[check.RoutineId])
                    && row.SignatureBodyEvidenceId == (check.RoutineId is null ? null : input.EvidenceByItem.GetValueOrDefault("body:" + check.RoutineId)), "Fila sin evidencias de llamada/definición.");
                Wire.Require(match is null ? check.Matches.Count == 0 && row.Position == 0 && row.ArgumentId is null && row.ParameterId is null
                    && row.Mode == AblComparison.NotRequired && row.Type == AblComparison.NotRequired && row.Writable == AblComparison.NotRequired
                    : row.ArgumentId == match.ArgumentId && row.ParameterId == match.ParameterId && row.Mode == match.Mode && row.Type == match.Type && row.Writable == match.Writable,
                    "Fila no corresponde a posiciones/proofs del contrato.");
                Wire.Require(row.ArgumentEvidenceId == (actual is null ? null : unit.EvidenceByItem[actual.Id])
                    && row.ParameterEvidenceId == (row.ParameterId is null ? null : input.EvidenceByItem[row.ParameterId])
                    && row.TypeDeclarationEvidenceId == (actual?.DeclarationId is null ? null : input.EvidenceByItem[actual.DeclarationId]), "Extremos de correspondencia/evidencia alterados.");
            }
        }
    }
}
