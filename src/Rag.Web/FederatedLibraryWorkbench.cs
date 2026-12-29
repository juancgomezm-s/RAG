using System.Text;
using System.Text.Json.Serialization;
using Rag.Core;

namespace Rag.Web;

internal sealed record FederatedLibraryQueryInput(
    List<string>? LibraryIds, string? Query, string? Mode,
    int? PerLibraryTopK = null, int? MaxContextUtf8Bytes = null);

internal sealed record FederatedLibraryCapabilities(
    bool FederatedLibrarySearch, bool HybridAvailable, int MaxLibraries,
    int MaxResultsPerLibrary, int MaxContextUtf8Bytes, int DefaultContextUtf8Bytes);

internal sealed record FederatedLibraryCatalogItem(
    string LibraryId, string Status, string? PublicationId, DateTimeOffset? PublishedUtc,
    int PublishedDocuments, int AccessibleDocuments, string? Code);

internal sealed record FederatedLibraryCatalogResponse(
    string Mode, FederatedLibraryCapabilities Capabilities, List<FederatedLibraryCatalogItem> Libraries);

internal sealed record FederatedLibraryHitView(
    int? Rank, string EvidenceId, string ResourceId, string VersionId, string UnitPath, string Text,
    bool Anchor, List<int> RequestedByRanks, int? PdfPage, long? ByteOffset, long? ByteLength,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentDocxLocator? Docx,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentCsvLocator? Csv,
    string CitationHref)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DocumentXlsxLocator? Xlsx { get; init; }
}

internal sealed record FederatedLibraryQueryGroup(
    string LibraryId, string? PublicationId, string Status, string? Code, string? Message,
    bool Limited, List<FederatedLibraryHitView> Hits);

internal sealed record FederatedLibraryQueryResponse(
    string Mode, string Status, bool Limited, int MaxContextUtf8Bytes, List<FederatedLibraryQueryGroup> Groups);

internal sealed record FederatedLibraryCitationView(
    string LibraryId, string PublicationId, string EvidenceId, string ResourceId, string VersionId,
    string UnitPath, string SourceSha256, string Text, int? PdfPage, long? ByteOffset, long? ByteLength,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentDocxLocator? Docx,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentCsvLocator? Csv,
    string ContentType, string FileDownloadName, string OriginalHref)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DocumentXlsxLocator? Xlsx { get; init; }
}

internal sealed class FederatedLibraryCitationUnavailableException()
    : InvalidOperationException("La cita ya no está disponible.");

/// <summary>
/// Read-only adapter for a bounded, explicit set of document libraries. It deliberately queries
/// each publication independently, keeps local ranks separate, and never invokes generation.
/// </summary>
internal sealed class FederatedLibraryWorkbench
{
    internal const int MaximumLibraries = 4;
    internal const int MaximumResultsPerLibrary = 10;
    internal const int MaximumContextUtf8Bytes = 32 * 1024;
    internal const int DefaultContextUtf8Bytes = 16 * 1024;
    private const int QueryDeadlineSeconds = 30;
    private const int MaximumQueryCharacters = 512;
    private const int MaximumLibraryDocuments = 8;
    private const string EmbeddingSpaceMismatchMessage = "Modelo, huella o dimensión del proveedor incompatible con el índice.";

    private readonly Workspace _workspace;
    private readonly string[] _allowedLibraryIds;
    private readonly HashSet<string> _allowedLibrarySet;
    private readonly DocumentEmbeddingConfiguration? _embeddingConfiguration;

    public FederatedLibraryWorkbench(string stateDirectory,
        IReadOnlyList<string> allowedLibraryIds, DocumentEmbeddingConfiguration? embeddings)
    {
        ArgumentNullException.ThrowIfNull(allowedLibraryIds);
        Wire.Require(allowedLibraryIds.Count is >= 1 and <= MaximumLibraries
            && allowedLibraryIds.All(IsValidLibraryId)
            && allowedLibraryIds.Distinct(StringComparer.Ordinal).Count() == allowedLibraryIds.Count,
            "La allowlist de bibliotecas debe contener entre uno y cuatro IDs distintos.");

        _allowedLibraryIds = allowedLibraryIds.ToArray();
        _allowedLibrarySet = _allowedLibraryIds.ToHashSet(StringComparer.Ordinal);
        _embeddingConfiguration = embeddings;
        _workspace = Workspace.OpenReadOnly(Paths.Full(stateDirectory));

        foreach (var id in _allowedLibraryIds)
        {
            if (_workspace.GetDocumentLibraryAdministration(id) is null)
                throw new ArgumentException("La allowlist contiene una biblioteca no registrada.", nameof(allowedLibraryIds));
        }
    }

    public FederatedLibraryCatalogResponse Catalog()
    {
        var libraries = _allowedLibraryIds.Select(ReadCatalogItem).ToList();
        return new("federated", new(true, _embeddingConfiguration is not null, MaximumLibraries,
            MaximumResultsPerLibrary, MaximumContextUtf8Bytes, DefaultContextUtf8Bytes), libraries);
    }

    public async Task<FederatedLibraryQueryResponse> QueryAsync(
        FederatedLibraryQueryInput input, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(input);
        var ids = ValidateRequest(input);
        var query = input.Query!.Trim();
        var mode = input.Mode!;
        var perLibraryTopK = input.PerLibraryTopK ?? 5;
        var maxContextUtf8Bytes = input.MaxContextUtf8Bytes ?? DefaultContextUtf8Bytes;
        var quotas = SplitBudget(maxContextUtf8Bytes, ids.Count);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(QueryDeadlineSeconds));

        IDocumentEmbeddings? embeddings = null;
        var providerCreationFailed = false;
        if (mode == "hybrid" && _embeddingConfiguration is not null)
        {
            try { embeddings = _embeddingConfiguration.Create(); }
            catch (Exception ex) when (IsNonFatal(ex)) { providerCreationFailed = true; }
        }

        var groups = new List<FederatedLibraryQueryGroup>(ids.Count);
        try
        {
            for (var i = 0; i < ids.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var id = ids[i];
                if (deadline.IsCancellationRequested)
                {
                    groups.Add(Group(id, null, "timed_out", "request_timeout", "La consulta superó el tiempo permitido."));
                    for (var rest = i + 1; rest < ids.Count; rest++)
                        groups.Add(Group(ids[rest], null, "not_started", "request_timeout", "La consulta no se inició antes del límite de tiempo."));
                    break;
                }

                try
                {
                    groups.Add(await QueryOneAsync(id, query, mode, perLibraryTopK, quotas[i], embeddings,
                        providerCreationFailed, deadline.Token).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    if (deadline.IsCancellationRequested)
                    {
                        groups.Add(Group(id, CurrentPublication(id), "timed_out", "request_timeout", "La consulta superó el tiempo permitido."));
                        for (var rest = i + 1; rest < ids.Count; rest++)
                            groups.Add(Group(ids[rest], null, "not_started", "request_timeout", "La consulta no se inició antes del límite de tiempo."));
                        break;
                    }
                    groups.Add(Group(id, CurrentPublication(id), "timed_out", "request_timeout", "La consulta de esta biblioteca expiró."));
                }
                catch (TimeoutException)
                {
                    groups.Add(Group(id, CurrentPublication(id), "timed_out", "request_timeout", "La consulta de esta biblioteca expiró."));
                    if (deadline.IsCancellationRequested)
                    {
                        for (var rest = i + 1; rest < ids.Count; rest++)
                            groups.Add(Group(ids[rest], null, "not_started", "request_timeout", "La consulta no se inició antes del límite de tiempo."));
                        break;
                    }
                }
                catch (Exception ex) when (IsNonFatal(ex))
                {
                    if (ex is FederatedLibrarySourceChangedException)
                        groups.Add(Group(id, CurrentPublication(id), "failed", "source_changed",
                            "La publicación cambió durante la consulta."));
                    else if (IsEmbeddingSpaceMismatch(ex))
                        groups.Add(Group(id, CurrentPublication(id), "incompatible_provider", "embedding_space_incompatible",
                            "El espacio del proveedor no es compatible con esta publicación."));
                    else
                        groups.Add(Group(id, CurrentPublication(id), "failed", "source_unavailable",
                            "No se pudo consultar esta biblioteca."));
                }
            }
        }
        finally
        {
            embeddings?.Dispose();
        }

        cancellation.ThrowIfCancellationRequested();
        var limited = groups.Any(group => group.Limited);
        var complete = !limited && groups.All(group => group.Status is "results" or "empty");
        return new(mode, complete ? "complete" : "partial", limited, maxContextUtf8Bytes, groups);
    }

    public (FederatedLibraryCitationView View, CitedOriginal? Original) Citation(
        string libraryId, string publicationId, string evidenceId,
        CancellationToken cancellation, bool includeOriginal = false)
    {
        if (!_allowedLibrarySet.Contains(libraryId) || !IsDigest(publicationId) || !IsDigest(evidenceId))
            throw new FederatedLibraryCitationUnavailableException();

        DocumentLibraryCitation resolved;
        try
        {
            resolved = _workspace.ResolveDocumentLibraryCitation(libraryId, evidenceId, cancellation, publicationId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsNonFatal(ex))
        {
            throw new FederatedLibraryCitationUnavailableException();
        }

        cancellation.ThrowIfCancellationRequested();
        if (!string.Equals(resolved.Generation, publicationId, StringComparison.Ordinal))
            throw new FederatedLibraryCitationUnavailableException();

        var document = resolved.Document;
        var segment = resolved.Segment;
        var location = segment.Location;
        var docx = location.Docx;
        var csv = location.Csv;
        var xlsx = location.Xlsx;
        Wire.Require(xlsx is null || resolved.XlsxOrigin is not null, "La cita XLSX no conserva origen revalidado.");
        Wire.Require((document.CsvExtractor is not null) == (csv is not null),
            "La cita CSV no coincide con el extractor del documento.");
        Wire.Require(Path.GetExtension(document.Path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            == (csv is not null), "La cita CSV no coincide con el archivo original resuelto.");
        Wire.Require(csv is null || resolved.CsvOrigin is not null,
            "La cita CSV no conserva un origen revalidado.");
        var page = docx is null && csv is null && xlsx is null ? location.PdfPage : null;
        long? byteOffset = docx is null && csv is null && xlsx is null && page is null ? location.ByteOffset : null;
        long? byteLength = docx is null && csv is null && xlsx is null && page is null ? location.ByteLength : null;
        var fileName = SafeFileName(document.Path);
        var contentType = ContentType(fileName);
        var originalHref = OriginalHref(libraryId, publicationId, evidenceId);
        var view = new FederatedLibraryCitationView(libraryId, publicationId, evidenceId, document.ResourceId,
            document.VersionId, document.Path, document.Sha256, segment.Text, page, byteOffset, byteLength,
            docx, csv, contentType, fileName, originalHref) { Xlsx = xlsx };
        var original = !includeOriginal ? null
            : xlsx is not null ? resolved.XlsxBytes
            : csv is not null ? resolved.CsvBytes
            : docx is not null ? resolved.DocxBytes
            : page.HasValue ? resolved.PdfBytes
            : resolved.TextBytes;
        var cited = CitedOriginal.From(original, includeOriginal ? resolved.OriginalPath : null);
        if (includeOriginal && cited is null) throw new FederatedLibraryCitationUnavailableException();
        return (view, cited);
    }

    private async Task<FederatedLibraryQueryGroup> QueryOneAsync(string libraryId, string query, string mode,
        int perLibraryTopK, int maxContextBytes, IDocumentEmbeddings? embeddings, bool providerCreationFailed,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var admin = _workspace.GetDocumentLibraryAdministration(libraryId);
        if (admin is null)
            return Group(libraryId, null, "unavailable", "library_blocked", "La biblioteca no está disponible.");

        var status = admin.Library;
        var publicationId = status.PublishedId;
        if (status.Blocked is not null)
            return Group(libraryId, publicationId, "unavailable", "library_blocked", "La biblioteca está bloqueada.");
        if (publicationId is null)
            return Group(libraryId, null, "unavailable", "no_publication", "La biblioteca todavía no tiene publicación.");
        if (status.AccessibleDocuments <= 0)
            return Group(libraryId, publicationId, "unavailable", "no_accessible_documents", "La biblioteca no tiene documentos accesibles.");
        if (mode == "hybrid")
        {
            if (_embeddingConfiguration is null)
                return Group(libraryId, publicationId, "incompatible_provider", "provider_missing", "La búsqueda híbrida requiere un provider configurado.");
            if (providerCreationFailed || embeddings is null)
                return Group(libraryId, publicationId, "failed", "source_unavailable", "No se pudo iniciar el provider configurado.");
            if (!_embeddingConfiguration.ResolvesExecutionAtUse
                && _embeddingConfiguration.Space != admin.PublishedSpace)
                return Group(libraryId, publicationId, "incompatible_provider", "embedding_space_incompatible",
                    "El espacio del provider no es compatible con esta publicación.");
        }

        FederatedLibraryQueryGroup result;
        if (mode == "lexical")
        {
            var search = _workspace.SearchDocumentLibraryLexical(libraryId,
                new(query, DocumentHybridMode.Lexical, Match: "any", TopK: perLibraryTopK), cancellation);
            var currentAdmin = _workspace.GetDocumentLibraryAdministration(libraryId);
            if (currentAdmin?.Library.PublishedId != search.PublicationId)
                throw new FederatedLibrarySourceChangedException();
            var hits = new List<FederatedLibraryHitView>();
            var usedBytes = 0;
            var limited = search.Search?.Limited == true;
            foreach (var hit in search.Search?.Hits ?? [])
            {
                cancellation.ThrowIfCancellationRequested();
                var textBytes = Encoding.UTF8.GetByteCount(hit.Segment.Text);
                if (hits.Count >= perLibraryTopK || textBytes > maxContextBytes - usedBytes)
                {
                    limited = true;
                    continue;
                }
                var verified = RevalidateHit(libraryId, search.PublicationId, hit.Segment,
                    hit.Citation.SourceSha256, cancellation);
                usedBytes += textBytes;
                hits.Add(ToHit(libraryId, search.PublicationId, hit.Rank, verified,
                    anchor: true, [hit.Rank]));
            }
            result = new(libraryId, search.PublicationId, hits.Count == 0 ? "empty" : "results",
                null, null, limited, hits);
        }
        else
        {
            var context = new DocumentHybridContextSpec(
                new(query, DocumentHybridMode.Hybrid, Match: "any", TopK: perLibraryTopK),
                NeighborRadius: 1, MaxResources: MaximumLibraryDocuments,
                MaxSegments: perLibraryTopK, MaxUtf8Bytes: Math.Max(1, maxContextBytes));
            var queryResult = await _workspace.SearchDocumentLibraryAsync(libraryId, context, embeddings!, cancellation)
                .ConfigureAwait(false);
            var currentAdmin = _workspace.GetDocumentLibraryAdministration(libraryId);
            if (currentAdmin?.Library.PublishedId != queryResult.Generation)
                throw new FederatedLibrarySourceChangedException();
            var report = queryResult.Context;
            var candidates = report?.Context.Fragments
                .OrderBy(fragment => fragment.RequestedByRanks.Count == 0 ? int.MaxValue : fragment.RequestedByRanks.Min())
                .ThenByDescending(fragment => fragment.Anchor)
                .ThenBy(fragment => fragment.UnitPath, StringComparer.Ordinal)
                .ThenBy(fragment => fragment.Segment.Number)
                .ToList() ?? [];
            var citationsByEvidence = report?.Citations.ToDictionary(item => item.Evidence.Id, StringComparer.Ordinal)
                ?? new Dictionary<string, DocumentContextCitation>(StringComparer.Ordinal);
            var hits = new List<FederatedLibraryHitView>();
            var usedBytes = 0;
            var limited = report?.Limited == true;
            foreach (var fragment in candidates)
            {
                cancellation.ThrowIfCancellationRequested();
                var textBytes = Encoding.UTF8.GetByteCount(fragment.Segment.Text);
                if (hits.Count >= perLibraryTopK || textBytes > maxContextBytes - usedBytes)
                {
                    limited = true;
                    continue;
                }
                if (!citationsByEvidence.TryGetValue(fragment.Segment.EvidenceId, out var citation))
                    throw new FederatedLibrarySourceChangedException();
                var verified = RevalidateHit(libraryId, queryResult.Generation, fragment.Segment,
                    citation.Evidence.SourceSha256, cancellation);
                usedBytes += textBytes;
                var requestedBy = fragment.RequestedByRanks.Distinct().Order().ToList();
                var rank = fragment.Anchor && requestedBy.Count > 0 ? requestedBy[0] : (int?)null;
                hits.Add(ToHit(libraryId, queryResult.Generation, rank, verified, fragment.Anchor, requestedBy));
            }
            if (candidates.Count == 0 && report is not null && report.Search.Hits.Count > 0) limited = true;
            result = new(libraryId, queryResult.Generation, hits.Count == 0 ? "empty" : "results",
                null, null, limited, hits);
        }

        return result;
    }

    private FederatedLibraryCatalogItem ReadCatalogItem(string libraryId)
    {
        var admin = _workspace.GetDocumentLibraryAdministration(libraryId);
        if (admin is null)
            return new(libraryId, "blocked", null, null, 0, 0, "library_blocked");
        var status = admin.Library;
        if (status.Blocked is not null)
            return new(libraryId, "blocked", status.PublishedId, status.PublishedUtc,
                status.PublishedDocuments, status.AccessibleDocuments, "library_blocked");
        if (status.PublishedId is null)
            return new(libraryId, "unpublished", null, null, status.PublishedDocuments,
                status.AccessibleDocuments, "no_publication");
        if (status.AccessibleDocuments == 0)
            return new(libraryId, "no_accessible_documents", status.PublishedId, status.PublishedUtc,
                status.PublishedDocuments, 0, "no_accessible_documents");
        return new(libraryId, "available", status.PublishedId, status.PublishedUtc,
            status.PublishedDocuments, status.AccessibleDocuments, null);
    }

    private List<string> ValidateRequest(FederatedLibraryQueryInput input)
    {
        var ids = input.LibraryIds;
        var query = input.Query?.Trim();
        var perLibraryTopK = input.PerLibraryTopK ?? 5;
        var maxContextBytes = input.MaxContextUtf8Bytes ?? DefaultContextUtf8Bytes;
        Wire.Require(ids is { Count: >= 1 and <= MaximumLibraries }
            && ids.All(IsValidLibraryId)
            && ids.Distinct(StringComparer.Ordinal).Count() == ids.Count,
            "Selecciona entre una y cuatro bibliotecas distintas.");
        Wire.Require(ids.All(_allowedLibrarySet.Contains), "Una o más bibliotecas no están permitidas en este host.");
        Wire.Require(query is { Length: > 0 and <= MaximumQueryCharacters }, "La consulta debe contener entre uno y 512 caracteres.");
        Wire.Require(input.Mode is "lexical" or "hybrid", "Selecciona el modo lexical o hybrid.");
        Wire.Require(perLibraryTopK is >= 1 and <= MaximumResultsPerLibrary,
            "El máximo por biblioteca debe estar entre uno y diez.");
        Wire.Require(maxContextBytes is >= 1 and <= MaximumContextUtf8Bytes,
            "El presupuesto de contexto debe estar entre uno y 32768 bytes.");
        return ids!;
    }

    private DocumentLibraryCitation RevalidateHit(string libraryId, string publicationId,
        DocumentSegment expected, string expectedSourceSha256, CancellationToken cancellation)
    {
        DocumentLibraryCitation resolved;
        try
        {
            resolved = _workspace.ResolveDocumentLibraryCitation(libraryId, expected.EvidenceId, cancellation, publicationId);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsNonFatal(ex)) { throw new FederatedLibrarySourceChangedException(); }

        cancellation.ThrowIfCancellationRequested();
        if (resolved.Generation != publicationId || resolved.Document.Sha256 != expectedSourceSha256
            || resolved.Segment.EvidenceId != expected.EvidenceId || resolved.Segment.Id != expected.Id
            || resolved.Segment.Sha256 != expected.Sha256 || resolved.Segment.Text != expected.Text
            || Wire.Encode(resolved.Segment.Location) != Wire.Encode(expected.Location)
            || (resolved.Document.XlsxExtractor is not null) != (resolved.Segment.Location.Xlsx is not null)
            || Path.GetExtension(resolved.Document.Path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) != (resolved.Segment.Location.Xlsx is not null)
            || (resolved.Document.CsvExtractor is not null) != (resolved.Segment.Location.Csv is not null)
            || Path.GetExtension(resolved.Document.Path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                != (resolved.Segment.Location.Csv is not null))
            throw new FederatedLibrarySourceChangedException();
        if (expected.Location.Csv is not null && resolved.CsvOrigin is null)
            throw new FederatedLibrarySourceChangedException();
        return resolved;
    }

    private static FederatedLibraryHitView ToHit(string libraryId, string publicationId, int? rank,
        DocumentLibraryCitation resolved,
        bool anchor, List<int> requestedByRanks)
    {
        var segment = resolved.Segment;
        var location = segment.Location;
        var docx = location.Docx;
        var csv = location.Csv;
        var xlsx = location.Xlsx;
        Wire.Require(xlsx is null || resolved.XlsxOrigin is not null, "La cita XLSX no conserva origen revalidado.");
        Wire.Require((resolved.Document.CsvExtractor is not null) == (csv is not null),
            "La cita CSV no coincide con el extractor del documento.");
        Wire.Require(Path.GetExtension(resolved.Document.Path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            == (csv is not null), "La cita CSV no coincide con el archivo original resuelto.");
        Wire.Require(csv is null || resolved.CsvOrigin is not null,
            "La cita CSV no conserva un origen revalidado.");
        var page = docx is null && csv is null && xlsx is null ? location.PdfPage : null;
        long? byteOffset = docx is null && csv is null && xlsx is null && page is null ? location.ByteOffset : null;
        long? byteLength = docx is null && csv is null && xlsx is null && page is null ? location.ByteLength : null;
        return new(rank, segment.EvidenceId, resolved.Document.ResourceId, resolved.Document.VersionId,
            resolved.Document.Path, segment.Text, anchor, requestedByRanks, page, byteOffset, byteLength, docx, csv,
            CitationHref(libraryId, publicationId, segment.EvidenceId)) { Xlsx = xlsx };
    }

    private string? CurrentPublication(string libraryId)
    {
        try { return _workspace.GetDocumentLibraryStatus(libraryId).PublishedId; }
        catch (Exception ex) when (IsNonFatal(ex)) { return null; }
    }

    private static FederatedLibraryQueryGroup Group(string id, string? publicationId, string status,
        string code, string message) => new(id, publicationId, status, code, message, false, []);

    private static int[] SplitBudget(int total, int count)
    {
        var each = total / count;
        var remainder = total % count;
        return Enumerable.Range(0, count).Select(index => each + (index < remainder ? 1 : 0)).ToArray();
    }

    private static bool IsValidLibraryId(string? id) => id is { Length: >= 1 and <= 64 }
        && id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool IsEmbeddingSpaceMismatch(Exception ex) =>
        ex is InvalidOperationException && string.Equals(ex.Message, EmbeddingSpaceMismatchMessage, StringComparison.Ordinal);

    private static bool IsNonFatal(Exception ex) => ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;

    private static string CitationHref(string libraryId, string publicationId, string evidenceId) =>
        $"/api/library-evidence/{Uri.EscapeDataString(libraryId)}/{Uri.EscapeDataString(publicationId)}/{Uri.EscapeDataString(evidenceId)}";

    private static string OriginalHref(string libraryId, string publicationId, string evidenceId) =>
        CitationHref(libraryId, publicationId, evidenceId) + "/original";

    private static string SafeFileName(string relativePath)
    {
        var fileName = Path.GetFileName(relativePath);
        Wire.Require(!string.IsNullOrWhiteSpace(fileName)
            && fileName.IndexOfAny(['\r', '\n', '\0', '/', '\\']) < 0,
            "El original de la cita no está disponible.");
        if (Path.GetExtension(fileName).Equals(".csv", StringComparison.OrdinalIgnoreCase))
        {
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var safeStem = new string(stem.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is ' ' or '-' or '_' or '(' or ')')
                .Take(100).ToArray()).Trim();
            return (safeStem.Length == 0 ? "documento" : safeStem) + ".csv";
        }
        return fileName;
    }

    private static string ContentType(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".csv" => "text/csv; charset=utf-8",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pdf" => "application/pdf",
        ".txt" => "text/plain; charset=utf-8",
        ".md" => "text/markdown; charset=utf-8",
        _ => throw new FederatedLibraryCitationUnavailableException()
    };

    private sealed class FederatedLibrarySourceChangedException()
        : InvalidOperationException("La publicación cambió durante la consulta.");
}
