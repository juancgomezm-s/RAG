using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    // Solo este consumidor puede aceptar una salida parcial materializada y seleccionada explícitamente.
    // La ingesta conserva Parcial; otras tareas mantienen sus bloqueos normales.
    private static bool DocumentContextAllowsPartialDependency(WorkspaceState state, WorkItem task, string dependencyId)
    {
        if (task.Kind != DocumentContextProjection.Kind || !state.DocumentContextPlans.TryGetValue(task.Key, out var plan)
            || plan.TaskId != task.Id || !plan.Spec.AllowPartial || state.Tasks[dependencyId].State != WorkState.Parcial) return false;
        return plan.Spec.CorpusResultIds.Select(id => state.DocumentCorpusResults[id]).Any(corpus => corpus.TaskId == dependencyId
            && !corpus.Complete && CurrentDocumentPlan(state, state.DocumentCorpusPlans[corpus.PlanId])
            && CurrentAbl(state, corpus.TaskId, corpus.Attempt));
    }

    private static bool CurrentDocumentContext(WorkspaceState state, DocumentContextPlan plan) => plan.Spec.CorpusResultIds.All(id =>
    {
        var corpus = state.DocumentCorpusResults[id];
        return CurrentDocumentPlan(state, state.DocumentCorpusPlans[corpus.PlanId]) && CurrentAbl(state, corpus.TaskId, corpus.Attempt);
    });
    private static DocumentContextPlan RequireDocumentContext(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentContextPlans.TryGetValue(id, out var plan) && CurrentDocumentContext(state, plan),
            "Plan de contexto desconocido, obsoleto o con corpus sustituido.");
        return plan;
    }
    private static DocumentContextResult RequireDocumentContextResult(WorkspaceState state, string id)
    {
        Wire.Require(state.DocumentContextResults.TryGetValue(id, out var result)
            && CurrentDocumentContext(state, state.DocumentContextPlans[result.PlanId]) && CurrentAbl(state, result.TaskId, result.Attempt),
            "Contexto desconocido, obsoleto o sustituido.");
        return result;
    }

    public DocumentContextPlan PrepareDocumentContext(DocumentContextSpec spec) => _store.Update(state =>
    {
        Wire.Require(spec is not null && spec.CorpusResultIds is { Count: >= 1 and <= 8 }, "Falta una selección de corpus acotada.");
        spec = spec with { CorpusResultIds = spec.CorpusResultIds.Order(StringComparer.Ordinal).ToList() };
        DocumentContextProjection.Validate(state, spec);
        foreach (var id in spec.CorpusResultIds) RequireDocumentResult(state, id);
        var idPlan = Wire.Id(DocumentContextProjection.Version, Wire.Encode(spec));
        if (state.DocumentContextPlans.TryGetValue(idPlan, out var previous)) return previous;
        var corpora = spec.CorpusResultIds.Select(id => state.DocumentCorpusResults[id]).ToList();
        var snapshot = state.Snapshots[state.DocumentCorpusPlans[corpora[0].PlanId].SnapshotId];
        var task = Add(state, snapshot, DocumentContextProjection.Kind, idPlan, "Contexto documental citado con vecinos y presupuestos",
            null, corpora.Select(c => c.TaskId).ToList(), 2, null);
        var plan = new DocumentContextPlan(idPlan, DocumentContextProjection.Version, spec, task.Id, state.Revision + 1);
        state.DocumentContextPlans.Add(plan.Id, plan);
        return plan;
    });

    public List<AblResultView<DocumentContextPlan>> DocumentContextPlans(bool all = false) => _store.Read(state =>
        state.DocumentContextPlans.Values.OrderBy(p => p.RegisteredRevision)
            .Select(p => new AblResultView<DocumentContextPlan>(p, CurrentDocumentContext(state, p))).Where(v => all || v.Current).ToList());

    public List<AblResultView<DocumentContextResult>> DocumentContextResults(string? planId = null, bool all = false) => _store.Read(state =>
    {
        Wire.Require(planId is null || state.DocumentContextPlans.ContainsKey(planId), "Plan de contexto desconocido.");
        return state.DocumentContextResults.Values.Where(r => planId is null || r.PlanId == planId)
            .OrderBy(r => state.DocumentContextPlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<DocumentContextResult>(r,
                CurrentDocumentContext(state, state.DocumentContextPlans[r.PlanId]) && CurrentAbl(state, r.TaskId, r.Attempt)))
            .Where(v => all || v.Current).ToList();
    });

    public DocumentContextRunReport RunDocumentContext(string planId, string owner = "document-context-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de contexto fuera de rango.");
        var plan = _store.Read(state => RequireDocumentContext(state, planId));
        var processed = 0;
        string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, DocumentContextProjection.Kind, taskId: plan.TaskId);
            if (claim is not null) { resultId = CompleteDocumentContext(plan.Id, claim.ClaimToken!, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(state => state.Tasks[plan.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested);
    }

    public DocumentContextResult? CompleteDocumentContext(string planId, string token, CancellationToken cancellation = default)
    {
        var input = _store.Read(state =>
        {
            var plan = RequireDocumentContext(state, planId);
            var task = RequireAblClaim(state, plan.TaskId, token, DocumentContextProjection.Kind);
            return (State: state, Plan: plan, Attempt: task.Attempts);
        });
        try
        {
            var report = DocumentContextProjection.Build(input.State, input.Plan.Spec, cancellation);
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var plan = RequireDocumentContext(state, planId);
                var task = RequireAblClaim(state, plan.TaskId, token, DocumentContextProjection.Kind);
                Wire.Require(task.Attempts == input.Attempt, "Cambió el intento de contexto.");
                cancellation.ThrowIfCancellationRequested();
                var id = Wire.Id(task.Id, task.Attempts.ToString(CultureInfo.InvariantCulture), Wire.Encode(report));
                var result = new DocumentContextResult(id, DocumentContextProjection.Version, planId, task.Id, task.Attempts, report);
                state.DocumentContextResults.Add(id, result);
                SetAblOutcome(task, WorkState.Resuelta, "Selección de contexto registrada: " + id, []);
                return result;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Finish(input.Plan.TaskId, token, WorkState.Parcial, "Contexto cancelado antes de publicar la selección.");
            return null;
        }
    }

    public DocumentContextReport ShowDocumentContext(string resultId) => _store.Read(state => RequireDocumentContextResult(state, resultId).Report);

    public DocumentContextCitation DocumentContextEvidence(string resultId, string citationId) => _store.Read(state =>
    {
        var result = RequireDocumentContextResult(state, resultId);
        var fragment = result.Report.Fragments.SingleOrDefault(f => f.CitationId == citationId);
        Wire.Require(fragment is not null, "Cita ajena al contexto seleccionado.");
        var corpus = result.Report.Corpora.Single(c => c.ResultId == fragment.CorpusResultId);
        return CiteDocumentFragment(state, corpus, fragment);
    });
    private static DocumentContextCitation CiteDocumentFragment(WorkspaceState state, DocumentContextCorpus corpus, DocumentContextFragment fragment)
    {
        var evidence = state.Evidence[fragment.Segment.EvidenceId];
        var resource = state.DocumentCorpusResults[corpus.ResultId].Resources.Single(r => r.Id == fragment.ResourceId);
        var page = evidence.Location.PdfPage is { } number && resource.SourceSha256 == evidence.SourceSha256
            ? resource.Pdf?.StructuredPages?.SingleOrDefault(p => p.Page == number) : null;
        var citation = new DocumentContextCitation(corpus, fragment, evidence) { SourcePdfPage = page };
        return page is null ? citation : citation with { PdfSourceStamp = DocumentPdfLiteralBinding.Stamp(citation) };
    }

}
