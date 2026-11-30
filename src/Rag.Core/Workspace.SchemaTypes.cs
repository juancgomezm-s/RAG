namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentTypeValueMap(WorkspaceState s, AblValueMap v) => v.AdapterVersion == AblValueAnalyzer.Version && CurrentAbl(s, v.TaskId, v.Attempt) && v.UnitResultIds.All(id => CurrentValue(s, s.Values[id]));
    private static bool CurrentSchemaTypes(WorkspaceState s, SchemaTypePlan p) => CurrentDataMap(s, s.DataMaps[p.DataMapId]) && CurrentTypeValueMap(s, s.ValueMaps[p.ValueMapId])
        && (p.DiscoveryPlanId is null || CurrentDiscovery(s, s.DiscoveryPlans[p.DiscoveryPlanId], s.DiscoveryCheckpoints[p.DiscoveryCheckpointId!].Outputs));
    private static SchemaTypePlan RequireSchemaTypes(WorkspaceState s, string id)
    { Wire.Require(s.SchemaTypePlans.TryGetValue(id, out var p) && CurrentSchemaTypes(s, p), "Plan de tipos desconocido u obsoleto."); return p; }
    private SchemaTypePlan PrepareSchemaTypesInState(WorkspaceState s, string dataId, string valuesId, SchemaTypeSpec spec, string? discovery, string? checkpoint)
    {
        SchemaTypeProjection.Input(s, dataId, valuesId, spec, discovery, checkpoint); var d = s.DataMaps[dataId]; var v = s.ValueMaps[valuesId];
        Wire.Require(CurrentDataMap(s, d) && CurrentTypeValueMap(s, v), "Mapas de tipos obsoletos.");
        var hash = Wire.Hash(Wire.Encode(spec)); var id = SchemaTypeProjection.PlanId(dataId, valuesId, discovery, checkpoint, hash);
        if (s.SchemaTypePlans.TryGetValue(id, out var previous)) return previous;
        var task = Add(s, s.Snapshots[d.SnapshotId], SchemaTypeProjection.Kind, id, "Tipos nominales candidatos y asignaciones directas; no conversiones/runtime", null, [d.TaskId, v.TaskId], 2, null);
        var p = new SchemaTypePlan(id, SchemaTypeProjection.Version, dataId, valuesId, discovery, checkpoint, spec, hash, task.Id, s.Revision + 1); s.SchemaTypePlans.Add(id, p); return p;
    }
    public SchemaTypePlan PrepareSchemaTypes(string dataId, string valuesId, SchemaTypeSpec spec) => _store.Update(s => PrepareSchemaTypesInState(s, dataId, valuesId, spec, null, null));
    public SchemaTypePlan PrepareDiscoverySchemaTypes(string discoveryId, SchemaTypeSpec spec) => _store.Update(s =>
    {
        var d = RequireDiscovery(s, discoveryId); var c = DiscoveryContract.Last(s, d.Id);
        Wire.Require(c is not null && c.CompletedStages >= 3 && c.Outputs.DataMapId is not null && c.Outputs.DynamicMapId is not null, "El recorrido aún no confirmó sus mapas de datos/valores.");
        var values = s.ModuleMaps[s.DynamicMaps[c.Outputs.DynamicMapId].ModuleMapId].ValueMapId;
        return PrepareSchemaTypesInState(s, c.Outputs.DataMapId, values, spec, d.Id, c.Id);
    });
    public List<AblResultView<SchemaTypePlan>> SchemaTypePlans(bool all = false) => _store.Read(s => s.SchemaTypePlans.Values.OrderBy(p => p.RegisteredRevision)
        .Select(p => new AblResultView<SchemaTypePlan>(p, CurrentSchemaTypes(s, p))).Where(v => all || v.Current).ToList());
    public List<AblResultView<SchemaTypeResult>> SchemaTypeResults(string? planId = null, bool all = false) => _store.Read(s =>
    {
        Wire.Require(planId is null || s.SchemaTypePlans.ContainsKey(planId), "Plan de tipos desconocido.");
        return s.SchemaTypeResults.Values.Where(r => planId is null || r.PlanId == planId).OrderBy(r => s.SchemaTypePlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<SchemaTypeResult>(r, CurrentAbl(s, r.TaskId, r.Attempt) && CurrentSchemaTypes(s, s.SchemaTypePlans[r.PlanId]))).Where(v => all || v.Current).ToList();
    });
    private static SchemaTypeResult RequireSchemaTypeResult(WorkspaceState s, string id)
    { Wire.Require(s.SchemaTypeResults.TryGetValue(id, out var r) && CurrentAbl(s, r.TaskId, r.Attempt) && CurrentSchemaTypes(s, s.SchemaTypePlans[r.PlanId]), "Resultado de tipos desconocido u obsoleto."); return r; }
    public SchemaTypeFact SchemaTypeBinding(string resultId, string bindingId) => _store.Read(s =>
    { var r = RequireSchemaTypeResult(s, resultId); var f = r.Report.Facts.SingleOrDefault(f => f.BindingId == bindingId); Wire.Require(f is not null, "Acceso ajeno al informe de tipos."); return f; });
    public SchemaTypeAssignment SchemaTypeAssignment(string resultId, string unitPath, string stepId) => _store.Read(s =>
    { var r = RequireSchemaTypeResult(s, resultId); var a = r.Report.Assignments.SingleOrDefault(a => a.UnitPath == unitPath && a.StepId == stepId); Wire.Require(a is not null, "Asignación ajena al informe de tipos."); return a; });
    public SchemaTypeRunReport RunSchemaTypes(string planId, SchemaTypeLimits? limits = null, string owner = "schema-types-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de tipos inválido.");
        var p = _store.Read(s => RequireSchemaTypes(s, planId)); var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, SchemaTypeProjection.Kind, taskId: p.TaskId);
            if (claim is not null) { resultId = CompleteSchemaTypes(planId, claim.ClaimToken!, limits, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(s => s.Tasks[p.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested, SchemaTypeProjection.Scope);
    }
    public SchemaTypeResult? CompleteSchemaTypes(string planId, string token, SchemaTypeLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); var input = _store.Read(s => { var p = RequireSchemaTypes(s, planId); var task = RequireAblClaim(s, p.TaskId, token, SchemaTypeProjection.Kind); return (State: s, Plan: p, Attempt: task.Attempts); });
        try
        {
            var report = SchemaTypeProjection.Build(input.State, input.Plan, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(s =>
            {
                var p = RequireSchemaTypes(s, planId); var task = RequireAblClaim(s, p.TaskId, token, SchemaTypeProjection.Kind); Wire.Require(task.Attempts == input.Attempt, "Cambió el intento de tipos.");
                var id = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Id, Wire.Encode(limits), Wire.Encode(report));
                var r = new SchemaTypeResult(id, SchemaTypeProjection.Version, p.Id, task.Id, task.Attempts, limits, report); s.SchemaTypeResults.Add(id, r);
                SetAblOutcome(task, WorkState.Resuelta, "Proyección de etiquetas nominales conservada; runtime pendiente: " + id, []); return r;
            });
        }
        catch (SchemaTypeBudgetException ex) { Finish(input.Plan.TaskId, token, WorkState.Parcial, ex.Message); return null; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Finish(input.Plan.TaskId, token, WorkState.Parcial, "Tipos cancelados; sin informe interrumpido."); return null; }
    }
}
