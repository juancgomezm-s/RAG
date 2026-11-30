using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Compact, read-only document knowledge graph and citation provenance HTTP view.
/// </summary>
public static class DocumentKnowledgeTraceabilityEndpoints
{
    private const int DefaultNodeLimit = 25;
    private const int DefaultEdgeLimit = 100;
    private const int MaxNodeLimit = 25;
    private const int MaxEdgeLimit = 100;

    private static readonly HashSet<string> GraphQueryKeys = new(
        ["maxNodes", "maxEdges"], StringComparer.Ordinal);

    private sealed record GraphQuery(int MaxNodes, int MaxEdges);

    private sealed record CompactConceptNode(string Id, string Key, string Name);

    public static void Map(RouteGroupBuilder group, Workspace workspace, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(workspace);

        group.MapGet("/{result}/graph", (string result, HttpContext http) =>
        {
            if (!enabled) return NotAvailable();

            var current = workspace.DocumentProposalResults().SingleOrDefault(row => row.Current
                && string.Equals(row.Result.Id, result, StringComparison.Ordinal));
            if (current is null) return UnknownCurrentResult();

            if (!TryReadGraphQuery(http.Request.Query, out var query))
                return Results.BadRequest(new
                {
                    error = "Los límites maxNodes y maxEdges deben ser únicos y respetar los rangos admitidos."
                });

            var graph = workspace.DocumentKnowledgeGraph(result, query.MaxNodes, query.MaxEdges);
            return Results.Ok(new
            {
                selection = new
                {
                    resultId = result,
                    maxNodes = query.MaxNodes,
                    maxEdges = query.MaxEdges
                },
                header = graph.Header,
                totalNodes = graph.TotalNodes,
                totalEdges = graph.TotalEdges,
                totalDiscrepancies = graph.TotalDiscrepancies,
                nodes = graph.Nodes.Select(node => new CompactConceptNode(node.Id, node.Key, node.Concept)).ToList(),
                edges = graph.Edges,
                discrepancies = graph.Discrepancies,
                knownCycles = graph.KnownCycles,
                isolatedConceptIds = graph.IsolatedConceptIds,
                omittedNodeIds = graph.OmittedNodeIds,
                omittedEdges = graph.OmittedEdges,
                omittedDiscrepancies = graph.OmittedDiscrepancies,
                complete = graph.Complete
            });
        });
    }

    private static bool TryReadGraphQuery(IQueryCollection query, out GraphQuery parsed)
    {
        parsed = null!;
        if (query.Keys.Any(key => !GraphQueryKeys.Contains(key))) return false;
        if (!TryReadSingle(query, "maxNodes", out var maxNodesText)
            || !TryReadSingle(query, "maxEdges", out var maxEdgesText)
            || !TryParseBounded(maxNodesText, DefaultNodeLimit, 1, MaxNodeLimit, out var maxNodes)
            || !TryParseBounded(maxEdgesText, DefaultEdgeLimit, 0, MaxEdgeLimit, out var maxEdges))
            return false;

        parsed = new(maxNodes, maxEdges);
        return true;
    }

    private static bool TryReadSingle(IQueryCollection query, string name, out string? value)
    {
        value = null;
        if (!query.TryGetValue(name, out var values)) return true;
        if (values.Count != 1) return false;
        var candidate = values[0];
        if (candidate is null) return false;
        value = candidate;
        return true;
    }

    private static bool TryParseBounded(string? value, int defaultValue, int minimum, int maximum, out int parsed)
    {
        parsed = defaultValue;
        if (value is null) return true;
        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed)
            && parsed >= minimum && parsed <= maximum;
    }

    private static IResult NotAvailable() => Results.NotFound(new
    {
        error = "El conocimiento documental no está disponible en este espacio."
    });

    private static IResult UnknownCurrentResult() => Results.NotFound(new
    {
        error = "No se encontró un expediente de conocimiento vigente."
    });
}
