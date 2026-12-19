namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static string BufferFieldStructureId(WorkspaceState state, AblExploreGraph graph)
    {
        var dynamic = state.DynamicMaps[graph.DynamicMapId];
        return state.ContractMaps[state.ValueMaps[state.ModuleMaps[dynamic.ModuleMapId].ValueMapId].ContractMapId].StructureMapId;
    }

    private static void ValidateExploreBufferFieldState(WorkspaceState state)
    {
        const string kind = AblBufferFieldMapBuilder.TaskKind;
        var tasks = state.Tasks.Values.Where(task => task.Kind == kind).ToList();
        Wire.Require(tasks.Select(task => task.Key).Distinct(StringComparer.Ordinal).Count() == tasks.Count,
            "Un grafo tiene más de un productor BUFFER-FIELD.");
        var allOwnedEvidence = new HashSet<string>(StringComparer.Ordinal);
        var attempts = new HashSet<(string TaskId, int Attempt)>();
        foreach (var task in tasks)
        {
            Wire.Require(state.ExploreGraphs.ContainsKey(task.Key), "Productor BUFFER-FIELD sin grafo fijado.");
            var graph = state.ExploreGraphs[task.Key];
            var structureId = BufferFieldStructureId(state, graph);
            Wire.Require(state.StructureMaps.ContainsKey(structureId), "Productor BUFFER-FIELD sin estructura seleccionada.");
            var structure = state.StructureMaps[structureId];
            Wire.Require(structure.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version or AblStructureAnalyzer.PreviousV6Version or AblStructureAnalyzer.PreviousV5Version or AblStructureAnalyzer.PreviousV4Version or AblStructureAnalyzer.PreviousV3Version or AblStructureAnalyzer.PreviousVersion,
                "Productor BUFFER-FIELD sin estructura v2 seleccionada.");
            Wire.Require(state.DataMaps.ContainsKey(graph.DataMapId), "Productor BUFFER-FIELD sin mapa de datos del grafo.");
            var data = state.DataMaps[graph.DataMapId];
            Wire.Require(state.SchemaMaps.ContainsKey(data.SchemaMapId), "Productor BUFFER-FIELD sin mapa de esquema del mapa de datos.");
            var schema = state.SchemaMaps[data.SchemaMapId];
            Wire.Require(schema.StructureMapId == structureId, "Productor BUFFER-FIELD sin mapas de datos/esquema fijados al grafo.");
            var includeTasks = task.DependsOn.Where(id => state.IncludeMaps.Values.Any(map => map.TaskId == id
                && map.LexicalGraphId == structure.LexicalGraphId)).Distinct(StringComparer.Ordinal).ToList();
            Wire.Require(includeTasks.Count <= 1, "Productor BUFFER-FIELD con varios mapas de includes seleccionados.");
            var dependencies = new[] { graph.TaskId, structure.TaskId, data.TaskId }.Concat(includeTasks).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            Wire.Require(task.Key == graph.Id && task.UnitPath is null && task.SnapshotId == graph.SnapshotId && task.ProfileId == graph.ProfileId
                && task.Generation == graph.Generation && task.DependsOn.SequenceEqual(dependencies),
                "Productor BUFFER-FIELD mezcla claves, dependencias o revisión.");

            var maps = state.ExploreBufferFieldMaps.Values.Where(map => map.TaskId == task.Id).OrderBy(map => map.Attempt).ToList();
            Wire.Require(maps.Select(map => map.Attempt).Distinct().Count() == maps.Count, "Intento BUFFER-FIELD duplicado.");
            foreach (var map in maps)
            {
                Wire.Require(state.IncludeMaps.TryGetValue(map.IncludeMapId ?? "", out var include)
                        == (map.IncludeMapId is not null), "Mapa BUFFER-FIELD con pin de includes inexistente.");
                if (map.IncludeMapId is not null)
                    Wire.Require(include!.LexicalGraphId == structure.LexicalGraphId && task.DependsOn.Contains(include.TaskId),
                        "Mapa BUFFER-FIELD fija includes ajenos al árbol estructural.");
                Wire.Require(state.ExploreBufferFieldMaps.TryGetValue(map.Id, out var persisted) && persisted.Id == map.Id
                    && Wire.Encode(persisted) == Wire.Encode(map) && attempts.Add((task.Id, map.Attempt)) && map.Attempt >= 1 && map.Attempt <= task.Attempts
                    && map.GraphId == graph.Id && map.StructureMapId == structure.Id && map.DataMapId == data.Id && map.SchemaMapId == schema.Id
                    && map.SnapshotId == graph.SnapshotId && map.ProfileId == graph.ProfileId && map.Generation == graph.Generation
                    && map.Version == AblBufferFieldMapBuilder.Version && map.ScopeStatement == AblBufferFieldMapBuilder.Scope
                    && map.CreatedUtc != default, "Mapa BUFFER-FIELD mezcla revisión, versión o mapas fijados.");
                var snapshot = state.Snapshots[map.SnapshotId];
                var structures = structure.UnitResultIds.Select(id => state.StructureUnits[id]).ToDictionary(unit => unit.UnitPath, StringComparer.Ordinal);
                var expectedUnits = structure.UnitResultIds.Select(id => state.StructureUnits[id]).Where(unit =>
                    AblBufferFieldMapBuilder.Supported(snapshot.Entries.Single(entry => entry.Path == unit.UnitPath)))
                    .OrderBy(unit => unit.UnitPath, StringComparer.Ordinal).ToList();
                Wire.Require(map.Units.Select(unit => unit.UnitPath).SequenceEqual(expectedUnits.Select(unit => unit.UnitPath)),
                    "Mapa BUFFER-FIELD omite o añade unidades al StructureMap fijado.");
                foreach (var unit in map.Units)
                {
                    var entry = snapshot.Entries.Single(item => item.Path == unit.UnitPath); var pinned = structures[unit.UnitPath];
                    unit.TextLimits.Validate(); unit.Limits.Validate();
                    Wire.Require(unit.SourceSha256 == entry.Sha256 && unit.StructureResultId == pinned.Id
                        && (unit.Complete || unit.Diagnostics.Count > 0), "Unidad BUFFER-FIELD sin origen o causa de parcialidad.");
                    var accessIds = new HashSet<string>(StringComparer.Ordinal);
                    for (var index = 0; index < unit.Accesses.Count; index++)
                    {
                        var row = unit.Accesses[index]; var access = row.Access;
                        var routine = pinned.Analysis.Routines.SingleOrDefault(item => item.Id == access.RoutineId);
                        Wire.Require(row.Id == Wire.Id(task.Id, map.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), unit.UnitPath,
                                index.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(access))
                            && accessIds.Add(row.Id) && access.RoutineId.Length > 0 && access.RecordName.Length > 0 && access.FieldName.Length > 0
                            && (access.CandidateStatus is "DeclaredInResolvedInclude" or "NotEstablished" or "AmbiguousIncludeOrDeclaration")
                            && (access.CandidateStatus != "DeclaredInResolvedInclude" || !string.IsNullOrWhiteSpace(access.CandidateBufferName))
                            && routine is not null && routine.Name == access.RoutineName && routine.Body is not null,
                            "Acceso BUFFER-FIELD sin identidad, rutina o estado candidato válido.");
                        static bool Within(EvidenceLocation inner, EvidenceLocation outer) => inner.ByteOffset >= outer.ByteOffset
                            && inner.ByteLength > 0 && outer.ByteLength > 0 && inner.ByteOffset - outer.ByteOffset <= outer.ByteLength
                            && inner.ByteLength <= outer.ByteLength - (inner.ByteOffset - outer.ByteOffset);
                        var expectedAnchors = AblBufferFieldMapBuilder.Anchors(access).ToList();
                        Wire.Require(row.Anchors.Count == expectedAnchors.Count, "Acceso BUFFER-FIELD con anclas omitidas/adicionales.");
                        for (var anchorIndex = 0; anchorIndex < expectedAnchors.Count; anchorIndex++)
                        {
                            var expected = expectedAnchors[anchorIndex]; var anchor = row.Anchors[anchorIndex];
                            Wire.Require(anchor.Role == expected.Role && anchor.UnitPath == expected.Anchor.UnitPath
                                && anchor.Location == expected.Anchor.Location && anchor.Kind == expected.Anchor.Kind
                                && allOwnedEvidence.Add(anchor.EvidenceId), "Ancla BUFFER-FIELD duplicada o alterada.");
                            var rootLocal = anchor.Role is "access" or "assignment" or "read" or "guard" or "lookup" or "receiver" or "receiverSource" or "candidateInclude";
                            Wire.Require(!rootLocal || anchor.UnitPath == unit.UnitPath && (anchor.Role == "candidateInclude"
                                    || routine!.Body is { } body && Within(anchor.Location, body)),
                                "Ancla de acceso BUFFER-FIELD fuera de unidad/rutina; solo declaraciones candidatas pueden ser cross-file.");
                            var source = snapshot.Entries.SingleOrDefault(item => item.Path == anchor.UnitPath);
                            Wire.Require(source is not null && source.State == EntryState.Incluida && !source.IsDirectory && source.Bytes.HasValue
                                && anchor.Location.PdfPage is null && anchor.Location.ByteOffset >= 0 && anchor.Location.ByteLength > 0
                                && anchor.Location.ByteLength <= source.Bytes.Value
                                && anchor.Location.ByteOffset <= source.Bytes.Value - anchor.Location.ByteLength,
                                "Ancla BUFFER-FIELD fuera de bytes incluidos.");
                            Wire.Require(state.Evidence.TryGetValue(anchor.EvidenceId, out var evidence) && evidence.SnapshotId == map.SnapshotId
                                && evidence.ProfileId == map.ProfileId && evidence.Generation == map.Generation && evidence.UnitPath == anchor.UnitPath
                                && evidence.SourceSha256 == source.Sha256 && evidence.Location == anchor.Location && evidence.Support == Support.Extraido
                                && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == map.Attempt,
                                "Ancla BUFFER-FIELD sin evidencia exacta de su productor.");
                        }
                    }
                    foreach (var diagnostic in unit.Diagnostics)
                        Wire.Require(diagnostic.Location is null || diagnostic.Location.PdfPage is null
                            && snapshot.Entries.Any(source => source.State == EntryState.Incluida && !source.IsDirectory && source.Bytes.HasValue
                                && diagnostic.Location.ByteOffset >= 0 && diagnostic.Location.ByteLength > 0
                                && diagnostic.Location.ByteOffset <= source.Bytes.Value - diagnostic.Location.ByteLength),
                            "Diagnóstico BUFFER-FIELD fuera de bytes incluidos.");
                }
                Wire.Require(map.Id == Wire.Id(task.Id, map.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), map.GraphId,
                    map.StructureMapId, map.IncludeMapId ?? "", map.DataMapId, map.SchemaMapId, map.ScopeStatement, Wire.Encode(map.Units)),
                    "Identidad BUFFER-FIELD no conserva el mapa persistido.");
            }
        }
        var orphaned = state.Evidence.Values.Where(evidence => evidence.ProducerTaskId is { } producer && tasks.Any(task => task.Id == producer))
            .Any(evidence => !allOwnedEvidence.Contains(evidence.Id));
        Wire.Require(!orphaned, "Productor BUFFER-FIELD tiene evidencia no referenciada por el mapa.");
    }
}
