namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateMemberAssignmentState(WorkspaceState state)
    {
        foreach (var (id, result) in state.MemberAssignmentUnits)
        {
            var task = state.Tasks.GetValueOrDefault(result.TaskId);
            Wire.Require(id == result.Id && task is not null
                && task.Kind == AblMemberAssignmentAnalyzer.ExtractKind,
                "Salida de asignación sin tarea/unidad administrada.");
            var key = Wire.Decode<AblMemberAssignmentUnitTaskKey>(task.Key);
            Wire.Require(key is not null && Wire.Encode(key) == task.Key, "Clave persistida de asignación inválida.");
            key.Limits.Validate();
            var controlUnit = state.Controls.GetValueOrDefault(result.ControlUnitResultId);
            Wire.Require(state.ControlMaps.TryGetValue(result.ControlMapId, out var controlMap)
                && controlMap.Id == key.ControlMapId && key.ControlUnitResultId == result.ControlUnitResultId
                && controlMap.UnitResultIds.Contains(result.ControlUnitResultId, StringComparer.Ordinal)
                && controlUnit is not null,
                "Salida de asignación sin su Control v2 exacto.");
            var inputTask = state.Tasks[controlUnit.TaskId];
            Wire.Require(result.Id == Wire.Id(task.Id, result.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    controlUnit.Id, Wire.Encode(result.Analysis))
                && result.TaskId == task.Id && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && result.SnapshotId == task.SnapshotId && result.ProfileId == task.ProfileId && result.Generation == task.Generation
                && result.UnitPath == task.UnitPath && result.SourceSha256 == controlUnit.SourceSha256
                && result.AdapterVersion == AblMemberAssignmentAnalyzer.Version
                && task.SnapshotId == controlMap.SnapshotId && task.ProfileId == controlMap.ProfileId
                && task.Generation == controlMap.Generation && inputTask.SnapshotId == task.SnapshotId
                && inputTask.ProfileId == task.ProfileId && inputTask.Generation == task.Generation
                && controlUnit.SnapshotId == task.SnapshotId && controlUnit.ProfileId == task.ProfileId
                && controlUnit.Generation == task.Generation && controlUnit.UnitPath == task.UnitPath
                && controlUnit.Analysis.Complete && controlUnit.AdapterVersion is AblControlAnalyzer.ObjectScopesVersion or AblControlAnalyzer.Version,
                "Salida de asignación mezcló intento, fuente, perfil o activación.");
            var dependencies = new[] { controlMap.TaskId, controlUnit.TaskId }.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            Wire.Require(task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(dependencies),
                "Tarea de asignación no depende del Control v2/mapa exactos.");
            var entry = state.Snapshots[result.SnapshotId].Entries.SingleOrDefault(x => x.Path == result.UnitPath
                && x.State == EntryState.Incluida && !x.IsDirectory && x.Sha256 == result.SourceSha256);
            Wire.Require(entry is not null && AblMemberAssignmentAnalyzer.Supports(entry.Path),
                "Salida de asignación no refiere a unidad inventariada incluida.");
            Workspace.ValidateMemberAssignmentDraft(result.Analysis, entry!, controlUnit, controlMap, key.Limits);
            if (result.Attempt == task.Attempts && task.State == WorkState.Resuelta)
                Wire.Require(result.Analysis.Complete, "La tarea resuelta tiene una salida parcial de asignación.");
            if (result.Attempt == task.Attempts && task.State == WorkState.Parcial)
                Wire.Require(!result.Analysis.Complete, "La tarea parcial tiene una salida completa de asignación.");
            Wire.Require(result.EvidenceByItem is not null, "Salida de asignación sin índice de evidencia.");

            var expectedItems = result.Analysis.Assignments.SelectMany(AblMemberAssignmentAnalyzer.EvidenceItems).ToList();
            Wire.Require(result.EvidenceByItem.Count == expectedItems.Count
                && result.EvidenceByItem.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(expectedItems.Select(x => x.Key)),
                "Salida de asignación con claves de evidencia faltantes/extra.");
            var dependencyFingerprint = Wire.Hash(Wire.Encode(task.DependsOn.Order(StringComparer.Ordinal).ToArray()));
            foreach (var item in expectedItems)
            {
                var evidenceId = result.EvidenceByItem[item.Key];
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence)
                    && evidence.Id == evidenceId && evidence.SnapshotId == result.SnapshotId
                    && evidence.ProfileId == result.ProfileId && evidence.Generation == result.Generation
                    && evidence.SourceId == task.SourceId && evidence.UnitPath == result.UnitPath
                    && evidence.SourceSha256 == result.SourceSha256 && evidence.Location == item.Location
                    && evidence.Support == Support.Extraido
                    && evidence.Claim == Workspace.MemberAssignmentEvidenceClaim(item.Key)
                    && evidence.Origin == AblMemberAssignmentAnalyzer.Version + "; bytes verificados contra inventario; RHS opaco."
                    && evidence.ProducerTaskId == result.TaskId && evidence.ProducerAttempt == result.Attempt
                    && evidence.ProducerDependenciesFingerprint == dependencyFingerprint,
                    "Evidencia de asignación no conserva localizador/procedencia/claim exactos.");
            }
        }

        foreach (var (id, map) in state.MemberAssignmentMaps)
        {
            var task = state.Tasks.GetValueOrDefault(map.TaskId);
            Wire.Require(id == map.Id && task is not null
                && task.Kind == AblMemberAssignmentAnalyzer.MapKind,
                "Mapa de asignación sin tarea administrada.");
            var key = Wire.Decode<AblMemberAssignmentMapTaskKey>(task.Key);
            Wire.Require(key is not null && Wire.Encode(key) == task.Key, "Clave persistida de mapa de asignación inválida.");
            key.Limits.Validate();
            Wire.Require(state.ControlMaps.TryGetValue(map.ControlMapId, out var controlMap)
                && controlMap.Id == key.ControlMapId && state.Tasks.ContainsKey(controlMap.TaskId),
                "Mapa de asignación sin mapa de control explícito.");
            Wire.Require(map.Id == Wire.Id(task.Id, map.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    controlMap.Id, Wire.Encode(map.UnitResultIds), Wire.Encode(map.Assignments), Wire.Encode(map.Skipped),
                    Wire.Encode(map.Diagnostics), Wire.Encode(map.Limits))
                && map.TaskId == task.Id && map.Attempt >= 1 && map.Attempt <= task.Attempts
                && map.SnapshotId == task.SnapshotId && map.ProfileId == task.ProfileId && map.Generation == task.Generation
                && map.AdapterVersion == AblMemberAssignmentAnalyzer.Version && map.Limits == key.Limits
                && task.SnapshotId == controlMap.SnapshotId && task.ProfileId == controlMap.ProfileId
                && task.Generation == controlMap.Generation,
                "Mapa de asignación mezcló identidad, versión, límites o activación.");
            Wire.Require(map.UnitResultIds is not null && map.ControlUnitResultIds is not null
                && map.Assignments is not null && map.Skipped is not null && map.Diagnostics is not null
                && map.UnitResultIds.Count == map.ControlUnitResultIds.Count
                && map.UnitResultIds.Distinct(StringComparer.Ordinal).Count() == map.UnitResultIds.Count
                && map.ControlUnitResultIds.Distinct(StringComparer.Ordinal).Count() == map.ControlUnitResultIds.Count
                && map.UnitResultIds.Count == controlMap.UnitResultIds.Count
                && map.Assignments.Count <= map.Limits.MaxMapAssignments,
                "Mapa de asignación incompleto, duplicado o fuera de presupuesto.");
            var units = map.UnitResultIds.Select(unitId => state.MemberAssignmentUnits.TryGetValue(unitId, out var unit) ? unit : null)
                .ToList();
            Wire.Require(units.All(x => x is not null), "Mapa de asignación con unidad ausente.");
            var orderedUnits = units.Select(x => x!).OrderBy(x => x.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal).ToList();
            Wire.Require(map.UnitResultIds.SequenceEqual(orderedUnits.Select(x => x.Id), StringComparer.Ordinal)
                && map.ControlUnitResultIds.SequenceEqual(orderedUnits.Select(x => x.ControlUnitResultId), StringComparer.Ordinal)
                && orderedUnits.All(x => x.Analysis.Complete && x.ControlMapId == controlMap.Id
                    && x.Analysis.Limits == map.Limits
                    && x.SnapshotId == map.SnapshotId && x.ProfileId == map.ProfileId && x.Generation == map.Generation)
                && map.ControlUnitResultIds.ToHashSet(StringComparer.Ordinal).SetEquals(controlMap.UnitResultIds),
                "Mapa mezcla unidades incompletas, orden alterado o ControlMap distinto.");
            var unitTasks = orderedUnits.Select(x => state.Tasks[x.TaskId]).ToList();
            var expectedDependencies = unitTasks.Select(x => x.Id).Append(controlMap.TaskId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            Wire.Require(task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(expectedDependencies),
                "Tarea de mapa no depende exactamente de ControlMap y resultados por unidad.");
            var assignments = orderedUnits.SelectMany(x => x.Analysis.Assignments).ToList();
            var skipped = orderedUnits.SelectMany(x => x.Analysis.Skipped).ToList();
            var diagnostics = orderedUnits.SelectMany(x => x.Analysis.Diagnostics).ToList();
            Wire.Require(assignments.Count <= map.Limits.MaxMapAssignments
                && assignments.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == assignments.Count
                && Wire.Encode(assignments) == Wire.Encode(map.Assignments)
                && Wire.Encode(skipped) == Wire.Encode(map.Skipped)
                && Wire.Encode(diagnostics) == Wire.Encode(map.Diagnostics),
                "Contenido agregado de mapa no corresponde a sus unidades completas.");
        }
    }
}
