using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentDocumentEvaluationProtocol(WorkspaceState state, DocumentEvaluationProtocol protocol)
    {
        var context = state.DocumentContextResults[protocol.ContextResultId];
        return CurrentDocumentContext(state, state.DocumentContextPlans[context.PlanId]) && CurrentAbl(state, context.TaskId, context.Attempt);
    }
    private static DocumentEvaluationProtocol RequireDocumentEvaluationProtocol(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentEvaluationProtocols.TryGetValue(id, out var protocol) && CurrentDocumentEvaluationProtocol(state, protocol),
            "Protocolo documental desconocido u obsoleto.");
        return protocol;
    }
    private static bool CurrentDocumentEvaluationRun(WorkspaceState state, DocumentEvaluationRun run) =>
        CurrentDocumentEvaluationProtocol(state, state.DocumentEvaluationProtocols[run.ProtocolId])
        && (run.ProposalResultId is null || CurrentDocumentProposal(state, state.DocumentProposalResults[run.ProposalResultId]));
    private static DocumentEvaluationRun RequireDocumentEvaluationRun(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentEvaluationRuns.TryGetValue(id, out var run) && run.Outcome == "Frozen" && CurrentDocumentEvaluationRun(state, run),
            "Salida documental no congelada, desconocida, sustituida u obsoleta.");
        return run;
    }
    private static bool CurrentDocumentEvaluationResult(WorkspaceState state, DocumentEvaluationResult result) =>
        CurrentDocumentEvaluationRun(state, state.DocumentEvaluationRuns[result.RunId]) && CurrentAbl(state, result.TaskId, result.Attempt);

    public DocumentEvaluationProtocol RegisterDocumentEvaluation(string contextResultId, EvaluationProtocolSpec spec) => _store.Update(state =>
    {
        RequireDocumentContextResult(state, contextResultId);
        DocumentEvaluationProjection.ValidateProtocol(spec);
        var id = Wire.Id(DocumentEvaluationProjection.Version, "protocol", contextResultId, Wire.Encode(spec));
        if (state.DocumentEvaluationProtocols.TryGetValue(id, out var prior)) return prior;
        Wire.Require(!state.DocumentProposalPlans.Values.Any(p => p.Spec.ContextResultId == contextResultId),
            "Registre criterios y referencia antes de preparar propuestas sobre este contexto.");
        var protocol = new DocumentEvaluationProtocol(id, DocumentEvaluationProjection.Version, contextResultId, state.Revision + 1, Now, spec);
        state.DocumentEvaluationProtocols.Add(id, protocol);
        return protocol;
    });

    public DocumentEvaluationRun FreezeDocumentEvaluation(string protocolId, string variant, string proposalResultId) => _store.Update(state =>
    {
        var protocol = RequireDocumentEvaluationProtocol(state, protocolId);
        var proposal = RequireDocumentProposalResult(state, proposalResultId);
        var plan = state.DocumentProposalPlans[proposal.PlanId];
        Wire.Require(plan.Spec.ContextResultId == protocol.ContextResultId && plan.RegisteredRevision > protocol.RegisteredRevision,
            "La salida debe pertenecer al contexto del protocolo y prepararse después de sus criterios.");
        var id = DocumentEvaluationProjection.RunId(protocol, variant);
        var hash = Wire.Hash(Wire.Encode(proposal));
        if (state.DocumentEvaluationRuns.TryGetValue(id, out var prior))
        {
            Wire.Require(prior.Outcome == "Frozen" && prior.ProposalResultId == proposalResultId && prior.OutputSha256 == hash,
                "La variante ya tiene una salida inmutable.");
            return prior;
        }
        var run = new DocumentEvaluationRun(id, protocolId, variant, "Frozen", proposalResultId, hash, null,
            DocumentEvaluationProjection.Claims(id, proposal), state.Revision + 1, Now);
        state.DocumentEvaluationRuns.Add(id, run);
        return run;
    });

    public DocumentEvaluationRun RecordDocumentEvaluationOutcome(string protocolId, string variant, string outcome, string reasonCode) => _store.Update(state =>
    {
        var protocol = RequireDocumentEvaluationProtocol(state, protocolId);
        Wire.Require(outcome is "Failed" or "Cancelled" or "NoOutput" && HypothesisProjection.Key(reasonCode), "Resultado sin salida o motivo inválidos.");
        var id = DocumentEvaluationProjection.RunId(protocol, variant);
        if (state.DocumentEvaluationRuns.TryGetValue(id, out var prior))
        {
            Wire.Require(prior.Outcome == outcome && prior.ReasonCode == reasonCode, "La variante ya tiene resultado inmutable.");
            return prior;
        }
        var run = new DocumentEvaluationRun(id, protocolId, variant, outcome, null, null, reasonCode, [], state.Revision + 1, Now);
        state.DocumentEvaluationRuns.Add(id, run);
        return run;
    });

    public DocumentEvaluationPlan PrepareDocumentEvaluation(string runId, EvaluationSpec spec) => _store.Update(state =>
    {
        var run = RequireDocumentEvaluationRun(state, runId);
        DocumentEvaluationProjection.ValidateReview(state, run, spec);
        var id = Wire.Id(DocumentEvaluationProjection.Version, "review", runId, Wire.Encode(spec));
        if (state.DocumentEvaluationPlans.TryGetValue(id, out var prior)) return prior;
        var producer = state.Tasks[state.DocumentProposalResults[run.ProposalResultId!].TaskId];
        var task = Add(state, state.Snapshots[producer.SnapshotId], DocumentEvaluationProjection.Kind, id,
            "Medición de dictámenes documentales declarados sobre salida congelada", null, [producer.Id], 2, null);
        var plan = new DocumentEvaluationPlan(id, runId, spec, task.Id, state.Revision + 1);
        state.DocumentEvaluationPlans.Add(id, plan);
        return plan;
    });

    public DocumentEvaluationRunReport RunDocumentEvaluation(string planId, EvaluationLimits? budget = null, string owner = "document-evaluation-local",
        int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease documental fuera de rango.");
        var plan = _store.Read(state =>
        {
            Wire.Require(state.DocumentEvaluationPlans.TryGetValue(planId, out var p), "Plan de evaluación documental desconocido.");
            RequireDocumentEvaluationRun(state, p.RunId); return p;
        });
        string? resultId = null; var processed = 0;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, DocumentEvaluationProjection.Kind, taskId: plan.TaskId);
            if (claim is not null) { resultId = CompleteDocumentEvaluation(plan.Id, claim.ClaimToken!, budget, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(state => state.Tasks[plan.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested);
    }

    public DocumentEvaluationResult? CompleteDocumentEvaluation(string planId, string token, EvaluationLimits? budget = null,
        CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate();
        var input = _store.Read(state =>
        {
            Wire.Require(state.DocumentEvaluationPlans.TryGetValue(planId, out var plan), "Plan documental desconocido.");
            var task = RequireAblClaim(state, plan.TaskId, token, DocumentEvaluationProjection.Kind);
            var run = RequireDocumentEvaluationRun(state, plan.RunId);
            return (State: state, Plan: plan, Run: run, Attempt: task.Attempts);
        });
        try
        {
            var measurement = DocumentEvaluationProjection.Build(input.State, input.Run, input.Plan.Spec, budget, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                RequireDocumentEvaluationRun(state, input.Run.Id);
                var task = RequireAblClaim(state, input.Plan.TaskId, token, DocumentEvaluationProjection.Kind);
                Wire.Require(task.Attempts == input.Attempt, "Cambió el intento de medición documental.");
                cancellation.ThrowIfCancellationRequested();
                var id = Wire.Id(task.Id, task.Attempts.ToString(CultureInfo.InvariantCulture), input.Plan.Id, Wire.Encode(budget), Wire.Encode(measurement));
                var result = new DocumentEvaluationResult(id, DocumentEvaluationProjection.Version, input.Plan.Id, input.Run.Id, task.Id,
                    task.Attempts, budget, measurement);
                state.DocumentEvaluationResults.Add(id, result);
                SetAblOutcome(task, measurement.Complete ? WorkState.Resuelta : WorkState.Parcial, "Medición documental registrada: " + id, []);
                return result;
            });
        }
        catch (EvaluationBudgetException ex)
        {
            Finish(input.Plan.TaskId, token, WorkState.Parcial, ex.Message + " Sin medición interrumpida."); return null;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Finish(input.Plan.TaskId, token, WorkState.Parcial, "Evaluación documental cancelada antes de publicar."); return null;
        }
    }

    public List<AblResultView<DocumentEvaluationProtocol>> DocumentEvaluationProtocols(bool all = false) => _store.Read(state =>
        state.DocumentEvaluationProtocols.Values.OrderBy(p => p.RegisteredRevision)
            .Select(p => new AblResultView<DocumentEvaluationProtocol>(p, CurrentDocumentEvaluationProtocol(state, p))).Where(v => all || v.Current).ToList());
    public List<AblResultView<DocumentEvaluationResult>> DocumentEvaluationResults(string? runId = null, bool all = false) => _store.Read(state =>
    {
        Wire.Require(runId is null || state.DocumentEvaluationRuns.ContainsKey(runId), "Salida documental desconocida.");
        return state.DocumentEvaluationResults.Values.Where(r => runId is null || r.RunId == runId)
            .OrderBy(r => state.DocumentEvaluationPlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<DocumentEvaluationResult>(r, CurrentDocumentEvaluationResult(state, r))).Where(v => all || v.Current).ToList();
    });
    public AblResultView<DocumentEvaluationResult> ShowDocumentEvaluation(string resultId, bool historical = false) => _store.Read(state =>
    {
        Wire.Require(state.DocumentEvaluationResults.TryGetValue(resultId, out var result), "Medición documental desconocida.");
        var current = CurrentDocumentEvaluationResult(state, result);
        Wire.Require(historical || current, "Medición histórica; seleccione consulta explícita.");
        return new AblResultView<DocumentEvaluationResult>(result, current);
    });
    public DocumentEvaluationComparison CompareDocumentEvaluation(string protocolId) => _store.Read(state =>
    {
        Wire.Require(state.DocumentEvaluationProtocols.TryGetValue(protocolId, out var protocol), "Protocolo documental desconocido.");
        var variants = protocol.Spec.Variants.Select(v =>
        {
            state.DocumentEvaluationRuns.TryGetValue(DocumentEvaluationProjection.RunId(protocol, v.Key), out var run);
            var results = state.DocumentEvaluationResults.Values.Where(r => r.RunId == run?.Id)
                .OrderBy(r => state.DocumentEvaluationPlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
                .Select(r => new AblResultView<DocumentEvaluationResult>(r, CurrentDocumentEvaluationResult(state, r))).ToList();
            return new DocumentEvaluationVariant(v.Key, run?.Outcome ?? "NotRecorded", run, run is not null && CurrentDocumentEvaluationRun(state, run), results);
        }).ToList();
        return new DocumentEvaluationComparison(protocol, CurrentDocumentEvaluationProtocol(state, protocol), variants,
            "Medición técnica documental sobre dictámenes declarados. Incluye variantes previstas, ausencia, fallos y revisiones de dictamen. "
                + "La referencia solo se identifica por huellas y conteos. No autentica independencia, revisor, aprobación empresarial o aceptación F2.");
    });
}
