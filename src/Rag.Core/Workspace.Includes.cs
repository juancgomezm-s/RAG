namespace Rag.Core;

public sealed partial class Workspace
{
    public AblIncludePlan PrepareIncludes(string sourceId)
    {
        var lexical = PrepareAbl(sourceId);
        return _store.Update(state =>
        {
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation, "Cambió la activación al preparar includes.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = lexical.UnitTaskIds.Select(id => Add(state, snapshot, AblIncludeAnalyzer.ExtractKind, state.Tasks[id].UnitPath!,
                "Rangos originales y marcadores de include " + AblIncludeAnalyzer.Version, state.Tasks[id].UnitPath, [id], 4, null).Id).ToList();
            var map = Add(state, snapshot, AblIncludeAnalyzer.MapKind, "inventario", "Proyección segmentada candidata de includes; no PREPROCESS/COMPILE AVM.", null,
                units.Append(lexical.GraphTaskId).ToList(), 1, null); return new AblIncludePlan(lexical, units, map.Id);
        });
    }
    public AblIncludeRunReport RunIncludes(string sourceId, int maxTasks = 100, AblLimits? textLimits = null, AblIncludeLimits? limits = null,
        string owner = "includes-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto/lease de includes inválido.");
        var plan = PrepareIncludes(sourceId); RecoverExpired(); var processed = 0; var results = new List<string>();
        var ids = plan.Lexical.UnitTaskIds.Append(plan.Lexical.GraphTaskId).Concat(plan.UnitTaskIds).Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue; var snapshot = GetSnapshot(claim.SnapshotId);
            switch (claim.Kind)
            {
                case AblAnalyzer.ExtractKind: results.Add(CompleteAblUnit(claim.Id, claim.ClaimToken!, new AblAnalyzer().Analyze(snapshot, snapshot.Entries.Single(e => e.Path == claim.UnitPath), textLimits, cancellation)).Id); break;
                case AblAnalyzer.GraphKind: if (CompleteAblGraph(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } graph) results.Add(graph.Id); break;
                case AblIncludeAnalyzer.ExtractKind: results.Add(CompleteIncludes(claim.Id, claim.ClaimToken!, new AblIncludeAnalyzer().Analyze(snapshot, snapshot.Entries.Single(e => e.Path == claim.UnitPath), textLimits, limits, cancellation)).Id); break;
                case AblIncludeAnalyzer.MapKind: if (CompleteIncludeMap(claim.Id, claim.ClaimToken!, limits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks(); var mapState = tasks.Single(t => t.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        var projectionBudget = IncludeMaps().FirstOrDefault(m => m.Result.TaskId == plan.MapTaskId)?.Result.Projection.BudgetExhausted ?? false;
        return new(plan, processed, tasks.Count(t => plan.UnitTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta), mapState,
            cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta" || projectionBudget, results,
            "Proyección segmentada candidata con procedencia de bytes, huecos y límites; sin texto expandido almacenado, preprocesador/compilación ABL o aceptación F0/F1/F2.");
    }
    internal static IEnumerable<(string Id, EvidenceLocation Location)> IncludeItems(AblIncludeDraft draft)
    {
        if (draft.ContentKnown && draft.ContentLength > 0) yield return ("content", new(draft.ContentOffset, draft.ContentLength, null));
        foreach (var marker in draft.Markers) yield return (marker.Id, marker.Location);
    }
    public AblIncludeResult CompleteIncludes(string id, string token, AblIncludeDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblIncludeAnalyzer.ExtractKind);
        var lexical = state.AblUnits.Values.Single(u => task.DependsOn.Contains(u.TaskId) && CurrentAbl(state, u.TaskId, u.Attempt) && u.Analysis.Complete);
        var unit = state.Snapshots[task.SnapshotId].Entries.Single(e => e.Path == task.UnitPath); ValidateIncludeDraft(draft, unit);
        var evidence = IncludeItems(draft).ToDictionary(item => item.Id, item => AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location,
            Support.Extraido, "Rango o marcador original de include; sin expansión AVM o actividad demostrada.", task.Id, AblIncludeAnalyzer.Version).Id, StringComparer.Ordinal);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), lexical.Id, Wire.Encode(draft));
        var result = new AblIncludeResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblIncludeAnalyzer.Version, lexical.Id, Now, draft, evidence); state.IncludeUnits.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id + ":" + i,
            draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial, $"{AblIncludeAnalyzer.Version}: {draft.Markers.Count} marcadores; {resultId}.", evidence.Values.ToList()); return result;
    });
    private static bool CurrentInclude(WorkspaceState state, AblIncludeResult result) => CurrentAbl(state, result.TaskId, result.Attempt)
        && state.AblUnits.TryGetValue(result.LexicalResultId, out var input) && CurrentAbl(state, input.TaskId, input.Attempt);
    private static bool CurrentIncludeMap(WorkspaceState state, AblIncludeMap map) => CurrentAbl(state, map.TaskId, map.Attempt)
        && map.UnitResultIds.All(id => CurrentInclude(state, state.IncludeUnits[id])) && state.AblGraphs.TryGetValue(map.LexicalGraphId, out var graph) && CurrentAbl(state, graph.TaskId, graph.Attempt);
    public List<AblResultView<AblIncludeResult>> IncludeUnits(bool all = false) => _store.Read(state => state.IncludeUnits.Values.OrderBy(u => u.UnitPath, StringComparer.Ordinal).ThenBy(u => u.CreatedUtc)
        .Select(u => new AblResultView<AblIncludeResult>(u, CurrentInclude(state, u))).Where(u => all || u.Current).ToList());
    public List<AblResultView<AblIncludeMap>> IncludeMaps(bool all = false) => _store.Read(state => state.IncludeMaps.Values.OrderBy(m => m.CreatedUtc)
        .Select(m => new AblResultView<AblIncludeMap>(m, CurrentIncludeMap(state, m))).Where(m => all || m.Current).ToList());
    public AblIncludeMap? CompleteIncludeMap(string id, string token, AblIncludeLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblIncludeAnalyzer.MapKind);
            var units = state.IncludeUnits.Values.Where(u => task.DependsOn.Contains(u.TaskId) && CurrentInclude(state, u) && u.Analysis.Complete).OrderBy(u => u.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan salidas completas de marcadores/rangos.");
            var graph = state.AblGraphs.Values.Single(g => task.DependsOn.Contains(g.TaskId) && CurrentAbl(state, g.TaskId, g.Attempt)); return (Units: units, Graph: graph);
        });
        try
        {
            var projection = AblIncludeProjection.Build(input.Units, input.Graph, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblIncludeAnalyzer.MapKind);
                Wire.Require(input.Units.All(u => CurrentInclude(state, u)) && CurrentAbl(state, input.Graph.TaskId, input.Graph.Attempt), "Entradas de procedencia cambiaron durante la proyección.");
                var byId = input.Units.ToDictionary(u => u.Id, StringComparer.Ordinal);
                var segments = projection.Segments.Select(segment =>
                {
                    var source = byId[segment.UnitResultId]; string? sourceEvidence = null;
                    if (segment.SourceLocation is { } range) sourceEvidence = AddEvidenceInState(state, task.SnapshotId, source.UnitPath, range,
                        Support.Extraido, "Rango original conservado en proyección candidata de includes.", task.Id, AblIncludeAnalyzer.Version).Id;
                    var relation = AddEvidenceInState(state, task.SnapshotId, source.UnitPath, segment.AnchorLocation, Support.Inferido,
                        "Segmento virtual " + segment.Id + " " + segment.Kind + "; coordenada candidata, no salida PREPROCESS/COMPILE.", task.Id, AblIncludeAnalyzer.Version);
                    return segment with { SourceEvidenceId = sourceEvidence, EvidenceId = relation.Id };
                }).ToList();
                var occurrences = projection.Occurrences.Select(occurrence =>
                {
                    var marker = state.Evidence[occurrence.MarkerEvidenceId]; return occurrence with { EvidenceId = AddEvidenceInState(state, task.SnapshotId, marker.UnitPath, marker.Location,
                        Support.Inferido, "Ocurrencia de include " + occurrence.Id + ": " + occurrence.Binding + "; sin actividad/expansión AVM confirmadas.", task.Id, AblIncludeAnalyzer.Version).Id };
                }).ToList();
                projection = projection with { Segments = segments, Occurrences = occurrences };
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(projection));
                var result = new AblIncludeMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblIncludeAnalyzer.Version, Now,
                    input.Graph.Id, input.Units.Select(u => u.Id).ToList(), projection, limits); state.IncludeMaps.Add(result.Id, result);
                for (var r = 0; r < projection.Roots.Count; r++) for (var i = 0; i < projection.Roots[r].Issues.Count; i++)
                {
                    var issue = projection.Roots[r].Issues[i]; var kind = issue.Code == "INCLUDES_CYCLE" ? "abl.ciclo.v1" : "abl.hueco.v1";
                    Add(state, state.Snapshots[task.SnapshotId], kind, result.Id + ":" + r + ":" + i, issue.Code + ": " + issue.Message,
                        byId[issue.UnitResultId].UnitPath, [task.Id], 10, issue.Message);
                }
                SetAblOutcome(task, projection.Complete ? WorkState.Resuelta : WorkState.Parcial,
                    $"Proyección candidata {resultId}: {projection.Roots.Count} raíces, {segments.Count} segmentos; completa en subconjunto: {projection.Complete}.",
                    segments.Select(s => s.EvidenceId).Concat(segments.Select(s => s.SourceEvidenceId).OfType<string>()).Concat(occurrences.Select(o => o.EvidenceId)).ToList()); return result;
            });
        }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Proyección cancelada; sin publicar mapa, entradas conservadas."); return null; }
    }
    private static AblIncludeMap RequireIncludeMap(WorkspaceState state, string mapId)
    { Wire.Require(state.IncludeMaps.TryGetValue(mapId, out var map) && CurrentIncludeMap(state, map), "Mapa de procedencia desconocido/obsoleto."); return map; }
    public AblIncludeLocation LocateInclude(string mapId, string rootPath, long offset) => _store.Read<AblIncludeLocation>(state =>
    {
        var map = RequireIncludeMap(state, mapId); var root = map.Projection.Roots.SingleOrDefault(r => r.UnitPath == rootPath);
        Wire.Require(root is not null, "Raíz fuera de la proyección."); Wire.Require(offset >= 0 && (offset < root.VirtualLength || offset == 0 && root.VirtualLength == 0), "Offset virtual fuera del tramo proyectado.");
        var segments = map.Projection.Segments.Where(s => s.RootId == root.Id).ToList();
        var segment = segments.SingleOrDefault(s => offset >= s.VirtualOffset && offset < s.VirtualOffset + s.VirtualLength);
        var index = map.Projection.Occurrences.ToDictionary(o => o.Id, StringComparer.Ordinal); var chain = new List<AblIncludeOccurrence>(); var occurrence = segment?.OccurrenceId;
        while (occurrence is not null) { var item = index[occurrence]; chain.Add(item); occurrence = item.ParentId; }
        var unit = segment is null ? null : state.IncludeUnits[segment.UnitResultId];
        return new(map.Id, root, offset, segment, unit?.UnitPath, unit?.SourceSha256,
            segment?.SourceLocation is { } range ? range.ByteOffset + offset - segment.VirtualOffset : null, chain,
            "Coordenada virtual de proyección candidata; GeneratedSpace no tiene byte original, solo ancla de invocación. Raíz parcial no acredita expansión completa o AVM.");
    });
    public AblIncludeSourceQuery IncludeSource(string mapId, string unitPath, long offset, string? rootPath = null, int maxResults = 200)
        => _store.Read(state => IncludeSourceInState(state, mapId, unitPath, offset, rootPath, maxResults));
    private static AblIncludeSourceQuery IncludeSourceInState(WorkspaceState state, string mapId, string unitPath, long offset, string? rootPath, int maxResults)
    {
        Wire.Require(maxResults is >= 1 and <= 10000, "Límite de resultados de procedencia inválido."); var map = RequireIncludeMap(state, mapId);
        var unit = map.UnitResultIds.Select(id => state.IncludeUnits[id]).SingleOrDefault(u => u.UnitPath == unitPath); Wire.Require(unit is not null, "Unidad fuera del mapa de includes.");
        var bytes = state.Snapshots[map.SnapshotId].Entries.Single(e => e.Path == unitPath).Bytes!.Value;
        Wire.Require(offset >= 0 && (offset < bytes || offset == 0 && bytes == 0), "Offset original fuera de bytes.");
        var roots = map.Projection.Roots.Where(r => rootPath is null || r.UnitPath == rootPath).ToDictionary(r => r.Id, StringComparer.Ordinal);
        Wire.Require(rootPath is null || roots.Count > 0, "Raíz fuera de la proyección.");
        var mappings = map.Projection.Segments.Where(s => roots.ContainsKey(s.RootId) && s.UnitResultId == unit.Id && s.SourceLocation is { } l
            && offset >= l.ByteOffset && offset < l.ByteOffset + l.ByteLength).Select(s => new AblIncludeOrigin(roots[s.RootId].UnitPath, s.Id,
                s.VirtualOffset + offset - s.SourceLocation!.ByteOffset, s.Kind, s.OccurrenceId, s.SourceEvidenceId, s.EvidenceId)).ToList();
        var markers = unit.Analysis.Markers.Where(m => offset >= m.Location.ByteOffset && offset < m.Location.ByteOffset + m.Location.ByteLength).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var occurrences = map.Projection.Occurrences.Where(o => roots.ContainsKey(o.RootId) && o.UnitResultId == unit.Id && markers.Contains(o.MarkerId)).ToList();
        var selected = mappings.Take(maxResults).ToList(); var calls = occurrences.Take(Math.Max(0, maxResults - selected.Count)).ToList();
        return new(map.Id, unitPath, offset, selected, calls, map.Projection.Complete, selected.Count + calls.Count < mappings.Count + occurrences.Count,
            "Localización inversa del subconjunto conocido; una referencia sustituida aparece como ocurrencia, no como byte copiado. Puede haber varias posiciones por inclusión repetida; no compila ABL.");
    }
    public AblIncludeSourceQuery IncludeEvidence(string mapId, string evidenceId, string? rootPath = null, int maxResults = 200) => _store.Read(state =>
    {
        var map = RequireIncludeMap(state, mapId); Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Evidencia desconocida.");
        Wire.Require(!evidence.Obsolete && evidence.SnapshotId == map.SnapshotId && evidence.ProfileId == map.ProfileId && evidence.Generation == map.Generation,
            "Evidencia de otra revisión/perfil/activación u obsoleta.");
        return IncludeSourceInState(state, mapId, evidence.UnitPath, evidence.Location.ByteOffset, rootPath, maxResults);
    });
}
