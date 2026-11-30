using Rag.Core;

namespace Rag.Web;

internal sealed partial class CodeWorkbench
{
    public object ExplorationSourceDecisionHistory(string catalogId, string snapshotId,
        CodeSourceRevision configuration, int offset, int take, string? viewToken, CancellationToken cancellation)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        return new
        {
            catalogId,
            snapshotId,
            page = _workspace!.CodeDiscoverySourceDecisionHistory(catalogId, SourceId, _root!, snapshotId, configuration.Number,
                configuration.AnalysisProfileExplicit != false ? configuration.Profile.Fingerprint : null,
                offset, take, viewToken, cancellation)
        };
    }

    public object ExplorationDecisionCatalog(string catalogId, string snapshotId)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        return new
        {
            snapshotId,
            items = _workspace!.CodeDiscoveryDecisionCatalog(catalogId, SourceId, _root!, snapshotId)
        };
    }

    public object ExplorationDecisionView(string catalogId, string snapshotId, string resultId,
        CodeSourceRevision configuration, string? targetType, string? targetId)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require((targetType is null) == (targetId is null), "Selecciona el tipo y el identificador del elemento.");
        var overview = _workspace!.CodeDiscoveryDecisionOverview(catalogId, configuration.Number, SourceId,
            _root!, snapshotId, resultId, configuration.AnalysisProfileExplicit != false ? configuration.Profile.Fingerprint : null);
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        var canWrite = !_readOnlyAnalysis && status.AnalysisCurrent == true && !selected.Snapshot.IsPartial
            && _workspace.ExploreResults().Any(view => view.Current && view.Result.Id == resultId && view.Result.Analysis.Complete);
        return new
        {
            configurationRevision = configuration.Number,
            canWrite,
            overview,
            history = targetType is null ? null : _workspace.CodeDiscoveryDecisionHistory(catalogId, SourceId, _root!,
                snapshotId, resultId, targetType, targetId!)
        };
    }

    public CodeDiscoveryDecisionCommit SaveExplorationDecision(string catalogId, string snapshotId, string resultId,
        CodeSourceRevision configuration, CodeDiscoveryDecisionRequest input, CancellationToken cancellation)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis && input.SnapshotId == snapshotId && input.ResultId == resultId
            && Inspect(snapshotId).Current, "La decisión solo se puede registrar en el expediente vigente y escribible.");
        RequireConfiguredProfile(snapshotId, configuration);
        return _workspace!.RecordCodeDiscoveryDecision(catalogId, configuration.Number, SourceId, _root!, input, cancellation);
    }

    public CodeDiscoveryDecisionExport ExportExplorationDecisions(string catalogId, string snapshotId, string resultId,
        CodeSourceRevision configuration, CancellationToken cancellation)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        return _workspace!.ExportCodeDiscoveryDecisions(catalogId, SourceId, _root!, snapshotId, resultId,
            status.AnalysisCurrent == true, cancellation);
    }

    public (string State, IReadOnlyList<CodeDiscoveryFollowUp> Items) ExplorationFollowUps(string catalogId,
        CodeSourceRevision configuration)
    {
        RequireAvailable();
        if (!HasState()) return ("inventory-missing", []);
        var latest = _store!.Read(state => state.Latest.GetValueOrDefault(SourceId));
        if (latest is null) return ("inventory-missing", []);
        var selected = Inspect(latest);
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        if (status.AnalysisCurrent != true) return ("profile-changed", []);
        return ("ready", _workspace!.CurrentCodeDiscoveryFollowUps(catalogId, SourceId, _root!,
            latest, selected.Generation, configuration.Profile.Fingerprint));
    }

    public (string State, string? SnapshotId, long? Generation, bool Reset, CodeDiscoveryQueuePage? Page) ExplorationReviewQueue(
        string catalogId, CodeSourceRevision configuration, string view, string? targetType, int maxResults, int take,
        ManagedReviewQueueCursor? marker, CancellationToken cancellation)
    {
        RequireAvailable();
        if (!HasState()) return ("inventory-missing", null, null, false, null);
        var latest = _store!.Read(state => state.Latest.GetValueOrDefault(SourceId));
        if (latest is null) return ("inventory-missing", null, null, false, null);
        var selected = Inspect(latest);
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        if (status.AnalysisCurrent != true) return ("profile-changed", null, null, false, null);
        if (view == "unreviewed" && _readOnlyAnalysis) return ("read-only", null, null, false, null);
        var reset = marker?.Position is not null && (marker.SnapshotId != latest || marker.Generation != selected.Generation);
        var page = _workspace!.CodeDiscoveryReviewQueue(catalogId, SourceId, _root!, latest, selected.Generation,
            configuration.Profile.Fingerprint, view, targetType, maxResults, take, reset ? null : marker?.Position, cancellation);
        return ("ready", latest, selected.Generation, reset, page);
    }
}
