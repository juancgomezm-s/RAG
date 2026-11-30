namespace Rag.Core;

internal static class DocumentEvaluationProjection
{
    internal const string Version = "document-evaluation/1", Kind = "local.document-evaluate.v1";

    internal static void ValidateProtocol(EvaluationProtocolSpec spec)
    {
        Wire.Require(spec is not null && spec.MatchingVersion == Version, "Metodología de evaluación documental no admitida.");
        // Adaptación al núcleo de métricas existente, sin registrar protocolos ni paquetes ABL.
        HypothesisEvaluationProjection.ValidateProtocol(spec with { MatchingVersion = HypothesisEvaluationProjection.Version });
    }
    internal static EvaluationProtocol MetricProtocol(WorkspaceState state, DocumentEvaluationProtocol protocol)
    {
        var anchor = state.DocumentContextResults[protocol.ContextResultId].Report.Corpora[0];
        return new(protocol.Id, anchor.SnapshotId, anchor.ProfileId, anchor.Generation, protocol.RegisteredRevision, protocol.CreatedUtc,
            Wire.Hash(Wire.Encode(protocol.Spec)), protocol.Spec with { MatchingVersion = HypothesisEvaluationProjection.Version });
    }
    internal static EvaluationRun MetricRun(DocumentEvaluationRun run) => new(run.Id, run.ProtocolId, run.VariantKey, run.Outcome,
        null, run.OutputSha256, run.RecordedUtc, run.ReasonCode, run.Claims, run.RegisteredRevision);

    internal static List<EvaluationClaim> Claims(string runId, DocumentProposalResult result)
    {
        var claims = new List<EvaluationClaim>();
        foreach (var concept in result.Report.Concepts.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            foreach (var field in concept.Fields.OrderBy(f => f.Kind, StringComparer.Ordinal))
                claims.Add(new(Wire.Id(runId, concept.Id, field.Kind), concept.Key, field.Kind == "Definition" ? "Rule" : field.Kind,
                    field.Kind, field.Proposal is null, field.Quotes.Select(q => q.EvidenceId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()));
            claims.Add(new(Wire.Id(runId, concept.Id, "Evidence"), concept.Key, "Evidence", null, concept.Fields.All(f => f.Proposal is null),
                concept.Fields.SelectMany(f => f.Quotes).Select(q => q.EvidenceId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()));
        }
        return claims;
    }
    internal static void ValidateReview(WorkspaceState state, DocumentEvaluationRun run, EvaluationSpec spec)
    {
        Wire.Require(run.Outcome == "Frozen", "Solo una salida congelada admite dictámenes.");
        HypothesisEvaluationProjection.ValidateSpec(spec, MetricRun(run), MetricProtocol(state, state.DocumentEvaluationProtocols[run.ProtocolId]));
    }
    internal static EvaluationMeasurement Build(WorkspaceState state, DocumentEvaluationRun run, EvaluationSpec spec,
        EvaluationLimits budget, CancellationToken cancellation = default)
    {
        ValidateReview(state, run, spec);
        var measured = HypothesisEvaluationProjection.Build(MetricProtocol(state, state.DocumentEvaluationProtocols[run.ProtocolId]),
            MetricRun(run), spec, budget, cancellation);
        var proposal = state.DocumentProposalResults[run.ProposalResultId!];
        var limits = measured.Limits.ToList();
        if (proposal.Report.LimitedContext) limits.Add("LIMITED_DOCUMENT_CONTEXT");
        if (proposal.Report.UncitedFields > 0) limits.Add("UNCITED_DOCUMENT_FIELDS");
        if (proposal.Report.Discrepancies.Count > 0) limits.Add("DECLARED_DISCREPANCIES_REQUIRE_REVIEW");
        limits.Add("DOCUMENTARY_PROPOSALS_NOT_EXECUTED_RULES");
        return measured with { Limits = limits };
    }
    internal static string RunId(DocumentEvaluationProtocol protocol, string variant)
    {
        Wire.Require(protocol.Spec.Variants.Any(v => v.Key == variant), "Variante documental no prevista.");
        return Wire.Id(Version, "run", protocol.Id, variant);
    }
}
