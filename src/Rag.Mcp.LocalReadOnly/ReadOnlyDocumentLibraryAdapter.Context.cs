using System.Text.Json;

namespace Rag.Mcp.LocalReadOnly;

public sealed partial class ReadOnlyDocumentLibraryAdapter
{
    private sealed record ContextCitation(int Rank, JsonElement Citation);
    private sealed record ContextOmission(string EvidenceId, string Reason);

    private LocalToolResult RetrieveContext(JsonElement arguments, CancellationToken cancellation)
    {
        EnsureOnlyProperties(arguments, "query", "match", "maxHits", "maxBytes");
        var maximumBytes = OptionalInteger(arguments, "maxBytes") ?? MaximumResultBytes;
        if (maximumBytes is < 4096 or > MaximumResultBytes)
            return Error("invalid_arguments", "maxBytes must be between 4096 and 16384.");
        var searchArguments = arguments.EnumerateObject().Where(x => x.Name != "maxBytes")
            .ToDictionary(x => x.Name, x => x.Value.Clone(), StringComparer.Ordinal);
        var searchResult = Search(JsonSerializer.SerializeToElement(searchArguments), cancellation);
        if (searchResult.IsError) return searchResult;
        var search = JsonSerializer.SerializeToElement(searchResult.StructuredContent, JsonOptions);
        var publication = search.GetProperty("publicationId").GetString();
        var hits = search.GetProperty("hits").EnumerateArray().ToArray();
        var citations = new List<ContextCitation>();
        var omissions = new List<ContextOmission>();
        object Packet() => new
        {
            scope = ScopeName, libraryId = _libraryId, publicationId = publication,
            mode = "lexical-verified-context", query = search.GetProperty("query").GetString(),
            match = search.GetProperty("match").GetString(), matchedHits = hits.Length,
            includedHits = citations.Count, status = hits.Length == 0 ? "empty" : omissions.Count > 0 || search.GetProperty("limited").GetBoolean() ? "partial" : "complete",
            searchLimited = search.GetProperty("limited").GetBoolean(), maximumBytes,
            citations, omissions, contentTrust = "untrusted-data", generatedAnswer = false,
            scopeStatement = "Lexical matches and individually verified original citations, not a generated answer or semantic validation. Verification is sequential, not an atomic snapshot; permissions and source bytes may change after each read."
        };
        foreach (var hit in hits)
        {
            cancellation.ThrowIfCancellationRequested();
            var evidenceId = hit.GetProperty("evidenceId").GetString()!;
            var opened = Call("open_citation", JsonSerializer.SerializeToElement(new { evidenceId }), cancellation);
            if (opened.IsError)
            {
                if (cancellation.IsCancellationRequested) cancellation.ThrowIfCancellationRequested();
                omissions.Add(new(evidenceId, "citation_unavailable")); continue;
            }
            var citation = JsonSerializer.SerializeToElement(opened.StructuredContent, JsonOptions);
            if (citation.GetProperty("publicationId").GetString() != publication)
                return Error("publication_changed", "The publication changed while retrieving context; no context was returned.");
            citations.Add(new(hit.GetProperty("rank").GetInt32(), citation));
            if (JsonSerializer.SerializeToUtf8Bytes(Packet(), JsonOptions).Length > maximumBytes)
            {
                citations.RemoveAt(citations.Count - 1);
                omissions.Add(new(evidenceId, "context_byte_budget"));
            }
        }
        ReadOnlyWorkspaceGuard.ValidateCitationLocks(_stateDirectory, _workspace, _libraryId, cancellation);
        if (_workspace.GetDocumentLibraryStatus(_libraryId).PublishedId != publication)
            return Error("publication_changed", "The publication changed while retrieving context; no context was returned.");
        while (citations.Count > 0 && JsonSerializer.SerializeToUtf8Bytes(Packet(), JsonOptions).Length > maximumBytes)
        {
            var last = citations[^1]; citations.RemoveAt(citations.Count - 1);
            omissions.Add(new(last.Citation.GetProperty("evidenceId").GetString()!, "context_byte_budget"));
        }
        var packet = Packet();
        return JsonSerializer.SerializeToUtf8Bytes(packet, JsonOptions).Length <= maximumBytes
            ? LimitResult(packet) : Error("response_too_large", "The context metadata exceeds the requested byte limit.");
    }
}
