using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object AuditExplorationRuleCandidate(string snapshotId, string resultId, string? expectedReportId,
        string? candidateKey, RuleCandidateLimits limits, int offset, int take, CancellationToken cancellation,
        CodeSourceRevision? configuration, string? memberAssignmentMapId = null)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId) && expectedReportId.Length <= 256
            && !string.IsNullOrWhiteSpace(candidateKey) && candidateKey.Length <= 256, "Selecciona reporte y candidato exactos.");
        var view = ExplorationRuleCandidates(snapshotId, resultId, limits, cancellation, configuration, memberAssignmentMapId);
        Wire.Require(view.Report.Id == expectedReportId, "El reporte cambió; vuelve a consultarlo antes de auditar.");
        var candidate = view.Report.Candidates.SingleOrDefault(c => c.Key == candidateKey);
        Wire.Require(candidate is not null, "El candidato no pertenece al reporte seleccionado.");
        var anchor = candidate.Action.Citations.FirstOrDefault(c => c.UnitPath == candidate.UnitPath);
        Wire.Require(anchor is not null, "El candidato no tiene ubicación de acción citable.");
        var audit = _workspace!.AuditControlContext(view.Report.ControlMapId, candidate.UnitPath, anchor.ByteOffset,
            offset, take, limits.MaxParents, cancellation);
        return new { reportId = view.Report.Id, candidateKey = candidate.Key, anchorEvidenceId = anchor.EvidenceId, audit };
    }
}
