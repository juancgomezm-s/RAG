namespace Rag.Core;

internal static class EvaluationReferenceProjection
{
    internal const string Version = "evaluation-reference/1", Kind = "abl.evaluation-reference.v1";
    private static bool Digest(string? text) => text is { Length: 64 } && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static List<EvaluationReferenceRevision> Lineage(WorkspaceState s, EvaluationReferenceRevision leaf)
    {
        var lineage = new List<EvaluationReferenceRevision>(); var seen = new HashSet<string>(StringComparer.Ordinal); var r = leaf;
        while (true)
        {
            Wire.Require(seen.Add(r.Id) && lineage.Count < 32, "Cadena de referencia cíclica o superior a 32 versiones."); lineage.Add(r);
            Wire.Require(r.Spec is not null && r.Spec.Dimensions is not null && r.Spec.Dimensions.Count == 7
                && r.Spec.Dimensions.All(d => d is not null && HypothesisEvaluationProjection.Dimensions.Contains(d.Kind) && d.AddedKeys is not null && d.RetiredKeys is not null && d.ConfirmedKeys is not null)
                && r.Spec.Dimensions.Select(d => d.Kind).Distinct().Count() == 7, "Dimensiones/acciones de una versión de la cadena inválidas.");
            if (r.ParentId is null) break;
            Wire.Require(s.EvaluationReferences.TryGetValue(r.ParentId, out var parent) && parent.ProtocolId == r.ProtocolId && parent.RegisteredRevision < r.RegisteredRevision, "Padre de referencia inexistente, posterior o de otro protocolo."); r = parent;
        }
        lineage.Reverse(); return lineage;
    }
    private static Dictionary<string, HashSet<string>> BaselineKeys(WorkspaceState s, EvaluationProtocol p, IEnumerable<EvaluationReferenceRevision> lineage)
    {
        var keys = HypothesisEvaluationProjection.Dimensions.ToDictionary(d => d, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        // Solo dictámenes inmutables que sustentaron estas versiones; no depender de mediciones futuras.
        foreach (var revision in lineage)
        {
            Wire.Require(s.EvaluationResults.TryGetValue(revision.BasisResultId, out var result), "Versión sin medición de base.");
            var run = s.EvaluationRuns[result.RunId]; Wire.Require(run.ProtocolId == p.Id, "Base de referencia de otra muestra.");
            var claims = run.Claims.ToDictionary(c => c.Id, StringComparer.Ordinal);
            foreach (var j in s.EvaluationPlans[result.PlanId].Spec.Judgments.Where(j => j.ReferenceKey is not null)) keys[claims[j.ClaimId].Dimension].Add(j.ReferenceKey!);
        }
        return keys;
    }
    internal static void Validate(WorkspaceState s, EvaluationReferenceRevision r)
    {
        Wire.Require(s.EvaluationProtocols.TryGetValue(r.ProtocolId, out var protocol) && r.Spec is not null && r.Version == Version, "Referencia sin protocolo/especificación/versión.");
        var spec = r.Spec;
        Wire.Require(Digest(spec.ReferenceSha256) && HypothesisProjection.Key(spec.ReviewerDeclaration) && HypothesisProjection.Key(spec.ReasonCode), "Huella/revisor/motivo de referencia inválidos.");
        Wire.Require(spec.Dimensions is not null && spec.Dimensions.Count == 7 && spec.Dimensions.All(d => d is not null)
            && spec.Dimensions.Select(d => d.Kind).ToHashSet(StringComparer.Ordinal).SetEquals(HypothesisEvaluationProjection.Dimensions), "Declare las siete dimensiones de referencia.");
        long total = 0;
        foreach (var d in spec.Dimensions)
        {
            Wire.Require(d.ReferenceCount is null or >= 0 and <= 100000 && d.CountBasis is "Delta" or "Unknown" or "ExternalRecount", "Conteo/origen del denominador inválido.");
            foreach (var list in new[] { d.AddedKeys, d.RetiredKeys, d.ConfirmedKeys })
            { Wire.Require(list is not null && list.Count <= 10000 && list.All(Digest) && list.Distinct(StringComparer.Ordinal).Count() == list.Count, "Claves de referencia inválidas/duplicadas/fuera de límite."); total += list.Count; }
            Wire.Require(!d.AddedKeys.Intersect(d.RetiredKeys).Any() && !d.AddedKeys.Intersect(d.ConfirmedKeys).Any() && !d.RetiredKeys.Intersect(d.ConfirmedKeys).Any(), "Una clave tiene acciones incompatibles en la misma versión.");
            if (d.Kind == "Evidence") Wire.Require(d.ReferenceCount is null && d.CountBasis == "Unknown" && d.AddedKeys.Count + d.RetiredKeys.Count + d.ConfirmedKeys.Count == 0, "Sustento no tiene referencia de recuperación.");
        }
        Wire.Require(total <= 40000, "Presupuesto de claves de referencia por versión agotado.");
        var lineage = Lineage(s, r); var known = BaselineKeys(s, protocol, lineage.Take(lineage.Count - 1));
        var retired = HypothesisEvaluationProjection.Dimensions.ToDictionary(d => d, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var ancestor in lineage.Take(lineage.Count - 1)) Apply(ancestor, known, retired);
        // Las claves originales de la base actual no reactivan una retirada anterior.
        var basis = BaselineKeys(s, protocol, [r]); foreach (var d in basis.Keys) known[d].UnionWith(basis[d].Where(k => !retired[d].Contains(k)));
        var previous = r.ParentId is null ? protocol.Spec.Dimensions.ToDictionary(d => d.Kind, d => d.ReferenceCount)
            : s.EvaluationReferences[r.ParentId].Spec.Dimensions.ToDictionary(d => d.Kind, d => d.ReferenceCount);
        var previousHash = r.ParentId is null ? protocol.Spec.ReferenceSha256 : s.EvaluationReferences[r.ParentId].Spec.ReferenceSha256;
        Wire.Require(spec.Dimensions.Sum(d => d.AddedKeys.Count + d.RetiredKeys.Count) == 0 || spec.ReferenceSha256 != previousHash, "Altas/retiros requieren una huella de referencia distinta de la anterior.");
        foreach (var d in spec.Dimensions)
        {
            Wire.Require(d.AddedKeys.All(k => !known[d.Kind].Contains(k)), "Alta de una clave ya conocida y activa; use confirmación sin aumentar el denominador.");
            Wire.Require(d.RetiredKeys.All(k => !retired[d.Kind].Contains(k)), "La clave ya fue retirada en esta cadena.");
            Wire.Require(d.ConfirmedKeys.All(k => !retired[d.Kind].Contains(k)), "Una confirmación no restaura una clave retirada; declare alta explícita.");
            if (d.CountBasis == "Delta") Wire.Require(previous[d.Kind] is { } old && d.ReferenceCount == old + d.AddedKeys.Count - d.RetiredKeys.Count, "El denominador no concuerda con las altas/retiros declarados.");
            else Wire.Require(d.CountBasis == "Unknown" ? d.ReferenceCount is null : d.ReferenceCount is not null, "Recuento externo/desconocido incoherente.");
        }
        Apply(r, known, retired);
        foreach (var d in spec.Dimensions) Wire.Require(d.ReferenceCount is null || known[d.Kind].Count <= d.ReferenceCount, "Las claves activas conocidas exceden el denominador declarado.");
    }
    private static void Apply(EvaluationReferenceRevision r, Dictionary<string, HashSet<string>> known, Dictionary<string, HashSet<string>> retired)
    {
        foreach (var d in r.Spec.Dimensions)
        {
            foreach (var key in d.RetiredKeys) { known[d.Kind].Remove(key); retired[d.Kind].Add(key); }
            foreach (var key in d.AddedKeys) { retired[d.Kind].Remove(key); known[d.Kind].Add(key); }
            known[d.Kind].UnionWith(d.ConfirmedKeys);
        }
    }
    internal static (EvaluationProtocol Protocol, EvaluationRun Run, EvaluationSpec Spec, List<EvaluationReferenceRevision> Lineage) Input(WorkspaceState s, EvaluationResult source, EvaluationReferenceRevision reference, EvaluationReferenceMatchSpec spec)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.ReviewerDeclaration) && HypothesisProjection.Key(spec.ReasonCode)
            && spec.Matches is not null && spec.Matches.Count <= 100000 && spec.Matches.All(m => m is not null) && spec.Matches.Select(m => m.ClaimId).Distinct().Count() == spec.Matches.Count, "Revisor/motivo/correspondencias inválidos.");
        var run = s.EvaluationRuns[source.RunId]; Wire.Require(run.ProtocolId == reference.ProtocolId, "Referencia de otro protocolo/muestra.");
        var originalProtocol = s.EvaluationProtocols[run.ProtocolId]; var original = s.EvaluationPlans[source.PlanId].Spec;
        var lineage = Lineage(s, reference); var known = BaselineKeys(s, originalProtocol, lineage);
        var claims = run.Claims.ToDictionary(c => c.Id, StringComparer.Ordinal);
        foreach (var j in original.Judgments.Where(j => j.ReferenceKey is not null)) known[claims[j.ClaimId].Dimension].Add(j.ReferenceKey!);
        var retired = HypothesisEvaluationProjection.Dimensions.ToDictionary(d => d, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var r in lineage) Apply(r, known, retired);
        var judgments = original.Judgments.ToDictionary(j => j.ClaimId, StringComparer.Ordinal);
        foreach (var m in spec.Matches)
        {
            Wire.Require(claims.TryGetValue(m.ClaimId, out var c) && !c.Unknown && c.Dimension != "Evidence", "Afirmación ajena/desconocida o de sustento.");
            Wire.Require(judgments.TryGetValue(c.Id, out var j) && j.Outcome == "CorrectSupported", "Solo se cambia correspondencia de afirmaciones correctas/sustentadas ya adjudicadas.");
            Wire.Require(m.ReferenceKey is null || Digest(m.ReferenceKey) && known[c.Dimension].Contains(m.ReferenceKey) && !retired[c.Dimension].Contains(m.ReferenceKey), "Clave no declarada/confirmada o retirada en esta cadena.");
            judgments[c.Id] = j with { ReferenceKey = m.ReferenceKey };
        }
        foreach (var j in judgments.Values.Where(j => j.ReferenceKey is not null)) Wire.Require(!retired[claims[j.ClaimId].Dimension].Contains(j.ReferenceKey!), "Una correspondencia apunta a clave retirada; declare su sustitución o anulación explícita.");
        var counts = reference.Spec.Dimensions.ToDictionary(d => d.Kind, d => d.ReferenceCount);
        var protocol = originalProtocol with { Spec = originalProtocol.Spec with { Dimensions = originalProtocol.Spec.Dimensions.Select(d => d with { ReferenceCount = counts[d.Kind] }).ToList() } };
        var adjusted = original with { Judgments = original.Judgments.Select(j => judgments[j.ClaimId]).ToList() };
        HypothesisEvaluationProjection.ValidateSpec(adjusted, run, protocol);
        return (protocol, run, adjusted, lineage);
    }
    internal static EvaluationReferenceMeasurement Build(WorkspaceState s, EvaluationResult source, EvaluationReferenceRevision reference, EvaluationReferenceMatchSpec spec, EvaluationReferenceBudget budget, CancellationToken cancellation = default)
    {
        budget.Validate(); if (spec.Matches.Count > budget.MaxMatches) throw new EvaluationBudgetException("Presupuesto de nuevas correspondencias agotado.");
        var input = Input(s, source, reference, spec); cancellation.ThrowIfCancellationRequested();
        var adjusted = HypothesisEvaluationProjection.Build(input.Protocol, input.Run, input.Spec, new(budget.MaxClaims, budget.MaxJudgments), cancellation);
        var limits = new List<string> { "EXTERNAL_REFERENCE_DECLARATION_NOT_AUTHENTICATED", "REFERENCE_CONTENT_NOT_IMPORTED", "OUTPUT_VERDICTS_AND_CRITERIA_UNCHANGED" };
        if (!source.Measurement.Complete) limits.Add("SOURCE_ADJUDICATION_PARTIAL");
        if (input.Lineage.Any(r => r.Spec.Dimensions.Any(d => d.CountBasis == "ExternalRecount"))) limits.Add("EXTERNAL_RECOUNT_DECLARED_NOT_VERIFIED");
        return new(source.Id, reference.Id, s.EvaluationProtocols[reference.ProtocolId].Spec.ReferenceSha256, reference.Spec.ReferenceSha256,
            input.Lineage.Select(r => r.Id).ToList(), source.Measurement, adjusted, limits, "TechnicalReferenceComparisonOnly");
    }
}
