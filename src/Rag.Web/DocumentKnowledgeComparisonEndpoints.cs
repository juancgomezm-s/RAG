using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Read-only historical comparison and potential review views over document knowledge.
/// </summary>
public static class DocumentKnowledgeComparisonEndpoints
{
    private const int MaxResultIdLength = 256;
    private const int MaxPairs = 20;
    private const int MaxFields = 120;
    private const int MaxCitations = 200;
    private const int MaxSeeds = 10;
    private const int MaxVisits = 50;
    private const int MaxEdges = 100;

    private sealed record RevisionSummary(string Id, string Key, long Revision, bool Current, bool Limited, int Concepts);
    private sealed record ComparisonQuery(string Before, bool Limited, bool MatchNames, int Depth);

    public static void Map(RouteGroupBuilder group, Workspace workspace, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(workspace);

        group.MapGet("/{result}/history", (string result, HttpContext http) =>
        {
            if (!enabled) return NotAvailable();
            if (http.Request.Query.Count != 0)
                return Results.BadRequest(new { error = "El historial no admite argumentos de consulta." });
            if (!ValidResultId(result))
                return Results.BadRequest(new { error = "Indique un identificador de expediente válido." });

            var allResults = workspace.DocumentProposalResults(all: true);
            var after = allResults.SingleOrDefault(row => string.Equals(row.Result.Id, result, StringComparison.Ordinal));
            if (after is null || !after.Current) return UnknownCurrentResult();

            var plans = workspace.DocumentProposalPlans(all: true)
                .ToDictionary(row => row.Result.Id, row => row.Result, StringComparer.Ordinal);
            if (!plans.TryGetValue(after.Result.PlanId, out var afterPlan)) return UnknownCurrentResult();

            var revisions = allResults
                .Where(row => row.Result.RegisteredRevision < after.Result.RegisteredRevision
                    && plans.TryGetValue(row.Result.PlanId, out var plan)
                    && string.Equals(plan.Spec.Key, afterPlan.Spec.Key, StringComparison.Ordinal))
                .OrderBy(row => row.Result.RegisteredRevision)
                .ThenBy(row => row.Result.Id, StringComparer.Ordinal)
                .Select(row => Summary(row, plans[row.Result.PlanId].Spec.Key))
                .ToList();

            return Results.Ok(new { after = Summary(after, afterPlan.Spec.Key), revisions });
        });

        group.MapGet("/{result}/compare", (string result, HttpContext http, CancellationToken cancellation) =>
        {
            if (!enabled) return NotAvailable();
            if (!TryReadQuery(http.Request.Query, impact: false, out var query))
                return Results.BadRequest(new { error = "Indique before y argumentos válidos para comparar." });

            var invalid = ResolveEndpoints(workspace, result, query.Before, out var before, out var after);
            if (invalid is not null) return invalid;

            var spec = CreateSpec(before.Id, after.Id, query);
            return Results.Ok(workspace.CompareDocumentKnowledge(spec, cancellation));
        });

        group.MapGet("/{result}/impact", (string result, HttpContext http, CancellationToken cancellation) =>
        {
            if (!enabled) return NotAvailable();
            if (!TryReadQuery(http.Request.Query, impact: true, out var query))
                return Results.BadRequest(new { error = "Indique before y argumentos válidos para revisar el impacto potencial." });

            var invalid = ResolveEndpoints(workspace, result, query.Before, out var before, out var after);
            if (invalid is not null) return invalid;

            var spec = CreateSpec(before.Id, after.Id, query);
            var limits = new DocumentImpactLimits(MaxSeeds, MaxVisits, MaxEdges, query.Depth);
            return Results.Ok(workspace.DocumentKnowledgeReviewImpact(spec, limits, cancellation));
        });
    }

    private static DocumentComparisonSpec CreateSpec(string beforeId, string afterId, ComparisonQuery query) =>
        new(beforeId, afterId, MatchUniqueNames: query.MatchNames,
            AllowFamilyChange: false, AllowSourceSetChange: false, AllowProfileChange: false,
            AllowLimitedContext: query.Limited, MaxPairs: MaxPairs, MaxFields: MaxFields, MaxCitations: MaxCitations);

    private static IResult? ResolveEndpoints(Workspace workspace, string afterId, string beforeId,
        out DocumentProposalResult before, out DocumentProposalResult after)
    {
        before = null!;
        after = null!;
        if (!ValidResultId(afterId) || !ValidResultId(beforeId))
            return Results.BadRequest(new { error = "Indique identificadores de expediente válidos." });
        if (string.Equals(afterId, beforeId, StringComparison.Ordinal))
            return Results.BadRequest(new { error = "Los extremos anterior y posterior deben ser distintos." });

        var allResults = workspace.DocumentProposalResults(all: true);
        var afterView = allResults.SingleOrDefault(row => string.Equals(row.Result.Id, afterId, StringComparison.Ordinal));
        if (afterView is null || !afterView.Current) return UnknownCurrentResult();
        var beforeView = allResults.SingleOrDefault(row => string.Equals(row.Result.Id, beforeId, StringComparison.Ordinal));
        if (beforeView is null) return Results.NotFound(new { error = "No existe el expediente anterior indicado." });
        if (beforeView.Result.RegisteredRevision >= afterView.Result.RegisteredRevision)
            return Results.BadRequest(new { error = "El expediente anterior debe preceder al posterior en el registro." });

        before = beforeView.Result;
        after = afterView.Result;
        return null;
    }

    private static bool TryReadQuery(IQueryCollection query, bool impact, out ComparisonQuery parsed)
    {
        parsed = null!;
        var allowed = impact
            ? new HashSet<string>(new[] { "before", "limited", "matchNames", "depth" }, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(new[] { "before", "limited", "matchNames" }, StringComparer.OrdinalIgnoreCase);
        if (query.Keys.Any(key => !allowed.Contains(key))) return false;
        if (!TryReadSingle(query, "before", out var before) || !ValidResultId(before)) return false;
        if (!TryReadSingle(query, "limited", out var limitedText)
            || !TryReadSingle(query, "matchNames", out var matchNamesText)) return false;

        var limited = false;
        if (limitedText is not null && !TryParseBoolean(limitedText, out limited)) return false;
        var matchNames = true;
        if (matchNamesText is not null && !TryParseBoolean(matchNamesText, out matchNames)) return false;

        var depth = 2;
        if (impact)
        {
            if (!TryReadSingle(query, "depth", out var depthText)) return false;
            if (depthText is not null && (!int.TryParse(depthText, NumberStyles.None, CultureInfo.InvariantCulture, out depth)
                || depth is < 0 or > 5)) return false;
        }

        parsed = new(before!, limited, matchNames, depth);
        return true;
    }

    private static bool TryReadSingle(IQueryCollection query, string name, out string? value)
    {
        value = null;
        if (!query.TryGetValue(name, out var values)) return true;
        if (values.Count != 1) return false;
        value = values[0];
        return true;
    }

    private static bool TryParseBoolean(string value, out bool parsed)
    {
        if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
        {
            parsed = true;
            return true;
        }
        if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase))
        {
            parsed = false;
            return true;
        }
        parsed = false;
        return false;
    }

    private static bool ValidResultId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= MaxResultIdLength && !id.Any(char.IsControl);

    private static RevisionSummary Summary(AblResultView<DocumentProposalResult> row, string key) =>
        new(row.Result.Id, key, row.Result.RegisteredRevision, row.Current,
            row.Result.Report.LimitedContext, row.Result.Report.Concepts.Count);

    private static IResult NotAvailable() => Results.NotFound(new
    {
        error = "El conocimiento documental no está disponible en este espacio."
    });

    private static IResult UnknownCurrentResult() => Results.NotFound(new
    {
        error = "No se encontró un expediente de conocimiento vigente."
    });
}
