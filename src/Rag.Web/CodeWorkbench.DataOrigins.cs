using Rag.Core;
namespace Rag.Web;
internal sealed partial class CodeWorkbench
{
    public object DataOrigins(string snapshotId, long generation, string moduleMapId, int maxStates, int maxRelations,
        int offset, int take, string? q, string? expectedId, string? originId, string? targetNodeId,
        CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        LineageScope(snapshotId, generation, configuration);
        Wire.Require(maxStates is >= 1 and <= 10000 && maxRelations is >= 1 and <= 50000
            && offset is >= 0 and <= 10000 && take is >= 1 and <= 100 && (q?.Length ?? 0) <= 120,
            "Consulta o presupuesto de origenes fuera de rango.");
        Wire.Require((originId is null) == (targetNodeId is null), "Seleccione origen y destino juntos.");
        var modules = LineageModules(snapshotId, generation).SingleOrDefault(m => m.Id == moduleMapId);
        Wire.Require(modules is not null, "Mapa de modulos ajeno u obsoleto.");
        var result = _workspace!.PropagateDataOrigins(modules.ValueMapId, modules.Id,
            new(maxStates, maxRelations), cancellation);
        Wire.Require(expectedId is null || expectedId == result.Id, "La propagacion cambio; vuelva a consultar antes de abrir el testigo.");
        LineageScope(snapshotId, generation, configuration);
        var rows = result.States.Where(s => string.IsNullOrEmpty(q)
            || s.NodeId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.OriginId.Contains(q, StringComparison.OrdinalIgnoreCase)
            || s.Classification.Contains(q, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.OriginId, StringComparer.Ordinal).ThenBy(s => s.Hops).ThenBy(s => s.NodeId, StringComparer.Ordinal).ToList();
        return new { snapshotId, generation, propagationId = result.Id, moduleMapId, valueMapId = modules.ValueMapId,
            result.Limits, result.InputCoverage, result.CoverageLimitations, result.Stable, result.StopReasons,
            result.RelationsExamined, result.UnsupportedRelationCount, result.UnmatchedModuleCheckCount,
            result.RecomputeRequired, result.ContinuationStatement, result.ScopeStatement,
            counts = new { seeds = result.Seeds.Count, excludedSeeds = result.ExcludedSeeds.Count,
                states = result.States.Count, boundaries = result.Boundaries.Count, frontier = result.Frontier.Count },
            offset, take, total = rows.Count, hasMore = offset + take < rows.Count, items = rows.Skip(offset).Take(take),
            seeds = result.Seeds.Take(100), excludedSeeds = result.ExcludedSeeds.Take(100),
            boundaries = result.Boundaries.Take(100), frontier = result.Frontier.Take(100),
            diagnosticsTruncated = result.Seeds.Count > 100 || result.ExcludedSeeds.Count > 100 || result.Boundaries.Count > 100 || result.Frontier.Count > 100,
            witness = originId is null ? null : AblDataOriginPropagationQueries.Witness(result, originId, targetNodeId!) };
    }
}
