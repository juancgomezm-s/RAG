namespace Rag.Core;

/// <summary>Lexical search over a library's current visible publication.</summary>
public sealed record DocumentLibraryLexicalSearch(string PublicationId, DocumentHybridReport? Search);

public sealed partial class Workspace
{
    /// <summary>
    /// Searches only the current visible publication with the lexical ranking mode. The access
    /// read lock protects filtering and ranking from concurrent access or publication changes.
    /// </summary>
    public DocumentLibraryLexicalSearch SearchDocumentLibraryLexical(string libraryId, DocumentHybridSearchSpec spec,
        CancellationToken cancellation = default)
    {
        Wire.Require(ValidLibraryId(libraryId), "Invalid library identifier.");
        Wire.Require(spec is not null && spec.Mode == DocumentHybridMode.Lexical
            && !string.IsNullOrWhiteSpace(spec.Query) && spec.Query.Length <= 512
            && spec.Match is "all" or "any" && spec.TopK is >= 1 and <= 10
            && spec.LexicalWindow is >= 1 and <= 50 && spec.VectorWindow is >= 1 and <= 50
            && spec.QueryVector is null && spec.Space is null,
            "Lexical search is outside the supported scope or budget.");

        // The shared access lock prevents access/publication writers during filtering and ranking.
        // Subsequent reads apply the current revocation state again.
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: cancellation);
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        var publication = RequireLibraryPublication(library);
        var visible = VisibleLibraryDocuments(library).Where(x => CheckpointSegments(x) > 0).ToList();
        if (visible.Count == 0) return new(publication.Manifest.Id, null);
        if (IsIndexedLibrary(library)) return SearchIndexedLibraryLexical(libraryId, publication, visible, spec, cancellation);

        var allowedSegments = visible.SelectMany(x => x.SegmentIds).ToHashSet(StringComparer.Ordinal);
        var index = ReadLibraryIndex(publication)
            ?? throw new InvalidOperationException("The current publication has no document index.");
        var staging = LibraryWorkspace();
        var filteredIndex = staging.BuildLibraryHybridIndex(index.Spec with
        {
            CorpusResultIds = visible.Select(x => x.ResultId).Order(StringComparer.Ordinal).ToList(),
            Vectors = index.Spec.Vectors.Where(x => allowedSegments.Contains(x.SegmentId)).ToList()
        }, library.Storage == ExternalLibraryStorage, cancellation);
        var search = staging.SearchDocumentHybrid(filteredIndex, spec, cancellation);
        return new(publication.Manifest.Id, search);
    }
}
