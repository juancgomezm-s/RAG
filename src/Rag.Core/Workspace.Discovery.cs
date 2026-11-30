namespace Rag.Core;

public sealed partial class Workspace
{
    internal Action<int>? DiscoveryStageCompleted { get; set; }
    private static bool CurrentDiscovery(WorkspaceState s, DiscoveryPlan p, DiscoveryOutputs o)
    {
        var snapshot = s.Snapshots[p.SnapshotId];
        return s.Latest.GetValueOrDefault(snapshot.SourceId) == p.SnapshotId && s.SourceGenerations[snapshot.SourceId] == p.Generation
            && (o.DynamicMapId is null || CurrentDynamicMap(s, s.DynamicMaps[o.DynamicMapId]))
            && (o.IncludeMapId is null || CurrentIncludeMap(s, s.IncludeMaps[o.IncludeMapId]))
            && (o.DataMapId is null || CurrentDataMap(s, s.DataMaps[o.DataMapId]))
            && (o.ExploreResultId is null || CurrentExploreResult(s, s.ExploreResults[o.ExploreResultId]))
            && (o.PackageId is null || CurrentHypothesis(s, s.HypothesisPackages[o.PackageId]));
    }
    private static DiscoveryPlan RequireDiscovery(WorkspaceState s, string id)
    {
        Wire.Require(s.DiscoveryPlans.TryGetValue(id, out var p) && CurrentDiscovery(s, p, DiscoveryContract.Last(s, id)?.Outputs ?? new()),
            "Recorrido desconocido u obsoleto; no se sustituyen entradas ya confirmadas. Prepare otra clave/activación."); return p;
    }
    public DiscoveryPlan PrepareDiscovery(string snapshotId, DiscoveryRecipe recipe) => _store.Update(s =>
    {
        var snapshot = SnapshotById(s, snapshotId); DiscoveryContract.ValidateRecipe(snapshot, recipe);
        Wire.Require(s.Latest.GetValueOrDefault(snapshot.SourceId) == snapshotId, "Prepare el recorrido sobre la revisión vigente.");
        var generation = s.SourceGenerations[snapshot.SourceId]; var hash = Wire.Hash(Wire.Encode(recipe));
        var id = DiscoveryContract.PlanId(snapshotId, snapshot.Profile.Fingerprint, generation, hash);
        if (s.DiscoveryPlans.TryGetValue(id, out var previous)) return previous;
        var task = Add(s, snapshot, DiscoveryContract.Kind, id, "Coordinar etapas técnicas locales; conservar parciales y procedencia", recipe.RootPath, [], 2, null);
        task.MaxAttempts = 16;
        var plan = new DiscoveryPlan(id, DiscoveryContract.Version, snapshotId, snapshot.Profile.Fingerprint, generation, hash, recipe, task.Id, s.Revision + 1);
        s.DiscoveryPlans.Add(id, plan); return plan;
    });
    private static DiscoveryView DiscoveryViewInState(WorkspaceState s, DiscoveryPlan p)
    {
        var c = DiscoveryContract.Last(s, p.Id); var task = s.Tasks[p.TaskId];
        var pending = (c?.StageTaskIds ?? []).Select(id => s.Tasks[id]).Where(t => t.State != WorkState.Resuelta)
            .Select(t => { var b = Blockers(s, t); return new TaskView(t, t.State == WorkState.Pendiente && b.Count > 0 ? WorkState.Bloqueada : t.State, b); }).ToList();
        return new(p, CurrentDiscovery(s, p, c?.Outputs ?? new()), task.State.ToString(), DiscoveryContract.Stages[c?.CompletedStages ?? 0], c, pending, DiscoveryContract.Scope);
    }
    public DiscoveryView ShowDiscovery(string planId) => _store.Read(s =>
    { Wire.Require(s.DiscoveryPlans.TryGetValue(planId, out var p), "Recorrido desconocido."); return DiscoveryViewInState(s, p); });
    public List<DiscoveryView> Discoveries(bool all = false) => _store.Read(s => s.DiscoveryPlans.Values.OrderBy(p => p.RegisteredRevision)
        .Select(p => DiscoveryViewInState(s, p)).Where(v => all || v.Current).ToList());
    public List<DiscoveryCheckpoint> DiscoveryHistory(string planId) => _store.Read(s =>
    { Wire.Require(s.DiscoveryPlans.ContainsKey(planId), "Recorrido desconocido."); return s.DiscoveryCheckpoints.Values.Where(c => c.PlanId == planId).OrderBy(c => c.Sequence).ToList(); });

    public DiscoveryView RunDiscovery(string planId, int maxStages = 6, string owner = "discovery-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        Wire.Require(maxStages is >= 1 and <= 6 && leaseSeconds is >= 1 and <= 86400, "Presupuesto de etapas/lease inválido."); Wire.Text(owner, "propietario");
        var p = _store.Read(s => RequireDiscovery(s, planId));
        if (cancellation.IsCancellationRequested) return ShowDiscovery(planId);
        var claim = Claim(owner, leaseSeconds, DiscoveryContract.Kind, taskId: p.TaskId);
        if (claim is null) return ShowDiscovery(planId);
        for (var i = 0; i < maxStages; i++)
        {
            if (ShowDiscovery(planId).Checkpoint?.CompletedStages == 6) break;
            var c = CompleteDiscoveryStage(planId, claim.ClaimToken!, owner, leaseSeconds, cancellation);
            DiscoveryStageCompleted?.Invoke(c.CompletedStages);
            if (c.StopReason is not null || c.CompletedStages == 6 || cancellation.IsCancellationRequested) break;
        }
        return FinishDiscovery(planId, claim.ClaimToken!);
    }
    public DiscoveryView FinishDiscovery(string planId, string token)
    {
        _store.Update(s =>
        {
            var p = RequireDiscovery(s, planId); var task = RequireAblClaim(s, p.TaskId, token, DiscoveryContract.Kind);
            var c = DiscoveryContract.Last(s, planId);
            SetAblOutcome(task, c?.CompletedStages == 6 ? WorkState.Resuelta : WorkState.Parcial,
                c?.CompletedStages == 6 ? "Recorrido técnico terminado; sin aceptación empresarial." : "Recorrido parcial; reanudación explícita y tareas pendientes consultables.", []);
            return true;
        });
        return ShowDiscovery(planId);
    }
    public DiscoveryView ResumeDiscovery(string planId, string reason, int maxStages = 6, int additionalAttempts = 0,
        string owner = "discovery-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        Wire.Text(reason, "motivo de reanudación");
        Wire.Require(maxStages is >= 1 and <= 6 && additionalAttempts is >= 0 and <= 1000 && leaseSeconds is >= 1 and <= 86400, "Reanudación fuera de rango.");
        Wire.Text(owner, "propietario"); var p = _store.Read(s => RequireDiscovery(s, planId));
        if (cancellation.IsCancellationRequested) return ShowDiscovery(planId);
        Retry(p.TaskId, reason, additionalAttempts);
        return RunDiscovery(planId, maxStages, owner, leaseSeconds, cancellation);
    }
    // El trabajo de los adaptadores ocurre fuera del bloqueo del almacén. El commit vuelve a cercar claim, época y prefijo.
    public DiscoveryCheckpoint CompleteDiscoveryStage(string planId, string token, string owner = "discovery-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease inválido.");
        var input = _store.Read(s =>
        {
            var p = RequireDiscovery(s, planId); var task = RequireAblClaim(s, p.TaskId, token, DiscoveryContract.Kind);
            var previous = DiscoveryContract.Last(s, planId); Wire.Require((previous?.CompletedStages ?? 0) < 6, "El recorrido ya terminó.");
            return (Plan: p, Previous: previous, Attempt: task.Attempts, Source: s.Snapshots[p.SnapshotId].SourceId);
        });
        var r = input.Plan.Recipe; var count = input.Previous?.CompletedStages ?? 0; var outputs = input.Previous?.Outputs ?? new();
        var next = outputs; var targets = new List<string>(); var complete = false; string? reason = null;
        try
        {
            if (!cancellation.IsCancellationRequested)
            {
            switch (count)
            {
                case 0:
                    var dy = RunDynamic(input.Source, r.MaxTasksPerStage, r.Text, r.Structure, r.Calls, r.Values, r.Modules, r.Dynamic, owner, leaseSeconds, cancellation);
                    targets.Add(dy.Plan.MapTaskId);
                    var dynamic = DynamicMaps().SingleOrDefault(v => v.Result.TaskId == dy.Plan.MapTaskId)?.Result;
                    if (dynamic is not null && dynamic.Graph.Complete) { next = outputs with { DynamicMapId = dynamic.Id }; complete = true; }
                    break;
                case 1:
                    var inc = RunIncludes(input.Source, r.MaxTasksPerStage, r.Text, r.Includes, owner, leaseSeconds, cancellation); targets.Add(inc.Plan.MapTaskId);
                    var includes = IncludeMaps().SingleOrDefault(v => v.Result.TaskId == inc.Plan.MapTaskId)?.Result;
                    if (includes is not null && includes.Projection.Complete) { next = outputs with { IncludeMapId = includes.Id }; complete = true; }
                    break;
                case 2:
                    var da = RunData(input.Source, r.SchemaPaths, r.MaxTasksPerStage, r.Text, r.Structure, r.Schema, r.Control, r.Data, owner, leaseSeconds, cancellation); targets.Add(da.Plan.MapTaskId);
                    var data = DataMaps().SingleOrDefault(v => v.Result.TaskId == da.Plan.MapTaskId)?.Result;
                    if (data is not null) { next = outputs with { DataMapId = data.Id }; complete = true; }
                    break;
                case 3:
                    var ep = PrepareExplore(outputs.DynamicMapId!, outputs.DataMapId!, [r.RootPath], r.Direction);
                    RunExplore(ep.Id, r.MaxTasksPerStage, r.Graph, r.Walk, owner, leaseSeconds, cancellation); targets.Add(ep.GraphTaskId); targets.AddRange(ep.RootTaskIds);
                    var explored = ExploreResults(ep.Id).SingleOrDefault(v => v.Result.Analysis.Complete)?.Result;
                    if (explored is not null) { next = outputs with { ExplorePlanId = ep.Id, ExploreResultId = explored.Id }; complete = true; }
                    break;
                case 4:
                    var suggestions = SuggestHypotheses(outputs.ExploreResultId!, r.Suggestions, cancellation);
                    if (suggestions.Complete) { next = outputs with { Suggestions = suggestions }; complete = true; }
                    else reason = "SUGGESTIONS_PARTIAL";
                    break;
                case 5:
                    if (outputs.Suggestions!.Items.Count == 0) { complete = true; break; }
                    try
                    {
                        var hp = PrepareSuggestedHypothesis(outputs.ExploreResultId!, limits: r.Suggestions, expectedReportId: outputs.Suggestions.Id, cancellation: cancellation);
                        targets.Add(hp.TaskId); RunHypothesis(hp.Id, r.Hypotheses, owner, leaseSeconds, cancellation);
                        var package = HypothesisPackages().SingleOrDefault(v => v.Result.PlanId == hp.Id)?.Result;
                        if (package is not null) { next = outputs with { HypothesisPlanId = hp.Id, PackageId = package.Id }; complete = true; }
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { reason = "CANCELLED"; }
                    break;
            }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { reason = "CANCELLED"; }
        reason = complete ? null : cancellation.IsCancellationRequested ? "CANCELLED" : reason ?? "STAGE_PENDING";
        return _store.Update(s =>
        {
            var p = RequireDiscovery(s, planId); var task = RequireAblClaim(s, p.TaskId, token, DiscoveryContract.Kind);
            Wire.Require(DiscoveryContract.Last(s, planId)?.Id == input.Previous?.Id && task.Attempts == input.Attempt, "Otro worker adelantó el checkpoint; no se bifurca la historia.");
            var completed = count + (complete ? 1 : 0); DiscoveryContract.ValidateOutputs(s, p, completed, next);
            Wire.Require(CurrentDiscovery(s, p, next), "Cambió una salida durante la etapa.");
            var observed = new HashSet<string>(targets, StringComparer.Ordinal); var queue = new Queue<string>(targets);
            while (queue.TryDequeue(out var id)) foreach (var dep in s.Tasks[id].DependsOn) if (observed.Add(dep)) queue.Enqueue(dep);
            var c = new DiscoveryCheckpoint("", planId, input.Previous?.Id, (input.Previous?.Sequence ?? 0) + 1, task.Attempts, completed, next,
                observed.Order(StringComparer.Ordinal).ToList(), reason, s.Revision + 1);
            c = c with { Id = DiscoveryContract.CheckpointId(c) }; s.DiscoveryCheckpoints.Add(c.Id, c); return c;
        });
    }
    public EvaluationRun FreezeDiscovery(string planId, string protocolId, string variantKey)
    {
        var view = _store.Read(s =>
        {
            var p = RequireDiscovery(s, planId); var c = DiscoveryContract.Last(s, planId); var protocol = RequireEvaluationProtocol(s, protocolId);
            Wire.Require(s.Tasks[p.TaskId].State == WorkState.Resuelta && c?.CompletedStages == 6, "Termine el recorrido antes de congelar su salida.");
            Wire.Require(protocol.SnapshotId == p.SnapshotId && protocol.ProfileId == p.ProfileId && protocol.Generation == p.Generation
                && protocol.RegisteredRevision < p.RegisteredRevision, "Protocolo de otra activación o posterior al compromiso del recorrido.");
            return c.Outputs;
        });
        return view.PackageId is { } package ? FreezeEvaluation(protocolId, variantKey, package)
            : RecordEvaluationOutcome(protocolId, variantKey, "NoOutput", "NO_STRUCTURAL_SUGGESTIONS");
    }
}
