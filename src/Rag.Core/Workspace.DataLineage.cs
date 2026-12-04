namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentDataLineage(WorkspaceState s, DataLineagePlan p)
    {
        var r = s.SchemaTypeResults[p.TypesResultId]; return p.Version == DataLineageProjection.Version && CurrentAbl(s, r.TaskId, r.Attempt) && CurrentSchemaTypes(s, s.SchemaTypePlans[r.PlanId]) && CurrentModuleMap(s, s.ModuleMaps[p.ModuleMapId]);
    }
    private static DataLineagePlan RequireDataLineage(WorkspaceState s, string id)
    { Wire.Require(s.DataLineagePlans.TryGetValue(id, out var p) && CurrentDataLineage(s, p), "Plan de linaje desconocido u obsoleto."); return p; }
    private static DataLineageResult RequireDataLineageResult(WorkspaceState s, string id)
    { Wire.Require(s.DataLineageResults.TryGetValue(id, out var r) && CurrentAbl(s, r.TaskId, r.Attempt) && CurrentDataLineage(s, s.DataLineagePlans[r.PlanId]), "Resultado de linaje desconocido u obsoleto."); return r; }
    public DataLineagePlan PrepareDataLineage(string typesId, string modulesId, DataLineageSpec spec) => _store.Update(s =>
    {
        DataLineageProjection.Input(s, typesId, modulesId, spec); var types = RequireSchemaTypeResult(s, typesId); var modules = RequireModuleMap(s, modulesId);
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id(DataLineageProjection.Version, typesId, modulesId, hash);
        if (s.DataLineagePlans.TryGetValue(id, out var previous)) return previous;
        var task = Add(s, s.Snapshots[modules.SnapshotId], DataLineageProjection.Kind, id, "Grafo de linaje potencial de esquema, accesos, valores y parámetros; runtime pendiente", null, [types.TaskId, modules.TaskId], 2, null);
        var p = new DataLineagePlan(id, DataLineageProjection.Version, typesId, modulesId, spec, hash, task.Id, s.Revision + 1); s.DataLineagePlans.Add(id, p); return p;
    });
    public List<AblResultView<DataLineagePlan>> DataLineagePlans(bool all = false) => _store.Read(s => s.DataLineagePlans.Values.OrderBy(p => p.RegisteredRevision)
        .Select(p => new AblResultView<DataLineagePlan>(p, CurrentDataLineage(s, p))).Where(v => all || v.Current).ToList());
    public List<AblResultView<DataLineageResult>> DataLineageResults(string? planId = null, bool all = false) => _store.Read(s =>
    {
        Wire.Require(planId is null || s.DataLineagePlans.ContainsKey(planId), "Plan de linaje desconocido.");
        return s.DataLineageResults.Values.Where(r => planId is null || r.PlanId == planId).OrderBy(r => s.DataLineagePlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<DataLineageResult>(r, CurrentAbl(s, r.TaskId, r.Attempt) && CurrentDataLineage(s, s.DataLineagePlans[r.PlanId]))).Where(v => all || v.Current).ToList();
    });
    public DataLineageNodePage DataLineageNodes(string resultId, string? unit = null, string? kind = null, int maxItems = 200) => _store.Read(s =>
    {
        var r = RequireDataLineageResult(s, resultId); Wire.Require(maxItems is >= 1 and <= 10000, "Presupuesto de nodos de consulta inválido.");
        Wire.Require(unit is null || r.Report.Nodes.Any(n => n.UnitPath == unit), "Unidad ajena al linaje.");
        Wire.Require(kind is null || r.Report.Nodes.Any(n => n.Kind == kind), "Tipo de nodo ajeno al linaje.");
        var nodes = r.Report.Nodes.Where(n => (unit is null || n.UnitPath == unit) && (kind is null || n.Kind == kind)).ToList();
        return new DataLineageNodePage(resultId, nodes.Count, nodes.Take(maxItems).ToList(), nodes.Count > maxItems, DataLineageProjection.Scope);
    });
    public DataLineageTrace TraceDataLineage(string resultId, string node, string direction = "outgoing", int maxDepth = 20, int maxNodes = 1000, int maxEdges = 10000, CancellationToken cancellation = default)
        => _store.Read(s => DataLineageWalker.Trace(RequireDataLineageResult(s, resultId), node, direction, maxDepth, maxNodes, maxEdges, cancellation));
    public DataLineageRoute RouteDataLineage(string resultId, string from, string to, string direction = "outgoing", int maxDepth = 20, int maxNodes = 1000, int maxEdges = 10000, CancellationToken cancellation = default)
        => _store.Read(s => DataLineageWalker.Route(RequireDataLineageResult(s, resultId), from, to, direction, maxDepth, maxNodes, maxEdges, cancellation));
    public DataLineageRunReport RunDataLineage(string planId, DataLineageLimits? limits = null, string owner = "data-lineage-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de linaje inválido.");
        var p = _store.Read(s => RequireDataLineage(s, planId)); var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, DataLineageProjection.Kind, taskId: p.TaskId);
            if (claim is not null) { resultId = CompleteDataLineage(planId, claim.ClaimToken!, limits, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(s => s.Tasks[p.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested, DataLineageProjection.Scope);
    }
    public DataLineageResult? CompleteDataLineage(string planId, string token, DataLineageLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); var input = _store.Read(s => { var p = RequireDataLineage(s, planId); var task = RequireAblClaim(s, p.TaskId, token, DataLineageProjection.Kind); return (State: s, Plan: p, Attempt: task.Attempts); });
        try
        {
            var report = DataLineageProjection.Build(input.State, input.Plan, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(s =>
            {
                var p = RequireDataLineage(s, planId); var task = RequireAblClaim(s, p.TaskId, token, DataLineageProjection.Kind); Wire.Require(task.Attempts == input.Attempt, "Cambió el intento de linaje.");
                var id = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Id, Wire.Encode(limits), Wire.Encode(report));
                var r = new DataLineageResult(id, DataLineageProjection.Version, p.Id, task.Id, task.Attempts, limits, report); s.DataLineageResults.Add(id, r);
                SetAblOutcome(task, WorkState.Resuelta, "Grafo potencial de linaje conservado; runtime pendiente: " + id, []); return r;
            });
        }
        catch (DataLineageBudgetException ex) { Finish(input.Plan.TaskId, token, WorkState.Parcial, ex.Message); return null; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Finish(input.Plan.TaskId, token, WorkState.Parcial, "Linaje cancelado; sin grafo interrumpido."); return null; }
    }
}
