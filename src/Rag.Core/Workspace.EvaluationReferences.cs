using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private static EvaluationResult RequireEvaluationResult(WorkspaceState s, string id)
    { Wire.Require(s.EvaluationResults.TryGetValue(id, out var r) && CurrentEvaluationResult(s, r), "Medición original desconocida/obsoleta."); return r; }
    private static bool CurrentReference(WorkspaceState s, EvaluationReferenceRevision r) => CurrentEvaluationProtocol(s, s.EvaluationProtocols[r.ProtocolId]);
    private static EvaluationReferenceRevision RequireReference(WorkspaceState s, string id)
    { Wire.Require(s.EvaluationReferences.TryGetValue(id, out var r) && CurrentReference(s, r), "Versión de referencia desconocida/obsoleta."); return r; }
    private static bool CurrentReferenceResult(WorkspaceState s, EvaluationReferenceResult r) => CurrentAbl(s, r.TaskId, r.Attempt)
        && CurrentEvaluationResult(s, s.EvaluationResults[r.SourceResultId]) && CurrentReference(s, s.EvaluationReferences[r.ReferenceId]);
    public EvaluationReferenceRevision RegisterEvaluationReference(string basisResultId, EvaluationReferenceSpec spec, string? parentId = null) => _store.Update(s =>
    {
        var basis = RequireEvaluationResult(s, basisResultId); var protocol = s.EvaluationProtocols[s.EvaluationRuns[basis.RunId].ProtocolId];
        if (parentId is not null) Wire.Require(RequireReference(s, parentId).ProtocolId == protocol.Id, "Padre de referencia de otra muestra.");
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id("evaluation-reference", protocol.Id, basis.Id, parentId ?? "", hash);
        if (s.EvaluationReferences.TryGetValue(id, out var previous)) return previous;
        var revision = new EvaluationReferenceRevision(id, protocol.Id, basis.Id, parentId, EvaluationReferenceProjection.Version, s.Revision + 1, Now, hash, spec);
        EvaluationReferenceProjection.Validate(s, revision); s.EvaluationReferences.Add(id, revision); return revision;
    });
    public EvaluationReferencePlan PrepareReferenceEvaluation(string sourceResultId, string referenceId, EvaluationReferenceMatchSpec spec) => _store.Update(s =>
    {
        var source = RequireEvaluationResult(s, sourceResultId); var reference = RequireReference(s, referenceId); EvaluationReferenceProjection.Input(s, source, reference, spec);
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id("evaluation-reference-plan", source.Id, reference.Id, hash);
        if (s.ReferenceEvaluationPlans.TryGetValue(id, out var previous)) return previous;
        var run = s.EvaluationRuns[source.RunId]; var task = s.Tasks[s.HypothesisPackages[run.PackageId!].TaskId];
        // Una base parcial sigue siendo medible: depender del expediente no completa sus dictámenes pendientes.
        var producer = Add(s, s.Snapshots[task.SnapshotId], EvaluationReferenceProjection.Kind, id,
            "Comparar referencia original/adjudicada sin modificar salida o dictámenes", task.UnitPath, [task.Id], 2, null);
        var plan = new EvaluationReferencePlan(id, source.Id, reference.Id, hash, spec, producer.Id); s.ReferenceEvaluationPlans.Add(id, plan); return plan;
    });
    public EvaluationRunReport RunReferenceEvaluation(string planId, EvaluationReferenceBudget? budget = null, string owner = "reference-evaluation-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de comparación inválido.");
        var plan = _store.Read(s => { Wire.Require(s.ReferenceEvaluationPlans.TryGetValue(planId, out var p), "Plan de comparación desconocido."); RequireEvaluationResult(s, p.SourceResultId); RequireReference(s, p.ReferenceId); return p; });
        var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        { var claim = Claim(owner, leaseSeconds, taskId: plan.TaskId); if (claim is not null) { resultId = CompleteReferenceEvaluation(claim.Id, claim.ClaimToken!, planId, budget, cancellation)?.Id; processed = 1; } }
        return new(plan.Id, processed, Tasks().Single(t => t.Task.Id == plan.TaskId).EffectiveState.ToString(), resultId, cancellation.IsCancellationRequested);
    }
    public EvaluationReferenceResult? CompleteReferenceEvaluation(string id, string token, string planId, EvaluationReferenceBudget? budget = null, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate();
        var input = _store.Read(s =>
        {
            RequireAblClaim(s, id, token, EvaluationReferenceProjection.Kind); Wire.Require(s.ReferenceEvaluationPlans.TryGetValue(planId, out var p) && p.TaskId == id, "Claim de otro plan de referencia.");
            return (State: s, Plan: p, Source: RequireEvaluationResult(s, p.SourceResultId), Reference: RequireReference(s, p.ReferenceId));
        });
        try
        {
            var measured = EvaluationReferenceProjection.Build(input.State, input.Source, input.Reference, input.Plan.Spec, budget, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(s =>
            {
                var task = RequireAblClaim(s, id, token, EvaluationReferenceProjection.Kind); RequireEvaluationResult(s, input.Source.Id); RequireReference(s, input.Reference.Id);
                var resultId = Wire.Id(id, task.Attempts.ToString(CultureInfo.InvariantCulture), planId, Wire.Encode(budget), Wire.Encode(measured));
                var result = new EvaluationReferenceResult(resultId, id, task.Attempts, planId, input.Source.Id, input.Reference.Id, EvaluationReferenceProjection.Version, Now, budget, measured);
                s.ReferenceEvaluationResults.Add(result.Id, result);
                SetAblOutcome(task, measured.Adjusted.Complete ? WorkState.Resuelta : WorkState.Parcial, "Comparación técnica de referencia " + result.Id, []); return result;
            });
        }
        catch (EvaluationBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Sin comparación incompleta."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Comparación cancelada; sin publicar cálculo interrumpido."); return null; }
    }
    public List<AblResultView<EvaluationReferenceRevision>> EvaluationReferences(string? protocolId = null, bool all = false) => _store.Read(s => s.EvaluationReferences.Values
        .Where(r => protocolId is null || r.ProtocolId == protocolId).OrderBy(r => r.RegisteredRevision).ThenBy(r => r.Id, StringComparer.Ordinal)
        .Select(r => new AblResultView<EvaluationReferenceRevision>(r, CurrentReference(s, r))).Where(r => all || r.Current).ToList());
    public List<AblResultView<EvaluationReferenceResult>> ReferenceEvaluationResults(string? sourceResultId = null, bool all = false) => _store.Read(s => s.ReferenceEvaluationResults.Values
        .Where(r => sourceResultId is null || r.SourceResultId == sourceResultId).OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id, StringComparer.Ordinal)
        .Select(r => new AblResultView<EvaluationReferenceResult>(r, CurrentReferenceResult(s, r))).Where(r => all || r.Current).ToList());
}
