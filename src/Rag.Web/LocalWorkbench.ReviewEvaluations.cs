using Rag.Core;

namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    public List<ReviewEvaluationSummary> ReviewEvaluations(Guid id) => ReadReviews(scope =>
    {
        RequireEvaluationAccess(id, scope);
        return _reviews.Evaluations(id);
    });

    public ReviewEvaluationView EvaluateReview(Guid id, ReviewEvaluationInput input, CancellationToken cancellation) => ReadReviews(scope =>
    {
        var review = RequireEvaluationAccess(id, scope);
        var (view, pins, metric) = ProjectReviewEvaluation(review, input.JudgmentIds);
        var inputs = EvaluationInputs(review, pins);
        var saved = _reviews.SaveEvaluation(inputs, Wire.Hash(Wire.Encode(metric)), cancellation);
        return new ReviewEvaluationView(saved, view, metric);
    });

    private static ReviewEvaluationInputs EvaluationInputs(SavedReview review, List<ReviewJudgmentPin?> pins) =>
        new(AnswerEvidenceReview.Version, review.Metadata.Id, Wire.Hash(Wire.Encode(review)), pins);

    public ReviewEvaluationView ReviewEvaluation(Guid id, string evaluation) =>
        ReadReviews(scope => ReadReviewEvaluation(RequireEvaluationAccess(id, scope), evaluation));

    public ReviewEvaluationComparison CompareReviewEvaluations(Guid left, Guid right, string leftEvaluation, string rightEvaluation) => ReadReviews(scope =>
    {
        var leftReview = RequireEvaluationAccess(left, scope);
        var rightReview = RequireEvaluationAccess(right, scope);
        var a = ReadReviewEvaluation(leftReview, leftEvaluation);
        var b = ReadReviewEvaluation(rightReview, rightEvaluation);
        var comparison = CompareReviewViews(a.Review, b.Review);
        return new ReviewEvaluationComparison(a, b, comparison.Compatibility, comparison.Differences, comparison.References);
    });

    private SavedReview RequireEvaluationAccess(Guid id, DocumentLibraryReviewScope? scope)
    {
        var review = RequireReview(id);
        Wire.Require(CanRead(review, scope), "La evaluación no está disponible para la publicación o el acceso actual.");
        return review;
    }

    private ReviewEvaluationView ReadReviewEvaluation(SavedReview review, string evaluation)
    {
        ValidateId(evaluation);
        var saved = _reviews.ReadEvaluation(review.Metadata.Id, evaluation);
        Wire.Require(saved is not null, "La evaluación no existe en esa ejecución.");
        Wire.Require(saved.Inputs.Version == AnswerEvidenceReview.Version && saved.Inputs.ReviewSha256 == Wire.Hash(Wire.Encode(review)),
            "La ejecución o el método difiere de la evaluación guardada.");
        Wire.Require(saved.Inputs.Pins is not null, "Falta la selección de dictámenes.");
        var (view, pins, metric) = ProjectReviewEvaluation(review, saved.Inputs.Pins.Select(pin => pin?.Id).ToList());
        Wire.Require(pins.SequenceEqual(saved.Inputs.Pins) && Wire.Hash(Wire.Encode(metric)) == saved.MeasurementSha256,
            "Los dictámenes o el cálculo difieren de la evaluación guardada.");
        return new(saved, view, metric);
    }

    private (ReviewView View, List<ReviewJudgmentPin?> Pins, EvaluationMetric Metric) ProjectReviewEvaluation(SavedReview review, List<Guid?>? ids)
    {
        var claims = review.Result.Claims ?? [];
        Wire.Require(ids is not null && ids.Count == claims.Count, "Selecciona una revisión o deja pendiente cada afirmación.");
        var history = ids.Any(id => id.HasValue) ? _reviews.ReadJudgments(review.Metadata.Id, claims.Count) : [];
        var pins = new List<ReviewJudgmentPin?>();
        var selected = new List<ClaimJudgment>();
        var verdicts = new List<ClaimVerdict?>();
        for (var index = 0; index < claims.Count; index++)
        {
            var claim = claims[index];
            var evidence = claim.Evidence ?? [new(claim.EvidenceId, claim.Quote)];
            Wire.Require(claim.Evidence is null ? claim.EvidenceVersion is null
                : claim.EvidenceVersion == "document-claim-evidence/2" && evidence.Count is >= 1 and <= 4
                    && evidence[0].EvidenceId == claim.EvidenceId && evidence[0].Quote == claim.Quote,
                "Contrato de evidencia de afirmacion invalido.");
            Wire.Require(evidence.All(item => !string.IsNullOrWhiteSpace(item.Quote)
                && review.Result.Citations.Count(citation => citation.Id == item.EvidenceId
                    && citation.ResultId == review.Metadata.Capture.Scope.PublicationId) == 1),
                "La afirmacion no conserva todos los localizadores de evidencia de esa publicacion.");
            if (ids[index] is not { } id)
            {
                pins.Add(null);
                verdicts.Add(null);
                continue;
            }
            var entry = history.SingleOrDefault(entry => entry.ClaimIndex == index && entry.Id == id);
            Wire.Require(entry is not null, "El dictamen seleccionado no pertenece a esa afirmación.");
            pins.Add(new(id, Wire.Hash(Wire.Encode(entry))));
            selected.Add(entry);
            verdicts.Add(entry.Verdict);
        }
        return (new(review.Metadata, review.Question, review.Result, selected), pins, AnswerEvidenceReview.Measure(verdicts));
    }
}
