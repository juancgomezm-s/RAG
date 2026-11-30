using Rag.Core;

namespace Rag.Web;

internal sealed record CodeCampaignIncidentInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedIncidentToken, CampaignIncidentSpec? Incident);

internal sealed partial class CodeWorkbench
{
    public object CampaignIncidentsView(string snapshotId, long? expectedGeneration, string campaignId, int? offset, int? take, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        Wire.Require(selected.Current && EvaluationProfileCurrent(selected, configuration), "La revisión o perfil no están vigentes.");
        var campaign = ScopedEvaluationCampaign(snapshotId, campaignId);
        var review = _workspace!.CampaignIncidentReview(campaignId);
        var size = CheckedPageSize(take, 20, 1, 100); var start = NormalizeOffset(offset);
        return new { snapshotId, generation, campaignId, incidentToken = review.Token, readOnly = _readOnlyAnalysis,
            samples = campaign.Spec.Samples.Select(x => new { x.Key, x.Role }).ToList(),
            relevantCount = review.RelevantCount, own = Page(review.Own, start, size),
            scope = "Declaraciones técnicas; no autentican al declarante ni aceptan F2. Otras campañas pueden aportar incidencias relacionadas." };
    }
    public CampaignIncident RecordCodeCampaignIncident(string snapshotId, string campaignId, CodeCampaignIncidentInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        ScopedEvaluationCampaign(snapshotId, campaignId);
        Wire.Require(input.Incident is not null && input.ExpectedIncidentToken is { Length: 64 }, "Confirma la incidencia y la versión consultada.");
        return _workspace!.RecordCampaignIncident(campaignId, input.Incident!, input.ExpectedIncidentToken);
    }
}
