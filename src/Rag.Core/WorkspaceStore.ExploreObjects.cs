using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateExploreObjectRelationsState(WorkspaceState state)
    {
        const string kind = AblObjectRelationMapBuilder.TaskKind;
        var tasks = state.Tasks.Values.Where(task => task.Kind == kind).ToDictionary(task => task.Id, StringComparer.Ordinal);
        Wire.Require(tasks.Values.Select(task => task.Key).Distinct(StringComparer.Ordinal).Count() == tasks.Count,
            "Un grafo tiene varios productores OO.");

        var inputs = new Dictionary<string, (AblExploreGraph Graph, AblStructureMap Structure)>(StringComparer.Ordinal);
        foreach (var task in tasks.Values)
        {
            Wire.Require(state.ExploreGraphs.TryGetValue(task.Key, out var graph), "Productor OO sin grafo fijado.");
            var dynamic = state.DynamicMaps[graph.DynamicMapId];
            var structureId = state.ContractMaps[state.ValueMaps[state.ModuleMaps[dynamic.ModuleMapId].ValueMapId].ContractMapId].StructureMapId;
            var structure = state.StructureMaps[structureId];
            Wire.Require(task.UnitPath is null && task.SnapshotId == graph.SnapshotId && task.ProfileId == graph.ProfileId
                && task.Generation == graph.Generation && structure.SnapshotId == graph.SnapshotId
                && structure.ProfileId == graph.ProfileId && structure.Generation == graph.Generation
                && structure.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version or AblStructureAnalyzer.PreviousV6Version or AblStructureAnalyzer.PreviousV5Version or AblStructureAnalyzer.PreviousV4Version or AblStructureAnalyzer.PreviousV3Version or AblStructureAnalyzer.PreviousVersion
                && task.DependsOn.SequenceEqual(new[] { graph.TaskId, structure.TaskId }.Order(StringComparer.Ordinal)),
                "Productor OO con dependencias o revisión ajenas al grafo.");
            inputs.Add(task.Id, (graph, structure));
        }

        var referenced = new HashSet<string>(StringComparer.Ordinal);
        var attempts = new HashSet<(string TaskId, int Attempt)>();
        foreach (var (id, map) in state.ExploreObjectRelations)
        {
            Wire.Require(tasks.TryGetValue(map.TaskId, out var task), "Mapa OO sin productor persistido.");
            var (graph, structure) = inputs[task.Id];
            Wire.Require(id == map.Id && map.Attempt >= 1 && map.Attempt <= task.Attempts && attempts.Add((task.Id, map.Attempt))
                && map.GraphId == graph.Id && map.StructureMapId == structure.Id && map.SnapshotId == graph.SnapshotId
                && map.ProfileId == graph.ProfileId && map.Generation == graph.Generation && map.CreatedUtc != default
                && map.Version == AblObjectRelationMapBuilder.Version && map.ScopeStatement == AblObjectRelationMapBuilder.Scope,
                "Mapa OO mezcla productor, intento, alcance o revisión.");

            var snapshot = state.Snapshots[map.SnapshotId];
            var entries = snapshot.Entries.Where(AblObjectRelationMapBuilder.IsClass).OrderBy(entry => entry.Path, StringComparer.Ordinal).ToArray();
            Wire.Require(map.Units.Select(unit => unit.UnitPath).SequenceEqual(entries.Select(entry => entry.Path)),
                "Mapa OO con unidades omitidas, repetidas o fuera del inventario.");
            var structures = structure.UnitResultIds.Select(unitId => state.StructureUnits[unitId])
                .ToDictionary(unit => unit.UnitPath, StringComparer.Ordinal);
            var resolutions = AblObjectRelationMapBuilder.Resolve(map.Units);
            for (var index = 0; index < entries.Length; index++)
            {
                var unit = map.Units[index];
                var entry = entries[index];
                var pinned = structures.GetValueOrDefault(unit.UnitPath);
                Wire.Require(unit.SourceSha256 == entry.Sha256 && unit.StructureResultId == pinned?.Id
                    && (unit.Complete ? unit.Class is not null : unit.Diagnostics.Count > 0),
                    "La unidad OO no conserva su origen o su parcialidad.");
                foreach (var diagnostic in unit.Diagnostics)
                    Wire.Require(diagnostic.Location is null || Within(diagnostic.Location, new(0, entry.Bytes!.Value, null)),
                        "Diagnóstico OO fuera de la unidad.");

                if (unit.Class is not { } cls)
                {
                    Wire.Require(unit.Sites.Count == 0, "Sitios SUPER sin clase declarada inequívoca.");
                    continue;
                }
                Wire.Require(pinned is not null && pinned.Analysis.Diagnostics.Count(diagnostic => diagnostic.Code == "STRUCT_CLASS_DECLARED") == 1
                    && pinned.Analysis.Diagnostics.Any(diagnostic => diagnostic.Code == "STRUCT_CLASS_DECLARED" && diagnostic.Location == cls.Header),
                    "Clase OO sin cabecera estructural fijada.");
                var expected = resolutions[unit.UnitPath];
                Wire.Require(cls.Resolution.Status == expected.Status && cls.Resolution.TargetUnitPath == expected.TargetUnitPath
                    && cls.Resolution.CandidateUnitPaths.SequenceEqual(expected.CandidateUnitPaths),
                    "La resolución OO no corresponde a los nombres nominales del inventario.");
                Evidence(cls.HeaderEvidenceId, unit, cls.Header, "Declaración CLASS: " + cls.Name);
                if (cls.BaseName is null)
                    Wire.Require(cls.BaseLocation is null && cls.BaseEvidenceId is null, "Cabecera sin INHERITS con evidencia de base.");
                else
                {
                    Wire.Require(cls.BaseLocation is not null && cls.BaseEvidenceId is not null && Within(cls.BaseLocation, cls.Header),
                        "Nombre base fuera de la cabecera de clase.");
                    Evidence(cls.BaseEvidenceId, unit, cls.BaseLocation, "Nombre de clase base declarado: " + cls.BaseName);
                }

                Wire.Require(unit.Sites.Count <= pinned.Analysis.Limits.MaxItems
                    && unit.Sites.Select(site => site.Location.ByteOffset).SequenceEqual(unit.Sites.Select(site => site.Location.ByteOffset).Distinct().Order()),
                    "Sitios SUPER fuera de presupuesto, duplicados o desordenados.");
                var routines = pinned.Analysis.Routines.ToDictionary(routine => routine.Id, StringComparer.Ordinal);
                foreach (var site in unit.Sites)
                {
                    Wire.Require(routines.TryGetValue(site.CallerRoutineId, out var caller) && caller.Name == site.CallerName
                        && caller.Kind is AblRoutineKind.Method or AblRoutineKind.Constructor && caller is { Closed: true, IsDefinition: true, Body: not null }
                        && Within(site.Location, caller.Body) && pinned.EvidenceByItem.GetValueOrDefault(caller.Id) == site.CallerEvidenceId
                        && site.DispatchStatus == "Unresolved", "Sitio SUPER fuera de su llamador fijado o con despacho inventado.");
                    Evidence(site.EvidenceId, unit, site.Location, "Invocación SUPER:" + site.MethodName + " en " + caller.Name + "; despacho sin resolver.");
                }
            }
            Wire.Require(map.Id == Wire.Id(task.Id, map.Attempt.ToString(CultureInfo.InvariantCulture), graph.Id, structure.Id,
                map.ScopeStatement, Wire.Encode(map.Units)), "La identidad del mapa OO no corresponde a su contenido.");

            void Evidence(string evidenceId, AblObjectUnit unit, EvidenceLocation range, string claim)
            {
                Wire.Require(referenced.Add(evidenceId) && state.Evidence.TryGetValue(evidenceId, out var evidence)
                    && evidence.SnapshotId == map.SnapshotId && evidence.UnitPath == unit.UnitPath && evidence.SourceSha256 == unit.SourceSha256
                    && evidence.ProducerTaskId == map.TaskId && evidence.ProducerAttempt == map.Attempt && evidence.Location == range
                    && evidence.Support == Support.Extraido && evidence.Origin == AblObjectRelationMapBuilder.Version && evidence.Claim == claim,
                    "Evidencia OO fuera de su rango, productor o intento exacto.");
            }
        }

        Wire.Require(state.Evidence.Values.All(evidence => evidence.ProducerTaskId is null || !tasks.ContainsKey(evidence.ProducerTaskId)
            || referenced.Contains(evidence.Id)), "El productor OO contiene evidencias sin salida persistida.");
    }

    private static bool Within(EvidenceLocation inner, EvidenceLocation outer) =>
        inner.PdfPage is null && inner.ByteOffset >= outer.ByteOffset && inner.ByteLength > 0
        && inner.ByteOffset - outer.ByteOffset <= outer.ByteLength - inner.ByteLength;
}

