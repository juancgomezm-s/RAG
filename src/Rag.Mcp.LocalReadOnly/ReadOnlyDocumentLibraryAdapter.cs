using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Mcp.LocalReadOnly;

public sealed record LocalToolResult(object StructuredContent, bool IsError = false);

/// <summary>
/// Read-only facade over one library selected by the process owner at startup.
/// It never accepts a library id from an MCP caller.
/// </summary>
public sealed partial class ReadOnlyDocumentLibraryAdapter
{
    public const string ScopeName = "personal-local";
    public const int MaximumQueryLength = 512;
    public const int MaximumHits = 10;
    public const int MaximumResultBytes = 16 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 16
    };

    private readonly Workspace _workspace;
    private readonly string _stateDirectory;
    private readonly string _libraryId;

    public ReadOnlyDocumentLibraryAdapter(Workspace workspace, string stateDirectory, string libraryId)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        if (!ReadOnlyWorkspaceGuard.ValidLibraryId(libraryId)) throw new ArgumentException("Invalid fixed library id.", nameof(libraryId));
        _stateDirectory = Paths.Full(stateDirectory);
        // Retain the constructor contract, but never inherit a caller's writable store
        // (or one mounted at a different path) for the configured personal-local scope.
        _workspace = Workspace.OpenReadOnly(_stateDirectory);
        _libraryId = libraryId;
        ReadOnlyWorkspaceGuard.ValidateStateDirectory(_stateDirectory);
        ReadOnlyWorkspaceGuard.ValidateCitationLocks(_stateDirectory, _workspace, _libraryId);
        if (_workspace.GetDocumentLibraryStatus(_libraryId).PublishedId is null)
            throw new InvalidOperationException("The configured library must already have a current publication.");
    }

    public static string[] ToolNames { get; } = ["search_library", "open_citation", "retrieve_context"];

    public LocalToolResult Call(string name, JsonElement arguments, CancellationToken cancellation = default)
    {
        try
        {
            if (arguments.ValueKind != JsonValueKind.Object)
                return Error("invalid_arguments", "Arguments must be an object.");

            return name switch
            {
                "search_library" => Search(arguments, cancellation),
                "open_citation" => OpenCitation(arguments, cancellation),
                "retrieve_context" => RetrieveContext(arguments, cancellation),
                _ => Error("unknown_tool", "The requested tool is not available.")
            };
        }
        catch (OperationCanceledException)
        {
            return Error("cancelled", "The read request was cancelled.");
        }
        catch (ArgumentException)
        {
            return Error("invalid_arguments", "Tool arguments are invalid or outside the allowed limits.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Do not return storage paths, source text, or exception messages to the caller.
            return name == "open_citation"
                ? Error("citation_unavailable", "The citation is unavailable in the accessible publication or failed original validation.")
                : Error("library_unavailable", "The configured library is unavailable in its current accessible publication.");
        }
        catch (Exception)
        {
            return Error("read_failed", "The read request could not be completed.");
        }
    }

    private LocalToolResult Search(JsonElement arguments, CancellationToken cancellation)
    {
        EnsureOnlyProperties(arguments, "query", "match", "maxHits");
        var query = RequiredString(arguments, "query", MaximumQueryLength);
        if (string.IsNullOrWhiteSpace(query)) return Error("invalid_arguments", "query must contain non-whitespace text.");
        var match = OptionalString(arguments, "match") ?? "all";
        if (match is not ("all" or "any")) return Error("invalid_arguments", "match must be all or any.");
        var maxHits = OptionalInteger(arguments, "maxHits") ?? 5;
        if (maxHits is < 1 or > MaximumHits) return Error("invalid_arguments", "maxHits must be between 1 and 10.");

        ReadOnlyWorkspaceGuard.ValidateCitationLocks(_stateDirectory, _workspace, _libraryId, cancellation);
        var result = _workspace.SearchDocumentLibraryLexical(_libraryId,
            new DocumentHybridSearchSpec(query, DocumentHybridMode.Lexical, Match: match,
                LexicalWindow: 50, VectorWindow: 50, TopK: maxHits), cancellation);

        var report = result.Search;
        var lexicalTerms = report?.Lexical.ToDictionary(x => x.SegmentId, x => x.MatchedTerms, StringComparer.Ordinal)
            ?? new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var hits = report?.Hits.Select(hit =>
        {
            if (!Paths.SafeRelative(hit.UnitPath) || !IsDigest(hit.Segment.EvidenceId))
                throw new InvalidOperationException("The published citation shape is invalid.");
            return new
            {
                rank = hit.Rank,
                evidenceId = hit.Segment.EvidenceId,
                relativePath = hit.UnitPath,
                segmentNumber = hit.Segment.Number,
                segmentSha256 = hit.Segment.Sha256,
                matchedTerms = lexicalTerms.GetValueOrDefault(hit.Segment.Id) ?? []
            };
        }).ToList() ?? [];

        return LimitResult(new
        {
            scope = ScopeName,
            libraryId = _libraryId,
            publicationId = result.PublicationId,
            mode = "lexical",
            query,
            match,
            hits,
            limited = report?.Limited ?? false,
            contentTrust = "untrusted-data"
        });
    }

    private LocalToolResult OpenCitation(JsonElement arguments, CancellationToken cancellation)
    {
        EnsureOnlyProperties(arguments, "evidenceId");
        var evidenceId = RequiredString(arguments, "evidenceId", 64);
        if (!IsDigest(evidenceId)) return Error("invalid_arguments", "evidenceId must be a lowercase SHA-256 identifier.");

        ReadOnlyWorkspaceGuard.ValidateCitationLocks(_stateDirectory, _workspace, _libraryId, cancellation);
        // This Core API reapplies current revocation/publication checks and validates original bytes.
        var citation = _workspace.ResolveDocumentLibraryCitation(_libraryId, evidenceId, cancellation);
        if (!Paths.SafeRelative(citation.Document.Path) || citation.Segment.Text.Length > 8192
            || Encoding.UTF8.GetByteCount(citation.Segment.Text) > 16 * 1024)
            return Error("response_too_large", "The verified citation exceeds the response limit.");

        object location;
        string excerptKind;
        object? verifiedOrigin = null;
        if (citation.Segment.Location.Csv is { } csv)
        {
            // Core returns CSV bytes only after reparsing and revalidating the source, origin,
            // locator, text and hashes. Never expose those bytes or imply raw-file offsets here.
            var origin = citation.CsvOrigin;
            if (citation.CsvBytes is not { Length: > 0 } && citation.OriginalPath is null || origin is null
                || string.IsNullOrWhiteSpace(origin.StableResourceId)
                || string.IsNullOrWhiteSpace(origin.ContentVersionId)
                || origin.Extractor != "csv-utf8-header/1"
                || !IsDigest(origin.ExtractionSha256) || !IsDigest(origin.HeaderSha256)
                || origin.DataRowCount is < 1 or > 100_000 || origin.ColumnCount is < 1 or > 64
                || csv.RowOrdinal < 2 || csv.RowOrdinal > origin.DataRowCount + 1
                || csv.ColumnStart != 1 || csv.ColumnEnd != origin.ColumnCount
                || csv.HeaderSha256 != origin.HeaderSha256 || !IsDigest(csv.RowSha256)
                || csv.TextUtf8Start != 0
                || csv.TextUtf8Length != Encoding.UTF8.GetByteCount(citation.Segment.Text))
                return Error("citation_unavailable", "The CSV citation failed original validation.");

            verifiedOrigin = new
            {
                stableResourceId = origin.StableResourceId,
                contentVersionId = origin.ContentVersionId,
                extractor = origin.Extractor,
                extractionSha256 = origin.ExtractionSha256,
                dataRowCount = origin.DataRowCount,
                columnCount = origin.ColumnCount,
                headerSha256 = origin.HeaderSha256
            };

            location = new
            {
                csv = new
                {
                    rowOrdinal = csv.RowOrdinal,
                    columnStart = csv.ColumnStart,
                    columnEnd = csv.ColumnEnd,
                    headerSha256 = csv.HeaderSha256,
                    rowSha256 = csv.RowSha256,
                    textUtf8Start = csv.TextUtf8Start,
                    textUtf8Length = csv.TextUtf8Length
                }
            };
            excerptKind = "verified-csv-derived-text-segment";
        }
        else if (citation.Document.Path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
        {
            // A CSV source without its verified row locator must never fall back to raw byte ranges.
            return Error("citation_unavailable", "The CSV citation failed original validation.");
        }
        else
        {
            location = new
            {
                byteOffset = citation.Segment.Location.ByteOffset,
                byteLength = citation.Segment.Location.ByteLength,
                pdfPage = citation.Segment.Location.PdfPage,
                docx = citation.Segment.Location.Docx
            };
            excerptKind = citation.Segment.Location.Docx is not null
                ? "verified-docx-derived-text-segment"
                : citation.Segment.Location.PdfPage is null
                    ? "verified-original-text-segment" : "verified-original-pdf-extracted-text-segment";
        }

        var result = new Dictionary<string, object?>
        {
            ["scope"] = ScopeName,
            ["libraryId"] = _libraryId,
            ["publicationId"] = citation.Generation,
            ["evidenceId"] = citation.Segment.EvidenceId,
            ["relativePath"] = citation.Document.Path,
            ["originalSha256"] = citation.Document.Sha256,
            ["segmentNumber"] = citation.Segment.Number,
            ["segmentSha256"] = citation.Segment.Sha256,
            ["location"] = location,
            ["excerptKind"] = excerptKind,
            ["contentTrust"] = "untrusted-data",
            ["text"] = citation.Segment.Text
        };
        if (verifiedOrigin is not null) result["origin"] = verifiedOrigin;
        return LimitResult(result);
    }

    private static LocalToolResult LimitResult(object content)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(content, JsonOptions);
        return bytes.Length <= MaximumResultBytes
            ? new LocalToolResult(JsonDocument.Parse(bytes).RootElement.Clone())
            : Error("response_too_large", "The result exceeds the local response limit.");
    }

    private static LocalToolResult Error(string code, string message) => new(new { error = new { code, message } }, true);

    private static void EnsureOnlyProperties(JsonElement obj, params string[] allowed)
    {
        var set = allowed.ToHashSet(StringComparer.Ordinal);
        foreach (var property in obj.EnumerateObject())
            if (!set.Contains(property.Name)) throw new ArgumentException("Unexpected tool argument.");
    }

    private static string RequiredString(JsonElement obj, string name, int maximumLength)
    {
        if (!obj.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            throw new ArgumentException("Required string argument is missing.");
        var text = value.GetString()!;
        if (text.Length is < 1 || text.Length > maximumLength) throw new ArgumentException("String argument is outside the allowed length.");
        return text;
    }

    private static string? OptionalString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String) throw new ArgumentException("Optional string argument has the wrong type.");
        return value.GetString();
    }

    private static int? OptionalInteger(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
            throw new ArgumentException("Optional integer argument has the wrong type.");
        return result;
    }

    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
