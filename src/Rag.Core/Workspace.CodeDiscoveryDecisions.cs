namespace Rag.Core;

public sealed partial class Workspace
{
    public CodeDiscoverySourceHistoryPage CodeDiscoverySourceDecisionHistory(string catalogId, string sourceId,
        string root, string anchorSnapshotId, int catalogRevision, string? configuredProfileId, int offset, int take,
        string? viewToken, CancellationToken cancellation)
    {
        Wire.Text(catalogId, "identificador de catálogo");
        Wire.Text(sourceId, "identificador de fuente");
        Wire.Require(offset is >= 0 and <= 100000 && take is >= 1 and <= 100,
            "Tramo del historial fuera de rango.");
        Wire.Require((viewToken is null && offset == 0) || viewToken is { Length: 64 },
            "Abre el primer tramo del historial para obtener la vista de continuación.");
        var fullRoot = Paths.Full(root);
        return _store.Read(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            _ = RequireAblSnapshot(state, sourceId, fullRoot, anchorSnapshotId);
            var token = Wire.Hash(Wire.Encode(new { catalogId, sourceId, anchorSnapshotId, catalogRevision, state.Revision }));
            var reset = viewToken is not null && viewToken != token;
            var start = reset ? 0 : offset;
            var rows = (state.CodeDiscoveryDecisions?.Values.AsEnumerable() ?? [])
                .Select(log => log.Events[^1])
                .Where(item => item.CatalogId == catalogId && item.SourceId == sourceId
                    && state.Snapshots.TryGetValue(item.SnapshotId, out var snapshot) && snapshot.Root == fullRoot)
                .OrderByDescending(item => item.AtUtc).ThenBy(item => item.SnapshotId, StringComparer.Ordinal)
                .ThenBy(item => item.ResultId, StringComparer.Ordinal).ThenBy(item => item.TargetType, StringComparer.Ordinal)
                .ThenBy(item => item.TargetId, StringComparer.Ordinal)
                .Skip(start).Take(take + 1).ToList();
            var hasMore = rows.Count > take;
            var items = rows.Take(take).Select(item => new CodeDiscoverySourceHistoryItem(item.SnapshotId,
                item.ProfileId, item.Generation, item.ResultId, item.TargetType, item.TargetId, item.TargetLabel,
                item.Revision, item.Outcome, item.AtUtc, item.DeclaredAuthor, item.Reason, item.EvidenceIds.ToList(),
                state.Snapshots[item.SnapshotId].Profile.Name,
                DecisionAnalysisStatus(state, state.Snapshots[item.SnapshotId], item.ResultId, configuredProfileId))).ToList();
            return new CodeDiscoverySourceHistoryPage(items, start, take, hasMore,
                hasMore ? start + items.Count : null, token, reset);
        });
    }

    public CodeDiscoveryDecisionHistory CodeDiscoveryDecisionHistory(string catalogId, string sourceId,
        string root, string snapshotId, string resultId, string targetType, string targetId) => _store.Read(state =>
    {
        RequireDecisionScope(state, catalogId, sourceId, root, snapshotId, resultId);
        ValidateDecisionTargetType(targetType);
        Wire.Text(targetId, "identificador del target");
        var id = WorkspaceStore.DecisionLogId(catalogId, sourceId, snapshotId, resultId, targetType, targetId);
        var events = state.CodeDiscoveryDecisions?.GetValueOrDefault(id)?.Events.ToList() ?? [];
        return new CodeDiscoveryDecisionHistory(targetType, targetId, events.Count, events);
    });

    public CodeDiscoveryDecisionOverview CodeDiscoveryDecisionOverview(string catalogId, int catalogRevision,
        string sourceId, string root, string snapshotId, string resultId, string? configuredProfileId) => _store.Read(state =>
    {
        RequireDecisionScope(state, catalogId, sourceId, root, snapshotId, resultId);
        Wire.Require(catalogRevision >= 1, "Revisión del catálogo no válida.");
        var result = state.ExploreResults[resultId];
        var generation = state.Tasks[result.TaskId].Generation;
        var snapshot = state.Snapshots[snapshotId];
        var items = DecisionEvents(state, catalogId, sourceId, snapshotId)
            .Where(item => item.ResultId == resultId).ToList();
        return new CodeDiscoveryDecisionOverview(catalogId, catalogRevision, sourceId, snapshotId,
            snapshot.Profile.Fingerprint, generation, resultId, items, snapshot.Profile.Name,
            DecisionAnalysisStatus(state, snapshot, resultId, configuredProfileId));
    });

    private static string DecisionAnalysisStatus(WorkspaceState state, Snapshot snapshot, string resultId, string? configuredProfileId)
    {
        if (state.Latest.GetValueOrDefault(snapshot.SourceId) != snapshot.Id) return "historical-inventory";
        if (snapshot.Profile.Fingerprint != configuredProfileId) return "historical-profile";
        return CurrentExploreResult(state, state.ExploreResults[resultId]) ? "current" : "historical-result";
    }

    public IReadOnlyList<CodeDiscoveryDecisionCatalogItem> CodeDiscoveryDecisionCatalog(string catalogId,
        string sourceId, string root, string snapshotId) => _store.Read(state =>
    {
        Wire.Text(catalogId, "identificador de catálogo");
        var snapshot = RequireAblSnapshot(state, sourceId, root, snapshotId);
        var rows = new List<CodeDiscoveryDecisionCatalogItem>();
        foreach (var latest in DecisionEvents(state, catalogId, sourceId, snapshotId))
        {
            rows.Add(new(snapshotId, snapshot.Profile.Fingerprint, latest.Generation, latest.ResultId,
                latest.TargetType, latest.TargetId, latest.TargetLabel, latest.Revision, latest.Outcome, latest.AtUtc, latest.DeclaredAuthor));
        }
        return (IReadOnlyList<CodeDiscoveryDecisionCatalogItem>)rows.OrderBy(row => row.ResultId, StringComparer.Ordinal)
            .ThenBy(row => row.TargetType, StringComparer.Ordinal).ThenBy(row => row.TargetId, StringComparer.Ordinal).ToList();
    });

    public CodeDiscoveryDecisionCommit RecordCodeDiscoveryDecision(string catalogId, int catalogRevision,
        string sourceId, string root, CodeDiscoveryDecisionRequest request, CancellationToken cancellation = default)
    {
        ValidateDecisionRequest(catalogId, catalogRevision, sourceId, request);
        cancellation.ThrowIfCancellationRequested();
        var hash = Wire.Hash(Wire.Encode(request));
        var target = _store.Read(state =>
        {
            RequireDecisionScope(state, catalogId, sourceId, root, request.SnapshotId, request.ResultId);
            var replay = Replay(state);
            return replay is not null ? (Label: (string?)null, Replay: replay)
                : (Label: VerifyTarget(state), Replay: (CodeDiscoveryDecisionCommit?)null);
        });
        if (target.Replay is not null) return target.Replay;
        if (request.EvidenceIds.Count > 0)
        {
            var verified = ReadAblEvidenceBatch(sourceId, root, request.SnapshotId, request.EvidenceIds, cancellation);
            Wire.Require(verified.Count == request.EvidenceIds.Count, "No se verificaron todas las evidencias elegidas.");
        }
        return _store.Update(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            RequireDecisionScope(state, catalogId, sourceId, root, request.SnapshotId, request.ResultId);
            var replay = Replay(state);
            if (replay is not null) return replay;
            _ = RequireCurrentDecisionResult(state, request);
            var key = WorkspaceStore.DecisionLogId(catalogId, sourceId, request.SnapshotId, request.ResultId,
                request.TargetType, request.TargetId);
            var logs = state.CodeDiscoveryDecisions ??= new(StringComparer.Ordinal);
            logs.TryGetValue(key, out var log);
            var currentRevision = log?.Events.Count ?? 0;
            Wire.Require(request.ExpectedRevision == currentRevision, "Cambió la decisión de este target. Actualiza el expediente.");
            Wire.Require(log is null || log.Events.Count < 10000, "El historial de este target alcanzó su límite.");
            var item = new CodeDiscoveryDecisionEvent(currentRevision + 1, request.OperationId, hash, Now,
                catalogId, catalogRevision, sourceId, request.SnapshotId, request.ProfileId,
                request.Generation, request.ResultId, request.TargetType, request.TargetId,
                target.Label!, request.Outcome, request.Reason, request.DeclaredAuthor, request.EvidenceIds.ToList());
            if (log is null) logs.Add(key, new(key, [item]));
            else log.Events.Add(item);
            return new CodeDiscoveryDecisionCommit(item.Revision, item, false);
        }, commit => !commit.AlreadyApplied);

        CodeDiscoveryDecisionCommit? Replay(WorkspaceState state)
        {
            foreach (var log in state.CodeDiscoveryDecisions?.Values.AsEnumerable() ?? [])
            {
                var prior = log.Events.SingleOrDefault(item => item.OperationId == request.OperationId);
                if (prior is null) continue;
                Wire.Require(prior.RequestSha256 == hash, "El identificador de operación ya se usó con otros datos.");
                return new(log.Events.Count, prior, true);
            }
            return null;
        }

        string VerifyTarget(WorkspaceState state)
        {
            var result = RequireCurrentDecisionResult(state, request);
            var snapshot = state.Snapshots[request.SnapshotId];
            var graph = state.ExploreGraphs[result.GraphId];
            string label;
            List<string> references;
            if (request.TargetType == "candidate")
            {
                var candidates = HypothesisSuggestionBuilder.Build(state, result, CodeDiscoveryReviewLimits.DecisionSuggestions, cancellation);
                var candidate = candidates.Items.SingleOrDefault(item => item.Key == request.TargetId);
                Wire.Require(candidate is not null, "El candidato no pertenece al expediente vigente.");
                label = candidate.Proposal.Concept;
                references = candidate.Proposal.Aspects.SelectMany(aspect => aspect.EvidenceIds).Distinct(StringComparer.Ordinal).ToList();
            }
            else
            {
                var question = graph.Graph.Needs.SingleOrDefault(need => need.Id == request.TargetId);
                Wire.Require(question is not null && result.Analysis.NeedIds.Contains(question.Id),
                    "La pregunta no pertenece al expediente vigente.");
                label = question.Code;
                references = question.SourceEvidenceIds.ToList();
            }
            if (request.EvidenceIds.Count > 0)
            {
                var anchors = ReadableExtractedAnchorMap(state, snapshot, graph.Generation, references)
                    .Values.SelectMany(ids => ids).ToHashSet(StringComparer.Ordinal);
                Wire.Require(request.EvidenceIds.All(anchors.Contains), "Alguna cita elegida no pertenece a este elemento.");
            }
            return label;
        }
    }

    private static IEnumerable<CodeDiscoveryDecisionEvent> DecisionEvents(WorkspaceState state, string catalogId,
        string sourceId, string snapshotId) => (state.CodeDiscoveryDecisions?.Values.AsEnumerable() ?? [])
        .Select(log => log.Events[^1])
        .Where(item => item.CatalogId == catalogId && item.SourceId == sourceId && item.SnapshotId == snapshotId);

    private static AblExploreResult RequireCurrentDecisionResult(WorkspaceState state, CodeDiscoveryDecisionRequest request)
    {
        var result = RequireExploreResult(state, request.ResultId);
        var snapshot = state.Snapshots[request.SnapshotId];
        Wire.Require(state.Latest.GetValueOrDefault(request.SourceId) == request.SnapshotId
            && state.SourceGenerations.GetValueOrDefault(request.SourceId) == request.Generation
            && snapshot.Profile.Fingerprint == request.ProfileId && !snapshot.IsPartial && result.Analysis.Complete,
            "La decisión requiere un expediente completo y vigente de la revisión y perfil indicados.");
        return result;
    }

    private static void RequireDecisionScope(WorkspaceState state, string catalogId, string sourceId,
        string root, string snapshotId, string resultId)
    {
        Wire.Text(catalogId, "identificador de catálogo");
        RequireAblSnapshot(state, sourceId, root, snapshotId);
        Wire.Require(state.ExploreResults.TryGetValue(resultId, out var result)
            && result.TaskId.Length > 0 && state.Tasks.TryGetValue(result.TaskId, out var task)
            && task.SnapshotId == snapshotId, "Resultado ajeno a esta revisión.");
    }

    private static void ValidateDecisionTargetType(string targetType) =>
        Wire.Require(targetType is "candidate" or "openQuestion", "Tipo de target no admitido.");

    private static void ValidateDecisionRequest(string catalogId, int catalogRevision, string sourceId,
        CodeDiscoveryDecisionRequest request)
    {
        Wire.Text(catalogId, "identificador de catálogo"); Wire.Text(sourceId, "identificador de fuente");
        Wire.Require(request is not null && request.OperationId != Guid.Empty && request.ExpectedRevision is >= 0 and < 10000
            && request.CatalogId == catalogId && request.CatalogRevision == catalogRevision && catalogRevision >= 1
            && request.SourceId == sourceId && request.Generation > 0, "La solicitud no coincide con el ámbito administrado estampado.");
        ValidateDecisionTargetType(request.TargetType); Wire.Text(request.SnapshotId, "identificador de snapshot");
        Wire.Text(request.ProfileId, "perfil"); Wire.Text(request.ResultId, "resultado"); Wire.Text(request.TargetId, "target");
        Wire.Require(request.TargetType == "candidate" ? request.Outcome is "Supported" or "Rejected" or "NeedsEvidence"
            : request.Outcome is "Resolved" or "Open" or "NeedsEvidence", "Outcome no válido para el target.");
        Wire.Require(WorkspaceStore.ValidCodeDiscoveryDecisionText(request.Reason, request.DeclaredAuthor)
            && request.EvidenceIds is { Count: <= 100 } && request.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == request.EvidenceIds.Count,
            "Motivo, autor declarado o evidencias inválidos.");
        Wire.Require(request.TargetType != "candidate" || request.Outcome != "Supported" || request.EvidenceIds.Count > 0,
            "Un candidato apoyado requiere evidencia elegida.");
        Wire.Require(request.TargetType != "openQuestion" || request.Outcome != "Resolved" || request.EvidenceIds.Count > 0,
            "Una pregunta resuelta requiere evidencia elegida.");
    }
}
