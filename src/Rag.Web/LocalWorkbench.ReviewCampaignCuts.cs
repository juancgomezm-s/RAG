using Rag.Core;

namespace Rag.Web;

internal sealed record CampaignJudgmentChoice(int ClaimIndex, string Text, ClaimJudgment? Current, List<ClaimJudgment> Later);
internal sealed record CampaignJudgmentOptions(string CaseKey, string Label, List<CampaignJudgmentChoice> Claims);
internal sealed record CampaignJudgmentSelection(string? CaseKey, int ClaimIndex, Guid JudgmentId);
internal sealed record CampaignJudgmentCutInput(List<CampaignJudgmentSelection>? Selections, string? PreviewSha256 = null, string? Title = null);
internal sealed record CampaignJudgmentChange(int ClaimIndex, ClaimJudgment? Before, ClaimJudgment After);
internal sealed record CampaignJudgmentCaseChange(string CaseKey, string Label, string? BeforeEvaluationId, string AfterEvaluationId,
    JudgmentOrigins Before, JudgmentOrigins After, List<CampaignJudgmentChange> Changes);
internal sealed record CampaignJudgmentCutPreview(string CampaignId, string PreviewSha256, string Title, int PendingHumanBefore, int PendingHumanAfter,
    List<CampaignJudgmentCaseChange> Cases);

internal sealed partial class LocalWorkbench
{
    public List<CampaignJudgmentOptions> CampaignJudgmentUpdates(string id) => ReadReviews(scope =>
    {
        var campaign = ReadCampaignView(scope, id);
        return campaign.Cases.Where(row => row.Execution is not null).Select(row =>
        {
            var review = RequireEvaluationAccess(row.Case.ReviewId!.Value, scope);
            return new CampaignJudgmentOptions(row.Case.Key, row.Case.Label,
                CampaignJudgmentChoices(row, review).Where(choice => choice.Later.Count > 0).ToList());
        }).Where(row => row.Claims.Count > 0).ToList();
    });

    public CampaignJudgmentCutPreview PreviewCampaignJudgments(string id, CampaignJudgmentCutInput input, CancellationToken cancellation) =>
        ReadReviews(scope => PlanCampaignJudgments(id, input, scope, cancellation).Preview);

    public CampaignView SaveCampaignJudgments(string id, CampaignJudgmentCutInput input, CancellationToken cancellation) => ReadReviews(scope =>
    {
        var plan = PlanCampaignJudgments(id, input, scope, cancellation);
        Wire.Require(input.PreviewSha256 == plan.Preview.PreviewSha256, "Confirma la vista previa de estas selecciones antes de guardar.");
        var rows = plan.Parent.Cases.ToList();
        foreach (var projected in plan.Evaluations)
        {
            var evaluation = _reviews.SaveEvaluation(projected.Inputs, projected.MeasurementSha256, cancellation);
            var row = rows[projected.CaseIndex];
            rows[projected.CaseIndex] = row with
            {
                Case = row.Case with { EvaluationId = evaluation.Id },
                Evaluation = evaluation,
                Evidence = projected.Metric,
                Origins = projected.Change.After
            };
        }
        var inputs = plan.Parent.Campaign.Inputs with
        {
            Title = plan.Preview.Title,
            ParentId = id,
            RootId = plan.Parent.Campaign.Inputs.RootId ?? id,
            Cases = rows.Select(row => row.Case).ToList()
        };
        return SummarizeCampaign(_reviews.SaveCampaign(CampaignScopeKey(scope!), inputs, cancellation), rows);
    });

    private sealed record CutEvaluation(int CaseIndex, ReviewEvaluationInputs Inputs, string MeasurementSha256,
        EvaluationMetric Metric, CampaignJudgmentCaseChange Change);
    private sealed record CutPlan(CampaignView Parent, List<CutEvaluation> Evaluations, CampaignJudgmentCutPreview Preview);

    private CutPlan PlanCampaignJudgments(string id, CampaignJudgmentCutInput input, DocumentLibraryReviewScope? scope, CancellationToken cancellation)
    {
        var parent = ReadCampaignView(scope, id);
        var title = input.Title is null ? parent.Campaign.Inputs.Title : CampaignText(input.Title, 100, "Escribe un título de hasta 100 caracteres.");
        var selections = input.Selections;
        Wire.Require(selections is { Count: >= 1 and <= 256 } && selections.All(row => row is { CaseKey: not null } && row.JudgmentId != Guid.Empty)
            && selections.Select(row => (row.CaseKey, row.ClaimIndex)).Distinct().Count() == selections.Count,
            "Elige una revisión posterior por afirmación, sin repetir selecciones.");
        var evaluations = new List<CutEvaluation>();
        var byCase = selections.ToLookup(row => row.CaseKey, StringComparer.Ordinal);
        for (var index = 0; index < parent.Cases.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var row = parent.Cases[index];
            var selected = byCase[row.Case.Key].OrderBy(choice => choice.ClaimIndex).ToList();
            if (selected.Count == 0) continue;
            Wire.Require(row.Case.ReviewId.HasValue, "Un caso seleccionado carece de una ejecución guardada.");
            var review = RequireEvaluationAccess(row.Case.ReviewId.Value, scope);
            var choices = CampaignJudgmentChoices(row, review);
            var ids = choices.Select(choice => choice.Current?.Id).ToList();
            var changes = new List<CampaignJudgmentChange>();
            foreach (var selection in selected)
            {
                Wire.Require(selection.ClaimIndex >= 0 && selection.ClaimIndex < choices.Count, "La afirmación seleccionada no existe en el caso.");
                var claim = choices[selection.ClaimIndex];
                var later = claim.Later.SingleOrDefault(candidate => candidate.Id == selection.JudgmentId);
                Wire.Require(later is not null, "El dictamen no es una revisión posterior de esa afirmación.");
                ids[selection.ClaimIndex] = later.Id;
                changes.Add(new(selection.ClaimIndex, claim.Current, later));
            }
            var (view, pins, metric) = ProjectReviewEvaluation(review, ids);
            var inputs = EvaluationInputs(review, pins);
            var sha = Wire.Hash(Wire.Encode(metric));
            var change = new CampaignJudgmentCaseChange(row.Case.Key, row.Case.Label, row.Evaluation?.Id,
                ReviewStore.EvaluationId(inputs, sha), row.Origins!, JudgmentOrigins.From(metric.Claims, view.Judgments ?? []), changes);
            evaluations.Add(new(index, inputs, sha, metric, change));
        }
        var results = evaluations.Select(item => item.Change).ToList();
        Wire.Require(results.Sum(row => row.Changes.Count) == selections.Count, "Una selección pertenece a un caso ajeno a la versión.");
        var fingerprint = Wire.Id("answer-campaign-judgment-cut/1", id, title, Wire.Hash(Wire.Encode(results)));
        var before = parent.Cases.Sum(row => row.Origins?.PendingHuman ?? 0);
        var after = before + results.Sum(row => row.After.PendingHuman - row.Before.PendingHuman);
        return new(parent, evaluations, new(id, fingerprint, title, before, after, results));
    }

    private List<CampaignJudgmentChoice> CampaignJudgmentChoices(CampaignCaseView row, SavedReview review)
    {
        Wire.Require(Wire.Hash(Wire.Encode(review)) == row.Case.ReviewSha256, "La ejecución difiere de la que fijó la campaña.");
        var claims = review.Result.Claims ?? [];
        var history = _reviews.ReadJudgments(review.Metadata.Id, claims.Count).ToLookup(entry => entry.ClaimIndex);
        return claims.Select((claim, index) =>
        {
            var pin = row.Evaluation?.Inputs.Pins[index];
            var entries = history[index];
            var current = pin is null ? null : entries.SingleOrDefault(entry => entry.Id == pin.Id);
            Wire.Require(pin is null || current is not null && Wire.Hash(Wire.Encode(current)) == pin.Sha256,
                "El dictamen difiere de la revisión que fijó la campaña.");
            return new CampaignJudgmentChoice(index, claim.Text, current,
                entries.Where(entry => entry.Revision > (current?.Revision ?? 0)).ToList());
        }).ToList();
    }
}
