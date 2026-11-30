namespace Rag.Core;

public enum ClaimVerdict { Supported = 1, Insufficient, Contradicted }

public static class AnswerEvidenceReview
{
    public const string Version = "answer-evidence-retrospective/1";

    public static EvaluationMetric Measure(IEnumerable<ClaimVerdict?> verdicts) =>
        HypothesisEvaluationProjection.MeasureDimension(new("Evidence", null), verdicts.Select(verdict => verdict switch
        {
            ClaimVerdict.Supported => "CorrectSupported",
            ClaimVerdict.Insufficient => "InsufficientEvidence",
            ClaimVerdict.Contradicted => "Incorrect",
            null => "Pending",
            _ => throw new InvalidOperationException("Veredicto desconocido.")
        }).ToArray(), matched: 0);
}
