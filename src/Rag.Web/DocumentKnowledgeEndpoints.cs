using Rag.Core;
using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Rag.Web;

/// <summary>
/// Read-only HTTP views over the current documentary knowledge results.
/// </summary>
public static class DocumentKnowledgeEndpoints
{
    private const int SearchWindow = 10;
    private const int CitationWindow = 20;
    private const int DictionaryWindow = 20;
    private const int TraceNodeLimit = 25;
    private const int TraceEdgeLimit = 100;
    private const int MaxDictionaryOffset = 1_000_000;
    private const int MaxQueryLength = 2048;
    private const int MaxDictionaryTermLength = 160;
    private const int MaxKeyLength = 256;
    private const int MaxConceptKeyLength = 80;
    private const int MaxCitationOffset = 1_000_000;
    private const int MaxCitationLimit = 20;

    private static readonly HashSet<string> CitationQueryKeys = new(
        ["key", "field", "evidenceId", "offset", "limit"], StringComparer.Ordinal);

    private sealed record CitationQuery(string? Key, string? Field, string? EvidenceId, int Offset, int Limit);

    public static void Map(WebApplication app, Workspace workspace, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(workspace);

        var group = app.MapGroup("/api/document-knowledge");

        group.MapGet("", () =>
        {
            if (!enabled) return (IResult)Results.Ok(new { enabled = false, results = Array.Empty<object>() });
            var plans = workspace.DocumentProposalPlans().ToDictionary(row => row.Result.Id, row => row.Result.Spec.Key,
                StringComparer.Ordinal);
            var results = CurrentResults(workspace).Select(row => new
            {
                id = row.Result.Id,
                key = plans.GetValueOrDefault(row.Result.PlanId, row.Result.PlanId),
                current = row.Current,
                limited = row.Result.Report.LimitedContext,
                concepts = row.Result.Report.Concepts.Count
            }).ToList();
            return (IResult)Results.Ok(new { enabled = true, results });
        });

        group.MapGet("/search", (string? result, string? q, bool? limited, CancellationToken cancellation) =>
        {
            if (!enabled) return NotFound();
            if (string.IsNullOrWhiteSpace(result) || string.IsNullOrWhiteSpace(q) || q.Length > MaxQueryLength)
                return Results.BadRequest(new { error = "Indique un expediente vigente y una consulta de hasta 2048 caracteres." });
            if (!IsCurrent(workspace, result)) return NotFound();

            var spec = new DocumentRetrievalSpec([result], q, MaxHits: SearchWindow,
                AllowLimitedContext: limited ?? false);
            return Results.Ok(workspace.SearchDocumentKnowledge(spec, cancellation));
        });

        group.MapGet("/{result}/card", (string result, string? key) =>
        {
            if (!enabled) return NotFound();
            if (!IsCurrent(workspace, result)) return NotFound();
            if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength)
                return Results.BadRequest(new { error = "Indique una clave de concepto de hasta 256 caracteres." });
            return Results.Ok(workspace.DescribeDocumentKnowledge(result, key));
        });

        group.MapGet("/{result}/citations", (string result, HttpContext http) =>
        {
            if (!enabled) return NotFound();
            var current = CurrentResults(workspace).SingleOrDefault(row =>
                string.Equals(row.Result.Id, result, StringComparison.Ordinal));
            if (current is null) return Results.NotFound(new { error = "No se encontró un expediente de conocimiento vigente." });
            if (!TryReadCitationQuery(http.Request.Query, out var query))
                return Results.BadRequest(new { error = "Los filtros de cita deben ser únicos, exactos y respetar los límites admitidos." });
            if (query.Key is not null && !current.Result.Report.Concepts.Any(concept =>
                    string.Equals(concept.Key, query.Key, StringComparison.Ordinal)))
                return Results.NotFound(new { error = "La clave exacta no pertenece a un concepto del expediente vigente." });

            DocumentKnowledgeCitationPage page;
            var evidenceIsQuotedInCurrentResult = query.EvidenceId is null || current.Result.Report.Concepts
                .SelectMany(concept => concept.Fields)
                .SelectMany(field => field.Quotes)
                .Any(quote => string.Equals(quote.EvidenceId, query.EvidenceId, StringComparison.Ordinal));
            if (query.EvidenceId is not null && !evidenceIsQuotedInCurrentResult)
            {
                // Revalidate current result in Core while obtaining the response header, without searching other results.
                var headerPage = workspace.DocumentKnowledgeCitations(result, query.Key, query.Field,
                    evidenceId: null, offset: 0, limit: 1);
                page = new(headerPage.Header, 0, query.Offset, [], false);
            }
            else
            {
                page = workspace.DocumentKnowledgeCitations(result, query.Key, query.Field, query.EvidenceId,
                    query.Offset, query.Limit);
            }

            return Results.Ok(new
            {
                header = page.Header,
                total = page.Total,
                offset = page.Offset,
                items = page.Items,
                hasMore = page.HasMore,
                selection = new
                {
                    resultId = result,
                    key = query.Key,
                    field = query.Field,
                    evidenceId = query.EvidenceId,
                    offset = query.Offset,
                    limit = query.Limit
                },
                limit = query.Limit
            });
        });

        group.MapGet("/{result}/dictionary", (string result, string? q, int? offset) =>
        {
            if (!enabled) return NotFound();
            if (!IsCurrent(workspace, result)) return NotFound();
            if (q is { Length: > MaxDictionaryTermLength })
                return Results.BadRequest(new { error = "El término excede 160 caracteres." });
            var pageOffset = offset ?? 0;
            if (pageOffset is < 0 or > MaxDictionaryOffset)
                return Results.BadRequest(new { error = "El desplazamiento debe estar entre 0 y 1000000." });
            return Results.Ok(workspace.DocumentKnowledgeDictionary(result, q, match: "contains",
                offset: pageOffset, limit: DictionaryWindow));
        });

        group.MapGet("/{result}/trace", (string result, string? key, string? direction, int? depth,
            CancellationToken cancellation) =>
        {
            if (!enabled) return NotFound();
            if (!IsCurrent(workspace, result)) return NotFound();
            if (string.IsNullOrWhiteSpace(key) || key.Length > MaxKeyLength)
                return Results.BadRequest(new { error = "Indique una clave de concepto de hasta 256 caracteres." });
            var traceDirection = direction ?? "dependencies";
            var maxDepth = depth ?? 2;
            if (traceDirection is not ("dependencies" or "dependents") || maxDepth is < 0 or > 5)
                return Results.BadRequest(new { error = "La dirección debe ser dependencies o dependents y la profundidad debe estar entre 0 y 5." });
            return Results.Ok(workspace.TraceDocumentKnowledge(result, key, traceDirection, maxDepth,
                TraceNodeLimit, TraceEdgeLimit, cancellation: cancellation));
        });

        DocumentKnowledgeRouteEndpoints.Map(group, workspace, enabled);

        DocumentKnowledgeTraceabilityEndpoints.Map(group, workspace, enabled);

        DocumentRetrievalEndpoints.Map(group, workspace, enabled);

        DocumentKnowledgeComparisonEndpoints.Map(group, workspace, enabled);
    }

    private static IResult NotFound() => Results.NotFound(new { error = "El conocimiento documental no está disponible en este espacio." });

    private static List<AblResultView<DocumentProposalResult>> CurrentResults(Workspace workspace) =>
        workspace.DocumentProposalResults().Where(row => row.Current).ToList();

    private static bool IsCurrent(Workspace workspace, string resultId) =>
        CurrentResults(workspace).Any(row => string.Equals(row.Result.Id, resultId, StringComparison.Ordinal));

    private static bool TryReadCitationQuery(IQueryCollection query, out CitationQuery parsed)
    {
        parsed = null!;
        if (query.Keys.Any(key => !CitationQueryKeys.Contains(key))) return false;
        if (!TryReadSingle(query, "key", out var key)
            || !TryReadSingle(query, "field", out var field)
            || !TryReadSingle(query, "evidenceId", out var evidenceId)
            || !TryReadSingle(query, "offset", out var offsetText)
            || !TryReadSingle(query, "limit", out var limitText))
            return false;

        if (key is not null && !ValidCitationKey(key)) return false;
        if (field is not null && field is not ("Definition" or "Condition" or "Effect" or "Exception" or "Scope" or "Validity"))
            return false;
        if (evidenceId is not null && !IsSha256(evidenceId)) return false;
        if (!TryParseBounded(offsetText, defaultValue: 0, 0, MaxCitationOffset, out var offset)
            || !TryParseBounded(limitText, defaultValue: CitationWindow, 1, MaxCitationLimit, out var limit))
            return false;

        parsed = new(key, field, evidenceId, offset, limit);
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

    private static bool ValidCitationKey(string key) => key.Length is >= 1 and <= MaxConceptKeyLength
        && key.All(character => char.IsLetterOrDigit(character) || character is '_' or '-');

    private static bool IsSha256(string value) => value.Length == 64 && value.All(character =>
        character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
