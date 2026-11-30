using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Primitives;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Read-only HTTP projection of bounded lexical document-knowledge context.
/// </summary>
public static class DocumentRetrievalEndpoints
{
    private const int MaxResultIds = 8;
    private const int MaxQueryLength = 2048;
    private const int DefaultHits = 10;
    private const int MaxHits = 10;
    private const int DefaultDepth = 1;
    private const int MaxDepth = 3;
    private const int DefaultConcepts = 12;
    private const int MaxConcepts = 24;
    private const int DefaultQuoteUses = 64;
    private const int MaxQuoteUses = 128;
    private const int DefaultUtf8Bytes = 65536;
    private const int MaxUtf8Bytes = 65536;

    private static readonly HashSet<string> AllowedQueryKeys = new(
        ["result", "q", "match", "field", "limited", "direction", "hits", "depth", "concepts", "quoteUses", "bytes"],
        StringComparer.Ordinal);
    private static readonly HashSet<string> KnownFields = new(
        ["Concept", "Alias", "Definition", "Condition", "Effect", "Exception", "Scope", "Validity"],
        StringComparer.Ordinal);

    private sealed record ContextQuery(List<string> ResultIds, string Query, string Match, List<string>? Fields,
        bool AllowLimitedContext, string Direction, int MaxHits, int NeighborDepth, int MaxConcepts,
        int MaxQuoteUses, int MaxUtf8Bytes);

    public static void Map(RouteGroupBuilder group, Workspace workspace, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(workspace);

        group.MapGet("/context", (HttpContext http, CancellationToken cancellation) =>
        {
            if (!enabled) return NotAvailable();
            if (!TryReadQuery(http.Request.Query, out var query))
                return Results.BadRequest(new
                {
                    error = "La consulta de contexto tiene parámetros desconocidos, repetidos o fuera de rango."
                });

            var currentIds = workspace.DocumentProposalResults()
                .Where(row => row.Current)
                .Select(row => row.Result.Id)
                .ToHashSet(StringComparer.Ordinal);
            if (query.ResultIds.Any(id => !currentIds.Contains(id))) return UnknownCurrentResult();

            var search = new DocumentRetrievalSpec(query.ResultIds, query.Query, query.Match, query.Fields,
                query.MaxHits, query.AllowLimitedContext);
            var spec = new DocumentRetrievalContextSpec(search, query.Direction, query.NeighborDepth,
                query.MaxConcepts, query.MaxQuoteUses, query.MaxUtf8Bytes);
            var context = workspace.BuildDocumentKnowledgeContext(spec, cancellation);
            return Results.Ok(context with
            {
                ScopeStatement = context.ScopeStatement
                    + " Recuperación lexical de propuestas documentales declaradas; los términos coincidentes no representan interpretación semántica ni aceptación."
                    + " Las citas originales solo se cotejan al abrirlas con el lector existente. La vigencia lógica del expediente no afirma frescura física continua."
            });
        });
    }

    private static bool TryReadQuery(IQueryCollection query, out ContextQuery parsed)
    {
        parsed = null!;
        if (query.Keys.Any(key => !AllowedQueryKeys.Contains(key))) return false;
        if (!TryReadValues(query, "result", out var resultValues) || resultValues.Count is < 1 or > MaxResultIds)
            return false;
        var resultIdValues = resultValues.ToArray();
        if (resultIdValues.Any(id => id is null || !ValidResultId(id))) return false;
        var resultIds = resultIdValues.Select(id => id!).ToList();
        if (resultIds.Distinct(StringComparer.Ordinal).Count() != resultIds.Count) return false;

        if (!TryReadSingle(query, "q", out var searchText) || string.IsNullOrWhiteSpace(searchText)
            || searchText.Length > MaxQueryLength || !HasValidLexicalTerms(searchText))
            return false;

        if (!TryReadSingle(query, "match", out var matchText)) return false;
        var match = matchText ?? "all";
        if (match is not ("all" or "any")) return false;

        List<string>? fields = null;
        if (query.TryGetValue("field", out var fieldValues))
        {
            if (fieldValues.Count is < 1 or > 8) return false;
            var fieldNameValues = fieldValues.ToArray();
            if (fieldNameValues.Any(field => field is null || !KnownFields.Contains(field))) return false;
            fields = fieldNameValues.Select(field => field!).ToList();
            if (fields.Distinct(StringComparer.Ordinal).Count() != fields.Count) return false;
        }

        if (!TryReadSingle(query, "limited", out var limitedText)
            || !TryReadSingle(query, "direction", out var directionText)
            || !TryReadSingle(query, "hits", out var hitsText)
            || !TryReadSingle(query, "depth", out var depthText)
            || !TryReadSingle(query, "concepts", out var conceptsText)
            || !TryReadSingle(query, "quoteUses", out var quoteUsesText)
            || !TryReadSingle(query, "bytes", out var bytesText))
            return false;

        var allowLimited = false;
        if (limitedText is not null && !TryParseBoolean(limitedText, out allowLimited)) return false;
        var direction = directionText ?? "dependencies";
        if (direction is not ("dependencies" or "dependents")) return false;
        if (!TryParseInteger(hitsText, DefaultHits, 1, MaxHits, out var hits)
            || !TryParseInteger(depthText, DefaultDepth, 0, MaxDepth, out var depth)
            || !TryParseInteger(conceptsText, DefaultConcepts, 1, MaxConcepts, out var concepts)
            || !TryParseInteger(quoteUsesText, DefaultQuoteUses, 0, MaxQuoteUses, out var quoteUses)
            || !TryParseInteger(bytesText, DefaultUtf8Bytes, 1, MaxUtf8Bytes, out var bytes))
            return false;

        parsed = new(resultIds, searchText, match, fields, allowLimited, direction,
            hits, depth, concepts, quoteUses, bytes);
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

    private static bool TryReadValues(IQueryCollection query, string name, out StringValues values)
    {
        if (query.TryGetValue(name, out values)) return true;
        values = StringValues.Empty;
        return false;
    }

    private static bool TryParseInteger(string? value, int fallback, int minimum, int maximum, out int parsed)
    {
        parsed = fallback;
        if (value is null) return true;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed)) return false;
        return parsed >= minimum && parsed <= maximum;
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

    private static bool HasValidLexicalTerms(string query)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var word = new StringBuilder();
        foreach (var rune in query.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(rune))
            {
                word.Append(rune.ToString());
                if (word.Length > 64) return false;
            }
            else if (word.Length > 0)
            {
                terms.Add(word.ToString());
                if (terms.Count > 16) return false;
                word.Clear();
            }
        }
        if (word.Length > 0) terms.Add(word.ToString());
        return terms.Count is >= 1 and <= 16;
    }

    private static bool ValidResultId(string? id) =>
        id is { Length: 64 } && id.All(character =>
            character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static IResult NotAvailable() => Results.NotFound(new
    {
        error = "El conocimiento documental no está disponible en este espacio."
    });

    private static IResult UnknownCurrentResult() => Results.NotFound(new
    {
        error = "No se encontró un expediente de conocimiento vigente."
    });
}