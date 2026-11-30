namespace Rag.Core;

public sealed record CodeDiscoveryDecisionExport(string Format, string Sha256, string Payload);
public sealed record CodeDiscoveryDecisionExportCitation(string Id, string UnitPath, string SourceSha256,
    EvidenceLocation Location);

public sealed partial class Workspace
{
    public CodeDiscoveryDecisionExport ExportCodeDiscoveryDecisions(string catalogId, string sourceId,
        string root, string snapshotId, string resultId, bool configurationCurrent,
        CancellationToken cancellation = default) => _store.Read(state =>
    {
        cancellation.ThrowIfCancellationRequested();
        RequireDecisionScope(state, catalogId, sourceId, root, snapshotId, resultId);
        var events = (state.CodeDiscoveryDecisions?.Values.AsEnumerable() ?? [])
            .Where(log => log.Events[0].CatalogId == catalogId && log.Events[0].SourceId == sourceId
                && log.Events[0].SnapshotId == snapshotId && log.Events[0].ResultId == resultId)
            .SelectMany(log => log.Events).Take(2001).ToList();
        Wire.Require(events.Count is > 0 and <= 2000,
            "El expediente debe tener entre 1 y 2000 decisiones para descargar el registro completo.");
        var evidenceIds = events.SelectMany(item => item.EvidenceIds).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).Take(1001).ToList();
        Wire.Require(evidenceIds.Count <= 1000, "El expediente supera el máximo de 1000 referencias para una descarga completa.");
        var citations = evidenceIds.Select(id =>
        {
            var entry = state.Evidence[id];
            return new CodeDiscoveryDecisionExportCitation(id, entry.UnitPath, entry.SourceSha256, entry.Location);
        }).ToList();
        var result = state.ExploreResults[resultId];
        var snapshot = state.Snapshots[snapshotId];
        var body = Wire.Encode(new
        {
            catalogId,
            sourceId,
            snapshotId,
            profileId = snapshot.Profile.Fingerprint,
            generation = state.Tasks[result.TaskId].Generation,
            resultId,
            analysisResultCurrent = configurationCurrent && CurrentExploreResult(state, result),
            evidenceMode = "StoredReferences",
            decisions = events.OrderBy(item => item.TargetType, StringComparer.Ordinal)
                .ThenBy(item => item.TargetId, StringComparer.Ordinal).ThenBy(item => item.Revision).ToList(),
            citations
        });
        cancellation.ThrowIfCancellationRequested();
        return new CodeDiscoveryDecisionExport("rag-code-review/1", Wire.Hash(body), body);
    });
}
