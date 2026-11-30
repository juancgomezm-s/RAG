namespace Rag.Core;

public sealed partial class Workspace
{
    public CodeDiscoveryQueuePage CodeDiscoveryReviewQueue(string catalogId, string sourceId, string root,
        string snapshotId, long generation, string profileId, string view, string? targetType,
        int maxResults, int take, CodeDiscoveryQueueCursor? cursor = null, CancellationToken cancellation = default)
    {
        Wire.Text(catalogId, "identificador de catálogo");
        Wire.Text(sourceId, "identificador de fuente");
        Wire.Text(root, "raíz de la fuente");
        Wire.Text(snapshotId, "identificador de snapshot");
        Wire.Text(profileId, "perfil");
        Wire.Require(view is "unreviewed" or "follow-up" or "reviewed", "Vista de cola no admitida.");
        Wire.Require(targetType is null or "candidate" or "openQuestion", "Tipo de target no admitido.");
        Wire.Require(maxResults is >= 1 and <= 1000 && take is >= 1 and <= 1000,
            "Presupuesto o tamaño de página fuera de rango.");
        Wire.Require(cursor is null || (cursor.AfterTargetType is null) == (cursor.AfterTargetId is null),
            "El cursor requiere tipo e identificador juntos.");
        if (cursor is not null) Wire.Text(cursor.AfterResultId, "resultado del cursor");
        cancellation.ThrowIfCancellationRequested();

        return _store.Read(state =>
        {
            var snapshot = RequireAblSnapshot(state, sourceId, root, snapshotId);
            var inScope = state.Latest.GetValueOrDefault(sourceId) == snapshotId
                && state.SourceGenerations.GetValueOrDefault(sourceId) == generation
                && snapshot.Profile.Fingerprint == profileId;
            Wire.Require(inScope, "La revisión cambió mientras se consultaba la cola.");

            var results = state.ExploreResults.Values
                .Where(result => state.Tasks.TryGetValue(result.TaskId, out var task)
                    && task.SnapshotId == snapshotId && task.Generation == generation)
                .OrderBy(result => result.Id, StringComparer.Ordinal).ToList();
            if (cursor is not null)
                results = results.Where(result => cursor.AfterTargetType is null
                    ? StringComparer.Ordinal.Compare(result.Id, cursor.AfterResultId) > 0
                    : StringComparer.Ordinal.Compare(result.Id, cursor.AfterResultId) >= 0).ToList();

            var latestEvents = (state.CodeDiscoveryDecisions?.Values.AsEnumerable() ?? [])
                .Select(log => log.Events[^1])
                .Where(item => item.CatalogId == catalogId && item.SourceId == sourceId && item.SnapshotId == snapshotId
                    && item.Generation == generation && item.ProfileId == profileId)
                .ToDictionary(item => (item.ResultId, item.TargetType, item.TargetId));

            var items = new List<CodeDiscoveryQueueItem>();
            var examined = 0;
            var partial = false;
            var hasMore = false;
            CodeDiscoveryQueueCursor? next = null;
            foreach (var result in results)
            {
                cancellation.ThrowIfCancellationRequested();
                if (examined == maxResults)
                {
                    hasMore = true;
                    partial = true;
                    break;
                }
                examined++;
                if (snapshot.IsPartial || !result.Analysis.Complete || !CurrentExploreResult(state, result))
                {
                    partial = true;
                    next = new(result.Id, null, null);
                    continue;
                }

                var targets = new List<(string Type, string Id, string Label)>();
                var graph = state.ExploreGraphs[result.GraphId];
                var questionIds = result.Analysis.NeedIds.ToHashSet(StringComparer.Ordinal);
                targets.AddRange(graph.Graph.Needs.Where(need => questionIds.Contains(need.Id))
                    .Select(need => ("openQuestion", need.Id, need.Code)));
                if (targetType != "openQuestion")
                {
                    var suggestion = HypothesisSuggestionBuilder.Build(state, result,
                        CodeDiscoveryReviewLimits.DecisionSuggestions, cancellation);
                    partial |= !suggestion.Complete;
                    targets.AddRange(suggestion.Items.Select(item => ("candidate", item.Key, item.Proposal.Concept)));
                }
                targets = targets.Where(target => targetType is null || target.Type == targetType)
                    .OrderBy(target => target.Type, StringComparer.Ordinal).ThenBy(target => target.Id, StringComparer.Ordinal).ToList();

                foreach (var target in targets)
                {
                    if (cursor is { AfterTargetType: not null } && result.Id == cursor.AfterResultId
                        && CompareTarget(target.Type, target.Id, cursor.AfterTargetType, cursor.AfterTargetId!) <= 0) continue;
                    latestEvents.TryGetValue((result.Id, target.Type, target.Id), out var decision);
                    var included = view switch
                    {
                        "unreviewed" => decision is null,
                        "follow-up" => decision?.Outcome is "Open" or "NeedsEvidence",
                        "reviewed" => decision?.Outcome is "Supported" or "Resolved" or "Rejected",
                        _ => false
                    };
                    if (!included) continue;
                    if (items.Count == take)
                    {
                        hasMore = true;
                        break;
                    }
                    items.Add(new(result.Id, result.RootPath, target.Type, target.Id, target.Label,
                        decision?.Outcome, decision?.DeclaredAuthor, decision?.Reason));
                    next = new(result.Id, target.Type, target.Id);
                }
                if (hasMore) break;
                next = new(result.Id, null, null);
            }
            if (!hasMore && results.Count > examined)
            {
                hasMore = true;
                partial = true;
                if (examined > 0) next = new(results[examined - 1].Id, null, null);
            }
            return new CodeDiscoveryQueuePage(items, examined, hasMore, next, partial);
        });
    }

    private static int CompareTarget(string leftType, string leftId, string rightType, string rightId)
    {
        var type = StringComparer.Ordinal.Compare(leftType, rightType);
        return type != 0 ? type : StringComparer.Ordinal.Compare(leftId, rightId);
    }
}
