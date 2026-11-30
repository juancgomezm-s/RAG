using Rag.Core;

namespace Rag.Web;

internal sealed record CodeCampaignAssessmentPrepareInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedStateToken, string? ReviewerDeclaration, List<CampaignSelection>? Selections);
internal sealed record CodeCampaignAssessmentRunInput(string? ExpectedSnapshotId, long? ExpectedGeneration);

internal sealed partial class CodeWorkbench
{
    public object CampaignAssessmentDetail(string snapshotId, long? expectedGeneration, string campaignId, string resultId, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        Wire.Require(selected.Current && EvaluationProfileCurrent(selected, configuration), "La revisión o perfil no están vigentes.");
        ScopedEvaluationCampaign(snapshotId, campaignId);
        var detail = _workspace!.CampaignAssessmentResultForCampaign(campaignId, resultId);
        return new { snapshotId, generation, campaignId, detail.Current, detail.Result,
            scope = "Resultado técnico persistido; no acredita independencia ni aceptación de F2." };
    }
    public object CampaignAssessmentView(string snapshotId, long? expectedGeneration, string campaignId,
        int? optionOffset, int? planOffset, int? resultOffset, int? take, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        Wire.Require(selected.Current && EvaluationProfileCurrent(selected, configuration), "La revisión o perfil no están vigentes.");
        ScopedEvaluationCampaign(snapshotId, campaignId);
        var catalog = _workspace!.CampaignAssessmentCatalog(campaignId); var size = CheckedPageSize(take, 20, 1, 100);
        var options = Page(catalog.Options, NormalizeOffset(optionOffset), size);
        var plans = Page(catalog.Plans, NormalizeOffset(planOffset), size);
        var results = Page(catalog.Results, NormalizeOffset(resultOffset), size);
        return new { snapshotId, generation, campaignId, catalog.StateToken, readOnly = _readOnlyAnalysis, options, plans, results,
            scope = "Preparación técnica sobre mediciones existentes; no ejecuta modelos, corpus ni referencia y no acepta F2." };
    }

    public CampaignAssessmentPlan PrepareCodeCampaignAssessment(string snapshotId, string campaignId,
        CodeCampaignAssessmentPrepareInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        ScopedEvaluationCampaign(snapshotId, campaignId);
        Wire.Require(input.ExpectedStateToken is { Length: 64 } && input.ReviewerDeclaration is not null && input.Selections is not null,
            "Confirma las entradas, el revisor declarado y la selección explícita.");
        return _workspace!.PrepareCampaignAssessment(campaignId, new CampaignAssessmentSpec(input.ReviewerDeclaration!, input.Selections!), input.ExpectedStateToken);
    }

    public EvaluationRunReport RunCodeCampaignAssessment(string snapshotId, string campaignId, string planId,
        CodeCampaignAssessmentRunInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        ScopedEvaluationCampaign(snapshotId, campaignId);
        _workspace!.CampaignAssessmentPlanForCampaign(campaignId, planId);
        return _workspace.RunCampaignAssessment(planId, cancellation: cancellation);
    }
}
