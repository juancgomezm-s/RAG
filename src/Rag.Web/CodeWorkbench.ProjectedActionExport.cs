using Rag.Core;

namespace Rag.Web;

internal sealed record CodeProjectedActionPackage(string Format, string ReportId, string ActionId,
    AblProjectedSimpleActionsReport Report, AblProjectedSimpleAction Action, int RequestedCitations,
    int MaxCitations, int MaxCitationBytes, long SelectedCitationBytes, int NonPhysicalSegments,
    List<AblEvidenceExcerpt> Citations, List<CodeOwnMemberEvidenceOmission> Omissions,
    bool EvidenceReadComplete, bool TextDecodedComplete, bool EffectiveContextVerified, bool RuntimeVerified, string Notice);
internal sealed record CodeProjectedActionBatchPackage(string Format, string ReportId, List<string> ActionIds,
    AblProjectedSimpleActionsReport Report, List<AblProjectedSimpleAction> Actions, int RequestedCitations,
    int MaxCitations, int MaxCitationBytes, long SelectedCitationBytes, int NonPhysicalSegments,
    List<AblEvidenceExcerpt> Citations, List<CodeOwnMemberEvidenceOmission> Omissions,
    bool EvidenceReadComplete, bool TextDecodedComplete, bool EffectiveContextVerified, bool RuntimeVerified, string Notice);

internal sealed partial class CodeWorkbench
{
    public CodeProjectedActionBatchPackage ExportProjectedActions(string snapshotId, long generation, string mapId, string rootPath,
        string? expectedReportId, string? actionIds, int maxCitations, int maxCitationBytes, CodeSourceRevision? configuration, CancellationToken cancellation, string? analysisVersion=null)
    {
        Wire.Require(expectedReportId is { Length: 64 } && actionIds is { Length: > 0 and <= 3249 }, "Selecciona el informe y las acciones exactas.");
        Wire.Require(maxCitations is >= 1 and <= 500 && maxCitationBytes is >= 1 and <= 262144, "Presupuesto de citas fuera de límites.");
        var ids = actionIds.Split(',');
        Wire.Require(ids.Length is >= 1 and <= 50 && ids.All(id => id.Length == 64 && id.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length, "La selección debe contener de 1 a 50 identificadores distintos.");
        var report = ProjectedSimpleActions(snapshotId, generation, mapId, rootPath, configuration, cancellation, analysisVersion);
        Wire.Require(report.Id == expectedReportId && report.ScanComplete, "El informe cambió o está bloqueado.");
        var lookup = report.Actions.ToDictionary(a => a.Id, StringComparer.Ordinal);
        Wire.Require(ids.All(lookup.ContainsKey), "Una acción no pertenece al informe seleccionado.");
        var actions = ids.Select(id => lookup[id]).ToList(); var evidenceIds = new HashSet<string>(StringComparer.Ordinal); var nonPhysical = 0;
        foreach (var origin in actions.SelectMany(a => a.StatementOrigins.Concat(a.Guards.SelectMany(g => g.Origins))))
        {
            cancellation.ThrowIfCancellationRequested();
            if (origin.SourceUnitPath is not null && origin.SourceByteOffset is not null && origin.SourceEvidenceId is { } id) evidenceIds.Add(id);
            else nonPhysical++;
        }
        var records = _workspace!.Evidence().Where(e => evidenceIds.Contains(e.Id)).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var selected = new List<string>(); var omitted = new List<CodeOwnMemberEvidenceOmission>(); long bytes = 0;
        foreach (var id in evidenceIds.Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(records.TryGetValue(id, out var record) && record.SnapshotId == snapshotId && record.ProfileId == report.ProfileId && record.Generation == generation,
                "La cita no pertenece al contexto de las acciones.");
            var size = record.Location.ByteLength;
            var reason = size is <= 0 or > 8192 ? "PhysicalRangePreviewLimit" : selected.Count >= maxCitations ? "CitationCountBudget" : bytes + size > maxCitationBytes ? "CitationByteBudget" : null;
            if (reason is not null) { omitted.Add(new(id, reason)); continue; } selected.Add(id); bytes += size;
        }
        var citations = _workspace.ReadAblEvidenceBatch(SourceId, _root!, snapshotId, selected, cancellation).ToList();
        Wire.Require(ProjectedSimpleActions(snapshotId, generation, mapId, rootPath, configuration, cancellation, analysisVersion).Id == report.Id,
            "El contexto cambió durante la exportación.");
        return new("abl-projected-actions-evidence/1", report.Id, ids.ToList(), report, actions, evidenceIds.Count, maxCitations,
            maxCitationBytes, bytes, nonPhysical, citations, omitted, omitted.Count == 0, citations.All(c => c.Text is not null), false, false,
            "Citas físicas contenedoras deduplicadas y verificadas al leer; segmentos generados o sin origen físico no son citas. La cobertura de citas no prueba semántica, contexto efectivo ni ejecución; no hay instantánea atómica de archivos externos.");
    }
    public CodeProjectedActionPackage ExportProjectedAction(string snapshotId, long generation, string mapId, string rootPath,
        string? expectedReportId, string? actionId, int maxCitations, int maxCitationBytes, CodeSourceRevision? configuration, CancellationToken cancellation, string? analysisVersion=null)
    {
        Wire.Require(expectedReportId is { Length: 64 } && actionId is { Length: 64 }, "Selecciona el informe y la acción exactos.");
        Wire.Require(maxCitations is >= 1 and <= 500 && maxCitationBytes is >= 1 and <= 262144, "Presupuesto de citas fuera de límites.");
        var report = ProjectedSimpleActions(snapshotId, generation, mapId, rootPath, configuration, cancellation, analysisVersion);
        Wire.Require(report.Id == expectedReportId && report.ScanComplete, "El informe cambió o está bloqueado.");
        var action = report.Actions.SingleOrDefault(x => x.Id == actionId);
        Wire.Require(action is not null, "La acción no pertenece al informe seleccionado.");
        var ids = new HashSet<string>(StringComparer.Ordinal); var nonPhysical = 0;
        foreach (var origin in action.StatementOrigins.Concat(action.Guards.SelectMany(g => g.Origins)))
        {
            cancellation.ThrowIfCancellationRequested();
            if (origin.SourceUnitPath is not null && origin.SourceByteOffset is not null && origin.SourceEvidenceId is { } id) ids.Add(id);
            else nonPhysical++;
        }
        var records = _workspace!.Evidence().Where(e => ids.Contains(e.Id)).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var selected = new List<string>(); var omitted = new List<CodeOwnMemberEvidenceOmission>(); long bytes = 0;
        foreach (var id in ids.Order(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(records.TryGetValue(id, out var record) && record.SnapshotId == snapshotId && record.ProfileId == report.ProfileId && record.Generation == generation,
                "La cita no pertenece al contexto de la acción.");
            var size = record.Location.ByteLength;
            var reason = size is <= 0 or > 8192 ? "PhysicalRangePreviewLimit" : selected.Count >= maxCitations ? "CitationCountBudget" : bytes + size > maxCitationBytes ? "CitationByteBudget" : null;
            if (reason is not null) { omitted.Add(new(id, reason)); continue; } selected.Add(id); bytes += size;
        }
        var citations = _workspace.ReadAblEvidenceBatch(SourceId, _root!, snapshotId, selected, cancellation).ToList();
        Wire.Require(ProjectedSimpleActions(snapshotId, generation, mapId, rootPath, configuration, cancellation, analysisVersion).Id == report.Id,
            "El contexto cambió durante la exportación.");
        return new("abl-projected-action-evidence/1", report.Id, action.Id, report, action, ids.Count, maxCitations,
            maxCitationBytes, bytes, nonPhysical, citations, omitted, omitted.Count == 0,
            citations.All(c => c.Text is not null), false, false,
            "Citas físicas contenedoras verificadas al leer; segmentos generados o sin origen físico no son citas. La cobertura de citas no prueba semántica, contexto efectivo ni ejecución; no hay instantánea atómica de archivos externos.");
    }
}
