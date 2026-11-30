namespace Rag.Core;

public sealed record ReverseDataImpactPath(string EntryUnit, string AccessUnit, AblDataBinding Access,
    AblDataStatement Statement, AblControlContext Control, List<AblEdge> Path, string Certainty);
public sealed record ReverseDataImpactGap(string Code, string? UnitPath, string? EvidenceId);
public sealed record ReverseDataImpactReport(string Version, string DataMapId, string GraphId, string SnapshotId,
    string ProfileId, long Generation, string TargetId, List<string> TargetEvidenceIds,
    List<ReverseDataImpactPath> Candidates, List<string> EntriesWithoutWitness,
    List<ReverseDataImpactGap> Gaps, List<List<string>> KnownCycles, bool Truncated, string ScopeStatement);

public sealed partial class Workspace
{
    /// <summary>Testigos inversos nominales por unidad y acceso. No prueba invocación de rutinas ni ejecución.</summary>
    public ReverseDataImpactReport ReverseDataImpact(string dataMapId, string targetId, IEnumerable<string> entryUnits,
        int maxDepth = 20, int maxVisits = 10000, int maxPaths = 1000, CancellationToken cancellation = default)
        => _store.Read(state =>
    {
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(maxDepth is >= 0 and <= 128 && maxVisits is >= 1 and <= 100000 && maxPaths is >= 1 and <= 10000,
            "Presupuesto de recorrido inverso inválido.");
        var map = RequireDataMap(state, dataMapId);
        var schema = state.SchemaMaps[map.SchemaMapId];
        var target = schema.Objects.SingleOrDefault(o => o.Id == targetId);
        Wire.Require(target is not null && target.Definition.Kind is "Table" or "Field", "Seleccione un ID exacto de tabla o campo del esquema.");
        var graph = state.AblGraphs[state.ControlMaps[map.ControlMapId].LexicalMapId];
        Wire.Require(CurrentAbl(state, graph.TaskId, graph.Attempt) && graph.SnapshotId == map.SnapshotId
            && graph.ProfileId == map.ProfileId && graph.Generation == map.Generation, "Grafo incompatible u obsoleto.");
        var entries = entryUnits.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Wire.Require(entries.Count is >= 1 and <= 100 && entries.All(graph.Nodes.Contains), "Entradas ajenas al grafo o fuera de presupuesto.");
        var selected = schema.Objects.Where(o => o.Id == targetId || target.Definition.Kind == "Table"
            && o.Definition.Kind == "Field" && o.UnitResultId == target.UnitResultId && o.Definition.ParentId == target.LocalId).ToList();
        var targetIds = selected.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        var gaps = new List<ReverseDataImpactGap> { new("UNIT_LEVEL_CANDIDATE_NOT_RUNTIME", null, null), new("GLOBAL_COVERAGE_NOT_PROVEN", null, null) };
        foreach (var unknown in state.Snapshots[map.SnapshotId].Profile.Unknowns()) gaps.Add(new("PROFILE_UNKNOWN:" + unknown, null, null));
        foreach (var edge in graph.Edges.Where(e => e.To is null || e.Binding != AblBinding.CandidateInInventory || e.ContextDependent))
            gaps.Add(new("CALL_OR_INCLUDE_UNCERTAIN:" + edge.Binding, edge.From, edge.EvidenceId));
        foreach (var unit in graph.Nodes.Where(p => !map.UnitResultIds.Any(id => state.DataUnits[id].UnitPath == p)))
            gaps.Add(new("NO_DATA_FACTS", unit, null));
        foreach (var id in graph.UnitResultIds.Where(id => !state.AblUnits[id].Analysis.Complete))
            gaps.Add(new("PARTIAL_LEXICAL_UNIT", state.AblUnits[id].UnitPath, null));
        foreach (var binding in map.Graph.Bindings.Where(b => b.CandidateIds.Count == 0 && b.Status != "LocalDeclaration"))
            gaps.Add(new("UNPLACED_ACCESS", state.DataUnits[binding.UnitResultId].UnitPath, binding.SourceEvidenceId));
        // Adaptación del BFS inverso de ReverseReach: un testigo por entrada Y acceso, sin descartar otros accesos.
        var callers = graph.Edges.Where(e => e.To is not null && graph.Nodes.Contains(e.To)
            && e.Binding == AblBinding.CandidateInInventory).OrderBy(e => e.From, StringComparer.Ordinal)
            .ThenBy(e => e.Location.ByteOffset).ToLookup(e => e.To!, StringComparer.Ordinal);
        var paths = new List<ReverseDataImpactPath>(); var visits = 0; var truncated = false;
        foreach (var access in map.Graph.Bindings.Where(b => b.CandidateIds.Any(targetIds.Contains)).OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            var unit = state.DataUnits[access.UnitResultId];
            var statement = unit.Analysis.Statements.Single(s => s.Id == access.StatementId);
            var location = unit.Analysis.Accesses.Single(a => a.Id == access.AccessId).Location;
            var control = ControlContextInState(state, map.ControlMapId, unit.UnitPath, location.ByteOffset, 128);
            var seen = new HashSet<string>(StringComparer.Ordinal) { unit.UnitPath };
            var queue = new Queue<(string Unit, List<AblEdge> Path)>(); queue.Enqueue((unit.UnitPath, []));
            while (queue.TryDequeue(out var item))
            {
                cancellation.ThrowIfCancellationRequested();
                if (++visits > maxVisits) { truncated = true; break; }
                if (entries.Contains(item.Unit))
                {
                    if (paths.Count == maxPaths) { truncated = true; break; }
                    var uncertain = access.Status != "NominalCandidate" || access.CandidateIds.Count != 1
                        || control.ContextUnknown || control.Truncated || item.Path.Any(e => e.ContextDependent)
                        || state.Snapshots[map.SnapshotId].Profile.Unknowns().Count != 0;
                    paths.Add(new(item.Unit, unit.UnitPath, access, statement, control, item.Path,
                        uncertain ? "ContextUnknownCandidate" : "NominalCandidate"));
                }
                foreach (var edge in callers[item.Unit])
                {
                    if (seen.Contains(edge.From)) continue;
                    if (item.Path.Count >= maxDepth) { truncated = true; continue; }
                    seen.Add(edge.From); queue.Enqueue((edge.From, new[] { edge }.Concat(item.Path).ToList()));
                }
            }
            if (visits > maxVisits || paths.Count == maxPaths && truncated) break;
        }
        if (truncated) gaps.Add(new("TRAVERSAL_BUDGET", null, null));
        return new ReverseDataImpactReport("reverse-data-impact/1", map.Id, graph.Id, map.SnapshotId, map.ProfileId, map.Generation,
            targetId, selected.Select(o => o.EvidenceId).ToList(), paths,
            entries.Where(e => paths.All(p => p.EntryUnit != e)).ToList(), gaps, graph.Cycles, truncated,
            "Operaciones candidatas por unidad y acceso del corte seleccionado; camino textual, guardas y citas conservados. "
            + "No acredita ejecución, invocación efectiva, efecto de negocio ni ausencia global; entrada sin testigo significa desconocido. "
            + "Citas conservadas, no auditadas físicamente por esta consulta; perfil declarado no autentica configuración efectiva.");
    });
}
