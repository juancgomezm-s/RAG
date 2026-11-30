using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Read-only, explicitly selected comparison between one current documentary citation and one code excerpt.
/// </summary>
internal static class DocumentCodeEvidenceEndpoints
{
    private const int MaxKeyLength = 256;
    private const int CitationWindow = 200;

    private sealed record Query(string Result, string Key, string Citation, int? Configuration,
        int? SourceRevision, int? ProfileRevision);

    internal static void Map(RouteGroupBuilder group, Workspace knowledgeWorkspace, LocalWorkbench documentWorkbench,
        bool enabled, Func<HttpContext, Func<CodeWorkbench, CodeSourceRevision?, object>, object> selectCode)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(knowledgeWorkspace);
        ArgumentNullException.ThrowIfNull(documentWorkbench);
        ArgumentNullException.ThrowIfNull(selectCode);

        group.MapGet("/evidence/{snapshot}/{id}/document", (HttpContext http, string snapshot, string id,
            CancellationToken cancellation) => Compare(http, snapshot, id, cancellation));

        IResult Compare(HttpContext http, string snapshot, string codeEvidenceId, CancellationToken cancellation)
        {
            if (!enabled) return NotAvailable();
            if (!IsId(snapshot) || !IsId(codeEvidenceId))
                return Results.BadRequest(new { error = "Indica un snapshot y un identificador de evidencia de código válidos." });
            var isRepository = http.Request.RouteValues["repositorySnapshot"] is string;
            if (!TryReadQuery(http.Request.Query, isRepository, out var query))
                return Results.BadRequest(new { error = isRepository
                    ? "Indica result, key y citation; las expectativas sourceRevision/profileRevision deben ser un par válido, sin duplicados ni aliases contradictorios."
                    : "Indica result, key y citation, sin argumentos duplicados o desconocidos; configuration es opcional." });
            if (!IsId(query.Result) || !IsId(query.Citation))
                return Results.BadRequest(new { error = "Los identificadores de resultado documental y cita deben tener 64 caracteres hexadecimales en minúsculas." });
            if (string.IsNullOrWhiteSpace(query.Key) || query.Key.Length > MaxKeyLength || query.Key.Any(char.IsControl))
                return Results.BadRequest(new { error = "Indica una clave exacta de concepto de hasta 256 caracteres, sin controles." });

            var hasManagedConfiguration = http.Request.RouteValues["source"] is string;
            if (query.Configuration.HasValue && !hasManagedConfiguration)
                return Results.BadRequest(new { error = "configuration solo aplica a una fuente de código configurada." });

            var resultView = knowledgeWorkspace.DocumentProposalResults(all: true)
                .SingleOrDefault(row => string.Equals(row.Result.Id, query.Result, StringComparison.Ordinal));
            if (resultView is null)
                return Results.NotFound(new { error = "No existe el resultado de conocimiento documental indicado." });
            if (!resultView.Current)
                return Results.NotFound(new { error = "El resultado documental ya no está vigente." });

            DocumentKnowledgeCitationPage citations;
            try
            {
                citations = knowledgeWorkspace.DocumentKnowledgeCitations(query.Result, key: query.Key,
                    offset: 0, limit: CitationWindow);
            }
            catch (InvalidOperationException)
            {
                return IsCurrentResult(knowledgeWorkspace, query.Result)
                    ? Results.NotFound(new { error = "La clave exacta no pertenece a un concepto del resultado documental." })
                    : Results.NotFound(new { error = "El resultado documental ya no está vigente." });
            }

            var citation = citations.Items.SingleOrDefault(item => string.Equals(item.Id, query.Citation, StringComparison.Ordinal));
            if (citation is null)
            {
                if (citations.HasMore)
                    return Results.Conflict(new
                    {
                        code = "CitationWindowLimited",
                        error = "La cita no aparece en las primeras 200 citas del concepto; no se afirma que sea inexistente.",
                        citationWindow = new { offset = citations.Offset, limit = CitationWindow, total = citations.Total,
                            returned = citations.Items.Count, hasMore = citations.HasMore, complete = false }
                    });
                return Results.NotFound(new { error = "La cita seleccionada no pertenece a ese concepto y resultado vigente." });
            }

            return (IResult)selectCode(http, (codeWorkbench, configuration) =>
            {
                var currentConfiguration = isRepository
                    ? configuration?.RepositorySourceRevision ?? configuration?.ConfigurationRevision ?? configuration?.Number
                    : configuration?.ConfigurationRevision ?? configuration?.Number;
                if (query.Configuration.HasValue && currentConfiguration != query.Configuration.Value)
                    return Results.Conflict(new { error = "La configuración de código cambió. Actualiza la selección antes de cotejar." });
                if (isRepository && (query.SourceRevision.HasValue && currentConfiguration != query.SourceRevision.Value
                    || query.ProfileRevision.HasValue && configuration?.RepositoryProfileRevision != query.ProfileRevision.Value))
                    return Results.Conflict(new { error = "La revisión de origen o perfil cambió. Actualiza explícitamente la selección antes de cotejar." });

                var codeEvidence = codeWorkbench.Evidence(snapshot, codeEvidenceId, cancellation, configuration);
                if (isRepository && codeEvidence.RepositorySnapshotId is not null
                    && (codeEvidence.RepositorySnapshotId != http.Request.RouteValues["repositorySnapshot"] as string
                        || codeEvidence.RepositorySourceId != http.Request.RouteValues["source"] as string
                        || codeEvidence.SourceRevision != configuration?.RepositorySourceRevision))
                    return Results.Conflict(new { error = "La evidencia de código pertenece a otra revisión exterior u origen." });
                var documentEvidence = documentWorkbench.Evidence(citation.Quote.CorpusResultId,
                    citation.Quote.EvidenceId, cancellation).View;

                if (!MatchesQuote(citation.Quote, documentEvidence))
                    return Results.Conflict(new { error = "El rango, texto o localizador de la cita documental ya no coincide con la evidencia verificada." });

                DocumentKnowledgeCitationPage finalCitations;
                try
                {
                    finalCitations = knowledgeWorkspace.DocumentKnowledgeCitations(query.Result, key: query.Key,
                        offset: 0, limit: CitationWindow);
                }
                catch (InvalidOperationException)
                {
                    return Results.Conflict(new { error = "El resultado documental dejó de estar vigente durante el cotejo." });
                }
                var finalCitation = finalCitations.Items.SingleOrDefault(item =>
                    string.Equals(item.Id, query.Citation, StringComparison.Ordinal));
                if (!finalCitations.Header.Current || !string.Equals(finalCitations.Header.ModelSha256,
                        citations.Header.ModelSha256, StringComparison.Ordinal)
                    || finalCitation is null || finalCitation.Quote != citation.Quote)
                    return Results.Conflict(new { error = "La selección documental cambió durante el cotejo." });

                var originKind = http.Request.RouteValues["repositorySnapshot"] is string ? "repository"
                    : http.Request.RouteValues["uploadRevision"] is string ? "upload"
                    : http.Request.RouteValues["source"] is string ? "managed" : "local";
                object origin = isRepository
                    ? new
                    {
                        kind = originKind,
                        source = http.Request.RouteValues["source"] as string,
                        uploadRevision = (string?)null,
                        repositorySnapshot = http.Request.RouteValues["repositorySnapshot"] as string,
                        configuration = currentConfiguration,
                        sourceRevision = configuration?.RepositorySourceRevision,
                        profileRevision = configuration?.RepositoryProfileRevision,
                        configuredProfileId = configuration?.Profile.Fingerprint
                    }
                    : new
                    {
                        kind = originKind,
                        source = http.Request.RouteValues["source"] as string,
                        uploadRevision = http.Request.RouteValues["uploadRevision"] as string,
                        repositorySnapshot = (string?)null,
                        configuration = currentConfiguration
                    };

                var warnings = new List<string>
                {
                    "La relación refleja una selección explícita del usuario; no se guarda como asociación persistida.",
                    "El cotejo no acredita soporte semántico, dependencia, implementación ni aceptación F2.",
                    "Las verificaciones físicas son puntuales, independientes y no atómicas ni continuas."
                };
                if (citations.Header.LimitedContext)
                    warnings.Add("El resultado documental se generó con contexto limitado.");
                if (citations.Header.UnknownFields > 0 || citations.Header.UncitedFields > 0)
                    warnings.Add("El resultado documental conserva campos desconocidos o sin cita.");
                if (citations.HasMore)
                    warnings.Add("La lista de citas del concepto supera la ventana de 200; la cita elegida sí aparece en la ventana verificada.");
                if (codeEvidence.StoredObsolete)
                    warnings.Add("La evidencia de código está marcada como obsoleta por su origen; se conserva ese estado.");
                if (codeEvidence.Stale)
                    warnings.Add("La evidencia de código está desactualizada: " + codeEvidence.StaleReason + ".");
                if (codeEvidence.Text is null)
                    warnings.Add("El lector verificó el rango físico de código, pero no pudo producir texto decodificado para ese rango.");

                return Results.Ok(new
                {
                    selection = "ExplicitlySelected",
                    persistentAssociation = false,
                    verification = new { mode = "PointInTime", document = "Verified", code = "Verified", atomic = false },
                    document = new
                    {
                        resultId = citations.Header.ResultId,
                        key = citation.Key,
                        citationId = citation.Id,
                        conceptId = citation.ConceptId,
                        fieldKind = citation.FieldKind,
                        contextResultId = citations.Header.ContextResultId,
                        modelSha256 = citations.Header.ModelSha256,
                        current = citations.Header.Current,
                        limitedContext = citations.Header.LimitedContext,
                        unknownFields = citations.Header.UnknownFields,
                        uncitedFields = citations.Header.UncitedFields,
                        scopeStatement = citations.Header.ScopeStatement,
                        citationWindow = new { offset = citations.Offset, limit = CitationWindow, total = citations.Total,
                            returned = citations.Items.Count, hasMore = citations.HasMore, complete = !citations.HasMore },
                        quote = new
                        {
                            citationId = citation.Quote.CitationId,
                            corpusResultId = citation.Quote.CorpusResultId,
                            resourceId = citation.Quote.ResourceId,
                            segmentId = citation.Quote.SegmentId,
                            evidenceId = citation.Quote.EvidenceId,
                            sourceId = citation.Quote.SourceId,
                            snapshotId = citation.Quote.SnapshotId,
                            profileId = citation.Quote.ProfileId,
                            generation = citation.Quote.Generation,
                            unitPath = citation.Quote.UnitPath,
                            sourceSha256 = citation.Quote.SourceSha256,
                            location = new { pdfPage = citation.Quote.Location.PdfPage,
                                byteOffset = citation.Quote.Location.ByteOffset, byteLength = citation.Quote.Location.ByteLength },
                            startUtf16 = citation.Quote.StartUtf16,
                            lengthUtf16 = citation.Quote.Text.Length,
                            text = citation.Quote.Text,
                            sha256 = citation.Quote.Sha256
                        },
                        evidence = documentEvidence
                    },
                    code = new
                    {
                        origin,
                        snapshotId = snapshot,
                        evidenceId = codeEvidenceId,
                        evidence = codeEvidence
                    },
                    warnings
                });
            });
        }
    }

    private static bool IsCurrentResult(Workspace workspace, string resultId) =>
        workspace.DocumentProposalResults().Any(row => string.Equals(row.Result.Id, resultId, StringComparison.Ordinal));

    private static bool MatchesQuote(DocumentQuote quote, CitationView evidence)
    {
        if (!string.Equals(evidence.ResultId, quote.CorpusResultId, StringComparison.Ordinal)
            || !string.Equals(evidence.Id, quote.EvidenceId, StringComparison.Ordinal)
            || !string.Equals(evidence.SourceId, quote.SourceId, StringComparison.Ordinal)
            || !string.Equals(evidence.SnapshotId, quote.SnapshotId, StringComparison.Ordinal)
            || !string.Equals(evidence.UnitPath, quote.UnitPath, StringComparison.Ordinal)
            || evidence.Page != quote.Location.PdfPage || evidence.Text is null)
            return false;

        if (quote.StartUtf16 < 0 || quote.Text.Length <= 0 || quote.StartUtf16 > evidence.Text.Length - quote.Text.Length
            || !Boundary(evidence.Text, quote.StartUtf16) || !Boundary(evidence.Text, quote.StartUtf16 + quote.Text.Length)
            || !evidence.Text.AsSpan(quote.StartUtf16, quote.Text.Length).SequenceEqual(quote.Text.AsSpan()))
            return false;

        var selected = quote.Location;
        if (selected.ByteOffset < evidence.ByteOffset || selected.ByteLength <= 0
            || selected.ByteLength > evidence.ByteLength
            || selected.ByteOffset - evidence.ByteOffset > evidence.ByteLength - selected.ByteLength)
            return false;

        return true;
    }

    private static bool Boundary(string text, int offset) => offset == 0 || offset == text.Length
        || !(char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]));

    private static bool TryReadQuery(IQueryCollection query, bool repository, out Query parsed)
    {
        parsed = null!;
        var allowed = new HashSet<string>(new[] { "result", "key", "citation", "configuration" }, StringComparer.OrdinalIgnoreCase);
        if (repository)
        {
            allowed.Add("sourceRevision");
            allowed.Add("profileRevision");
        }
        if (query.Keys.Any(key => !allowed.Contains(key))) return false;
        if (!TryReadSingle(query, "result", out var result) || !TryReadSingle(query, "key", out var key)
            || !TryReadSingle(query, "citation", out var citation)
            || !TryReadSingle(query, "configuration", out var configurationText)
            || !TryReadSingle(query, "sourceRevision", out var sourceRevisionText)
            || !TryReadSingle(query, "profileRevision", out var profileRevisionText)
            || string.IsNullOrWhiteSpace(result) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(citation))
            return false;

        if (!TryPositive(configurationText, out var configuration)
            || !TryPositive(sourceRevisionText, out var sourceRevision)
            || !TryPositive(profileRevisionText, out var profileRevision)) return false;
        if (sourceRevision.HasValue && configuration.HasValue && sourceRevision != configuration) return false;
        if (sourceRevision.HasValue && !profileRevision.HasValue) return false;
        sourceRevision ??= repository ? configuration : null;
        if (profileRevision.HasValue && !sourceRevision.HasValue) return false;
        parsed = new(result!, key!, citation!, configuration, sourceRevision, profileRevision);
        return true;
    }

    private static bool TryPositive(string? text, out int? value)
    {
        value = null;
        if (text is null) return true;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed < 1) return false;
        value = parsed;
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

    private static bool IsId(string? id) => id is { Length: 64 }
        && id.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static IResult NotAvailable() => Results.NotFound(new
    {
        error = "El conocimiento documental no está disponible en este espacio."
    });
}
