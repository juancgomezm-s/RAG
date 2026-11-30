namespace Rag.Core;

public sealed partial class Workspace
{
    private static string ExploreStructureMap(WorkspaceState state, AblDynamicMap dynamic) => state.ContractMaps[state.ValueMaps[state.ModuleMaps[dynamic.ModuleMapId].ValueMapId].ContractMapId].StructureMapId;
    private static void RequireExploreInputs(WorkspaceState state, string dynamicId, string dataId)
    {
        Wire.Require(state.DynamicMaps.TryGetValue(dynamicId, out var dynamic) && CurrentDynamicMap(state, dynamic) && dynamic.Graph.Complete,
            "Exploración requiere mapa dinámico completo y vigente; amplíe/reintente sus entradas parciales.");
        Wire.Require(state.DataMaps.TryGetValue(dataId, out var data) && CurrentDataMap(state, data) && data.SnapshotId == dynamic.SnapshotId
            && data.ProfileId == dynamic.ProfileId && data.Generation == dynamic.Generation && state.SchemaMaps[data.SchemaMapId].StructureMapId == ExploreStructureMap(state, dynamic),
            "Mapas de exploración obsoletos o de otra revisión/perfil/activación/estructura.");
    }
    public AblExplorePlan PrepareExplore(string dynamicId, string dataId, IEnumerable<string>? roots = null, string direction = "both") => _store.Update(state =>
    {
        RequireExploreInputs(state, dynamicId, dataId); Wire.Require(direction is "incoming" or "outgoing" or "both", "Dirección de exploración inválida.");
        var dynamic = state.DynamicMaps[dynamicId]; var data = state.DataMaps[dataId]; var snapshot = state.Snapshots[dynamic.SnapshotId];
        var available = dynamic.UnitResultIds.Select(id => state.DynamicUnits[id].UnitPath).ToHashSet(StringComparer.Ordinal);
        var paths = (roots ?? available).Order(StringComparer.Ordinal).ToList();
        Wire.Require(paths.Count is >= 1 and <= 10000 && paths.Distinct().Count() == paths.Count && paths.All(p => Paths.SafeRelative(p) && available.Contains(p)), "Entradas de exploración ajenas, duplicadas o vacías.");
        var planId = Wire.Id("explore-plan", dynamicId, dataId, direction, Wire.Encode(paths));
        if (state.ExplorePlans.TryGetValue(planId, out var previous)) return previous;
        var graph = Add(state, snapshot, AblExploreGraphBuilder.GraphKind, Wire.Id(dynamicId, dataId), "Relaciones candidatas para investigación técnica " + AblExploreGraphBuilder.Version,
            null, [dynamic.TaskId, data.TaskId], 1, null);
        var tasks = paths.Select(path => Add(state, snapshot, AblExploreGraphBuilder.WalkKind, planId + ":" + path,
            "Explorar dependencias técnicas " + direction + "; no cerrar hipótesis de negocio.", path, [graph.Id], AblExploreGraphBuilder.Priority(state, dynamic, data, path), null).Id).ToList();
        var plan = new AblExplorePlan(planId, snapshot.Id, dynamic.ProfileId, dynamic.Generation, dynamicId, dataId, direction, paths, graph.Id, tasks);
        state.ExplorePlans.Add(plan.Id, plan); return plan;
    });
    private static bool CurrentExploreGraph(WorkspaceState state, AblExploreGraph graph) => CurrentAbl(state, graph.TaskId, graph.Attempt)
        && CurrentDynamicMap(state, state.DynamicMaps[graph.DynamicMapId]) && CurrentDataMap(state, state.DataMaps[graph.DataMapId]);
    private static bool CurrentExploreResult(WorkspaceState state, AblExploreResult result) => CurrentAbl(state, result.TaskId, result.Attempt)
        && CurrentExploreGraph(state, state.ExploreGraphs[result.GraphId]);
    private static AblExplorePlan ExplorePlan(WorkspaceState state, string id)
    {
        Wire.Require(state.ExplorePlans.TryGetValue(id, out var plan), "Plan de exploración desconocido."); RequireExploreInputs(state, plan.DynamicMapId, plan.DataMapId); return plan;
    }
    public AblExploreRunReport RunExplore(string planId, int maxTasks = 100, AblExploreLimits? limits = null, AblExploreWalkLimits? walkLimits = null,
        string owner = "explore-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        limits ??= new(); walkLimits ??= new(); limits.Validate(); walkLimits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto/lease de exploración inválido.");
        var plan = _store.Read(state =>
        {
            var selected = ExplorePlan(state, planId);
            foreach (var rootId in selected.RootTaskIds.Where(id => state.Tasks[id].State == WorkState.Pendiente))
            {
                var previous = state.ExploreResults.Values.Where(r => r.TaskId == rootId).OrderByDescending(r => r.Attempt).FirstOrDefault();
                Wire.Require(previous is null || walkLimits.MaxDepth >= previous.Limits.MaxDepth, "No se reduce profundidad de un checkpoint; use otro plan/entrada.");
            }
            return selected;
        }); var ids = plan.RootTaskIds.Append(plan.GraphTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>(); var processed = 0;
        if (!cancellation.IsCancellationRequested) RecoverExpired();
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, taskId: next.Task.Id); if (claim is null) continue;
            if (claim.Kind == AblExploreGraphBuilder.GraphKind)
            { if (CompleteExploreGraph(claim.Id, claim.ClaimToken!, limits, cancellation) is { } graph) results.Add(graph.Id); }
            else if (CompleteExplore(claim.Id, claim.ClaimToken!, plan.Id, walkLimits, cancellation) is { } result) results.Add(result.Id);
            processed++;
        }
        var tasks = Tasks(); var graphState = tasks.Single(t => t.Task.Id == plan.GraphTaskId).EffectiveState.ToString();
        var remaining = tasks.Count(t => plan.RootTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta);
        return new(plan, processed, graphState, remaining, cancellation.IsCancellationRequested, processed == maxTasks && (remaining > 0 || graphState != "Resuelta"), results,
            "Exploración técnica sobre relaciones candidatas conocidas; fronteras/preguntas explícitas. No reglas descubiertas/valores ejecutados, suficiencia empresarial o aceptación F0/F1/F2.");
    }
    public AblExploreGraph? CompleteExploreGraph(string id, string token, AblExploreLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblExploreGraphBuilder.GraphKind);
            var dynamic = state.DynamicMaps.Values.Single(m => task.DependsOn.Contains(m.TaskId) && CurrentDynamicMap(state, m));
            var data = state.DataMaps.Values.Single(m => task.DependsOn.Contains(m.TaskId) && CurrentDataMap(state, m));
            RequireExploreInputs(state, dynamic.Id, data.Id); return (State: state, Dynamic: dynamic, Data: data);
        });
        try
        {
            var graph = AblExploreGraphBuilder.Build(input.State, input.Dynamic, input.Data, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblExploreGraphBuilder.GraphKind); RequireExploreInputs(state, input.Dynamic.Id, input.Data.Id);
                string Relation(string sourceId, string claim)
                { var source = state.Evidence[sourceId]; return AddEvidenceInState(state, task.SnapshotId, source.UnitPath, source.Location, Support.Inferido, claim, task.Id, AblExploreGraphBuilder.Version).Id; }
                graph = graph with { Edges = graph.Edges.Select(e => e with { EvidenceId = Relation(e.SourceEvidenceId, "Relación de investigación candidata " + e.Id + ": " + e.Kind) }).ToList(),
                    Needs = graph.Needs.Select(n => n with { EvidenceId = n.SourceEvidenceIds.Count == 0 ? null : Relation(n.SourceEvidenceIds[0], "Pregunta pendiente " + n.Id + ": " + n.Code) }).ToList() };
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), input.Dynamic.Id, input.Data.Id, Wire.Encode(graph));
                var result = new AblExploreGraph(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblExploreGraphBuilder.Version, Now, input.Dynamic.Id, input.Data.Id, graph, limits);
                state.ExploreGraphs.Add(result.Id, result);
                var byId = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
                foreach (var need in graph.Needs) Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id + ":" + need.Id,
                    "Investigación pendiente: " + need.Code, need.NodeId is null ? null : byId[need.NodeId].UnitPath, [task.Id], 10,
                    "Revisión/evidencia adicional requerida; no ejecutar destinos ni promover candidatos automáticamente.");
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa de investigación {resultId}: {graph.Nodes.Count} nodos, {graph.Edges.Count} relaciones, {graph.Needs.Count} preguntas.",
                    graph.Edges.Select(e => e.EvidenceId).Concat(graph.Needs.Select(n => n.EvidenceId).OfType<string>()).ToList()); return result;
            });
        }
        catch (AblExploreBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Sin publicar mapa incompleto."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa de exploración cancelado; sin salida interrumpida."); return null; }
    }
    public AblExploreResult? CompleteExplore(string id, string token, string planId, AblExploreWalkLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblExploreGraphBuilder.WalkKind); var plan = ExplorePlan(state, planId);
            Wire.Require(plan.RootTaskIds.Contains(id), "Tarea de otra pregunta/plan de exploración.");
            var graph = state.ExploreGraphs.Values.Single(g => g.TaskId == plan.GraphTaskId && CurrentExploreGraph(state, g));
            var previous = state.ExploreResults.Values.Where(r => r.TaskId == task.Id && r.Attempt < task.Attempts && r.GraphId == graph.Id).OrderByDescending(r => r.Attempt).FirstOrDefault();
            return (Plan: plan, Graph: graph, Previous: previous, Root: task.UnitPath!);
        });
        try
        {
            var walk = AblExploreWalker.Advance(input.Graph, input.Root, input.Plan.Direction, limits, input.Previous, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblExploreGraphBuilder.WalkKind); ExplorePlan(state, planId);
                Wire.Require(CurrentExploreGraph(state, input.Graph), "Mapa de investigación cambió durante recorrido.");
                var edges = input.Graph.Graph.Edges.ToDictionary(e => e.Id, StringComparer.Ordinal);
                var evidence = walk.Arcs.ToDictionary(a => a.Id, a =>
                {
                    var anchor = state.Evidence[edges[a.EdgeId].EvidenceId]; return AddEvidenceInState(state, task.SnapshotId, anchor.UnitPath, anchor.Location,
                        Support.Inferido, "Recorrido técnico " + a.Id + ": " + a.Disposition + "; relación candidata, no flujo ejecutado.", task.Id, AblExploreGraphBuilder.Version).Id;
                }, StringComparer.Ordinal);
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), planId, input.Graph.Id, input.Previous?.Id ?? "", Wire.Encode(walk), Wire.Encode(limits));
                var result = new AblExploreResult(resultId, task.Id, task.Attempts, planId, input.Graph.Id, input.Root, input.Previous?.Id, Now, walk, limits, evidence); state.ExploreResults.Add(result.Id, result);
                SetAblOutcome(task, walk.Complete ? WorkState.Resuelta : WorkState.Parcial, $"Recorrido {resultId}: {walk.Visits.Count} nodos conocidos visitados, {walk.Frontier.Count} fronteras, {walk.NeedIds.Count} preguntas sin resolver.", evidence.Values.ToList()); return result;
            });
        }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Recorrido cancelado; chunk sin publicar, checkpoint anterior conservado."); return null; }
    }
    public List<AblExplorePlan> ExplorePlans() => _store.Read(state => state.ExplorePlans.Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToList());
    public List<AblResultView<AblExploreGraph>> ExploreGraphs(bool all = false) => _store.Read(state => state.ExploreGraphs.Values.OrderBy(g => g.CreatedUtc)
        .Select(g => new AblResultView<AblExploreGraph>(g, CurrentExploreGraph(state, g))).Where(g => all || g.Current).ToList());
    public List<AblResultView<AblExploreResult>> ExploreResults(string? planId = null, bool all = false) => _store.Read(state =>
    {
        Wire.Require(planId is null || state.ExplorePlans.ContainsKey(planId), "Plan de exploración desconocido.");
        return state.ExploreResults.Values.Where(r => planId is null || r.PlanId == planId).OrderBy(r => r.RootPath, StringComparer.Ordinal).ThenBy(r => r.CreatedUtc)
            .Select(r => new AblResultView<AblExploreResult>(r, CurrentExploreResult(state, r))).Where(r => all || r.Current).ToList();
    });
    private static AblExploreResult RequireExploreResult(WorkspaceState state, string id)
    { Wire.Require(state.ExploreResults.TryGetValue(id, out var result) && CurrentExploreResult(state, result), "Recorrido desconocido/obsoleto."); return result; }
    public AblExploreFrontier ExploreFrontier(string resultId, int maxItems = 200) => _store.Read(state =>
    {
        Wire.Require(maxItems is >= 1 and <= 10000, "Límite de frontera inválido."); var result = RequireExploreResult(state, resultId); var graph = state.ExploreGraphs[result.GraphId];
        var ids = result.Analysis.NeedIds.ToHashSet(StringComparer.Ordinal); var needs = graph.Graph.Needs.Where(n => ids.Contains(n.Id)).ToList();
        return new AblExploreFrontier(result.Id, graph.Id, result.RootPath, result.Analysis.Complete, result.Analysis.Frontier.Take(maxItems).ToList(), needs.Take(maxItems).ToList(),
            result.Analysis.Frontier.Count, needs.Count, result.Analysis.Frontier.Count > maxItems || needs.Count > maxItems, result.Analysis.StopReasons,
            "Fronteras del grafo conocido y preguntas pendientes; recorrido completo no equivale a regla resuelta, estabilización semántica o aceptación empresarial.");
    });
    public AblExploreRoute ExploreRoute(string resultId, string nodeId) => _store.Read(state =>
    {
        var result = RequireExploreResult(state, resultId); var graph = state.ExploreGraphs[result.GraphId]; var visits = result.Analysis.Visits.ToDictionary(v => v.NodeId, StringComparer.Ordinal);
        Wire.Require(visits.TryGetValue(nodeId, out var current), "Nodo no visitado en este recorrido."); var path = new List<string>(); var edges = new List<string>();
        while (current is not null) { path.Add(current.NodeId); if (current.ViaEdgeId is not null) edges.Add(current.ViaEdgeId); current = current.ParentNodeId is null ? null : visits[current.ParentNodeId]; }
        path.Reverse(); edges.Reverse(); var byNode = graph.Graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal); var byEdge = graph.Graph.Edges.ToDictionary(e => e.Id, StringComparer.Ordinal);
        return new AblExploreRoute(result.Id, path.Select(id => byNode[id]).ToList(), edges.Select(id => byEdge[id]).ToList(), "Primer camino candidato por amplitud; no pila de llamadas, valores, causalidad de negocio o ejecución observada.");
    });
}
