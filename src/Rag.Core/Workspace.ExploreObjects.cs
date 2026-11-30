using System.Globalization;

namespace Rag.Core;

internal static class AblObjectRelationMapBuilder
{
    internal const string Version = "abl-object-relations/1";
    internal const string TaskKind = "abl.object-relations.v1";
    internal const string Scope = "Candidatos nominales por nombre calificado en el inventario. Cada SUPER conserva su llamador textual y despacho sin resolver. AVM y PROPATH efectivo pendientes.";

    internal static bool IsClass(InventoryEntry entry) => entry.State == EntryState.Incluida && !entry.IsDirectory
        && Path.GetExtension(entry.Path).Equals(".cls", StringComparison.OrdinalIgnoreCase);

    internal static Dictionary<string, AblObjectBaseResolution> Resolve(IReadOnlyList<AblObjectUnit> units)
    {
        var declarations = units.Where(unit => unit.Class is not null).ToArray();
        var byName = declarations.GroupBy(unit => unit.Class!.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(unit => unit.UnitPath).Order(StringComparer.Ordinal).ToList(),
                StringComparer.OrdinalIgnoreCase);
        var resolutions = new Dictionary<string, AblObjectBaseResolution>(StringComparer.Ordinal);
        foreach (var unit in declarations)
        {
            var baseName = unit.Class!.BaseName;
            var matches = baseName is not null && baseName.Contains('.') ? byName.GetValueOrDefault(baseName) ?? [] : [];
            var status = baseName is null ? "NoBase" : !baseName.Contains('.') ? "SimpleUnresolved"
                : matches.Count == 0 ? "Missing" : matches.Count > 1 ? "Ambiguous"
                : matches[0] == unit.UnitPath ? "Self" : "QualifiedUniqueInventoryCandidate";
            resolutions.Add(unit.UnitPath, new(status, status == "QualifiedUniqueInventoryCandidate" ? matches[0] : null, matches));
        }

        // Follow the single nominal link per class to identify cycle members without choosing implementations.
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var start in resolutions.Keys.ToArray())
        {
            if (visited.Contains(start)) continue;
            var positions = new Dictionary<string, int>(StringComparer.Ordinal);
            var path = new List<string>();
            string? next = start;
            while (next is not null && !visited.Contains(next))
            {
                if (!positions.TryAdd(next, path.Count))
                {
                    foreach (var member in path.Skip(positions[next]))
                        resolutions[member] = resolutions[member] with { Status = "Cycle", TargetUnitPath = null };
                    break;
                }
                path.Add(next);
                next = resolutions[next].TargetUnitPath;
            }
            visited.UnionWith(path);
        }
        return resolutions;
    }
}

public sealed partial class Workspace
{
    private static bool CurrentObjectRelations(WorkspaceState state, AblExploreObjectRelations map) =>
        CurrentAbl(state, map.TaskId, map.Attempt) && CurrentExploreGraph(state, state.ExploreGraphs[map.GraphId])
        && CurrentStructureMap(state, state.StructureMaps[map.StructureMapId]);

    private static (AblExploreGraph Graph, AblStructureMap Structure) ObjectRelationInputs(WorkspaceState state, string graphId)
    {
        Wire.Require(state.ExploreGraphs.TryGetValue(graphId, out var graph) && CurrentExploreGraph(state, graph),
            "Mapa de exploración inexistente u obsoleto.");
        var structure = state.StructureMaps[ExploreStructureMap(state, state.DynamicMaps[graph.DynamicMapId])];
        Wire.Require(CurrentStructureMap(state, structure), "El grafo no conserva su mapa estructural vigente.");
        return (graph, structure);
    }

    private static AblExploreObjectRelations? LatestObjectRelations(WorkspaceState state, string graphId) =>
        state.ExploreObjectRelations.Values.Where(map => map.GraphId == graphId).OrderByDescending(map => map.Attempt).FirstOrDefault();

    public AblObjectRelationRunReport RunExploreObjectRelations(string graphId, CancellationToken cancellation = default)
    {
        const string kind = AblObjectRelationMapBuilder.TaskKind;
        const string scope = AblObjectRelationMapBuilder.Scope;
        if (cancellation.IsCancellationRequested) return new(graphId, "Cancelada", null, true, 0, scope);
        var existing = _store.Read(state =>
        {
            _ = ObjectRelationInputs(state, graphId);
            return (Task: state.Tasks.Values.SingleOrDefault(task => task.Kind == kind && task.Key == graphId),
                Result: LatestObjectRelations(state, graphId));
        });
        if (existing.Task is { } previous && previous.State is WorkState.Resuelta or WorkState.Parcial)
            return new(graphId, previous.State.ToString(), existing.Result?.Id, false, existing.Result?.Units.Count ?? 0, scope);

        var task = existing.Task ?? _store.Update(state =>
        {
            var (graph, structure) = ObjectRelationInputs(state, graphId);
            var snapshot = state.Snapshots[graph.SnapshotId];
            return Add(state, snapshot, kind, graph.Id, "Extraer CLASS, INHERITS y SUPER textual para el grafo fijado.",
                null, [graph.TaskId, structure.TaskId], 1, null);
        });
        var claim = Claim("explore-oo-local", 300, kind, taskId: task.Id);
        if (claim is null)
            return _store.Read(state =>
            {
                var current = TaskById(state, task.Id);
                var result = LatestObjectRelations(state, graphId);
                return new AblObjectRelationRunReport(graphId, current.State.ToString(), result?.Id, false, result?.Units.Count ?? 0, scope);
            });
        try
        {
            var input = _store.Read(state =>
            {
                _ = RequireAblClaim(state, claim.Id, claim.ClaimToken!, kind);
                var (graph, structure) = ObjectRelationInputs(state, graphId);
                var snapshot = state.Snapshots[graph.SnapshotId];
                return (Structure: structure, Snapshot: snapshot,
                    Units: structure.UnitResultIds.Select(id => state.StructureUnits[id]).ToDictionary(unit => unit.UnitPath, StringComparer.Ordinal));
            });

            var outputs = new List<(InventoryEntry Entry, AblStructureResult? Structure, AblObjectUnitDraft Draft)>();
            foreach (var entry in input.Snapshot.Entries.Where(AblObjectRelationMapBuilder.IsClass).OrderBy(entry => entry.Path, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                var structure = input.Units.GetValueOrDefault(entry.Path);
                var draft = structure is null
                    ? new AblObjectUnitDraft(false, null, [], [new("OBJECT_STRUCTURE_MISSING", "La unidad carece de estructura en el mapa fijado.", null)])
                    : AblObjectRelationAnalyzer.Analyze(input.Snapshot, entry, structure, cancellation);
                outputs.Add((entry, structure, draft));
            }

            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var producing = RequireAblClaim(state, claim.Id, claim.ClaimToken!, kind);
                var (_, structure) = ObjectRelationInputs(state, graphId);
                Wire.Require(structure.Id == input.Structure.Id, "Cambió la estructura OO durante la extracción.");
                var units = outputs.Select(output =>
                {
                    cancellation.ThrowIfCancellationRequested();
                    string Capture(EvidenceLocation location, string text) => AddEvidenceInState(state, input.Snapshot.Id, output.Entry.Path,
                        location, Support.Extraido, text, producing.Id, AblObjectRelationMapBuilder.Version).Id;

                    AblObjectClass? cls = null;
                    if (output.Draft.Class is { } declaration)
                    {
                        var header = Capture(declaration.Header, "Declaración CLASS: " + declaration.Name);
                        var basis = declaration.BaseLocation is { } range
                            ? Capture(range, "Nombre de clase base declarado: " + declaration.BaseName) : null;
                        cls = new(declaration.Name, declaration.BaseName, declaration.Header, declaration.BaseLocation,
                            header, basis, new("NoBase", null, []));
                    }
                    var routines = output.Structure?.Analysis.Routines.ToDictionary(routine => routine.Id, StringComparer.Ordinal);
                    var sites = output.Draft.Sites.OrderBy(site => site.Location.ByteOffset).Select(site =>
                    {
                        var routine = routines![site.CallerRoutineId];
                        var evidence = Capture(site.Location, "Invocación SUPER:" + site.MethodName + " en " + routine.Name + "; despacho sin resolver.");
                        return new AblObjectSuperSite(site.MethodName, routine.Id, routine.Name, output.Structure!.EvidenceByItem[routine.Id],
                            site.Location, evidence, "Unresolved");
                    }).ToList();
                    return new AblObjectUnit(output.Entry.Path, output.Entry.Sha256!, output.Structure?.Id, output.Draft.Complete,
                        cls, sites, output.Draft.Diagnostics);
                }).ToList();
                var resolutions = AblObjectRelationMapBuilder.Resolve(units);
                units = units.Select(unit => unit.Class is null ? unit : unit with
                {
                    Class = unit.Class with { Resolution = resolutions[unit.UnitPath] }
                }).ToList();

                var resultId = Wire.Id(producing.Id, producing.Attempts.ToString(CultureInfo.InvariantCulture), graphId,
                    structure.Id, scope, Wire.Encode(units));
                var map = new AblExploreObjectRelations(resultId, producing.Id, producing.Attempts, producing.SnapshotId, producing.ProfileId,
                    producing.Generation, AblObjectRelationMapBuilder.Version, Now, graphId, structure.Id, scope, units);
                state.ExploreObjectRelations.Add(map.Id, map);
                var stateValue = units.All(unit => unit.Complete) ? WorkState.Resuelta : WorkState.Parcial;
                SetAblOutcome(producing, stateValue, $"{AblObjectRelationMapBuilder.Version}: {units.Count} clases inventariadas. {map.Id}.",
                    units.SelectMany(unit => AblObjectRelationEvidence.Ids(unit)).ToList());
                return new AblObjectRelationRunReport(graphId, stateValue.ToString(), map.Id, false, units.Count, scope);
            });
        }
        catch (OperationCanceledException)
        {
            Finish(claim.Id, claim.ClaimToken!, WorkState.Parcial, "Extracción OO cancelada antes de publicar.");
            return new(graphId, "Parcial", null, true, 0, scope);
        }
    }

    public AblResultView<AblExploreObjectRelations>? ExploreObjectRelations(string graphId, bool historical = false) => _store.Read<AblResultView<AblExploreObjectRelations>?>(state =>
    {
        Wire.Require(state.ExploreGraphs.ContainsKey(graphId), "Mapa de exploración desconocido.");
        var result = LatestObjectRelations(state, graphId);
        if (result is null) return null;
        var current = CurrentObjectRelations(state, result);
        return historical || current ? new(result, current) : null;
    });

    public IReadOnlyList<AblEvidenceExcerpt> ReadExploreObjectEvidence(string graphId, IReadOnlyList<string> evidenceIds,
        bool historical = false, CancellationToken cancellation = default)
    {
        var source = _store.Read(state =>
        {
            var map = LatestObjectRelations(state, graphId);
            Wire.Require(map is not null && (historical || CurrentObjectRelations(state, map)), "Mapa OO desconocido u obsoleto.");
            var allowed = map.Units.SelectMany(unit => AblObjectRelationEvidence.Ids(unit, includeCallers: true)).ToHashSet(StringComparer.Ordinal);
            Wire.Require(evidenceIds.Count is >= 1 and <= 10000 && evidenceIds.All(allowed.Contains),
                "La evidencia solicitada no pertenece al mapa OO del grafo.");
            var snapshot = state.Snapshots[map.SnapshotId];
            return (snapshot.SourceId, snapshot.Root, snapshot.Id, MapId: map.Id);
        });
        var excerpts = ReadAblEvidenceBatch(source.SourceId, source.Root, source.Id, evidenceIds, cancellation);
        if (!historical)
            Wire.Require(_store.Read(state => CurrentObjectRelations(state, state.ExploreObjectRelations[source.MapId])),
                "El mapa OO dejó de estar vigente durante la lectura.");
        return excerpts;
    }
}
