namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateCodeDiscoveryDecisions(WorkspaceState state)
    {
        if (state.CodeDiscoveryDecisions is null) return;
        var operations = new HashSet<Guid>();
        foreach (var (id, log) in state.CodeDiscoveryDecisions)
        {
            Wire.Require(log is not null && id == log.Id && log.Events is { Count: > 0 and <= 10000 },
                "Historial de decisiones inválido.");
            var first = log.Events[0];
            Wire.Require(id == DecisionLogId(first.CatalogId, first.SourceId, first.SnapshotId, first.ResultId,
                    first.TargetType, first.TargetId), "Clave de historial de decisiones inválida.");
            for (var i = 0; i < log.Events.Count; i++)
            {
                var item = log.Events[i];
                Wire.Require(item is not null && item.Revision == i + 1 && item.OperationId != Guid.Empty
                    && operations.Add(item.OperationId) && item.AtUtc != default && item.CatalogId.Length is >= 1 and <= 64
                    && item.CatalogRevision >= 1 && state.Snapshots.TryGetValue(item.SnapshotId, out var snapshot)
                    && snapshot.SourceId == item.SourceId && snapshot.Profile.Fingerprint == item.ProfileId
                    && item.Generation > 0 && item.Generation <= state.SourceGenerations.GetValueOrDefault(item.SourceId)
                    && state.ExploreResults.TryGetValue(item.ResultId, out var result) && result.TaskId.Length > 0
                    && state.Tasks.TryGetValue(result.TaskId, out var task) && task.SnapshotId == item.SnapshotId
                    && task.ProfileId == item.ProfileId && task.Generation == item.Generation
                    && item.TargetType is "candidate" or "openQuestion"
                    && item.TargetLabel is { Length: >= 1 and <= 500 }
                    && (item.TargetType == "candidate" ? item.Outcome is "Supported" or "Rejected" or "NeedsEvidence"
                        : item.Outcome is "Resolved" or "Open" or "NeedsEvidence")
                    && ValidCodeDiscoveryDecisionText(item.Reason, item.DeclaredAuthor)
                    && item.EvidenceIds is not null && item.EvidenceIds.Count <= 100
                    && item.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == item.EvidenceIds.Count
                    && item.EvidenceIds.All(eid => state.Evidence.TryGetValue(eid, out var evidence)
                        && evidence.SnapshotId == item.SnapshotId && evidence.SourceId == item.SourceId
                        && evidence.Generation == item.Generation && evidence.ProfileId == item.ProfileId
                        && evidence.Support == Support.Extraido),
                    "Evento de decisión sin procedencia, target o evidencias coherentes.");
                Wire.Require(item.TargetType != "candidate" || item.Outcome != "Supported" || item.EvidenceIds.Count > 0,
                    "Un candidato apoyado requiere evidencia seleccionada.");
                Wire.Require(item.TargetType != "openQuestion" || item.Outcome != "Resolved" || item.EvidenceIds.Count > 0,
                    "Una pregunta resuelta requiere evidencia seleccionada.");
                var request = new CodeDiscoveryDecisionRequest(i, item.OperationId, item.CatalogId, item.CatalogRevision,
                    item.SourceId, item.SnapshotId, item.ProfileId, item.Generation, item.ResultId, item.TargetType,
                    item.TargetId, item.Outcome, item.Reason, item.DeclaredAuthor, item.EvidenceIds);
                Wire.Require(item.RequestSha256 == Wire.Hash(Wire.Encode(request)), "Huella de solicitud de decisión inválida.");
                if (i > 0)
                    Wire.Require(item.CatalogId == first.CatalogId && item.SourceId == first.SourceId
                        && item.SnapshotId == first.SnapshotId && item.ProfileId == first.ProfileId
                        && item.Generation == first.Generation && item.ResultId == first.ResultId
                        && item.TargetType == first.TargetType && item.TargetId == first.TargetId,
                        "El historial mezcla targets o revisiones.");
            }
        }
    }

    internal static string DecisionLogId(string catalogId, string sourceId, string snapshotId,
        string resultId, string targetType, string targetId) =>
        Wire.Id("code-discovery-decision/1", catalogId, sourceId, snapshotId, resultId, targetType, targetId);

    internal static bool ValidCodeDiscoveryDecisionText(string? reason, string? author) =>
        reason is { Length: >= 1 and <= 2000 } && reason == reason.Trim()
        && !reason.Any(ch => char.IsControl(ch) && ch is not ('\r' or '\n' or '\t'))
        && author is { Length: >= 1 and <= 120 } && author == author.Trim() && !author.Any(char.IsControl);
}
