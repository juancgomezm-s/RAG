using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentDocumentProposalPlan(WorkspaceState state, DocumentProposalPlan plan)
    {
        var context = state.DocumentContextResults[plan.Spec.ContextResultId];
        return CurrentDocumentContext(state, state.DocumentContextPlans[context.PlanId]) && CurrentAbl(state, context.TaskId, context.Attempt);
    }
    private static bool BaseCurrentDocumentProposal(WorkspaceState state, DocumentProposalResult result) =>
        CurrentDocumentProposalPlan(state, state.DocumentProposalPlans[result.PlanId]) && CurrentAbl(state, result.TaskId, result.Attempt);
    private static bool CurrentDocumentProposal(WorkspaceState state, DocumentProposalResult result) => BaseCurrentDocumentProposal(state, result)
        && !state.DocumentProposalResults.Values.Any(next => state.DocumentProposalPlans[next.PlanId].Spec.SupersedesResultId == result.Id);
    private static DocumentProposalPlan RequireDocumentProposalPlan(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentProposalPlans.TryGetValue(id, out var plan) && CurrentDocumentProposalPlan(state, plan),
            "Plan documental desconocido, obsoleto o con contexto sustituido.");
        return plan;
    }
    private static DocumentProposalResult RequireDocumentProposalResult(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentProposalResults.TryGetValue(id, out var result) && CurrentDocumentProposal(state, result),
            "Expediente documental desconocido, obsoleto o sustituido.");
        return result;
    }

    public DocumentProposalPlan PrepareDocumentProposals(DocumentProposalSpec spec) => _store.Update(state =>
    {
        DocumentProposalProjection.Validate(state, spec);
        var context = RequireDocumentContextResult(state, spec.ContextResultId);
        var id = Wire.Id(DocumentProposalProjection.Version, Wire.Encode(spec));
        if (state.DocumentProposalPlans.TryGetValue(id, out var prior)) return prior;
        var contextTask = state.Tasks[context.TaskId];
        var task = Add(state, state.Snapshots[contextTask.SnapshotId], DocumentProposalProjection.Kind, id,
            "Expediente de propuestas documentales con citas exactas y revisión pendiente", null, [context.TaskId], 2, null);
        var plan = new DocumentProposalPlan(id, DocumentProposalProjection.Version, spec, task.Id, state.Revision + 1);
        state.DocumentProposalPlans.Add(id, plan);
        return plan;
    });

    public List<AblResultView<DocumentProposalPlan>> DocumentProposalPlans(bool all = false) => _store.Read(state =>
        state.DocumentProposalPlans.Values.OrderBy(p => p.RegisteredRevision)
            .Select(p => new AblResultView<DocumentProposalPlan>(p, CurrentDocumentProposalPlan(state, p))).Where(v => all || v.Current).ToList());

    public List<AblResultView<DocumentProposalResult>> DocumentProposalResults(string? planId = null, bool all = false) => _store.Read(state =>
    {
        Wire.Require(planId is null || state.DocumentProposalPlans.ContainsKey(planId), "Plan documental desconocido.");
        return state.DocumentProposalResults.Values.Where(r => planId is null || r.PlanId == planId)
            .OrderBy(r => r.RegisteredRevision).Select(r => new AblResultView<DocumentProposalResult>(r, CurrentDocumentProposal(state, r)))
            .Where(v => all || v.Current).ToList();
    });

    public DocumentProposalRunReport RunDocumentProposals(string planId, string owner = "document-proposals-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease documental fuera de rango.");
        var plan = _store.Read(state => RequireDocumentProposalPlan(state, planId));
        var processed = 0;
        string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, DocumentProposalProjection.Kind, taskId: plan.TaskId);
            if (claim is not null) { resultId = CompleteDocumentProposals(plan.Id, claim.ClaimToken!, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(state => state.Tasks[plan.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested);
    }

    public DocumentProposalResult? CompleteDocumentProposals(string planId, string token, CancellationToken cancellation = default)
    {
        var input = _store.Read(state =>
        {
            var plan = RequireDocumentProposalPlan(state, planId);
            var task = RequireAblClaim(state, plan.TaskId, token, DocumentProposalProjection.Kind);
            return (State: state, Plan: plan, Attempt: task.Attempts);
        });
        try
        {
            var report = DocumentProposalProjection.Build(input.State, input.Plan, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var plan = RequireDocumentProposalPlan(state, planId);
                var task = RequireAblClaim(state, plan.TaskId, token, DocumentProposalProjection.Kind);
                Wire.Require(task.Attempts == input.Attempt, "Cambió el intento del expediente.");
                cancellation.ThrowIfCancellationRequested();
                var revision = state.Revision + 1;
                var id = Wire.Id(task.Id, task.Attempts.ToString(CultureInfo.InvariantCulture), revision.ToString(CultureInfo.InvariantCulture), Wire.Encode(report));
                var result = new DocumentProposalResult(id, DocumentProposalProjection.Version, planId, task.Id, task.Attempts, revision, report);
                state.DocumentProposalResults.Add(id, result);
                SetAblOutcome(task, WorkState.Resuelta, "Expediente documental registrado: " + id, []);
                return result;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Finish(input.Plan.TaskId, token, WorkState.Parcial, "Expediente documental cancelado antes de publicar.");
            return null;
        }
    }

    public AblResultView<DocumentProposalResult> ShowDocumentProposals(string resultId, bool historical = false) => _store.Read(state =>
    {
        Wire.Require(state.DocumentProposalResults.TryGetValue(resultId, out var result), "Expediente documental desconocido.");
        var current = CurrentDocumentProposal(state, result);
        Wire.Require(historical || current, "Expediente obsoleto o sustituido; seleccione consulta histórica explícita.");
        return new AblResultView<DocumentProposalResult>(result, current);
    });

    public List<DocumentProposalCitation> DocumentProposalEvidence(string resultId, string key, string fieldKind) => _store.Read(state =>
    {
        var result = RequireDocumentProposalResult(state, resultId);
        var concept = result.Report.Concepts.SingleOrDefault(c => c.Key == key);
        var field = concept?.Fields.SingleOrDefault(f => f.Kind == fieldKind);
        Wire.Require(field is not null, "Concepto o campo ajeno al expediente.");
        return field.Quotes.Select(q => new DocumentProposalCitation(q, state.Evidence[q.EvidenceId])).ToList();
    });
}
