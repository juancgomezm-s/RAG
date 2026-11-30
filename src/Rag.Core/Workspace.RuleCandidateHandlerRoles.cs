namespace Rag.Core;

public sealed partial class Workspace
{
    /// <summary>
    /// Evidence IDs cited by rule-candidate finalization facts (or legacy exception facts) that belong to a typed FINALLY node of the
    /// report's own control map. FINALLY declares block finalization, not exception handling or capture.
    /// New v4 reports keep finalization separate; legacy v1-3 reports are read without rewriting their stored contract.
    /// </summary>
    public IReadOnlyList<string> RuleCandidateFinallyEvidenceIds(RuleCandidateReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var cited = report.Candidates.SelectMany(candidate => candidate.Exceptions
                .Concat(candidate.Finalizations ?? []))
            .SelectMany(fact => fact.Citations).Select(citation => citation.EvidenceId)
            .Distinct(StringComparer.Ordinal).ToList();
        if (cited.Count == 0) return [];
        return _store.Read(state => cited
            .Where(evidenceId => IsAblSynthesisFinallyEvidence(state, report.ControlMapId, evidenceId))
            .Order(StringComparer.Ordinal).ToList());
    }
}
