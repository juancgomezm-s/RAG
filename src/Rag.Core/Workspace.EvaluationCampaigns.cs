using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentCampaign(WorkspaceState s, EvaluationCampaign c) => c.Samples.All(x => CurrentEvaluationProtocol(s, s.EvaluationProtocols[x.ProtocolId]));
    private static EvaluationCampaign RequireCampaign(WorkspaceState s, string id)
    { Wire.Require(s.EvaluationCampaigns.TryGetValue(id, out var c) && CurrentCampaign(s, c), "Campaña desconocida/obsoleta."); return c; }
    private static bool CurrentCampaignPlan(WorkspaceState s, CampaignAssessmentPlan p)
    {
        var c = s.EvaluationCampaigns[p.CampaignId];
        return CurrentCampaign(s, c) && p.IncidentIds.SequenceEqual(EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, s.Revision))
            && p.ObservedRunIds.SequenceEqual(EvaluationCampaignProjection.ObservedRuns(s, c, s.Revision))
            && (p.SharedDecisionIds ?? []).SequenceEqual(EvaluationCampaignProjection.CurrentSharedDecisions(s, c, s.Revision))
            && p.Spec.Selections.All(x => CurrentEvaluationResult(s, s.EvaluationResults[x.SourceResultId])
                && (x.ReferenceResultId is null || CurrentReferenceResult(s, s.ReferenceEvaluationResults[x.ReferenceResultId])));
    }
    private static bool CurrentCampaignResult(WorkspaceState s, CampaignAssessmentResult r) => CurrentAbl(s, r.TaskId, r.Attempt) && CurrentCampaignPlan(s, s.CampaignAssessmentPlans[r.PlanId]);
    public EvaluationCampaign RegisterCampaign(CampaignSpec spec) => _store.Update(s =>
    {
        var manifests = EvaluationCampaignProjection.Manifest(s, spec); foreach (var m in manifests) RequireEvaluationProtocol(s, m.ProtocolId);
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id("evaluation-campaign", hash, Wire.Encode(manifests));
        if (s.EvaluationCampaigns.TryGetValue(id, out var previous)) return previous;
        Wire.Require(!s.HypothesisPlans.Values.Any(p => manifests.Any(m => s.Tasks[p.TaskId].SnapshotId == m.SnapshotId && s.Tasks[p.TaskId].Generation == m.Generation)),
            "Registre la campaña antes de preparar propuestas en cualquiera de sus muestras.");
        var campaign = new EvaluationCampaign(id, EvaluationCampaignProjection.Version, hash, spec, manifests, s.Revision + 1, Now); s.EvaluationCampaigns.Add(id, campaign); return campaign;
    });
    public (string Token, List<CampaignIncident> Own, int RelevantCount) CampaignIncidentReview(string campaignId) => _store.Read(s =>
    {
        var c = RequireCampaign(s, campaignId);
        var relevant = EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, s.Revision);
        return (Wire.Hash(Wire.Encode(relevant)), s.CampaignIncidents.Values.Where(x => x.CampaignId == c.Id)
            .OrderByDescending(x => x.RegisteredRevision).ThenBy(x => x.Id, StringComparer.Ordinal).ToList(), relevant.Count);
    });
    public CampaignIncident RecordCampaignIncident(string campaignId, CampaignIncidentSpec spec, string? expectedIncidentToken = null) => _store.Update(s =>
    {
        Wire.Require(s.EvaluationCampaigns.TryGetValue(campaignId, out var c), "Campaña desconocida."); EvaluationCampaignProjection.ValidateIncident(c, spec, s);
        if (expectedIncidentToken is not null)
        {
            RequireCampaign(s, campaignId);
            var relevant = EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, s.Revision);
            Wire.Require(expectedIncidentToken == Wire.Hash(Wire.Encode(relevant)), "Las incidencias cambiaron; actualiza antes de registrar.");
        }
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id("campaign-incident", c.Id, hash);
        if (s.CampaignIncidents.TryGetValue(id, out var previous)) return previous;
        var incident = new CampaignIncident(id, c.Id, hash, spec, s.Revision + 1, Now); s.CampaignIncidents.Add(id, incident); return incident;
    });
    public List<CampaignSharedFileMatch> CampaignSharedFiles(string campaignId) => _store.Read(s =>
    {
        var c = RequireCampaign(s, campaignId);
        return EvaluationCampaignProjection.SharedFiles(s, c).Select(x => new CampaignSharedFileMatch(x.Held, x.Previous, x.Sha256, x.Bytes)).ToList();
    });
    public List<AblResultView<EvaluationCampaign>> EvaluationCampaignsForSnapshot(string snapshotId) => _store.Read(s => s.EvaluationCampaigns.Values
        .Where(c => c.Samples.Any(sample => sample.SnapshotId == snapshotId)).OrderBy(c => c.RegisteredRevision).ThenBy(c => c.Id, StringComparer.Ordinal)
        .Select(c => new AblResultView<EvaluationCampaign>(c, CurrentCampaign(s, c))).ToList());
    public string CampaignSharedDecisionToken(string campaignId) => _store.Read(s =>
    {
        var c = RequireCampaign(s, campaignId);
        return Wire.Hash(Wire.Encode(EvaluationCampaignProjection.CurrentSharedDecisions(s, c, s.Revision)));
    });
    public CampaignSharedReview CampaignSharedFileReview(string campaignId) => _store.Read(s =>
    {
        var c = RequireCampaign(s, campaignId);
        return new CampaignSharedReview(c.Id, Wire.Hash(Wire.Encode(EvaluationCampaignProjection.CurrentSharedDecisions(s, c, s.Revision))),
            EvaluationCampaignProjection.SharedFiles(s, c).Select(x => new CampaignSharedFileMatch(x.Held, x.Previous, x.Sha256, x.Bytes)).ToList(),
            s.CampaignSharedFileDecisions.Values.Where(x => x.CampaignId == c.Id).OrderBy(x => x.RegisteredRevision).ThenBy(x => x.Id, StringComparer.Ordinal).ToList());
    });
    public CampaignSharedFileDecision RecordCampaignSharedFileDecision(string campaignId, CampaignSharedFileDecisionSpec spec, string? expectedDecisionToken = null)
    {
        var changed = false;
        return _store.Update(s =>
        {
            var c = RequireCampaign(s, campaignId); EvaluationCampaignProjection.ValidateSharedDecision(s, c, spec);
            Wire.Require(expectedDecisionToken is null || expectedDecisionToken == Wire.Hash(Wire.Encode(EvaluationCampaignProjection.CurrentSharedDecisions(s, c, s.Revision))),
                "Las decisiones de la campaña cambiaron; vuelve a consultarlas antes de guardar.");
            var hash = Wire.Hash(Wire.Encode(spec)); var previous = s.CampaignSharedFileDecisions.Values.Where(x => x.CampaignId == c.Id && x.Spec.HeldSampleKey == spec.HeldSampleKey && x.Spec.PreviousSampleKey == spec.PreviousSampleKey && x.Spec.Sha256 == spec.Sha256 && x.Spec.Bytes == spec.Bytes).OrderByDescending(x => x.RegisteredRevision).FirstOrDefault();
            if (previous is not null && previous.InputSha256 == hash) return previous;
            var revision = s.Revision + 1; var id = Wire.Id("campaign-shared-file-decision/1", c.Id, hash, revision.ToString(CultureInfo.InvariantCulture));
            var decision = new CampaignSharedFileDecision(id, c.Id, hash, spec, revision, Now); s.CampaignSharedFileDecisions.Add(id, decision); changed = true; return decision;
        }, _ => changed);
    }
    private static List<CampaignMeasurementOption> CampaignMeasurementOptions(WorkspaceState s, EvaluationCampaign c)
    {
        var protocols = c.Samples.ToDictionary(x => x.ProtocolId, x => x.Key, StringComparer.Ordinal);
        return s.EvaluationResults.Values.Where(r => CurrentEvaluationResult(s, r) && protocols.ContainsKey(s.EvaluationRuns[r.RunId].ProtocolId))
            .Select(r => new CampaignMeasurementOption(protocols[s.EvaluationRuns[r.RunId].ProtocolId], s.EvaluationRuns[r.RunId].VariantKey,
                r.Id, r.Measurement.Complete, r.Measurement.PendingClaims, s.ReferenceEvaluationResults.Values.Where(x => x.SourceResultId == r.Id && CurrentReferenceResult(s, x))
                    .Select(x => x.Id).Order(StringComparer.Ordinal).ToList()))
            .OrderBy(x => x.SampleKey, StringComparer.Ordinal).ThenBy(x => x.VariantKey, StringComparer.Ordinal).ThenBy(x => x.SourceResultId, StringComparer.Ordinal).ToList();
    }
    private static string CampaignAssessmentToken(WorkspaceState s, EvaluationCampaign c, List<CampaignMeasurementOption> options) => Wire.Hash(Wire.Encode(new
    {
        c.Id, Incidents = EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, s.Revision),
        Runs = EvaluationCampaignProjection.ObservedRuns(s, c, s.Revision),
        Decisions = EvaluationCampaignProjection.CurrentSharedDecisions(s, c, s.Revision), Options = options
    }));
    public CampaignAssessmentInputs CampaignAssessmentCatalog(string campaignId) => _store.Read(s =>
    {
        var c = RequireCampaign(s, campaignId); var options = CampaignMeasurementOptions(s, c);
        var taskViews = Views(s).ToDictionary(x => x.Task.Id, StringComparer.Ordinal);
        var plans = s.CampaignAssessmentPlans.Values.Where(p => p.CampaignId == c.Id).OrderByDescending(p => p.RegisteredRevision).ThenBy(p => p.Id, StringComparer.Ordinal)
            .Select(p => new CampaignPlanSummary(p.Id, CurrentCampaignPlan(s, p), CurrentCampaignPlan(s, p) && EvaluationCampaignProjection.IsIncidentOverlapPlan(p) && taskViews[p.TaskId].EffectiveState == WorkState.Pendiente,
                taskViews[p.TaskId].EffectiveState.ToString(), p.Spec.Selections.Count)).ToList();
        var results = s.CampaignAssessmentResults.Values.Where(r => r.CampaignId == c.Id).OrderByDescending(r => r.CreatedUtc).ThenBy(r => r.Id, StringComparer.Ordinal)
            .Select(r => new CampaignResultSummary(r.Id, r.PlanId, CurrentCampaignResult(s, r), r.Assessment.Status, r.Assessment.PlannedSlots, r.Assessment.SelectedSlots, r.Assessment.Issues)).ToList();
        return new CampaignAssessmentInputs(c.Id, CampaignAssessmentToken(s, c, options), options, plans, results);
    });
    public CampaignAssessmentPlan CampaignAssessmentPlanForCampaign(string campaignId, string planId) => _store.Read(s =>
    {
        RequireCampaign(s, campaignId); Wire.Require(s.CampaignAssessmentPlans.TryGetValue(planId, out var plan) && plan.CampaignId == campaignId, "Plan ajeno a esta campaña."); return plan;
    });
    public AblResultView<CampaignAssessmentResult> CampaignAssessmentResultForCampaign(string campaignId, string resultId) => _store.Read(s =>
    {
        RequireCampaign(s, campaignId);
        Wire.Require(s.CampaignAssessmentResults.TryGetValue(resultId, out var result) && result.CampaignId == campaignId, "Resultado ajeno a esta campaña.");
        return new AblResultView<CampaignAssessmentResult>(result, CurrentCampaignResult(s, result));
    });
    public CampaignAssessmentPlan PrepareCampaignAssessment(string campaignId, CampaignAssessmentSpec spec, string? expectedStateToken = null) => _store.Update(s =>
    {
        var c = RequireCampaign(s, campaignId); EvaluationCampaignProjection.ValidateSelection(s, c, spec);
        Wire.Require(expectedStateToken is null || expectedStateToken == CampaignAssessmentToken(s, c, CampaignMeasurementOptions(s, c)), "Las mediciones o incidencias cambiaron; actualiza antes de preparar.");
        foreach (var x in spec.Selections)
        { RequireEvaluationResult(s, x.SourceResultId); if (x.ReferenceResultId is { } id) Wire.Require(CurrentReferenceResult(s, s.ReferenceEvaluationResults[id]), "Comparación de referencia obsoleta."); }
        var incidents = EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, s.Revision); var runs = EvaluationCampaignProjection.ObservedRuns(s, c, s.Revision);
        var decisions = EvaluationCampaignProjection.CurrentSharedDecisions(s, c, s.Revision);
        var hash = Wire.Hash(Wire.Encode(spec)); var planId = Wire.Id("campaign-assessment", c.Id, hash, Wire.Encode(incidents), Wire.Encode(runs), Wire.Encode(decisions), EvaluationCampaignProjection.IncidentOverlapVersion);
        if (s.CampaignAssessmentPlans.TryGetValue(planId, out var previous)) return previous;
        var anchor = s.Snapshots[c.Samples[0].SnapshotId];
        var task = Add(s, anchor, EvaluationCampaignProjection.Kind, planId, "Evaluar preparación técnica de campaña; sin promoción empresarial", null, EvaluationCampaignProjection.Dependencies(s, spec), 2, null);
        var plan = new CampaignAssessmentPlan(planId, c.Id, hash, spec, incidents, runs, s.Revision + 1, task.Id, decisions); s.CampaignAssessmentPlans.Add(plan.Id, plan); return plan;
    });
    public EvaluationRunReport RunCampaignAssessment(string planId, CampaignBudget? budget = null, string owner = "campaign-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de campaña inválido.");
        var p = _store.Read(s => { Wire.Require(s.CampaignAssessmentPlans.TryGetValue(planId, out var p) && EvaluationCampaignProjection.IsIncidentOverlapPlan(p) && CurrentCampaignPlan(s, p), "Plan desconocido, histórico u obsoleto; prepare uno nuevo con el estado actual."); return p; });
        var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        { var claim = Claim(owner, leaseSeconds, taskId: p.TaskId); if (claim is not null) { resultId = CompleteCampaignAssessment(claim.Id, claim.ClaimToken!, planId, budget, cancellation)?.Id; processed = 1; } }
        return new(planId, processed, Tasks().Single(t => t.Task.Id == p.TaskId).EffectiveState.ToString(), resultId, cancellation.IsCancellationRequested);
    }
    public CampaignAssessmentResult? CompleteCampaignAssessment(string id, string token, string planId, CampaignBudget? budget = null, CancellationToken cancellation = default)
    {
        budget ??= new(); budget.Validate();
        var input = _store.Read(s =>
        {
            RequireAblClaim(s, id, token, EvaluationCampaignProjection.Kind);
            Wire.Require(s.CampaignAssessmentPlans.TryGetValue(planId, out var p) && EvaluationCampaignProjection.IsIncidentOverlapPlan(p) && p.TaskId == id && CurrentCampaignPlan(s, p), "Claim de otra campaña o entradas modificadas.");
            return (State: s, Plan: p, Campaign: s.EvaluationCampaigns[p.CampaignId]);
        });
        try
        {
            var assessment = EvaluationCampaignProjection.Build(input.State, input.Campaign, input.Plan, budget, EvaluationCampaignProjection.IncidentOverlapVersion, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(s =>
            {
                var task = RequireAblClaim(s, id, token, EvaluationCampaignProjection.Kind); Wire.Require(CurrentCampaignPlan(s, input.Plan), "Entradas/incidencias cambiaron durante la evaluación; no se publica el resultado.");
                var resultId = Wire.Id(id, task.Attempts.ToString(CultureInfo.InvariantCulture), planId, Wire.Encode(budget), Wire.Encode(assessment));
                var result = new CampaignAssessmentResult(resultId, id, task.Attempts, planId, input.Campaign.Id, EvaluationCampaignProjection.IncidentOverlapVersion, Now, budget, assessment);
                s.CampaignAssessmentResults.Add(result.Id, result);
                SetAblOutcome(task, assessment.Status == "ReadyForIndependentReview" ? WorkState.Resuelta : WorkState.Parcial, "Preparación técnica " + assessment.Status + ": " + result.Id, []); return result;
            });
        }
        catch (EvaluationBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Sin informe interrumpido."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Campaña cancelada; sin publicar informe interrumpido."); return null; }
    }
    public List<AblResultView<CampaignAssessmentResult>> CampaignResults(string? campaignId = null, bool all = false) => _store.Read(s => s.CampaignAssessmentResults.Values
        .Where(r => campaignId is null || r.CampaignId == campaignId).OrderBy(r => r.CreatedUtc).ThenBy(r => r.Id, StringComparer.Ordinal)
        .Select(r => new AblResultView<CampaignAssessmentResult>(r, CurrentCampaignResult(s, r))).Where(r => all || r.Current).ToList());
    public CampaignOverview ShowCampaign(string campaignId) => _store.Read(s =>
    {
        Wire.Require(s.EvaluationCampaigns.TryGetValue(campaignId, out var c), "Campaña desconocida."); var protocols = c.Samples.Select(x => x.ProtocolId).ToHashSet(StringComparer.Ordinal);
        var runs = s.EvaluationRuns.Values.Where(r => protocols.Contains(r.ProtocolId)).OrderBy(r => r.ProtocolId, StringComparer.Ordinal).ThenBy(r => r.VariantKey, StringComparer.Ordinal).ToList();
        var runIds = runs.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var measurements = s.EvaluationResults.Values.Where(r => runIds.Contains(r.RunId)).OrderBy(r => r.CreatedUtc).Select(r => new AblResultView<EvaluationResult>(r, CurrentEvaluationResult(s, r))).ToList();
        var sourceIds = measurements.Select(r => r.Result.Id).ToHashSet(StringComparer.Ordinal);
        var reference = s.ReferenceEvaluationResults.Values.Where(r => sourceIds.Contains(r.SourceResultId)).OrderBy(r => r.CreatedUtc).Select(r => new AblResultView<EvaluationReferenceResult>(r, CurrentReferenceResult(s, r))).ToList();
        var assessments = s.CampaignAssessmentResults.Values.Where(r => r.CampaignId == c.Id).OrderBy(r => r.CreatedUtc).Select(r => new AblResultView<CampaignAssessmentResult>(r, CurrentCampaignResult(s, r))).ToList();
        return new CampaignOverview(c, CurrentCampaign(s, c), EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, s.Revision).Select(id => s.CampaignIncidents[id]).ToList(), assessments, runs, measurements, reference,
            "Selecciones explícitas y todo el historial de mediciones, fallos, pendientes e incidencias; sin escoger la mejor, sumar denominadores incompatibles o aprobar fases. Independencia/custodia/identidad siguen requiriendo revisión externa.",
            s.CampaignSharedFileDecisions.Values.Where(x => x.CampaignId == c.Id).OrderBy(x => x.RegisteredRevision).ToList());
    });
}
