using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public ProjectedCandidateReport ProjectedRuleCandidates(string snapshotId, string resultId,
        string? expectedReportId, string? includeMapId, CancellationToken cancellation,
        CodeSourceRevision? configuration, string? memberAssignmentMapId = null)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId) && expectedReportId.Length <= 256
            && !string.IsNullOrWhiteSpace(includeMapId) && includeMapId.Length <= 256,
            "Selecciona el reporte exacto y un mapa de includes.");
        var baseline = ExplorationRuleCandidates(snapshotId, resultId, new RuleCandidateLimits(),
            cancellation, configuration, memberAssignmentMapId).Report;
        Wire.Require(baseline.Id == expectedReportId, "El reporte cambió; consulta nuevamente antes de proyectar.");
        var projected = _workspace!.SuggestProjectedRuleCandidates(resultId, includeMapId!, memberAssignmentMapId, cancellation);
        Wire.Require(projected.BaseReportId == expectedReportId && projected.SnapshotId == snapshotId
            && projected.ProfileId == baseline.ProfileId && projected.Generation == baseline.Generation,
            "La proyección no corresponde al reporte seleccionado.");
        return projected;
    }
}
