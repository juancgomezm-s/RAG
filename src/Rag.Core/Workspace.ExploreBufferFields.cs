namespace Rag.Core;

internal static class AblBufferFieldMapBuilder
{
    internal const string Version = "abl-buffer-field-map/1", TaskKind = "abl.buffer-field-map.v1";
    internal const string Scope = "Accesos sintácticos de campos y procedencia local candidata. Los nombres de buffer/handle no demuestran tabla efectiva, despacho, valores ni resultado de ejecución.";
    internal static bool Supported(InventoryEntry entry) => entry.State == EntryState.Incluida && !entry.IsDirectory
        && Path.GetExtension(entry.Path) is var extension && (extension.Equals(".p", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".w", StringComparison.OrdinalIgnoreCase) || extension.Equals(".cls", StringComparison.OrdinalIgnoreCase));

    internal static IEnumerable<(string Role, AblBufferFieldAnchor Anchor)> Anchors(AblBufferFieldAccess access)
    {
        yield return ("access", access.Access);
        if (access.Assignment is { } assignment) yield return ("assignment", assignment);
        if (access.Read is { } read) yield return ("read", read);
        if (access.Guard is { } guard) yield return ("guard", guard);
        if (access.Lookup is { } lookup) yield return ("lookup", lookup);
        if (access.Receiver is { } receiver) yield return ("receiver", receiver);
        if (access.ReceiverSource is { } receiverSource) yield return ("receiverSource", receiverSource);
        if (access.CandidateInclude is { } include) yield return ("candidateInclude", include);
        if (access.CandidateDeclaration is { } declaration) yield return ("candidateDeclaration", declaration);
        for (var i = 0; i < access.Alternatives.Count; i++) yield return ($"alternative:{i}", access.Alternatives[i]);
    }
}

public sealed partial class Workspace
{
    internal static bool CurrentExploreBufferFieldMap(WorkspaceState state, AblExploreBufferFieldMap map) =>
        CurrentAbl(state, map.TaskId, map.Attempt) && state.ExploreGraphs.TryGetValue(map.GraphId, out var graph)
        && CurrentExploreGraph(state, graph) && state.StructureMaps.TryGetValue(map.StructureMapId, out var structure)
        && CurrentStructureMap(state, structure) && state.DataMaps.TryGetValue(map.DataMapId, out var data)
        && graph.DataMapId == map.DataMapId && CurrentDataMap(state, data) && data.SchemaMapId == map.SchemaMapId
        && (map.IncludeMapId is null || state.IncludeMaps.TryGetValue(map.IncludeMapId, out var include) && CurrentIncludeMap(state, include));

    private static (AblExploreGraph Graph, AblStructureMap Structure, AblDataMap Data, AblSchemaMap Schema, AblIncludeMap? Include)
        ExploreBufferFieldInputs(WorkspaceState state, string graphId)
    {
        Wire.Require(state.ExploreGraphs.TryGetValue(graphId, out var graph) && CurrentExploreGraph(state, graph), "Grafo de exploración desconocido u obsoleto.");
        var dynamic = state.DynamicMaps[graph.DynamicMapId];
        var structure = state.StructureMaps[ExploreStructureMap(state, dynamic)];
        Wire.Require(state.DataMaps.ContainsKey(graph.DataMapId), "El grafo no tiene mapa de datos seleccionado.");
        var data = state.DataMaps[graph.DataMapId];
        Wire.Require(state.SchemaMaps.ContainsKey(data.SchemaMapId), "El mapa de datos no tiene mapa de esquema seleccionado.");
        var schema = state.SchemaMaps[data.SchemaMapId];
        Wire.Require(CurrentStructureMap(state, structure) && structure.AdapterVersion == AblStructureAnalyzer.Version
            && CurrentDataMap(state, data) && CurrentSchemaMap(state, schema) && schema.StructureMapId == structure.Id,
            "El grafo no conserva mapas estructurales, de datos y de esquema vigentes.");
        var include = state.IncludeMaps.Values.Where(map => map.LexicalGraphId == structure.LexicalGraphId && CurrentIncludeMap(state, map))
            .OrderByDescending(map => map.Attempt).ThenBy(map => map.Id, StringComparer.Ordinal).FirstOrDefault();
        return (graph, structure, data, schema, include);
    }

    internal static bool IsBufferFieldEvidence(WorkspaceState state, string evidenceId) =>
        state.ExploreBufferFieldMaps.Values.Any(map => map.Units.Any(unit => unit.Accesses.Any(access =>
            access.Anchors.Any(anchor => anchor.EvidenceId == evidenceId))));

    public AblBufferFieldRunReport RunExploreBufferFields(string graphId, CancellationToken cancellation = default)
    {
        var existing = _store.Read(state =>
        {
            var input = ExploreBufferFieldInputs(state, graphId);
            var task = state.Tasks.Values.SingleOrDefault(item => item.Kind == AblBufferFieldMapBuilder.TaskKind && item.Key == graphId);
            return (Input: input, Task: task, Result: task is null ? null : state.ExploreBufferFieldMaps.Values
                .Where(map => map.TaskId == task.Id).OrderByDescending(map => map.Attempt).FirstOrDefault(),
                ResultCurrent: task is not null && state.ExploreBufferFieldMaps.Values.Where(map => map.TaskId == task.Id)
                    .OrderByDescending(map => map.Attempt).FirstOrDefault() is { } map && CurrentExploreBufferFieldMap(state, map));
        });
        if (cancellation.IsCancellationRequested)
            return new(graphId, "Cancelada", null, true, existing.Result?.Units.Count ?? 0, AblBufferFieldMapBuilder.Scope);
        if (existing.Task is { } previous && (previous.State is WorkState.Resuelta or WorkState.Parcial) && !existing.ResultCurrent)
            return new(graphId, "Obsoleta", null, false, existing.Result?.Units.Count ?? 0, AblBufferFieldMapBuilder.Scope);
        if (existing.Task is { } completed && (completed.State is WorkState.Resuelta or WorkState.Parcial))
            return new(graphId, completed.State.ToString(), existing.Result?.Id, false, existing.Result?.Units.Count ?? 0, AblBufferFieldMapBuilder.Scope);

        var task = existing.Task ?? _store.Update(state =>
        {
            var input = ExploreBufferFieldInputs(state, graphId); var snapshot = state.Snapshots[input.Graph.SnapshotId];
            var dependencies = new[] { input.Graph.TaskId, input.Structure.TaskId, input.Data.TaskId }
                .Concat(input.Include is null ? [] : [input.Include.TaskId]).Distinct(StringComparer.Ordinal).ToList();
            return Add(state, snapshot, AblBufferFieldMapBuilder.TaskKind, graphId,
                "Extraer accesos BUFFER-FIELD del grafo fijado con evidencias sintácticas; no inferir buffer efectivo.", null, dependencies, 1, null);
        });
        var claim = Claim("explore-buffer-field-local", 300, AblBufferFieldMapBuilder.TaskKind, taskId: task.Id);
        if (claim is null)
            return _store.Read(state =>
            {
                var current = TaskById(state, task.Id);
                var result = state.ExploreBufferFieldMaps.Values.Where(map => map.TaskId == task.Id).OrderByDescending(map => map.Attempt).FirstOrDefault();
                return new AblBufferFieldRunReport(graphId, current.State.ToString(), result?.Id, false, result?.Units.Count ?? 0, AblBufferFieldMapBuilder.Scope);
            });
        try
        {
            var input = _store.Read(state =>
            {
                _ = RequireAblClaim(state, claim.Id, claim.ClaimToken!, AblBufferFieldMapBuilder.TaskKind);
                var selected = ExploreBufferFieldInputs(state, graphId); var snapshot = state.Snapshots[selected.Graph.SnapshotId];
                var units = selected.Structure.UnitResultIds.Select(id => state.StructureUnits[id])
                    .ToDictionary(unit => unit.UnitPath, StringComparer.Ordinal);
                return (Selected: selected, Snapshot: snapshot, Units: units);
            });
            var paths = input.Selected.Structure.UnitResultIds.Select(id => input.Units.Values.Single(unit => unit.Id == id).UnitPath)
                .Where(path => AblBufferFieldMapBuilder.Supported(input.Snapshot.Entries.Single(entry => entry.Path == path)))
                .Order(StringComparer.Ordinal).ToList();
            var outputs = new List<(InventoryEntry Entry, AblStructureResult Structure, AblBufferFieldDraft Draft)>();
            foreach (var path in paths)
            {
                cancellation.ThrowIfCancellationRequested();
                var entry = input.Snapshot.Entries.Single(x => x.Path == path); var structure = input.Units[path];
                outputs.Add((entry, structure, AblBufferFieldAnalyzer.Analyze(input.Snapshot, entry, structure, cancellation)));
            }
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var producer = RequireAblClaim(state, claim.Id, claim.ClaimToken!, AblBufferFieldMapBuilder.TaskKind);
                var current = ExploreBufferFieldInputs(state, graphId);
                Wire.Require(current.Structure.Id == input.Selected.Structure.Id && current.Data.Id == input.Selected.Data.Id
                    && current.Schema.Id == input.Selected.Schema.Id && current.Include?.Id == input.Selected.Include?.Id,
                    "Cambió alguno de los mapas fijados durante BUFFER-FIELD.");
                var units = outputs.Select(output =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    var accessRows = output.Draft.Accesses.Select((access, index) =>
                    {
                        var accessId = Wire.Id(producer.Id, producer.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                            output.Entry.Path, index.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(access));
                        var anchors = AblBufferFieldMapBuilder.Anchors(access).Select(anchor =>
                        {
                            Wire.Require(Paths.SafeRelative(anchor.Anchor.UnitPath), "Ancla BUFFER-FIELD con ruta fuera del inventario.");
                            var evidence = AddEvidenceInState(state, input.Snapshot.Id, anchor.Anchor.UnitPath, anchor.Anchor.Location,
                                Support.Extraido, $"BUFFER-FIELD {accessId} {anchor.Role}; {access.Operation} {access.RecordName}.{access.FieldName}.",
                                producer.Id, AblBufferFieldMapBuilder.Version);
                            return new AblBufferFieldEvidenceAnchor(anchor.Role, anchor.Anchor.UnitPath, anchor.Anchor.Location,
                                anchor.Anchor.Kind, evidence.Id);
                        }).ToList();
                        return new AblExploreBufferFieldAccess(accessId, access, anchors);
                    }).ToList();
                    return new AblExploreBufferFieldUnit(output.Entry.Path, output.Entry.Sha256!, output.Structure.Id,
                        output.Draft.Complete, accessRows, output.Draft.Diagnostics, output.Draft.TextLimits, output.Draft.Limits);
                }).ToList();
                var mapId = Wire.Id(producer.Id, producer.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    current.Graph.Id, current.Structure.Id, current.Include?.Id ?? "", current.Data.Id, current.Schema.Id,
                    AblBufferFieldMapBuilder.Scope, Wire.Encode(units));
                var map = new AblExploreBufferFieldMap(mapId, producer.Id, producer.Attempts, producer.SnapshotId, producer.ProfileId,
                    producer.Generation, AblBufferFieldMapBuilder.Version, Now, current.Graph.Id, current.Structure.Id,
                    current.Include?.Id, current.Data.Id, current.Schema.Id, AblBufferFieldMapBuilder.Scope, units);
                state.ExploreBufferFieldMaps.Add(map.Id, map);
                var evidence = units.SelectMany(unit => unit.Accesses).SelectMany(access => access.Anchors)
                    .Select(anchor => anchor.EvidenceId).Distinct(StringComparer.Ordinal).ToList();
                var outcome = units.All(unit => unit.Complete) ? WorkState.Resuelta : WorkState.Parcial;
                SetAblOutcome(producer, outcome, $"{AblBufferFieldMapBuilder.Version}: {units.Sum(unit => unit.Accesses.Count)} accesos en {units.Count} unidades. {map.Id}.", evidence);
                return new AblBufferFieldRunReport(graphId, outcome.ToString(), map.Id, false, units.Count, AblBufferFieldMapBuilder.Scope);
            });
        }
        catch (OperationCanceledException)
        {
            Finish(claim.Id, claim.ClaimToken!, WorkState.Parcial, "Extracción BUFFER-FIELD cancelada; no se publica resultado interrumpido.");
            return new(graphId, "Parcial", null, true, 0, AblBufferFieldMapBuilder.Scope);
        }
    }

    public AblResultView<AblExploreBufferFieldMap>? ExploreBufferFields(string graphId, bool historical = false) => _store.Read<AblResultView<AblExploreBufferFieldMap>?>(state =>
    {
        Wire.Require(state.ExploreGraphs.ContainsKey(graphId), "Grafo de exploración desconocido.");
        var result = state.ExploreBufferFieldMaps.Values.Where(map => map.GraphId == graphId).OrderByDescending(map => map.Attempt).FirstOrDefault();
        if (result is null) return null;
        var current = CurrentExploreBufferFieldMap(state, result);
        return historical || current ? new(result, current) : null;
    });

    public IReadOnlyList<AblEvidenceExcerpt> ReadExploreBufferFieldEvidence(string graphId, IReadOnlyList<string> evidenceIds,
        bool historical = false, CancellationToken cancellation = default)
    {
        var source = _store.Read(state =>
        {
            var map = state.ExploreBufferFieldMaps.Values.Where(item => item.GraphId == graphId).OrderByDescending(item => item.Attempt).FirstOrDefault();
            Wire.Require(map is not null && (historical || CurrentExploreBufferFieldMap(state, map)), "Mapa BUFFER-FIELD desconocido u obsoleto.");
            var allowed = map!.Units.SelectMany(unit => unit.Accesses).SelectMany(access => access.Anchors)
                .Select(anchor => anchor.EvidenceId).ToHashSet(StringComparer.Ordinal);
            Wire.Require(evidenceIds.Count is >= 1 and <= 10000 && evidenceIds.Distinct(StringComparer.Ordinal).Count() == evidenceIds.Count
                && evidenceIds.All(allowed.Contains), "La evidencia no pertenece a los anclajes explícitos de este mapa BUFFER-FIELD.");
            var snapshot = state.Snapshots[map.SnapshotId]; return (snapshot.SourceId, snapshot.Root, snapshot.Id, MapId: map.Id);
        });
        var excerpts = ReadAblEvidenceBatch(source.SourceId, source.Root, source.Id, evidenceIds, cancellation);
        if (!historical) Wire.Require(_store.Read(state => CurrentExploreBufferFieldMap(state, state.ExploreBufferFieldMaps[source.MapId])),
            "El mapa BUFFER-FIELD dejó de estar vigente durante la lectura.");
        return excerpts;
    }
}
