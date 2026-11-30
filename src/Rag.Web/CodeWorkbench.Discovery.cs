using Rag.Core;

namespace Rag.Web;

internal sealed partial class CodeWorkbench
{
    public object ExplorationCatalog(string snapshotId, CodeSourceRevision? configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var plans = _workspace!.ExplorePlans().Where(plan => plan.SnapshotId == snapshotId
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint && plan.Generation == selected.Generation).ToList();
        var graphs = _workspace.ExploreGraphs().Where(item => item.Current && item.Result.SnapshotId == snapshotId
            && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint && item.Result.Generation == selected.Generation)
            .ToDictionary(item => item.Result.TaskId, item => item.Result, StringComparer.Ordinal);
        var planIds = plans.Select(plan => plan.Id).ToHashSet(StringComparer.Ordinal);
        var results = _workspace.ExploreResults().Where(item => item.Current && planIds.Contains(item.Result.PlanId))
            .Select(item => item.Result).ToList();
        var available = plans.Any(plan => graphs.ContainsKey(plan.GraphTaskId));
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuration?.Profile,
            configuration is null ? null : configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null));
        return new
        {
            available,
            reason = available ? null : "No hay un mapa de exploración vigente para esta revisión/perfil. La vista no crea ni repite análisis automáticamente.",
            snapshot = new
            {
                snapshotId,
                profileId = selected.Snapshot.Profile.Fingerprint,
                selected.Generation,
                selected.Current,
                selected.Snapshot.IsPartial,
                analysisCurrent = status.AnalysisCurrent,
                staleReason = status.StaleReason
            },
            maps = new
            {
                dynamic = _workspace.DynamicMaps().Where(item => item.Current && item.Result.SnapshotId == snapshotId
                    && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint && item.Result.Generation == selected.Generation)
                    .Select(item => new { item.Result.Id, item.Result.AdapterVersion, complete = item.Result.Graph.Complete }).ToList(),
                data = _workspace.DataMaps().Where(item => item.Current && item.Result.SnapshotId == snapshotId
                    && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint && item.Result.Generation == selected.Generation)
                    .Select(item => new { item.Result.Id, item.Result.AdapterVersion, item.Result.Graph.Bindings.Count }).ToList()
            },
            plans = plans.Select(plan =>
            {
                graphs.TryGetValue(plan.GraphTaskId, out var graph);
                var planResults = results.Where(result => result.PlanId == plan.Id)
                    .OrderBy(result => result.RootPath, StringComparer.Ordinal)
                    .Select(result => new
                    {
                        result.Id,
                        result.RootPath,
                        result.CreatedUtc,
                        result.Analysis.Complete,
                        visitedNodes = result.Analysis.Visits.Count,
                        candidateArcs = result.Analysis.Arcs.Count,
                        openQuestions = result.Analysis.NeedIds.Count,
                        frontier = result.Analysis.Frontier.Count
                    }).ToList();
                return new
                {
                    plan.Id,
                    plan.Direction,
                    plan.Roots,
                    plan.DynamicMapId,
                    plan.DataMapId,
                    graph = graph is null ? null : new
                    {
                        graph.Id,
                        nodes = graph.Graph.Nodes.Count,
                        candidateEdges = graph.Graph.Edges.Count,
                        openQuestions = graph.Graph.Needs.Count
                    },
                    results = planResults
                };
            }).ToList(),
            scopeStatement = "La exploración sigue relaciones candidatas conocidas; no valida flujo de negocio o ejecución OpenEdge."
        };
    }

    public CodeDiscoveryNominalSupport ExplorationTypedNominalSupport(string snapshotId,string resultId,string targetType,string targetId,string expectedDataMapId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var review=ExplorationReview(snapshotId,resultId,null,new(),cancellation,configuration,null,true,targetType,targetId);
        Wire.Require(review.DataMapId==expectedDataMapId&&(targetType=="candidate"?review.Candidates.Count==1&&review.Candidates[0].Key==targetId:targetType=="openQuestion"&&review.OpenQuestions.Count==1&&review.OpenQuestions[0].Id==targetId),"Selecciona el objetivo exacto de esta revision.");
        return _workspace!.ReadCodeDiscoveryTypedNominalSupport(SourceId,_root!,resultId,targetType,targetId,expectedDataMapId,cancellation);
    }
    public CodeDiscoveryNominalSupport ExplorationNominalSupport(string snapshotId,string resultId,string candidateKey,string expectedDataMapId,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var review=ExplorationReview(snapshotId,resultId,null,new(),cancellation,configuration,null,true,"candidate",candidateKey);
        Wire.Require(review.DataMapId==expectedDataMapId&&review.Candidates.Count==1&&review.Candidates[0].Key==candidateKey,"Selecciona el candidato exacto de esta revision.");
        return _workspace!.ReadCodeDiscoveryNominalSupport(SourceId,_root!,resultId,candidateKey,expectedDataMapId,cancellation);
    }
    public CodeDiscoveryReviewReport ExplorationReview(string snapshotId, string resultId, string? query,
        CodeDiscoveryReviewLimits limits, CancellationToken cancellation, CodeSourceRevision? configuration, string? graphNodeId,
        bool canonicalDecisionProjection, string? focusedTargetType, string? focusedTargetId)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current, "El snapshot seleccionado no es la revisión actual de esta fuente.");
        var planIds = _workspace!.ExplorePlans().Where(plan => plan.SnapshotId == snapshotId
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint && plan.Generation == selected.Generation)
            .Select(plan => plan.Id).ToHashSet(StringComparer.Ordinal);
        var result = _workspace.ExploreResults().SingleOrDefault(item => item.Current
            && item.Result.Id == resultId && planIds.Contains(item.Result.PlanId));
        Wire.Require(result is not null, "El recorrido no pertenece a la revisión actual, o está obsoleto.");
        if (configuration is not null) RequireConfiguredProfile(snapshotId, configuration);
        return _workspace.CodeDiscoveryReview(SourceId, _root!, resultId, query, limits, cancellation, graphNodeId,
            canonicalDecisionProjection, focusedTargetType, focusedTargetId);
    }
}
