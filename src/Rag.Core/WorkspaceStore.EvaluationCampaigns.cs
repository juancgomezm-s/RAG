using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateCampaignState(WorkspaceState s)
    {
        foreach (var (id, c) in s.EvaluationCampaigns)
        {
            var expected = EvaluationCampaignProjection.Manifest(s, c.Spec);
            Wire.Require(id == c.Id && c.Version == EvaluationCampaignProjection.Version && c.RegisteredRevision > 0 && c.RegisteredRevision <= s.Revision
                && c.InputSha256 == Wire.Hash(Wire.Encode(c.Spec)) && Wire.Encode(expected) == Wire.Encode(c.Samples)
                && id == Wire.Id("evaluation-campaign", c.InputSha256, Wire.Encode(expected)), "Campaña/manifiesto/identidad alterados.");
            foreach (var sample in c.Samples)
            {
                Wire.Require(s.EvaluationProtocols[sample.ProtocolId].RegisteredRevision < c.RegisteredRevision, "La campaña precede al protocolo comprometido.");
                Wire.Require(s.HypothesisPlans.Values.Where(p => s.Tasks[p.TaskId].SnapshotId == sample.SnapshotId && s.Tasks[p.TaskId].Generation == sample.Generation)
                    .All(p => p.CreatedRevision > c.RegisteredRevision), "Campaña registrada después de preparar propuestas.");
            }
        }
        foreach (var (id, i) in s.CampaignIncidents)
        {
            Wire.Require(s.EvaluationCampaigns.TryGetValue(i.CampaignId, out var c) && id == i.Id && i.RegisteredRevision > c.RegisteredRevision && i.RegisteredRevision <= s.Revision
                && i.InputSha256 == Wire.Hash(Wire.Encode(i.Spec)) && id == Wire.Id("campaign-incident", c.Id, i.InputSha256), "Incidencia sin campaña/revisión/identidad coherentes.");
            EvaluationCampaignProjection.ValidateIncident(c, i.Spec, s);
        }
        foreach (var (id, d) in s.CampaignSharedFileDecisions)
        {
            Wire.Require(s.EvaluationCampaigns.TryGetValue(d.CampaignId, out var c) && id == d.Id && d.RegisteredRevision > c.RegisteredRevision && d.RegisteredRevision <= s.Revision
                && d.InputSha256 == Wire.Hash(Wire.Encode(d.Spec)) && id == Wire.Id("campaign-shared-file-decision/1", c.Id, d.InputSha256, d.RegisteredRevision.ToString(CultureInfo.InvariantCulture)), "Decisión de archivo compartido alterada.");
            EvaluationCampaignProjection.ValidateSharedDecision(s, c, d.Spec);
        }
        foreach (var (id, p) in s.CampaignAssessmentPlans)
        {
            Wire.Require(s.EvaluationCampaigns.ContainsKey(p.CampaignId) && s.Tasks.ContainsKey(p.TaskId) && p.RegisteredRevision > s.EvaluationCampaigns[p.CampaignId].RegisteredRevision && p.RegisteredRevision <= s.Revision,
                "Plan de campaña sin entradas/revisión/productor.");
            var c = s.EvaluationCampaigns[p.CampaignId]; var task = s.Tasks[p.TaskId]; EvaluationCampaignProjection.ValidateSelection(s, c, p.Spec);
            var incidents = EvaluationCampaignProjection.IsIncidentOverlapPlan(p)
                ? EvaluationCampaignProjection.RelevantIncidentsWithFileOverlap(s, c, p.RegisteredRevision)
                : EvaluationCampaignProjection.RelevantIncidents(s, c, p.RegisteredRevision);
            var runs = EvaluationCampaignProjection.ObservedRuns(s, c, p.RegisteredRevision);
            Wire.Require(p.Spec.Selections.All(x => runs.Contains(s.EvaluationResults[x.SourceResultId].RunId)), "Selección de una salida no observada al preparar el plan.");
            var anchor = c.Samples[0];
            Wire.Require(id == p.Id && p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec)) && p.IncidentIds.SequenceEqual(incidents) && p.ObservedRunIds.SequenceEqual(runs)
                && (p.SharedDecisionIds is null && (id == Wire.Id("campaign-assessment", c.Id, p.InputSha256, Wire.Encode(incidents), Wire.Encode(runs))
                    || id == Wire.Id("campaign-assessment", c.Id, p.InputSha256, Wire.Encode(incidents), Wire.Encode(runs), EvaluationCampaignProjection.AssessmentVersion))
                    || p.SharedDecisionIds is not null && p.SharedDecisionIds.SequenceEqual(EvaluationCampaignProjection.CurrentSharedDecisions(s, c, p.RegisteredRevision))
                       && (id == Wire.Id("campaign-assessment", c.Id, p.InputSha256, Wire.Encode(incidents), Wire.Encode(runs), Wire.Encode(p.SharedDecisionIds), EvaluationCampaignProjection.AdjudicatedVersion)
                           || EvaluationCampaignProjection.IsIncidentOverlapPlan(p)))
                && task.Kind == EvaluationCampaignProjection.Kind && task.Key == id && task.SnapshotId == anchor.SnapshotId && task.ProfileId == anchor.ProfileId && task.Generation == anchor.Generation
                && task.UnitPath is null && task.DependsOn.SequenceEqual(EvaluationCampaignProjection.Dependencies(s, p.Spec)) && task.EvidenceIds.Count == 0, "Plan de campaña mezcla entradas/incidencias/dependencias o promueve evidencia.");
        }
        foreach (var (id, r) in s.CampaignAssessmentResults)
        {
            Wire.Require(s.CampaignAssessmentPlans.ContainsKey(r.PlanId) && s.Tasks.ContainsKey(r.TaskId), "Resultado de campaña sin plan/productor.");
            var p = s.CampaignAssessmentPlans[r.PlanId]; var task = s.Tasks[r.TaskId]; var expected = EvaluationCampaignProjection.Build(s, s.EvaluationCampaigns[p.CampaignId], p, r.Budget, r.Version);
            Wire.Require(id == r.Id && r.CampaignId == p.CampaignId && r.TaskId == p.TaskId && r.Attempt >= 1 && r.Attempt <= task.Attempts && (r.Version is EvaluationCampaignProjection.Version or EvaluationCampaignProjection.AssessmentVersion or EvaluationCampaignProjection.AdjudicatedVersion or EvaluationCampaignProjection.IncidentOverlapVersion)
                && (r.Version is EvaluationCampaignProjection.AdjudicatedVersion or EvaluationCampaignProjection.IncidentOverlapVersion) == (p.SharedDecisionIds is not null)
                && (r.Version == EvaluationCampaignProjection.IncidentOverlapVersion) == EvaluationCampaignProjection.IsIncidentOverlapPlan(p)
                && Wire.Encode(expected) == Wire.Encode(r.Assessment) && id == Wire.Id(task.Id, r.Attempt.ToString(CultureInfo.InvariantCulture), p.Id, Wire.Encode(r.Budget), Wire.Encode(expected)), "Resultado, criterios o identidad de campaña alterados.");
        }
    }
}
