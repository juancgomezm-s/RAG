using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentEvaluationProtocol(WorkspaceState s, EvaluationProtocol p) => s.Latest.GetValueOrDefault(s.Snapshots[p.SnapshotId].SourceId) == p.SnapshotId && s.SourceGenerations[s.Snapshots[p.SnapshotId].SourceId] == p.Generation;
    private static EvaluationProtocol RequireEvaluationProtocol(WorkspaceState s, string id)
    { Wire.Require(s.EvaluationProtocols.TryGetValue(id, out var p) && CurrentEvaluationProtocol(s, p), "Protocolo desconocido/obsoleto."); return p; }
    private static bool CurrentEvaluationRun(WorkspaceState s, EvaluationRun r) => CurrentEvaluationProtocol(s, s.EvaluationProtocols[r.ProtocolId]) && (r.PackageId is null || CurrentHypothesis(s, s.HypothesisPackages[r.PackageId]));
    private static EvaluationRun RequireEvaluationRun(WorkspaceState s, string id)
    { Wire.Require(s.EvaluationRuns.TryGetValue(id, out var r) && r.Outcome == "Frozen" && CurrentEvaluationRun(s, r), "Salida congelada desconocida/obsoleta o sin expediente."); return r; }
    private static bool CurrentEvaluationResult(WorkspaceState s, EvaluationResult r) => CurrentAbl(s, r.TaskId, r.Attempt) && CurrentEvaluationRun(s, s.EvaluationRuns[r.RunId]);
    public EvaluationProtocol RegisterEvaluation(string snapshotId, EvaluationProtocolSpec spec) => _store.Update(s =>
    {
        HypothesisEvaluationProjection.ValidateProtocol(spec); var snapshot = SnapshotById(s, snapshotId);
        Wire.Require(s.Latest.GetValueOrDefault(snapshot.SourceId) == snapshotId, "Registre criterios sobre la instantánea vigente.");
        var generation = s.SourceGenerations[snapshot.SourceId]; var hash = Wire.Hash(Wire.Encode(spec));
        var id = Wire.Id("evaluation-protocol", snapshot.Id, generation.ToString(CultureInfo.InvariantCulture), hash);
        if (s.EvaluationProtocols.TryGetValue(id, out var previous)) return previous;
        Wire.Require(!s.HypothesisPlans.Values.Any(p => s.Tasks[p.TaskId].SnapshotId == snapshotId && s.Tasks[p.TaskId].Generation == generation), "Registre referencia/criterios antes de preparar propuestas en esta activación.");
        Wire.Require(!s.HypothesisPackages.Values.Any(p => s.Tasks[p.TaskId].SnapshotId == snapshotId && s.Tasks[p.TaskId].Generation == generation), "Registre referencia/criterios antes de generar expedientes; no retrospectivamente.");
        Wire.Require(!(s.AblCodeSynthesisPlans?.Values.Any(p => p.SnapshotId == snapshotId && p.Generation == generation
            && p.DispatchStartedUtc is not null) ?? false),
            "Registre protocolo/variante antes del primer despacho generativo en esta activación; no retrospectivamente.");
        var protocol = new EvaluationProtocol(id, snapshotId, snapshot.Profile.Fingerprint, generation, s.Revision + 1, Now, hash, spec);
        s.EvaluationProtocols.Add(id, protocol); return protocol;
    });
    private static string EvaluationRunId(EvaluationProtocol p, string key)
    { Wire.Require(p.Spec.Variants.Any(v => v.Key == key), "Variante no prevista en el protocolo previo."); return Wire.Id("evaluation-run", p.Id, key); }
    public EvaluationRun FreezeEvaluation(string protocolId, string variantKey, string packageId) => _store.Update(s =>
    {
        var p = RequireEvaluationProtocol(s, protocolId); var package = RequireHypothesis(s, packageId); var task = s.Tasks[package.TaskId];
        Wire.Require(task.SnapshotId == p.SnapshotId && task.ProfileId == p.ProfileId && task.Generation == p.Generation && package.CreatedRevision > p.RegisteredRevision, "Expediente de otra activación o anterior al compromiso de referencia/criterios.");
        var id = EvaluationRunId(p, variantKey); var hash = Wire.Hash(Wire.Encode(package));
        if (s.EvaluationRuns.TryGetValue(id, out var previous))
        { Wire.Require(previous.PackageId == packageId && previous.OutputSha256 == hash && previous.Outcome == "Frozen", "La variante ya tiene un resultado inmutable."); return previous; }
        var run = new EvaluationRun(id, protocolId, variantKey, "Frozen", packageId, hash, Now, null, HypothesisEvaluationProjection.Claims(id, package), s.Revision + 1);
        s.EvaluationRuns.Add(id, run); return run;
    });
    public EvaluationRun RecordEvaluationOutcome(string protocolId, string variantKey, string outcome, string reasonCode) => _store.Update(s =>
    {
        var p = RequireEvaluationProtocol(s, protocolId); var id = EvaluationRunId(p, variantKey);
        Wire.Require(outcome is "Failed" or "Cancelled" or "NoOutput" && HypothesisProjection.Key(reasonCode), "Resultado sin salida/motivo codificado inválido.");
        if (s.EvaluationRuns.TryGetValue(id, out var previous))
        { Wire.Require(previous.Outcome == outcome && previous.ReasonCode == reasonCode, "No se sobrescribe el resultado de una variante."); return previous; }
        var run = new EvaluationRun(id, protocolId, variantKey, outcome, null, null, Now, reasonCode, [], s.Revision + 1); s.EvaluationRuns.Add(id, run); return run;
    });
    public EvaluationPlan PrepareEvaluation(string runId, EvaluationSpec spec) => _store.Update(s =>
    {
        var run = RequireEvaluationRun(s, runId); var p = s.EvaluationProtocols[run.ProtocolId]; HypothesisEvaluationProjection.ValidateSpec(spec, run, p);
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id("evaluation-plan", run.Id, hash);
        if (s.EvaluationPlans.TryGetValue(id, out var previous)) return previous;
        var task = s.Tasks[s.HypothesisPackages[run.PackageId!].TaskId];
        var producer = Add(s, s.Snapshots[p.SnapshotId], HypothesisEvaluationProjection.Kind, id, "Medir dictámenes sobre salida congelada; sin aceptar política o fase", task.UnitPath, [task.Id], 2, null);
        var plan = new EvaluationPlan(id, runId, hash, spec, producer.Id); s.EvaluationPlans.Add(id, plan); return plan;
    });
    public EvaluationRunReport RunEvaluation(string planId, EvaluationLimits? budget = null, string owner = "evaluation-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de evaluación inválido.");
        var plan = _store.Read(s => { Wire.Require(s.EvaluationPlans.TryGetValue(planId, out var p), "Plan de evaluación desconocido."); RequireEvaluationRun(s, p.RunId); return p; });
        var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        { var claim = Claim(owner, leaseSeconds, taskId: plan.TaskId); if (claim is not null) { resultId = CompleteEvaluation(claim.Id, claim.ClaimToken!, plan.Id, budget, cancellation)?.Id; processed = 1; } }
        return new(plan.Id, processed, Tasks().Single(t => t.Task.Id == plan.TaskId).EffectiveState.ToString(), resultId, cancellation.IsCancellationRequested);
    }
    public EvaluationResult? CompleteEvaluation(string id, string token, string planId, EvaluationLimits? budget = null, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate();
        var input = _store.Read(s => { RequireAblClaim(s, id, token, HypothesisEvaluationProjection.Kind);
            Wire.Require(s.EvaluationPlans.TryGetValue(planId, out var p) && p.TaskId == id, "Claim de otro plan de evaluación.");
            var run = RequireEvaluationRun(s, p.RunId); return (Plan: p, Run: run, Protocol: s.EvaluationProtocols[run.ProtocolId]); });
        try
        {
            var measured = HypothesisEvaluationProjection.Build(input.Protocol, input.Run, input.Plan.Spec, budget, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(s =>
            {
                var task = RequireAblClaim(s, id, token, HypothesisEvaluationProjection.Kind); RequireEvaluationRun(s, input.Run.Id);
                var resultId = Wire.Id(id, task.Attempts.ToString(CultureInfo.InvariantCulture), planId, Wire.Encode(budget), Wire.Encode(measured));
                var result = new EvaluationResult(resultId, id, task.Attempts, planId, input.Run.Id, HypothesisEvaluationProjection.Version, Now, budget, measured);
                s.EvaluationResults.Add(result.Id, result);
                SetAblOutcome(task, measured.Complete ? WorkState.Resuelta : WorkState.Parcial, "Medición técnica " + result.Id + "; dictámenes pendientes: " + measured.PendingClaims, []);
                if (!measured.Complete || measured.Metrics.Any(m => m.NotAdjudicable > 0 || m.Incorrect > 0 || m.InsufficientEvidence > 0 || m.UnmatchedCorrect > 0))
                    Add(s, s.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id, "Adjudicación o revisión de medición pendiente", task.UnitPath, [task.Id], 10, "Dictámenes locales no autentican al revisor ni aceptan referencia, política o fase.");
                return result;
            });
        }
        catch (EvaluationBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Sin medición incompleta."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Evaluación cancelada; sin publicar cálculo interrumpido."); return null; }
    }
    public List<AblResultView<EvaluationProtocol>> EvaluationProtocols(bool all = false) => _store.Read(s => s.EvaluationProtocols.Values.OrderBy(p => p.RegisteredRevision)
        .Select(p => new AblResultView<EvaluationProtocol>(p, CurrentEvaluationProtocol(s, p))).Where(p => all || p.Current).ToList());
    public AblResultView<EvaluationRun> EvaluationRunView(string runId, bool historical = false) => _store.Read(s =>
    {
        Wire.Require(s.EvaluationRuns.TryGetValue(runId, out var run), "Ejecución de evaluación desconocida.");
        var current = CurrentEvaluationRun(s, run);
        Wire.Require(historical || current, "La ejecución de evaluación está obsoleta.");
        return new AblResultView<EvaluationRun>(run, current);
    });
    public AblResultView<EvaluationPlan> EvaluationPlanView(string planId, bool historical = false) => _store.Read(s =>
    {
        Wire.Require(s.EvaluationPlans.TryGetValue(planId, out var plan), "Plan de evaluación desconocido.");
        var current = s.EvaluationRuns.TryGetValue(plan.RunId, out var run) && CurrentEvaluationRun(s, run);
        Wire.Require(historical || current, "El plan de evaluación está obsoleto.");
        return new AblResultView<EvaluationPlan>(plan, current);
    });
    public List<AblResultView<EvaluationPlan>> EvaluationPlans(string runId, bool all = false) => _store.Read(s =>
    {
        Wire.Require(s.EvaluationRuns.ContainsKey(runId), "Ejecución de evaluación desconocida.");
        var current = CurrentEvaluationRun(s, s.EvaluationRuns[runId]);
        return s.EvaluationPlans.Values.Where(plan => plan.RunId == runId).OrderBy(plan => plan.InputSha256, StringComparer.Ordinal)
            .Select(plan => new AblResultView<EvaluationPlan>(plan, current)).Where(view => all || view.Current).ToList();
    });
    public List<AblResultView<EvaluationResult>> EvaluationResults(string? runId = null, bool all = false) => _store.Read(s => s.EvaluationResults.Values.Where(r => runId is null || r.RunId == runId)
        .OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => new AblResultView<EvaluationResult>(r, CurrentEvaluationResult(s, r))).Where(r => all || r.Current).ToList());
    public EvaluationComparison CompareEvaluation(string protocolId) => _store.Read(s =>
    {
        Wire.Require(s.EvaluationProtocols.TryGetValue(protocolId, out var p), "Protocolo desconocido.");
        var variants = p.Spec.Variants.Select(v =>
        {
            s.EvaluationRuns.TryGetValue(EvaluationRunId(p, v.Key), out var run);
            var results = s.EvaluationResults.Values.Where(r => r.RunId == run?.Id).OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id, StringComparer.Ordinal)
                .Select(r => new AblResultView<EvaluationResult>(r, CurrentEvaluationResult(s, r))).ToList();
            var referenceResults = s.ReferenceEvaluationResults.Values.Where(r => s.EvaluationResults[r.SourceResultId].RunId == run?.Id)
                .OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => new AblResultView<EvaluationReferenceResult>(r, CurrentReferenceResult(s, r))).ToList();
            return new EvaluationVariantView(v.Key, run?.Outcome ?? "NotRecorded", run, run is not null && CurrentEvaluationRun(s, run), results, referenceResults);
        }).ToList();
        return new EvaluationComparison(p, variants, "Todas las variantes previstas, incluidos fallos, ausencia, parciales y pendientes. Dictámenes declarados, no verdad automática, independencia autenticada, promoción o cobertura global. Referencia reservada no importada.",
            s.EvaluationReferences.Values.Where(r => r.ProtocolId == p.Id).OrderBy(r => r.RegisteredRevision).ToList());
    });
}
