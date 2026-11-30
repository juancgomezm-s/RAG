namespace Rag.Core;

public sealed record CodeDiscoveryFollowUp(string SnapshotId, string ResultId, string TargetType, string TargetId,
    string TargetLabel, string Outcome, string Reason, string DeclaredAuthor, DateTimeOffset AtUtc);

public sealed partial class Workspace
{
    public IReadOnlyList<CodeDiscoveryFollowUp> CurrentCodeDiscoveryFollowUps(string catalogId, string sourceId,
        string root, string snapshotId, long generation, string profileId) => _store.Read(state =>
    {
        var snapshot = RequireAblSnapshot(state, sourceId, root, snapshotId);
        Wire.Require(state.Latest.GetValueOrDefault(sourceId) == snapshotId
            && state.SourceGenerations.GetValueOrDefault(sourceId) == generation && snapshot.Profile.Fingerprint == profileId,
            "La revisión cambió mientras se consultaba el seguimiento.");
        var current = state.ExploreResults.Values.Where(result => state.Tasks[result.TaskId].SnapshotId == snapshotId
                && state.Tasks[result.TaskId].Generation == generation && CurrentExploreResult(state, result))
            .Select(result => result.Id).ToHashSet(StringComparer.Ordinal);
        return (IReadOnlyList<CodeDiscoveryFollowUp>)DecisionEvents(state, catalogId, sourceId, snapshotId)
            .Where(item => item.Generation == generation && current.Contains(item.ResultId)
                && item.Outcome is "NeedsEvidence" or "Open")
            .Select(item => new CodeDiscoveryFollowUp(item.SnapshotId, item.ResultId, item.TargetType, item.TargetId,
                item.TargetLabel, item.Outcome, item.Reason, item.DeclaredAuthor, item.AtUtc)).ToList();
    });
}
