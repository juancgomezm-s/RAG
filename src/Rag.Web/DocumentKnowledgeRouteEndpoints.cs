using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Read-only HTTP route queries over declared dependencies in one current documentary result.
/// </summary>
public static class DocumentKnowledgeRouteEndpoints
{
    private const int MaxKeyLength = 256;
    private const int DefaultDepth = 2;
    private const int MaxDepth = 5;
    private const int NodeLimit = 25;
    private const int EdgeLimit = 100;

    private static readonly HashSet<string> AllowedQueryKeys = new(
        ["from", "to", "direction", "depth"], StringComparer.Ordinal);

    private sealed record RouteQuery(string From, string To, string Direction, int Depth);

    public static void Map(RouteGroupBuilder group, Workspace workspace, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(workspace);

        group.MapGet("/{result}/route", (string result, HttpContext http, CancellationToken cancellation) =>
        {
            if (!enabled) return NotAvailable();

            var current = workspace.DocumentProposalResults()
                .SingleOrDefault(row => row.Current && string.Equals(row.Result.Id, result, StringComparison.Ordinal));
            if (current is null) return UnknownCurrentResult();

            if (!TryReadQuery(http.Request.Query, out var query))
                return Results.BadRequest(new
                {
                    error = "Indique from y to como claves exactas, sin argumentos desconocidos o repetidos y con límites válidos."
                });

            if (!ContainsExactKey(current.Result, query.From) || !ContainsExactKey(current.Result, query.To))
                return Results.NotFound(new { error = "Una clave exacta no pertenece a un concepto del resultado documental vigente." });

            var route = workspace.RouteDocumentKnowledge(result, query.From, query.To, query.Direction,
                query.Depth, NodeLimit, EdgeLimit, cancellation: cancellation);
            return Results.Ok(new
            {
                selection = new
                {
                    resultId = result,
                    from = query.From,
                    to = query.To,
                    direction = query.Direction,
                    depth = query.Depth,
                    maxNodes = NodeLimit,
                    maxEdges = EdgeLimit
                },
                header = route.Header,
                direction = route.Direction,
                reachable = route.Reachable,
                completeSearch = route.CompleteSearch,
                nodes = route.Nodes,
                edges = route.Edges,
                frontier = route.Frontier
            });
        });
    }

    private static bool TryReadQuery(IQueryCollection query, out RouteQuery parsed)
    {
        parsed = null!;
        if (query.Keys.Any(key => !AllowedQueryKeys.Contains(key))) return false;
        if (!TryReadSingle(query, "from", out var from)
            || !TryReadSingle(query, "to", out var to)
            || !TryReadSingle(query, "direction", out var directionText)
            || !TryReadSingle(query, "depth", out var depthText)
            || !ValidKey(from) || !ValidKey(to))
            return false;

        var direction = directionText ?? "dependencies";
        if (direction is not ("dependencies" or "dependents")) return false;
        if (!TryParseDepth(depthText, out var depth)) return false;

        parsed = new(from!, to!, direction, depth);
        return true;
    }

    private static bool TryReadSingle(IQueryCollection query, string name, out string? value)
    {
        value = null;
        if (!query.TryGetValue(name, out var values)) return true;
        if (values.Count != 1) return false;
        value = values[0];
        return value is not null;
    }

    private static bool TryParseDepth(string? value, out int depth)
    {
        depth = DefaultDepth;
        if (value is null) return true;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out depth)) return false;
        return depth is >= 0 and <= MaxDepth;
    }

    private static bool ValidKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= MaxKeyLength && !key.Any(char.IsControl);

    private static bool ContainsExactKey(DocumentProposalResult result, string key) =>
        result.Report.Concepts.Any(concept => string.Equals(concept.Key, key, StringComparison.Ordinal));

    private static IResult NotAvailable() => Results.NotFound(new
    {
        error = "El conocimiento documental no está disponible en este espacio."
    });

    private static IResult UnknownCurrentResult() => Results.NotFound(new
    {
        error = "No se encontró un expediente de conocimiento vigente."
    });
}
