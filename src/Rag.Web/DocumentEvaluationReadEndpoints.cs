using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Bounded read-only HTTP views over frozen document evaluations.
/// </summary>
public static class DocumentEvaluationReadEndpoints
{
    private const int PageSize = 20;
    private const int MaxOffset = 1_000_000;
    private const string ProposalRelation = "exact-run-proposal-result-id";

    private static readonly string[] Warnings =
    [
        "La medici\u00f3n t\u00e9cnica aplica a dict\u00e1menes declarados sobre una salida documental congelada y su contexto D40; no mide una consulta din\u00e1mica D45.",
        "Las declaraciones locales de revisor y referencia no se autentican; el sistema no acredita independencia, aprobaci\u00f3n empresarial ni aceptaci\u00f3n F2.",
        "Current indica vigencia l\u00f3gica del registro, no frescura f\u00edsica continua."
    ];

    private sealed record PageInfo(int Offset, int Limit, int TotalItems, int ReturnedItems, bool HasMore, bool Complete);
    private sealed record HistoryInfo(bool Included, int OmittedHistoricalProtocols, int OmittedHistoricalRuns,
        int OmittedHistoricalResults);
    private sealed record SelectionInfo(string? ProposalResultId, string Relation, int OmittedHistoricalMatches);
    private sealed record EvaluationDimensionDto(string Kind, int? ReferenceCount, decimal? MinimumPrecision,
        decimal? MinimumRecall, int? MinimumAdjudicated);
    private sealed record EvaluationVariantSpecDto(string Key, string SystemVersion, string InstructionsSha256, string? ModelVersion);
    private sealed record ProtocolSummaryDto(string Id, string Version, string ContextResultId, long RegisteredRevision,
        DateTimeOffset CreatedUtc, bool Current, string SampleKey, string ReferenceSha256, string MatchingVersion,
        string VisibilityDeclaration, IReadOnlyList<EvaluationDimensionDto> Dimensions,
        IReadOnlyList<EvaluationVariantSpecDto> Variants);
    private sealed record RunSummaryDto(string Id, string VariantKey, string Outcome, string? ProposalResultId,
        string? OutputSha256, string? ReasonCode, bool Current);
    private sealed record ResultSummaryDto(string Id, int Attempt, bool Current, string? ProposalResultId,
        string? ProposalHref, string DetailsHref);
    private sealed record VariantComparisonDto(string Key, string Outcome, bool Current, bool HistoricalRunOmitted,
        RunSummaryDto? Run, PageInfo ResultPage, int OmittedHistoricalResults, IReadOnlyList<ResultSummaryDto> Results);

    public static void Map(WebApplication app, Workspace workspace, bool enabled)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(workspace);

        var group = app.MapGroup("/api/document-evaluations");

        group.MapGet("", (HttpContext http) =>
        {
            if (!enabled) return NotAvailable();
            if (!TryReadListQuery(http.Request.Query, out var proposalId, out var offset, out var historical))
                return BadQuery("Use solo proposal, offset e historical; cada par\u00e1metro debe aparecer una vez con un valor v\u00e1lido.");

            var protocols = workspace.DocumentEvaluationProtocols(all: true);
            var omittedHistoricalMatches = 0;
            var omittedHistoricalProtocols = 0;
            if (proposalId is not null)
            {
                var matchingProtocols = new List<AblResultView<DocumentEvaluationProtocol>>();
                var currentMatchingProtocolIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var row in protocols)
                {
                    var comparison = workspace.CompareDocumentEvaluation(row.Result.Id);
                    var matches = comparison.Variants.Where(variant =>
                        string.Equals(variant.Run?.ProposalResultId, proposalId, StringComparison.Ordinal)).ToList();
                    if (matches.Count == 0) continue;
                    matchingProtocols.Add(row);
                    if (!historical)
                    {
                        omittedHistoricalMatches += matches.Count(variant => !comparison.Current || !variant.Current);
                        if (row.Current && comparison.Current && matches.Any(variant => variant.Current))
                            currentMatchingProtocolIds.Add(row.Result.Id);
                    }
                }
                protocols = matchingProtocols;
                omittedHistoricalProtocols = historical ? 0 : matchingProtocols.Count(row => !row.Current);
                if (!historical)
                    protocols = protocols.Where(row => currentMatchingProtocolIds.Contains(row.Result.Id)).ToList();
            }
            else omittedHistoricalProtocols = historical ? 0 : protocols.Count(row => !row.Current);
            var eligible = historical ? protocols : protocols.Where(row => row.Current).ToList();
            var pageRows = eligible.Skip(offset).Take(PageSize).ToList();
            var summaries = pageRows.Select(row => Summary(row.Result, row.Current)).ToList();
            var hasMore = offset + summaries.Count < eligible.Count;

            return Results.Ok(new
            {
                enabled = true,
                selection = new SelectionInfo(proposalId, ProposalRelation, historical ? 0 : omittedHistoricalMatches),
                page = new PageInfo(offset, PageSize, eligible.Count, summaries.Count, hasMore, !hasMore),
                history = new HistoryInfo(historical, omittedHistoricalProtocols, 0, 0),
                protocols = summaries,
                warnings = Warnings
            });
        });

        group.MapGet("/{protocolId}/comparison", (string protocolId, HttpContext http) =>
        {
            if (!enabled) return NotAvailable();
            if (!IsId(protocolId)) return BadQuery("Indique un identificador de protocolo v\u00e1lido.");
            if (!TryReadHistoryQuery(http.Request.Query, allowOffset: true, out var historical, out var offset))
                return BadQuery("Use solo historical y offset, cada uno una vez y con un valor v\u00e1lido.");

            var protocolView = workspace.DocumentEvaluationProtocols(all: true)
                .SingleOrDefault(row => string.Equals(row.Result.Id, protocolId, StringComparison.Ordinal));
            if (protocolView is null) return Unknown("No existe el protocolo documental indicado.");
            if (!historical && !protocolView.Current)
                return HistoricalSelectionRequired("El protocolo es hist\u00f3rico; seleccione historical=true para consultarlo expl\u00edcitamente.");

            var comparison = workspace.CompareDocumentEvaluation(protocolId);
            if (!historical && !comparison.Current)
                return HistoricalSelectionRequired("El protocolo pas\u00f3 a hist\u00f3rico durante la lectura; seleccione historical=true para consultarlo expl\u00edcitamente.");
            var currentProposals = workspace.DocumentProposalResults(all: true)
                .Where(row => row.Current).Select(row => row.Result.Id).ToHashSet(StringComparer.Ordinal);
            var variants = comparison.Variants.Select(variant =>
            {
                var historicalRunOmitted = !historical && variant.Run is not null && !variant.Current;
                var visible = historical ? variant.Results : variant.Results.Where(row => row.Current).ToList();
                var selected = visible.Skip(offset).Take(PageSize).ToList();
                var hasMore = offset + selected.Count < visible.Count;
                var run = variant.Run is null || historicalRunOmitted ? null : new RunSummaryDto(variant.Run.Id, variant.Run.VariantKey,
                    variant.Run.Outcome, variant.Run.ProposalResultId, variant.Run.OutputSha256, variant.Run.ReasonCode, variant.Current);
                var results = selected.Select(row => ResultSummary(row.Result, row.Current,
                    variant.Run?.ProposalResultId, currentProposals)).ToList();
                return new VariantComparisonDto(variant.Key, historicalRunOmitted ? "HistoricalNotIncluded" : variant.Outcome,
                    variant.Current, historicalRunOmitted, run,
                    new PageInfo(offset, PageSize, visible.Count, selected.Count, hasMore, !hasMore),
                    historical ? 0 : variant.Results.Count(row => !row.Current), results);
            }).ToList();
            var omittedRuns = historical ? 0 : comparison.Variants.Count(variant => variant.Run is not null && !variant.Current);
            var omittedResults = historical ? 0 : comparison.Variants.Sum(variant => variant.Results.Count(row => !row.Current));

            return Results.Ok(new
            {
                enabled = true,
                protocol = Summary(comparison.Protocol, comparison.Current),
                current = comparison.Current,
                historicalIncluded = historical,
                history = new HistoryInfo(historical, 0, omittedRuns, omittedResults),
                variants,
                scopeStatement = comparison.ScopeStatement,
                warnings = Warnings
            });
        });

        group.MapGet("/results/{resultId}", (string resultId, HttpContext http) =>
        {
            if (!enabled) return NotAvailable();
            if (!IsId(resultId)) return BadQuery("Indique un identificador de medici\u00f3n v\u00e1lido.");
            if (!TryReadHistoryQuery(http.Request.Query, allowOffset: false, out var historical, out _))
                return BadQuery("Use solo historical=true o historical=false, una vez.");

            var resultView = workspace.DocumentEvaluationResults(all: true)
                .SingleOrDefault(row => string.Equals(row.Result.Id, resultId, StringComparison.Ordinal));
            if (resultView is null) return Unknown("No existe la medici\u00f3n documental indicada.");
            if (!historical && !resultView.Current)
                return HistoricalSelectionRequired("La medici\u00f3n es hist\u00f3rica; seleccione historical=true para consultarla expl\u00edcitamente.");
            _ = workspace.ShowDocumentEvaluation(resultId, historical);

            var owner = FindResultOwner(workspace, resultId);
            if (owner is null) return Unknown("No se pudo enlazar la medici\u00f3n con su protocolo registrado.");
            var exactRow = owner.Variant.Results.SingleOrDefault(row =>
                string.Equals(row.Result.Id, resultId, StringComparison.Ordinal));
            if (exactRow is null) return Unknown("No se pudo enlazar la medici\u00f3n con su protocolo registrado.");
            if (!historical && (!owner.Comparison.Current || !owner.Variant.Current || !exactRow.Current))
                return HistoricalSelectionRequired("La medici\u00f3n o su salida pas\u00f3 a hist\u00f3rica durante la lectura; seleccione historical=true para consultarla expl\u00edcitamente.");
            var proposalId = owner.Variant.Run?.ProposalResultId;
            var currentProposals = workspace.DocumentProposalResults(all: true)
                .Where(row => row.Current).Select(row => row.Result.Id).ToHashSet(StringComparer.Ordinal);
            var proposalHref = ProposalHref(proposalId, currentProposals);
            var result = exactRow.Result;

            return Results.Ok(new
            {
                enabled = true,
                current = exactRow.Current,
                historicalIncluded = historical,
                protocol = Summary(owner.Comparison.Protocol, owner.Comparison.Current),
                run = owner.Variant.Run is null ? null : new RunSummaryDto(owner.Variant.Run.Id,
                    owner.Variant.Run.VariantKey, owner.Variant.Run.Outcome,
                    owner.Variant.Run.ProposalResultId, owner.Variant.Run.OutputSha256,
                    owner.Variant.Run.ReasonCode, owner.Variant.Current),
                result = new
                {
                    result.Id,
                    result.Version,
                    result.PlanId,
                    result.RunId,
                    result.TaskId,
                    result.Attempt,
                    result.Budget,
                    result.Measurement,
                    proposalResultId = proposalId,
                    proposalHref,
                    detailsHref = DetailsHref(result.Id, exactRow.Current)
                },
                warnings = Warnings
            });
        });
    }

    private static ProtocolSummaryDto Summary(DocumentEvaluationProtocol protocol, bool current) =>
        new(protocol.Id, protocol.Version, protocol.ContextResultId, protocol.RegisteredRevision, protocol.CreatedUtc,
            current, protocol.Spec.SampleKey, protocol.Spec.ReferenceSha256, protocol.Spec.MatchingVersion,
            protocol.Spec.VisibilityDeclaration,
            protocol.Spec.Dimensions.Select(d => new EvaluationDimensionDto(d.Kind, d.ReferenceCount,
                d.MinimumPrecision, d.MinimumRecall, d.MinimumAdjudicated)).ToList(),
            protocol.Spec.Variants.Select(v => new EvaluationVariantSpecDto(v.Key, v.SystemVersion,
                v.InstructionsSha256, v.ModelVersion)).ToList());

    private static ResultSummaryDto ResultSummary(DocumentEvaluationResult result, bool current, string? proposalId,
        IReadOnlySet<string> currentProposals) => new(result.Id, result.Attempt, current, proposalId,
            ProposalHref(proposalId, currentProposals), DetailsHref(result.Id, current));

    private static string DetailsHref(string resultId, bool current) =>
        $"/api/document-evaluations/results/{resultId}{(current ? string.Empty : "?historical=true")}";

    private static string? ProposalHref(string? proposalId, IReadOnlySet<string> currentProposalIds) =>
        proposalId is not null && currentProposalIds.Contains(proposalId)
            ? $"/api/document-knowledge/{Uri.EscapeDataString(proposalId)}/citations"
            : null;

    private sealed record ResultOwner(DocumentEvaluationComparison Comparison, DocumentEvaluationVariant Variant);

    private static ResultOwner? FindResultOwner(Workspace workspace, string resultId)
    {
        foreach (var protocol in workspace.DocumentEvaluationProtocols(all: true))
        {
            var comparison = workspace.CompareDocumentEvaluation(protocol.Result.Id);
            var variant = comparison.Variants.SingleOrDefault(candidate => candidate.Results
                .Any(row => string.Equals(row.Result.Id, resultId, StringComparison.Ordinal)));
            if (variant is not null) return new ResultOwner(comparison, variant);
        }
        return null;
    }

    private static bool TryReadListQuery(IQueryCollection query, out string? proposalId, out int offset, out bool historical)
    {
        proposalId = null;
        offset = 0;
        historical = false;
        if (query.Keys.Any(key => key is not ("proposal" or "offset" or "historical"))) return false;
        if (!TryReadSingle(query, "proposal", out proposalId)
            || !TryReadSingle(query, "offset", out var offsetText)
            || !TryReadSingle(query, "historical", out var historicalText)) return false;
        if (proposalId is not null && !IsId(proposalId)) return false;
        return TryParseOffset(offsetText, out offset) && TryParseBoolean(historicalText, out historical);
    }

    private static bool TryReadHistoryQuery(IQueryCollection query, bool allowOffset, out bool historical, out int offset)
    {
        historical = false;
        offset = 0;
        if (query.Keys.Any(key => key is not ("historical" or "offset") || key == "offset" && !allowOffset)) return false;
        return TryReadSingle(query, "historical", out var historicalText)
            && TryReadSingle(query, "offset", out var offsetText)
            && TryParseBoolean(historicalText, out historical)
            && TryParseOffset(offsetText, out offset);
    }

    private static bool TryReadSingle(IQueryCollection query, string key, out string? value)
    {
        value = null;
        if (!query.TryGetValue(key, out var values)) return true;
        if (values.Count != 1) return false;
        value = values[0];
        return value is not null;
    }

    private static bool TryParseOffset(string? text, out int offset)
    {
        offset = 0;
        if (text is null) return true;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out offset)
            && offset is >= 0 and <= MaxOffset;
    }

    private static bool TryParseBoolean(string? text, out bool value)
    {
        value = false;
        if (text is null) return true;
        if (string.Equals(text, "true", StringComparison.Ordinal)) { value = true; return true; }
        return string.Equals(text, "false", StringComparison.Ordinal);
    }

    private static bool IsId(string value) => value.Length == 64
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static IResult NotAvailable() => Results.NotFound(new { error = "La evaluaci\u00f3n documental no est\u00e1 disponible en este espacio." });
    private static IResult BadQuery(string message) => Results.BadRequest(new { error = message });
    private static IResult Unknown(string message) => Results.NotFound(new { error = message });
    private static IResult HistoricalSelectionRequired(string message) => Results.Conflict(new { error = message });
}
