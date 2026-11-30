namespace Rag.Core;

public sealed partial class Workspace
{
    internal static void ValidateModuleDraft(AblModuleDraft draft, AblStructureResult structure, AblCallResult contracts, InventoryEntry unit)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.ParameterIds is not null && draft.CallCheckIds is not null && draft.Diagnostics is not null
            && draft.ParameterIds.Count <= draft.Limits.MaxParameters && draft.CallCheckIds.Count <= draft.Limits.MaxCalls, "Salida entre módulos fuera de contrato/presupuesto.");
        var parameters = structure.Analysis.Declarations.Where(d => d.Kind == AblDeclarationKind.Parameter && d.ScopeId == AblStructureAnalyzer.MainScope).OrderBy(d => d.Location.ByteOffset).ToList();
        var checks = contracts.Analysis.Checks.ToDictionary(c => c.CallId, StringComparer.Ordinal);
        var expectedCalls = structure.Analysis.Calls.Where(c => c.Kind == AblCallKind.Run && c.Binding != AblLocalBinding.UniqueLocalDefinition).OrderBy(c => c.Location.ByteOffset).Select(c => checks[c.Id].Id).ToList();
        Wire.Require(draft.ParameterIds.SequenceEqual(parameters.Take(draft.ParameterIds.Count).Select(p => p.Id)) && draft.ParameterIds.Count + draft.RemainingParameters == parameters.Count
            && draft.CallCheckIds.SequenceEqual(expectedCalls.Take(draft.CallCheckIds.Count)) && draft.CallCheckIds.Count + draft.RemainingCalls == expectedCalls.Count
            && draft.RemainingParameters >= 0 && draft.RemainingCalls >= 0 && (!draft.Complete || draft.RemainingParameters == 0 && draft.RemainingCalls == 0), "Entrada/llamadas entre módulos incompletas o ajenas sin parcialidad.");
        Wire.Require(!draft.EntrySupported || draft.Complete && structure.Analysis.LocalBindingSafe && Path.GetExtension(unit.Path).ToLowerInvariant() is ".p" or ".w"
            && parameters.All(p => p.DetailsComplete && p.TypeName is not null && p.Direction is "INPUT" or "OUTPUT" or "INPUT-OUTPUT")
            && parameters.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == parameters.Count
            && !draft.Diagnostics.Any(d => d.Code == "MODULE_ENTRY_UNKNOWN"), "Firma entre módulos no sustentada en el subconjunto.");
        bool Valid(EvidenceLocation l) => l.ByteOffset >= 0 && l.ByteLength > 0 && l.ByteLength <= unit.Bytes && l.ByteOffset <= unit.Bytes - l.ByteLength;
        Wire.Require(draft.EntryLocation is null || Valid(draft.EntryLocation), "Entrada de módulo fuera de bytes.");
        if (draft.Complete && draft.EntryLocation is { } entry)
            Wire.Require(ModuleItems(draft, structure, contracts).All(i => i.Location.ByteOffset >= entry.ByteOffset && i.Location.ByteOffset + i.Location.ByteLength <= entry.ByteOffset + entry.ByteLength), "Elemento fuera de la entrada del módulo.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Módulo parcial sin diagnóstico.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "Diagnóstico de módulo fuera de bytes.");
    }
}

public sealed partial class WorkspaceStore
{
    private static void ValidateModuleState(WorkspaceState state)
    {
        foreach (var (id, result) in state.ModuleUnits)
        {
            Wire.Require(id == result.Id, "Identidad de módulo alterada.");
            Wire.Require(state.Tasks.TryGetValue(result.TaskId, out var task), "Entrada de módulo sin productor.");
            Wire.Require(state.Values.TryGetValue(result.ValueResultId, out var value), "Entrada de módulo sin modelo simbólico.");
            var contract = state.CallContracts[value.ContractResultId]; var structure = state.StructureUnits[contract.StructureResultId]; var snapshot = state.Snapshots[result.SnapshotId];
            var legacyStructure = structure.AdapterVersion == AblStructureAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == AblModuleAnalyzer.ExtractKind && task.UnitPath == result.UnitPath && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId
                && task.Generation == result.Generation && result.Attempt >= 1 && result.Attempt <= task.Attempts && result.AdapterVersion == AblModuleAnalyzer.Version
                && Workspace.DependencyIdentity(task, [value.TaskId], legacyStructure, result.UnitPath)
                && value.SnapshotId == result.SnapshotId && value.ProfileId == result.ProfileId && value.Generation == result.Generation
                && value.UnitPath == result.UnitPath && value.SourceSha256 == result.SourceSha256 && value.Analysis.Complete, "Entrada de módulo mezcla procedencia/intento o salida parcial.");
            var unit = snapshot.Entries.Single(e => e.Path == result.UnitPath); Workspace.ValidateModuleDraft(result.Analysis, structure, contract, unit);
            Wire.Require(!result.Analysis.EntrySupported || snapshot.Profile.Unknowns().Count == 0, "Firma de entrada con perfil desconocido.");
            var items = Workspace.ModuleItems(result.Analysis, structure, contract).ToList(); Wire.Require(result.EvidenceByItem.Count == items.Count, "Evidencia de módulo adicional/faltante.");
            foreach (var item in items)
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId), "Elemento de módulo sin evidencia.");
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Evidencia de módulo inexistente.");
                Wire.Require(evidence.Location == item.Location && evidence.UnitPath == result.UnitPath && evidence.Support == Support.Extraido
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == result.Attempt, "Evidencia de módulo alterada/de otro productor.");
            }
        }
        foreach (var (id, map) in state.ModuleMaps)
        {
            Wire.Require(id == map.Id, "Identidad del mapa de módulos alterada.");
            Wire.Require(state.Tasks.TryGetValue(map.TaskId, out var task), "Mapa de módulos sin productor.");
            Wire.Require(state.ValueMaps.TryGetValue(map.ValueMapId, out var values), "Mapa de módulos sin modelo base."); map.Limits.Validate();
            Wire.Require(map.UnitResultIds is not null && map.UnitResultIds.All(state.ModuleUnits.ContainsKey), "Mapa de módulos referencia unidades inexistentes.");
            Wire.Require(state.ContractMaps.ContainsKey(values.ContractMapId), "Mapa de valores sin contratos base.");
            var structureMap = state.StructureMaps[state.ContractMaps[values.ContractMapId].StructureMapId];
            var expectedDependencies = map.UnitResultIds.Select(unitId => state.ModuleUnits[unitId].TaskId).Append(values.TaskId).ToArray();
            var legacyStructure = structureMap.AdapterVersion == AblStructureAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == AblModuleAnalyzer.MapKind && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts && map.AdapterVersion == AblModuleAnalyzer.Version
                && Workspace.DependencyIdentity(task, expectedDependencies, legacyStructure, "inventario")
                && values.SnapshotId == map.SnapshotId && values.ProfileId == map.ProfileId && values.Generation == map.Generation
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count && task.DependsOn.Count == map.UnitResultIds.Count + 1, "Mapa de módulos mezcla procedencia o entradas.");
            var units = map.UnitResultIds.Select(unitId => state.ModuleUnits[unitId]).ToList();
            Wire.Require(units.All(u => u.Analysis.Complete && task.DependsOn.Contains(u.TaskId) && u.SnapshotId == map.SnapshotId && u.ProfileId == map.ProfileId && u.Generation == map.Generation)
                && units.Select(u => u.ValueResultId).Order(StringComparer.Ordinal).SequenceEqual(values.UnitResultIds.Order(StringComparer.Ordinal)), "Mapa de módulos con entradas parciales/ajenas.");
            var expected = AblModuleGraph.Build(state, units, values, map.Limits);
            Wire.Require(Wire.Encode(map.Checks.Select(c => c with { EvidenceId = "" }).ToList()) == Wire.Encode(expected.Checks)
                && Wire.Encode(map.Bridges.Select(b => b with { EvidenceId = "" }).ToList()) == Wire.Encode(expected.Bridges)
                && Wire.Encode(map.Cycles) == Wire.Encode(expected.Cycles), "Contratos, puentes o ciclos de módulos alterados.");
            var byCheck = map.Checks.ToDictionary(c => c.Id, StringComparer.Ordinal);
            void RelationEvidence(string evidenceId, string callEvidenceId)
            {
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Relación de módulos sin evidencia."); var call = state.Evidence[callEvidenceId];
                Wire.Require(evidence.Support == Support.Inferido && evidence.Location == call.Location && evidence.UnitPath == call.UnitPath
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == map.Attempt, "Relación de módulos con soporte/procedencia incorrectos.");
            }
            foreach (var check in map.Checks) RelationEvidence(check.EvidenceId, check.CallEvidenceId);
            foreach (var bridge in map.Bridges) RelationEvidence(bridge.EvidenceId, byCheck[bridge.CheckId].CallEvidenceId);
        }
    }
}
