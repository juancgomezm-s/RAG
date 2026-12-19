namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static bool StructureProducer(string kind, string version, bool map) => version switch
    {
        AblStructureAnalyzer.Version => kind == (map ? AblStructureAnalyzer.MapKind : AblStructureAnalyzer.ExtractKind),
        AblStructureAnalyzer.LikeFieldsVersion => kind == (map ? AblStructureAnalyzer.LikeFieldsMapKind : AblStructureAnalyzer.LikeFieldsExtractKind),
        AblStructureAnalyzer.FieldLikeVersion => kind == (map ? AblStructureAnalyzer.FieldLikeMapKind : AblStructureAnalyzer.FieldLikeExtractKind),
        AblStructureAnalyzer.PreviousV8Version => kind == (map ? AblStructureAnalyzer.PreviousV8MapKind : AblStructureAnalyzer.PreviousV8ExtractKind),
        AblStructureAnalyzer.PreviousV7Version => kind == (map ? AblStructureAnalyzer.PreviousV7MapKind : AblStructureAnalyzer.PreviousV7ExtractKind),
        AblStructureAnalyzer.PreviousV6Version => kind == (map ? AblStructureAnalyzer.PreviousV6MapKind : AblStructureAnalyzer.PreviousV6ExtractKind),
        AblStructureAnalyzer.PreviousV5Version => kind == (map ? AblStructureAnalyzer.PreviousV5MapKind : AblStructureAnalyzer.PreviousV5ExtractKind),
        AblStructureAnalyzer.PreviousV4Version => kind == (map ? AblStructureAnalyzer.PreviousV4MapKind : AblStructureAnalyzer.PreviousV4ExtractKind),
        AblStructureAnalyzer.PreviousV3Version => kind == (map ? AblStructureAnalyzer.PreviousV3MapKind : AblStructureAnalyzer.PreviousV3ExtractKind),
        AblStructureAnalyzer.PreviousVersion => kind == (map ? AblStructureAnalyzer.PreviousMapKind : AblStructureAnalyzer.PreviousExtractKind),
        AblStructureAnalyzer.LegacyVersion => kind == (map ? AblStructureAnalyzer.LegacyMapKind : AblStructureAnalyzer.LegacyExtractKind),
        _ => false
    };
    private static void ValidateStructureState(WorkspaceState state)
    {
        foreach (var (id, result) in state.StructureUnits)
        {
            Wire.Require(id == result.Id && state.Tasks.ContainsKey(result.TaskId) && state.AblUnits.ContainsKey(result.LexicalResultId), "Estructura sin productor/entrada textual.");
            Wire.Require(result.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version or AblStructureAnalyzer.PreviousV6Version || result.Analysis.DataDeclarations is null, "Historical structure cannot claim typed data.");
            Wire.Require(result.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version||(result.Analysis.DataDeclarations??[]).All(d=>d.Kind is not (AblDataDeclarationKind.BeforeTable or AblDataDeclarationKind.Index or AblDataDeclarationKind.DataRelation)
                &&d.Options is null&&d.IndexFields is null&&d.RelationFields is null),"Historical structure cannot claim /7 data clauses.");
            Wire.Require(result.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion || !(result.Analysis.DataDeclarations ?? []).Any(t => t.Kind == AblDataDeclarationKind.TempTable && t.Options?.Any(o => o.Kind == "LIKE") == true && (result.Analysis.DataDeclarations ?? []).Any(f => f.ParentId == t.Id)), "Historical structure cannot claim local fields after table LIKE.");
            Wire.Require(result.AdapterVersion == AblStructureAnalyzer.Version || !result.Analysis.Diagnostics.Any(d => d.Code is "STRUCT_CLOSE_SCOPE" or "STRUCT_CLOSE_BODY"), "Historical structure cannot claim CLOSE event scopes.");
            var task = state.Tasks[result.TaskId]; var lexical = state.AblUnits[result.LexicalResultId];
            Wire.Require(result.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version || result.Analysis.Declarations.All(d => d.TargetKind is null),
                "Historical structure cannot claim explicit temporal buffer targets.");
            Wire.Require(result.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion || (result.Analysis.DataDeclarations ?? []).All(d => d.TypeName != "LIKE" && d.Options?.Any(o => o.Kind == "LIKE" && d.Kind == AblDataDeclarationKind.Field) != true),
                "Historical structure cannot claim FIELD LIKE metadata.");
            Wire.Require(result.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version or AblStructureAnalyzer.PreviousV6Version or AblStructureAnalyzer.PreviousV5Version || result.Analysis.Declarations.All(d => d.DeclaringClass is null),
                "Historical structure cannot claim class member metadata.");
            Wire.Require(StructureProducer(task.Kind, result.AdapterVersion, false) && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId
                && task.Generation == result.Generation && task.UnitPath == result.UnitPath && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && task.DependsOn.Contains(lexical.TaskId), "Estructura sin procedencia compatible.");
            Wire.Require(result.AdapterVersion != AblStructureAnalyzer.LegacyVersion || result.Analysis.Routines.All(r =>
                r.Kind is AblRoutineKind.Procedure or AblRoutineKind.Function or AblRoutineKind.FunctionForward),
                "Una estructura legacy declara rutinas de otro motor.");
            Wire.Require(lexical.SnapshotId == result.SnapshotId && lexical.ProfileId == result.ProfileId && lexical.Generation == result.Generation
                && lexical.UnitPath == result.UnitPath && lexical.SourceSha256 == result.SourceSha256 && lexical.Analysis.Complete, "Estructura mezcla revisiÃ³n/perfil/entrada parcial.");
            var unit = state.Snapshots[result.SnapshotId].Entries.Single(x => x.Path == result.UnitPath);
            Workspace.ValidateStructureDraft(result.Analysis, unit);
            Wire.Require(unit.State == EntryState.Incluida && unit.Sha256 == result.SourceSha256 && result.EvidenceByItem is not null, "Estructura sin bytes/evidencias vÃ¡lidos.");
            foreach (var item in Workspace.StructureItems(result.Analysis))
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId) && state.Evidence.ContainsKey(evidenceId), "Entidad estructural sin evidencia.");
                Wire.Require(state.Evidence[evidenceId].Location == item.Location, "Entidad estructural con localizador de otra evidencia.");
            }
            foreach (var evidenceId in result.EvidenceByItem.Values)
            {
                Wire.Require(state.Evidence.ContainsKey(evidenceId), "Evidencia estructural inexistente."); var evidence = state.Evidence[evidenceId];
                Wire.Require(evidence.ProducerTaskId == result.TaskId && evidence.ProducerAttempt == result.Attempt && evidence.UnitPath == result.UnitPath,
                    "Evidencia estructural de otro productor/intento/unidad.");
            }
            foreach (var routine in result.Analysis.Routines.Where(x => x.Body is not null))
                Wire.Require(result.EvidenceByItem.TryGetValue("body:" + routine.Id, out var bodyId) && state.Evidence[bodyId].Location == routine.Body,
                    "Cuerpo estructural sin evidencia exacta.");
        }
        foreach (var (id, map) in state.StructureMaps)
        {
            Wire.Require(id == map.Id && state.Tasks.ContainsKey(map.TaskId) && state.AblGraphs.ContainsKey(map.LexicalGraphId), "Mapa estructural sin productor/mapa textual.");
            var task = state.Tasks[map.TaskId]; var lexical = state.AblGraphs[map.LexicalGraphId];
            Wire.Require(StructureProducer(task.Kind, map.AdapterVersion, true) && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId
                && task.Generation == map.Generation && map.Attempt >= 1 && map.Attempt <= task.Attempts
                && lexical.SnapshotId == map.SnapshotId && lexical.ProfileId == map.ProfileId && lexical.Generation == map.Generation
                && task.DependsOn.Contains(lexical.TaskId), "Mapa estructural sin procedencia vÃ¡lida.");
            map.Limits.Validate();
            var nodeIds = map.Nodes.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
            Wire.Require(map.Nodes.Count <= map.Limits.MaxGraphNodes && map.Edges.Count <= map.Limits.MaxGraphEdges
                && nodeIds.Count == map.Nodes.Count && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count,
                "Mapa estructural duplicado/fuera de presupuesto.");
            foreach (var unitId in map.UnitResultIds)
            {
                Wire.Require(state.StructureUnits.ContainsKey(unitId), "Mapa estructural sin unidad."); var unit = state.StructureUnits[unitId];
                Wire.Require(unit.SnapshotId == map.SnapshotId && unit.ProfileId == map.ProfileId && unit.Generation == map.Generation
                    && unit.AdapterVersion == map.AdapterVersion && unit.Analysis.Complete && task.DependsOn.Contains(unit.TaskId), "Mapa estructural mezcla versiones/unidades parciales.");
            }
            foreach (var node in map.Nodes)
            {
                Wire.Require(map.UnitResultIds.Contains(node.UnitResultId) && node.Id == Wire.Id(node.UnitResultId, node.LocalId), "Nodo estructural sin unidad/localizador.");
                var unit = state.StructureUnits[node.UnitResultId];
                Wire.Require(node.LocalId == AblStructureAnalyzer.MainScope ? node.EvidenceId is null
                    : unit.EvidenceByItem.GetValueOrDefault(node.LocalId) == node.EvidenceId && node.EvidenceId is not null, "Nodo estructural sin evidencia propia.");
            }
            foreach (var edge in map.Edges)
            {
                Wire.Require(map.UnitResultIds.Contains(edge.UnitResultId) && (edge.From is null || nodeIds.Contains(edge.From))
                    && (edge.To is null || nodeIds.Contains(edge.To)), "RelaciÃ³n estructural sin nodos vÃ¡lidos.");
                var unit = state.StructureUnits[edge.UnitResultId];
                Wire.Require(unit.EvidenceByItem.GetValueOrDefault(edge.ItemId) == edge.EvidenceId && state.Evidence.ContainsKey(edge.EvidenceId)
                    && state.Evidence[edge.EvidenceId].Location == edge.Location, "RelaciÃ³n estructural sin evidencia/localizador del productor.");
            }
            Wire.Require(map.CallCycles.All(c => c.Count > 0 && c.All(nodeIds.Contains)), "Ciclo local sin nodos vÃ¡lidos.");
        }
    }
}
