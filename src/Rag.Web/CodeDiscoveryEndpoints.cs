using Rag.Core;

namespace Rag.Web;

internal static class CodeDiscoveryEndpoints
{
    public static void Map(RouteGroupBuilder group,
        Func<HttpContext, Func<CodeWorkbench, CodeSourceRevision?, object>, object> read)
    {
        group.MapGet("/revisions/{id}/exploration", (HttpContext http, string id) =>
            read(http, (workbench, configuration) => workbench.ExplorationCatalog(id, configuration)));
        group.MapGet("/revisions/{id}/exploration/{resultId}/typed-nominal-support",
            (HttpContext http,string id,string resultId,string targetType,string targetId,string expectedDataMapId,CancellationToken cancellation)=>
                read(http,(workbench,configuration)=>workbench.ExplorationTypedNominalSupport(id,resultId,targetType,targetId,expectedDataMapId,configuration,cancellation)));
        group.MapGet("/revisions/{id}/exploration/{resultId}/nominal-support",
            (HttpContext http,string id,string resultId,string candidateKey,string expectedDataMapId,CancellationToken cancellation)=>
                read(http,(workbench,configuration)=>workbench.ExplorationNominalSupport(id,resultId,candidateKey,expectedDataMapId,configuration,cancellation)));
        group.MapGet("/revisions/{id}/exploration/{resultId}/review",
            (HttpContext http, string id, string resultId, string? q, int? maxBindings, int? maxCandidates,
                int? maxReferences, int? maxParents, int? maxQuestions, int? maxEvidenceReferences, int? maxGraphItems, string? graphNode,
                bool? reviewable, string? focusedTargetType, string? focusedTargetId,
                CancellationToken cancellation) =>
            read(http, (workbench, configuration) => workbench.ExplorationReview(id, resultId, q,
                new CodeDiscoveryReviewLimits(maxBindings ?? 20000, maxCandidates ?? 200, maxReferences ?? 20000,
                    maxParents ?? 128, maxQuestions ?? 200, maxEvidenceReferences ?? 400, maxGraphItems ?? 2000),
                cancellation, configuration, graphNode, reviewable == true, focusedTargetType, focusedTargetId)));
    }
}
