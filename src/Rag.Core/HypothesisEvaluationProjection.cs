namespace Rag.Core;

internal sealed class EvaluationBudgetException(string message) : Exception(message);
internal static class HypothesisEvaluationProjection
{
    internal const string Version = "hypothesis-evaluation/1", Kind = "abl.hypothesis-evaluate.v1";
    internal static readonly string[] Dimensions = ["Rule", "Condition", "Effect", "Exception", "Scope", "Validity", "Evidence"];
    private static bool Digest(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static void ValidateProtocol(EvaluationProtocolSpec spec)
    {
        Wire.Require(spec is not null, "Protocolo nulo.");
        Wire.Require(HypothesisProjection.Key(spec.SampleKey) && Digest(spec.ReferenceSha256) && spec.MatchingVersion == Version
            && spec.VisibilityDeclaration is "SyntheticDevelopment" or "CustodianDeclaredHidden" or "KnownPublicSample", "Muestra/huella/metodología/declaración de referencia inválidas.");
        Wire.Require(spec.Dimensions is not null && spec.Dimensions.Count == Dimensions.Length && spec.Dimensions.All(d => d is not null)
            && spec.Dimensions.Select(d => d.Kind).ToHashSet(StringComparer.Ordinal).SetEquals(Dimensions), "Declare exactamente las siete dimensiones de evaluación.");
        foreach (var d in spec.Dimensions)
        {
            Wire.Require(d.ReferenceCount is null or >= 0 and <= 100000 && d.MinimumPrecision is null or >= 0 and <= 1
                && d.MinimumRecall is null or >= 0 and <= 1 && d.MinimumAdjudicated is null or >= 1 and <= 100000,
                "Denominadores/criterios de muestra fuera de rango.");
            Wire.Require(d.Kind != "Evidence" || d.ReferenceCount is null && d.MinimumRecall is null, "Sustento usa precisión por afirmación; no una referencia de reglas distinta.");
        }
        Wire.Require(spec.Variants is not null && spec.Variants.Count is >= 1 and <= 32 && spec.Variants.All(v => v is not null)
            && spec.Variants.Select(v => v.Key).Distinct(StringComparer.Ordinal).Count() == spec.Variants.Count, "Variantes vacías/duplicadas/fuera de límite.");
        foreach (var v in spec.Variants)
        { Wire.Require(HypothesisProjection.Key(v.Key) && Digest(v.InstructionsSha256), "Clave/huella de instrucciones inválida."); HypothesisProjection.Text(v.SystemVersion, 120); if (v.ModelVersion is not null) HypothesisProjection.Text(v.ModelVersion, 120); }
    }
    internal static List<EvaluationClaim> Claims(string runId, HypothesisPackage package)
    {
        var claims = new List<EvaluationClaim>();
        foreach (var c in package.Model.Candidates.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            var ids = c.Fields.SelectMany(f => f.SourceEvidenceIds.Concat(f.EvidenceId is null ? [] : new[] { f.EvidenceId }))
                .Concat(c.EvidenceId is null ? [] : new[] { c.EvidenceId }).Distinct().Order(StringComparer.Ordinal).ToList();
            claims.Add(new(Wire.Id(runId, c.Id, "Rule"), c.Key, "Rule", null, false, ids));
            claims.Add(new(Wire.Id(runId, c.Id, "Evidence"), c.Key, "Evidence", null, false, ids));
            // Alternative is retained as a separately cited hypothesis field. The legacy seven-dimension
            // evaluator has no Alternative metric; its evidence remains included in the parent Rule claim.
            foreach (var f in c.Fields.Where(f => f.Kind != "Alternative").OrderBy(f => f.Key, StringComparer.Ordinal))
                claims.Add(new(Wire.Id(runId, f.Id), c.Key, f.Kind, f.Key, f.State == "Unknown",
                    f.SourceEvidenceIds.Concat(f.EvidenceId is null ? [] : new[] { f.EvidenceId }).Distinct().Order(StringComparer.Ordinal).ToList()));
        }
        return claims;
    }
    internal static void ValidateSpec(EvaluationSpec spec, EvaluationRun run, EvaluationProtocol protocol)
    {
        Wire.Require(spec is not null, "Dictámenes nulos.");
        Wire.Require(HypothesisProjection.Key(spec.ReviewerDeclaration) && spec.Judgments is not null && spec.Judgments.Count <= 100000
            && spec.Judgments.All(j => j is not null), "Declaración de revisor/dictámenes inválidos; use identificador ficticio o de función, sin datos personales.");
        var claims = run.Claims.ToDictionary(c => c.Id, StringComparer.Ordinal);
        Wire.Require(spec.Judgments.Select(j => j.ClaimId).Distinct(StringComparer.Ordinal).Count() == spec.Judgments.Count, "Dictamen duplicado para una afirmación.");
        var judgments = spec.Judgments.ToDictionary(j => j.ClaimId, StringComparer.Ordinal);
        foreach (var j in spec.Judgments)
        {
            Wire.Require(claims.TryGetValue(j.ClaimId, out var c) && HypothesisProjection.Key(j.ReasonCode), "Dictamen ajeno al run o motivo no codificado.");
            Wire.Require(j.Outcome is "CorrectSupported" or "Incorrect" or "InsufficientEvidence" or "NotAdjudicable" or "Abstained" or "Duplicate", "Resultado de adjudicación desconocido.");
            Wire.Require(c.Unknown ? j.Outcome == "Abstained" : j.Outcome != "Abstained", "Desconocido explícito no se convierte en afirmación correcta o error adjudicado.");
            Wire.Require(j.EvidenceIds is not null && j.EvidenceIds.Count <= 100 && j.EvidenceIds.Distinct().Count() == j.EvidenceIds.Count
                && j.EvidenceIds.All(c.EvidenceIds.Contains), "Dictamen con evidencia ajena/duplicada/fuera de límite.");
            Wire.Require(j.Outcome != "CorrectSupported" || j.EvidenceIds.Count > 0, "CorrectSupported requiere referencias de soporte de la afirmación.");
            Wire.Require(j.ReferenceKey is null || Digest(j.ReferenceKey) && j.Outcome == "CorrectSupported" && c.Dimension != "Evidence",
                "La correspondencia reservada debe ser una huella opaca de un elemento correcto, sin contenido de referencia.");
            if (j.Outcome == "Duplicate")
            {
                Wire.Require(j.DuplicateOfClaimId is not null && j.DuplicateOfClaimId != c.Id && claims.TryGetValue(j.DuplicateOfClaimId, out var other)
                    && !other.Unknown && other.Dimension == c.Dimension && judgments.TryGetValue(other.Id, out var canonical)
                    && canonical.Outcome is "CorrectSupported" or "Incorrect" or "InsufficientEvidence" or "NotAdjudicable", "Duplicado sin afirmación canónica adjudicada de la misma dimensión.");
            }
            else Wire.Require(j.DuplicateOfClaimId is null, "Solo un duplicado declara afirmación canónica.");
        }
        foreach (var dimension in protocol.Spec.Dimensions)
        {
            var matched = spec.Judgments.Where(j => j.ReferenceKey is not null && claims[j.ClaimId].Dimension == dimension.Kind).Select(j => j.ReferenceKey!).ToList();
            Wire.Require(matched.Distinct().Count() == matched.Count, "Emparejamiento uno a uno: declare los duplicados sin volver a contar la referencia.");
            Wire.Require(dimension.ReferenceCount is null || matched.Count <= dimension.ReferenceCount, "Correspondencias exceden el denominador comprometido.");
        }
    }
    internal static EvaluationMeasurement Build(EvaluationProtocol protocol, EvaluationRun run, EvaluationSpec spec, EvaluationLimits budget, CancellationToken cancellation = default)
    {
        budget.Validate();
        if (run.Claims.Count > budget.MaxClaims || spec.Judgments.Count > budget.MaxJudgments) throw new EvaluationBudgetException("Presupuesto de afirmaciones/dictámenes agotado.");
        var judgments = spec.Judgments.ToDictionary(j => j.ClaimId, StringComparer.Ordinal); var metrics = new List<EvaluationMetric>(); var limits = new List<string>();
        foreach (var dimension in protocol.Spec.Dimensions.OrderBy(d => d.Kind, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); var claims = run.Claims.Where(c => c.Dimension == dimension.Kind).ToList();
            string Outcome(EvaluationClaim c) => c.Unknown ? "Abstained" : judgments.TryGetValue(c.Id, out var j) ? j.Outcome : "Pending";
            var matched = claims.Where(c => judgments.TryGetValue(c.Id, out var j) && j.ReferenceKey is not null).Select(c => judgments[c.Id].ReferenceKey).Distinct().Count();
            metrics.Add(MeasureDimension(dimension, claims.Select(Outcome).ToArray(), matched));
        }
        var totalPending = metrics.Sum(m => m.Pending);
        if (totalPending > 0) limits.Add("PENDING_JUDGMENTS"); if (metrics.Any(m => m.NotAdjudicable > 0)) limits.Add("NOT_ADJUDICABLE");
        if (protocol.Spec.Dimensions.Any(d => d.Kind != "Evidence" && d.ReferenceCount is null)) limits.Add("REFERENCE_DENOMINATOR_UNKNOWN");
        if (metrics.Any(m => m.CriterionState == "NotConfigured")) limits.Add("CRITERIA_NOT_CONFIGURED");
        if (metrics.Any(m => m.UnmatchedCorrect > 0 && m.Dimension != "Evidence")) limits.Add("NEW_FINDINGS_REQUIRE_REFERENCE_ADJUDICATION");
        limits.Add("DECLARED_REVIEWER_NOT_AUTHENTICATED"); limits.Add("REFERENCE_INDEPENDENCE_NOT_ATTESTED_BY_SYSTEM");
        return new(totalPending == 0, totalPending, metrics, limits, "TechnicalMeasurementOnly");
    }

    internal static EvaluationMetric MeasureDimension(EvaluationDimension dimension, IReadOnlyCollection<string> outcomes, int matched)
    {
        int Count(string outcome) => outcomes.Count(value => value == outcome);
        var correct = Count("CorrectSupported");
        var incorrect = Count("Incorrect");
        var insufficient = Count("InsufficientEvidence");
        var pending = Count("Pending");
        var notAdjudicable = Count("NotAdjudicable");
        var adjudicable = correct + incorrect + insufficient;
        static EvaluationFraction Fraction(int n, int? d) => new(n, d, d is > 0 ? (decimal)n / d.Value : null);
        var precision = Fraction(correct, adjudicable);
        var recall = Fraction(matched, dimension.ReferenceCount);
        var configured = dimension.MinimumPrecision is not null || dimension.MinimumRecall is not null || dimension.MinimumAdjudicated is not null;
        var criterion = !configured ? "NotConfigured" : pending > 0 || notAdjudicable > 0 ? "PendingAdjudication"
            : dimension.MinimumAdjudicated is { } min && adjudicable < min ? "InsufficientSample"
            : dimension.MinimumPrecision is not null && precision.Value is null || dimension.MinimumRecall is not null && recall.Value is null ? "MetricUnavailable"
            : dimension.MinimumPrecision is { } p && precision.Value < p || dimension.MinimumRecall is { } r && recall.Value < r ? "BelowTarget" : "TargetsMet";
        return new(dimension.Kind, outcomes.Count, Count("Abstained"), pending, correct, incorrect, insufficient, notAdjudicable, Count("Duplicate"),
            dimension.Kind == "Evidence" ? 0 : correct - matched, dimension.ReferenceCount is { } count ? count - matched : null, precision, recall, criterion);
    }
}
