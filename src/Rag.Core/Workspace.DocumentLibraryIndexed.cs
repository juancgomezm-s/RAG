using System.Collections.Concurrent;
using System.Diagnostics;

namespace Rag.Core;

/// <summary>
/// F7-H6: libraries whose versions, segments and vectors live in a per-library SQLite index
/// (<see cref="LibraryIndexStore"/>) instead of workspace.json. The state keeps the manifest, access and counts.
/// </summary>
public sealed partial class Workspace
{
    internal const string LibraryIndexStorage = "sqlite-index/1";
    internal const string LibraryGenerationStorage = "sqlite-index-generation/1";
    internal const string LibraryAdmittedGenerationStorage = "sqlite-index-generation/2";
    internal const int LibraryIndexedMaximumDocuments = 100_000;
    private const int IndexedEmbeddingBatch = 64;
    private const int IndexedEmbeddingSegments = 256;
    private static readonly TimeSpan IndexedCheckpointInterval = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<string, Lazy<LibraryIndexStore>> LibraryIndexStores =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, VerifiedLibraryFile> VerifiedLibraryFiles = new(StringComparer.OrdinalIgnoreCase);
    private sealed record VerifiedLibraryFile(long Length, DateTime WrittenUtc, DateTime CreatedUtc, string Sha256);
    private sealed record LibraryCitationSelection(LibraryDocument Document, DocumentSegment Segment, DocumentCorpusResult Result,
        DocumentResource Resource, DocumentCorpusPlan Plan, Snapshot Snapshot);

    private sealed record IndexedRanking(DocumentHybridSearchSpec Spec, DocumentHybridReport Search, WorkspaceState State,
        DocumentContextSpec Scope);

    /// <summary>Maximum number of documents of an indexed library.</summary>
    public static int IndexedLibraryDocumentLimit => LibraryIndexedMaximumDocuments;

    /// <summary>Legacy maintenance keeps its whole history; an indexed library keeps a rolling window of recent events.</summary>
    internal const int LegacyMaintenanceRevisionLimit = 128;
    internal const int IndexedMaintenanceRevisionLimit = 100_000_000;
    internal const int IndexedMaintenanceHistoryWindow = 4096;

    internal static int MaintenanceRevisionLimit(DocumentLibraryState library) =>
        IsIndexedLibrary(library) ? IndexedMaintenanceRevisionLimit : LegacyMaintenanceRevisionLimit;

    internal static int MaintenanceHistoryCount(DocumentLibraryState library, int revision) =>
        IsIndexedLibrary(library) ? Math.Min(revision, IndexedMaintenanceHistoryWindow) : revision;

    /// <summary>
    /// Drops the oldest events of an indexed library. A retried operation older than the window is no longer
    /// recognized as a replay, but it still fails safely: its expected revision no longer matches.
    /// </summary>
    internal static void TrimMaintenanceHistory(DocumentLibraryState library, List<LibraryMaintenanceEvent> history)
    {
        if (IsIndexedLibrary(library) && history.Count > IndexedMaintenanceHistoryWindow)
            history.RemoveRange(0, history.Count - IndexedMaintenanceHistoryWindow);
    }

    internal static bool IsIndexedLibrary(DocumentLibraryState library) => library.Storage is LibraryIndexStorage or LibraryGenerationStorage or LibraryAdmittedGenerationStorage;

    /// <summary>Documents the library admits: eight for the legacy storage, tens of thousands when indexed.</summary>
    public int DocumentLibraryCapacity(string libraryId, bool indexedWhenNew = false)
    {
        var newCapacity = indexedWhenNew ? LibraryIndexedMaximumDocuments : LibraryMaximumDocuments;
        return !File.Exists(Path.Combine(_store.DirectoryPath, "workspace.json")) ? newCapacity
            : _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId) is { } library
                ? LibraryCapacity(library) : newCapacity);
    }

    internal static string LibraryFolderLimitMessage(DocumentLibraryState library) => LibraryCapacity(library) == LibraryMaximumDocuments
        ? "La carpeta admite hasta ocho documentos en total." : $"La carpeta admite hasta {LibraryCapacity(library)} documentos en total.";

    public bool IsIndexedDocumentLibrary(string libraryId) =>
        _store.Read(state => state.DocumentLibraries?.GetValueOrDefault(libraryId) is { } library && IsIndexedLibrary(library));

    private string GenerationIndexPath(string id, string generation)
    {
        Wire.Require(ValidLibraryId(id) && Guid.TryParseExact(generation, "N", out _), "Generación de índice inválida.");
        return Path.Combine(LibraryStorage, "index", id + ".generations", generation + ".sqlite");
    }
    private string LibraryIndexPath(DocumentLibraryState library)
    {
        if (library.IndexGeneration is not { } generation) return Path.Combine(LibraryStorage, "index", library.Id + ".sqlite");
        var path = GenerationIndexPath(library.Id, generation); Paths.NoLinks(path);
        if (library.Storage == LibraryAdmittedGenerationStorage) LibraryGenerationAdmission.RequireBinding(path, LibraryAdmissionSeal(library)!);
        Wire.Require(File.Exists(path), "Falta la generación seleccionada; no se crea otro índice.");
        return path;
    }

    private LibraryIndexStore LibraryIndex(DocumentLibraryState library)
    {
        var path = Paths.Full(LibraryIndexPath(library));
        if (library.IndexGeneration is not null) { using var existing = LibraryIndexStore.OpenReadOnly(path, pooling: false); }
        // A read-only reader in the owner's process (reviews, previews) shares the owner's store and vector cache.
        if (_store.IsReadOnly && LibraryIndexStores.TryGetValue(path, out var owner) && owner.IsValueCreated) return owner.Value;
        var key = _store.IsReadOnly ? "ro|" + path : path;
        if (LibraryIndexStores.TryGetValue(key, out var open)) return open.Value;
        var store = LibraryIndexStores.GetOrAdd(key, _ => new Lazy<LibraryIndexStore>(
            () => _store.IsReadOnly ? LibraryIndexStore.OpenReadOnly(path) : LibraryIndexStore.Open(path), LazyThreadSafetyMode.PublicationOnly)).Value;
        ReleaseSupersededIndexes(library.Id, path);
        return store;
    }

    /// <summary>
    /// A library uses one index file at a time. When a compaction or its rollback selects another, the previous store and
    /// its vectors leave memory. A search that is still using it finishes normally; the files stay.
    /// </summary>
    private void ReleaseSupersededIndexes(string id, string selected)
    {
        var original = Paths.Full(Path.Combine(LibraryStorage, "index", id + ".sqlite"));
        var generations = Paths.Full(Path.Combine(LibraryStorage, "index", id + ".generations")) + Path.DirectorySeparatorChar;
        foreach (var key in LibraryIndexStores.Keys)
        {
            var file = key.StartsWith("ro|", StringComparison.Ordinal) ? key[3..] : key;
            if (file.Equals(selected, StringComparison.OrdinalIgnoreCase)
                || !file.Equals(original, StringComparison.OrdinalIgnoreCase) && !file.StartsWith(generations, StringComparison.OrdinalIgnoreCase)) continue;
            if (LibraryIndexStores.TryRemove(key, out var superseded) && superseded.IsValueCreated) superseded.Value.Dispose();
        }
    }

    /// <summary>Closes every open library index (tests and shutdown; the files stay).</summary>
    internal static void ReleaseLibraryIndexes()
    {
        WorkspaceCatalog.ReleaseCache();
        foreach (var key in LibraryIndexStores.Keys.ToList())
            if (LibraryIndexStores.TryRemove(key, out var store) && store.IsValueCreated) store.Value.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    /// <summary>Registers an indexed library before its first synchronization. Idempotent for the same folder.</summary>
    public DocumentLibraryStatus RegisterIndexedDocumentLibrary(string libraryId, string root)
    {
        Wire.Require(ValidLibraryId(libraryId), "Identificador de biblioteca inválido.");
        root = Paths.Full(root);
        Paths.Separate(root, _store.DirectoryPath);
        Wire.Require(Directory.Exists(root), "La carpeta de la biblioteca no existe.");
        using var synchronization = OpenLibraryLock("sync", create: true);
        var library = _store.Update(state =>
        {
            state.DocumentLibraries ??= new(StringComparer.Ordinal);
            if (state.DocumentLibraries.TryGetValue(libraryId, out var current))
            {
                Wire.Require(IsIndexedLibrary(current) && current.Root == root,
                    "La biblioteca ya existe con otra carpeta o con el almacenamiento anterior; usa la migración.");
                return current;
            }
            var created = new DocumentLibraryState(libraryId, root, null, null, [], null) { Storage = LibraryIndexStorage };
            state.DocumentLibraries.Add(libraryId, created);
            return created;
        });
        return LibraryStatus(library);
    }

    // ---------------------------------------------------------------- synchronization

    private async Task<DocumentLibraryState> StageIndexedLibraryDocumentsAsync(string libraryId, string root,
        List<LibraryDocument> documents, IDocumentEmbeddings embeddings, DocumentVectorSpace space,
        Func<string, string, CancellationToken, Task<DocumentPdfReport>>? extractPdfByExtractor,
        LibraryPdfBytesExtractor? extractPdfFromVerifiedBytes,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews, DocumentPdfWindowExtractor? extractPdfWindows,
        CancellationToken cancellation)
    {
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        var store = LibraryIndex(library);
        var staged = new List<LibraryCheckpoint>();
        var unembedded = new List<LibraryCheckpoint>();
        var unembeddedSegments = 0;
        var clock = Stopwatch.StartNew();
        var cancellationClock = Stopwatch.StartNew();

        async Task EmbedAsync()
        {
            if (unembedded.Count == 0) return;
            ProbeProductPublish(libraryId);
            await EmbedIndexedVersionsAsync(store, unembedded.Select(x => x.Document.VersionId).ToList(), embeddings, space,
                cancellation).ConfigureAwait(false);
            ProbeProductPublish(libraryId);
            staged.AddRange(unembedded);
            unembedded.Clear();
            unembeddedSegments = 0;
        }

        // A checkpoint is recorded only after its vectors are stored, so a recorded step is publishable.
        // The state file is rewritten at most every 30 seconds; the index itself makes the work resumable.
        void Checkpoint()
        {
            if (staged.Count == 0) return;
            var steps = staged.ToList();
            staged.Clear();
            library = ChangeLibrary(libraryId, current => current with
            {
                Pending = current.Pending! with { Completed = [.. current.Pending.Completed, .. steps] }
            });
            clock.Restart();
        }

        using var progress = new ProductScopeRelease(() => StagingProgress.TryRemove(StagingKey(libraryId), out _));
        foreach (var document in documents)
        {
            cancellation.ThrowIfCancellationRequested();
            if(cancellationClock.Elapsed>=TimeSpan.FromSeconds(1)){ProbeProductPublish(libraryId);cancellationClock.Restart();}
            var step = await StageIndexedLibraryDocumentAsync(store, libraryId, root, document, extractPdfByExtractor,
                extractPdfFromVerifiedBytes, expectedPdfPreviews, extractPdfWindows, cancellation).ConfigureAwait(false);
            if (step.Unreadable is not null) staged.Add(step);
            else if (step.Parts is { } parts)
            {
                // One part at a time: the vectors of a large document are saved as it advances and memory stays bounded.
                var done = 0;
                foreach (var version in CheckpointVersions(step))
                {
                    ProbeProductPublish(libraryId);
                    StagingProgress[StagingKey(libraryId)] = new(document.Path, "Indexing", done++, parts);
                    await EmbedIndexedVersionsAsync(store, [version], embeddings, space, cancellation).ConfigureAwait(false);
                }
                staged.Add(step);
            }
            else
            {
                unembedded.Add(step);
                unembeddedSegments += CheckpointSegments(step);
            }
            StagingProgress.TryRemove(StagingKey(libraryId), out _);
            if (unembeddedSegments >= IndexedEmbeddingSegments) await EmbedAsync().ConfigureAwait(false);
            if (clock.Elapsed >= IndexedCheckpointInterval)
            {
                await EmbedAsync().ConfigureAwait(false);
                Checkpoint();
            }
        }
        await EmbedAsync().ConfigureAwait(false);
        Checkpoint();
        return library;
    }

    private async Task<LibraryCheckpoint> StageIndexedLibraryDocumentAsync(LibraryIndexStore store, string libraryId, string root,
        LibraryDocument document, Func<string, string, CancellationToken, Task<DocumentPdfReport>>? extractPdfByExtractor,
        LibraryPdfBytesExtractor? extractPdfFromVerifiedBytes,
        IReadOnlyDictionary<string, LibraryPdfPreviewExpectation>? expectedPdfPreviews, DocumentPdfWindowExtractor? extractPdfWindows,
        CancellationToken cancellation)
    {
        if (store.VersionInfo(document.VersionId) is { } stored)
        {
            // Already extracted by an earlier, interrupted run: only the verified original copy is required.
            EnsureLibraryOriginal(root, document, cancellation);
            if (expectedPdfPreviews?.GetValueOrDefault(document.ResourceId) is { } expected
                && !string.Equals(IndexedPdfExtractionSha(store, document.VersionId, stored.ResultId, Path.GetFileName(document.Path)),
                    expected.ReportSha256, StringComparison.Ordinal))
                throw new LibraryPdfPreviewCheckpointConflictException();
            return new(document, stored.ResultId, []) { SegmentCount = stored.Segments };
        }
        var pdf = DocumentPdfExtraction.IsPdf(document.Path);
        var expectsReport = expectedPdfPreviews?.ContainsKey(document.ResourceId) == true;
        // An earlier run already needed parts for this version; a reviewed PDF is read again to compare its report.
        if (document.Bytes > LibraryMaximumBytes || !expectsReport && store.VersionInfo(LibraryPartVersionId(document.VersionId, 0)) is not null
            && (!pdf || extractPdfWindows is not null))
        {
            if (expectsReport) throw new LibraryPdfPreviewCheckpointConflictException();
            return await StageLibraryDocumentPartsAsync(store, libraryId, root, document, null, extractPdfWindows, cancellation).ConfigureAwait(false);
        }
        var scratch = Path.Combine(LibraryStorage, "scratch", Guid.NewGuid().ToString("N"));
        try
        {
            // A throwaway workspace per version: nothing accumulates in a shared workspace.json.
            var staging = new Workspace(WorkspaceStore.Throwaway(scratch), _clock);
            var step = await StageLibraryDocument(staging, root, document, extractPdfByExtractor, extractPdfFromVerifiedBytes,
                expectedPdfPreviews, cancellation).ConfigureAwait(false);
            store.PutVersion(staging.ReadLibraryVersionBundle(document.VersionId, step.ResultId), cancellation);
            return new(document, step.ResultId, []) { SegmentCount = step.SegmentIds.Count };
        }
        catch (LibraryIngestionIncompleteException incomplete) when (incomplete.Report is { } report)
        {
            // The report of the whole file is already here: cut it at the pages a windowed reading would use.
            return await StageLibraryDocumentPartsAsync(store, libraryId, root, document, ReportWindows(report), null, cancellation).ConfigureAwait(false);
        }
        catch (Exception ex) when (!pdf && ex is LibraryIngestionIncompleteException || pdf && ex is InvalidOperationException && !expectsReport
            && extractPdfWindows is not null)
        {
            return await StageLibraryDocumentPartsAsync(store, libraryId, root, document, null, extractPdfWindows, cancellation).ConfigureAwait(false);
        }
        finally
        {
            try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async IAsyncEnumerable<DocumentPdfWindow> ReportWindows(DocumentPdfReport report)
    {
        foreach (var window in DocumentPdfExtraction.Windows(report, 1)) yield return window;
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static async Task EmbedIndexedVersionsAsync(LibraryIndexStore store, IReadOnlyCollection<string> versionIds,
        IDocumentEmbeddings embeddings, DocumentVectorSpace space, CancellationToken cancellation)
    {
        // Identical segment texts (same hash) share one vector, across versions and publications.
        var missing = store.MissingVectors(space, versionIds, cancellation);
        for (var offset = 0; offset < missing.Count; offset += IndexedEmbeddingBatch)
        {
            var chunk = missing.Skip(offset).Take(IndexedEmbeddingBatch).ToList();
            var batch = await DocumentEmbeddingRouting.EmbedAsync(embeddings, chunk.Select(x => x.Text).ToList(),
                query: false, space, cancellation).ConfigureAwait(false);
            Wire.Require(batch.Space == space && batch.Vectors.Count == chunk.Count,
                "El proveedor no devolvió el espacio o todos los vectores esperados.");
            store.PutVectors(space, chunk.Select((item, i) => (item.Sha256, batch.Vectors[i])).ToList(), cancellation);
        }
    }

    private DocumentLibrarySyncReport PublishIndexedLibrary(string libraryId, string root, DocumentLibraryState registered,
        string pendingId, LibrarySync pending, List<LibraryDocument> documents, LibraryIngestionBudgetProfile? contentBudget,
        bool structuredPdf, CancellationToken cancellation)
    {
        var store = LibraryIndex(registered);
        var space = pending.Space;
        var publishedId = LibraryManifestId(libraryId, space, documents, contentBudget);
        var versions = ManifestVersions(pending).ToList();
        if (versions.Count > 0)
        {
            // Idempotent: a retry after a failed state change finds the same publication.
            var indexed = store.Publish(publishedId, space, versions, Now, cancellation);
            if (indexed.Segments > 0) store.Warm(publishedId, cancellation);
        }
        cancellation.ThrowIfCancellationRequested();
        var latest = ScanLibrary(libraryId, root, cancellation, structuredPdf, LibraryCapacity(registered));
        FileReaders.InParallel(pending.Documents.Count, cancellation, i =>
            VerifyLibraryBytes(LibraryVersionRoot(pending.Documents[i]), pending.Documents[i], Path.GetFileName(pending.Documents[i].Path), cancellation));
        using var access = OpenLibraryLock("access", cancellation: cancellation);
        ProductPublishCheckpoint?.Invoke("BeforeSeal");
        var library = ChangeLibrary(libraryId, current =>
        {
            if (!IsIndexedLibrary(current)
                || current.Published?.Manifest.Id != registered.Published?.Manifest.Id
                || current.Pending?.Id != pendingId
                || LibraryManifestId(libraryId, space, EligibleLibraryDocuments(current, latest, structuredPdf), contentBudget) != publishedId)
                throw new LibrarySourceChangedException("La fuente cambió durante la sincronización. Se conserva la publicación anterior.");
            PreserveLibraryPublication(current, cancellation);
            return SealProductPublication(current,current with { Pending = null, Published = new(pending with { Id = publishedId }, null, Now), Blocked = null });
        });
        ProductPublishCheckpoint?.Invoke("AfterSeal");
        // Keep historical and unclassified versions. Publication is not authorization to
        // prune saved citations; general retention needs a separate verified plan.
        return new(LibrarySyncOutcome.Published, LibraryStatus(library));
    }

    // ---------------------------------------------------------------- query

    private async Task<DocumentLibraryQuery> QueryIndexedLibraryAsync(string libraryId, DocumentLibraryState library,
        LibraryPublication publication, List<LibraryCheckpoint> visible, DocumentHybridContextSpec spec,
        IDocumentEmbeddings embeddings, DocumentGeneration? generator, DocumentLibraryReviewScope? reviewScope,
        CancellationToken cancellation)
    {
        Wire.Require(spec is not null, "Falta el contexto de embeddings.");
        ValidateHybridOptions(spec.Search);
        Wire.Require(spec.Search.Space is null && spec.Search.QueryVector is null,
            "La consulta de embeddings recibe texto, sin vectores ni espacio manual.");
        var search = spec.Search;
        if (search.Mode != DocumentHybridMode.Lexical)
        {
            var batch = await DocumentEmbeddingRouting.EmbedAsync(embeddings, [search.Query], query: true,
                publication.Manifest.Space, cancellation).ConfigureAwait(false);
            search = search with { Space = batch.Space, QueryVector = batch.Vectors.Single() };
        }
        var ranking = RankIndexedLibrary(library, publication, visible, search, spec, cancellation);
        var effective = spec with { Search = ranking.Spec };
        var context = ProjectHybridContext(ranking.State, ranking.Scope, ranking.Search, effective, cancellation);
        if (spec.ExpandDocxTableRows) ValidateIndexedRowContext(libraryId, library, publication, visible, context, cancellation);
        var answer = generator is null ? null : await SelectDocumentAnswerAsync(context, generator, cancellation).ConfigureAwait(false);
        if (generator?.UsesMultiEvidence == true) ValidateIndexedRowContext(libraryId, library, publication, visible, context, cancellation);
        return new(publication.Manifest.Id, context, answer) { ReviewScope = reviewScope, EmbeddingSpace = publication.Manifest.Space };
    }

    private DocumentLibraryLexicalSearch SearchIndexedLibraryLexical(DocumentLibraryState library, LibraryPublication publication,
        List<LibraryCheckpoint> visible, DocumentHybridSearchSpec spec, CancellationToken cancellation) =>
        new(publication.Manifest.Id, RankIndexedLibrary(library, publication, visible, spec, null, cancellation).Search);

    /// <summary>
    /// Ranks the visible versions in the index and loads only the versions of the returned hits. Windows, ranks and
    /// fusion follow the legacy ranking; corpora list only the hit versions instead of the whole library.
    /// </summary>
    private IndexedRanking RankIndexedLibrary(DocumentLibraryState library, LibraryPublication publication, List<LibraryCheckpoint> visible,
        DocumentHybridSearchSpec spec, DocumentHybridContextSpec? context, CancellationToken cancellation)
    {
        var libraryId = library.Id;
        ValidateHybridOptions(spec);
        if (spec.Mode == DocumentHybridMode.Lexical)
            Wire.Require(spec.QueryVector is null && spec.Space is null, "El modo léxico no recibe configuración ni vector de consulta.");
        else
        {
            Wire.Require(spec.Space == publication.Manifest.Space, "Espacio vectorial de consulta incompatible con el índice.");
            ValidateHybridVector(spec.QueryVector, publication.Manifest.Space.Dimensions);
        }
        var scope = new DocumentContextSpec("hybrid-context", [], spec.Query, spec.Match, spec.TopK) { MaxQueryTerms = spec.MaxQueryTerms };
        if (context is not null) scope = WithContextLimits(scope, context);
        DocumentContextProjection.ValidateBudget(scope);

        var store = LibraryIndex(library);
        var indexed = store.ReadPublication(publication.Manifest.Id)
            ?? throw new InvalidOperationException("Falta la publicación en el índice de la biblioteca.");
        var visibleVersions = visible.SelectMany(CheckpointVersions).ToHashSet(StringComparer.Ordinal);
        var excluded = ManifestVersions(publication.Manifest)
            .Where(id => !visibleVersions.Contains(id)).ToHashSet(StringComparer.Ordinal);
        var result = store.Search(publication.Manifest.Id, excluded, spec.Query, spec.Match, spec.LexicalWindow, spec.QueryVector,
            spec.VectorWindow, spec.MinCosine, lexical: spec.Mode != DocumentHybridMode.Vector,
            vector: spec.Mode != DocumentHybridMode.Lexical, cancellation, informative: spec.TermRanking is not null);

        var lexicalWindow = result.Lexical.Select((hit, i) =>
            new DocumentHybridSignalHit(i + 1, hit.SegmentId, result.TermWeights is null ? hit.MatchedTerms.Count : hit.Score, hit.MatchedTerms)).ToList();
        var vectorWindow = result.Vector.Select((hit, i) => new DocumentHybridSignalHit(i + 1, hit.SegmentId, hit.Score, [])).ToList();
        var located = result.Lexical.Concat(result.Vector).GroupBy(hit => hit.SegmentId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var lexicalRanks = lexicalWindow.ToDictionary(h => h.SegmentId, h => h.Rank, StringComparer.Ordinal);
        var vectorRanks = vectorWindow.ToDictionary(h => h.SegmentId, h => h.Rank, StringComparer.Ordinal);
        var covering = InformativeRanking.Covering(result.TermWeights, lexicalWindow);
        // The snapshot source of a library version is its version ID, the legacy tie-breaker.
        var ranked = lexicalRanks.Keys.Union(vectorRanks.Keys, StringComparer.Ordinal).Select(id =>
        {
            int? lexicalRank = lexicalRanks.TryGetValue(id, out var l) ? l : null;
            int? vectorRank = vectorRanks.TryGetValue(id, out var v) ? v : null;
            return (Hit: located[id], LexicalRank: lexicalRank, VectorRank: vectorRank,
                Score: RankContribution(lexicalRank) + RankContribution(vectorRank));
        }).OrderByDescending(x => covering.Contains(x.Hit.SegmentId)).ThenByDescending(x => x.Score).ThenBy(x => x.Hit.VersionId, StringComparer.Ordinal)
            .ThenBy(x => x.Hit.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Hit.Number).ToList();
        if (spec.PreferredLexicalTerm is { } preferred)
        {
            var ids=lexicalWindow.Where(h=>h.MatchedTerms.Contains(preferred,StringComparer.OrdinalIgnoreCase)).Select(h=>h.SegmentId).ToHashSet(StringComparer.Ordinal);
            if(ids.Count>0)ranked=ranked.Where(x=>ids.Contains(x.Hit.SegmentId)).ToList();
        }
        var written = result.Lexical.Select(hit => (hit.MatchedTerms, hit.NamedTerms)).ToList();
        var names = result.TermWeights is null || !spec.FocusTerms ? []
            : InformativeRanking.WithOthers(spec.Query, InformativeRanking.Names(result.TermWeights, result.SearchedSegments, written), result.TermWeights, written);
        var qualifiers = InformativeRanking.Qualifiers(spec.Query, names, written);
        if (spec.FocusTerms && InformativeRanking.Focus(names, covering, lexicalWindow) is { } focus)
            ranked = ranked.Where(x => focus.Contains(x.Hit.SegmentId)).ToList();
        var top = ranked.Take(spec.TopK).ToList();
        var bundles = store.ReadVersions(top.Select(x => x.Hit.VersionId), cancellation);
        var state = LibraryIndexState(bundles.Values);
        var hits = top.Select((x, i) =>
        {
            var bundle = bundles[x.Hit.VersionId];
            var resource = bundle.Result.Resources.Single();
            var segment = resource.Segments[x.Hit.Number];
            Wire.Require(segment.Id == x.Hit.SegmentId, "El índice de la biblioteca no coincide con la versión publicada.");
            return new DocumentHybridHit(i + 1, bundle.Result.Id, resource.Id, resource.UnitPath, segment,
                state.Evidence[segment.EvidenceId], x.LexicalRank, x.VectorRank,
                spec.Mode == DocumentHybridMode.Hybrid ? x.Score : null);
        }).ToList();
        var corpora = bundles.Values.Select(bundle => DocumentContextProjection.Corpus(state, bundle.Result))
            .OrderBy(c => c.ResultId, StringComparer.Ordinal).ToList();
        // Exact in lexical or vector mode; in hybrid mode the union is bounded below by the larger signal.
        var total = Math.Max(Math.Max(result.LexicalMatches, result.VectorMatches), ranked.Count);
        var digest = Wire.Id("library-index-query/1", indexed.Digest,
            Wire.Encode(excluded.Order(StringComparer.Ordinal).ToList()));
        var report = new DocumentHybridReport(HybridVersion, digest, Wire.Hash(Wire.Encode(spec)), corpora,
            publication.Manifest.Space, spec.Query, spec.Mode, spec.Match, result.Terms, spec.LexicalWindow, spec.VectorWindow,
            spec.TopK, spec.MinCosine, result.LexicalMatches, result.VectorMatches, result.BelowCosine, lexicalWindow, vectorWindow,
            total, ranked.Count, hits, total == 0 || result.LexicalCapped || result.LexicalMatches > lexicalWindow.Count
                || result.VectorMatches > vectorWindow.Count || ranked.Count > hits.Count)
            { TermWeights = result.TermWeights, Names = names.Count == 0 ? null : names, Qualifiers = qualifiers.Count == 0 ? null : qualifiers,
                AbsentSubject = spec.FocusTerms ? DocumentQuerySupport.AbsentSubject(spec.Query, result.TermWeights, result.SearchedSegments, hits.Select(h => h.Segment.Text), names) : null };
        cancellation.ThrowIfCancellationRequested();
        return new(spec, report, state, scope with { CorpusResultIds = corpora.Select(c => c.ResultId).ToList() });
    }

    private void ValidateIndexedRowContext(string libraryId, DocumentLibraryState library, LibraryPublication publication,
        List<LibraryCheckpoint> visible, DocumentHybridContextReport context, CancellationToken cancellation)
    {
        // Only the documents that reach the reader are revalidated; the ranking itself comes from the frozen index.
        var byResult = visible.Where(x => x.Parts is null).ToDictionary(x => x.ResultId, StringComparer.Ordinal);
        Dictionary<string, LibraryCheckpoint>? byPart = null;
        var store = LibraryIndex(library);
        var touched = context.Search.Hits.Select(hit => (Result: hit.CorpusResultId, Evidence: hit.Citation.Id))
            .Concat(context.Citations.Select(citation => (Result: citation.Fragment.CorpusResultId, Evidence: citation.Evidence.Id)))
            .DistinctBy(x => x.Result, StringComparer.Ordinal).ToList();
        LibraryCheckpoint? PartOwner(string evidenceId)
        {
            byPart ??= visible.Where(x => x.Parts is not null)
                .SelectMany(x => CheckpointVersions(x).Select(version => (version, x))).ToDictionary(x => x.version, x => x.x, StringComparer.Ordinal);
            return store.EvidenceVersions(evidenceId).Select(version => byPart.GetValueOrDefault(version)).FirstOrDefault(owner => owner is not null);
        }
        foreach (var item in touched.Select(x => byResult.GetValueOrDefault(x.Result) ?? PartOwner(x.Evidence)
            ?? throw new InvalidOperationException("Cita ajena a la publicación accesible.")).DistinctBy(x => x.Document.VersionId, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            try
            {
                if (item.Document.Bytes > LibraryMaximumBytes) VerifyLibraryDependency(library, library.Root, item.Document, item.Document.Path);
                else ReadLibraryBytes(library.Root, item.Document, item.Document.Path, cancellation);
            }
            catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        }
        var returned = context.Search.Hits.Select(hit => (EvidenceId: hit.Citation.Id, Segment: hit.Segment))
            .Concat(context.Citations.Select(citation => (EvidenceId: citation.Evidence.Id, Segment: citation.Fragment.Segment)));
        foreach (var item in returned)
        {
            cancellation.ThrowIfCancellationRequested();
            var resolved = ResolveDocumentLibraryCitation(libraryId, item.EvidenceId, cancellation, publication.Manifest.Id);
            Wire.Require(resolved.Segment.Id == item.Segment.Id && resolved.Segment.Text == item.Segment.Text
                && resolved.Segment.Sha256 == item.Segment.Sha256 && resolved.Segment.Location == item.Segment.Location,
                "El contexto de fila no coincide con la evidencia publicada.");
        }
    }

    private LibraryCitationSelection SelectIndexedCitation(DocumentLibraryState library, List<LibraryCheckpoint> visible, string evidenceId)
    {
        var store = LibraryIndex(library);
        foreach (var versionId in store.EvidenceVersions(evidenceId))
        {
            if (visible.FirstOrDefault(x => x.Parts is null ? x.Document.VersionId == versionId
                : CheckpointVersions(x).Contains(versionId, StringComparer.Ordinal)) is not { } item) continue;
            var bundle = store.ReadVersions([versionId])[versionId];
            Wire.Require(bundle.Result.Complete && (item.Parts is not null ? bundle.Plan.Spec.Part is not null : bundle.Result.Id == item.ResultId),
                "La cita pertenece a una extracción incompleta.");
            var resource = bundle.Result.Resources.Single();
            Wire.Require(resource.SourceSha256 == item.Document.Sha256, "La extracción no corresponde a la versión original publicada.");
            var segment = resource.Segments.SingleOrDefault(x => x.EvidenceId == evidenceId);
            if (segment is not null) return new(item.Document, segment, bundle.Result, resource, bundle.Plan, bundle.Snapshot);
        }
        throw new InvalidOperationException("Cita ajena a la publicación accesible.");
    }

    /// <summary>The PDF report digest of an indexed version, or null when the index lacks that extraction.</summary>
    private static string? IndexedPdfExtractionSha(LibraryIndexStore store, string versionId, string resultId, string unitName)
    {
        if (store.VersionInfo(versionId) is not { } info || info.ResultId != resultId) return null;
        var bundle = store.ReadVersions([versionId])[versionId];
        return bundle.Result.Resources.SingleOrDefault(item => item.UnitPath == unitName)?.Pdf?.ExtractionSha256;
    }

    /// <summary>
    /// The published extraction of one document version with only its published segments, for both storages.
    /// Screens use it instead of opening the staging workspace, which an indexed library does not have.
    /// It does not authorize: callers still authorize each evidence before showing it.
    /// </summary>
    public PublishedLibraryResource ReadPublishedLibraryResource(string libraryId, string publicationId, string resourceId,
        string sourceSha256, CancellationToken cancellation = default, int part = 0)
    {
        Wire.Require(ValidLibraryId(libraryId) && LibraryDigest(publicationId) && LibraryDigest(sourceSha256),
            "Identificador de biblioteca, publicación o versión inválido.");
        using var access = OpenLibraryLock("access", sharedRead: true);
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        var publication = RequireLibraryPublication(library);
        Wire.Require(publication.Manifest.Id == publicationId, "La publicación cambió durante la lectura.");
        var item = publication.Manifest.Completed.SingleOrDefault(x => x.Document.ResourceId == resourceId && x.Document.Sha256 == sourceSha256)
            ?? throw new InvalidOperationException("El documento no pertenece a la publicación vigente.");
        cancellation.ThrowIfCancellationRequested();
        if (IsIndexedLibrary(library))
        {
            var versions = CheckpointVersions(item);
            if (versions.Count == 0) throw new DocumentUnreadableException(item.Unreadable!, LibraryUnreadableReason(item.Unreadable!));
            Wire.Require(part >= 0 && part < versions.Count, "Parte ajena al documento publicado.");
            var bundle = LibraryIndex(library).ReadVersions([versions[part]], cancellation)
                .GetValueOrDefault(versions[part]) ?? throw new InvalidOperationException("Falta la versión en el índice de la biblioteca.");
            Wire.Require(item.Parts is not null ? bundle.Plan.Spec.Part?.Number == part : bundle.Result.Id == item.ResultId,
                "La versión indexada no coincide con la publicación.");
            var resource = bundle.Result.Resources.Single(x => x.SourceSha256 == sourceSha256);
            return new(publicationId, bundle.Result.Id, bundle.Result.Complete, resource, resource.Segments.ToList()) { Parts = versions.Count };
        }
        return LibraryWorkspace()._store.Read(state =>
        {
            var result = RequireDocumentResult(state, item.ResultId);
            var resource = result.Resources.Single(x => x.SourceSha256 == sourceSha256);
            var published = item.SegmentIds.ToHashSet(StringComparer.Ordinal);
            return new PublishedLibraryResource(publicationId, item.ResultId, result.Complete, resource,
                resource.Segments.Where(x => published.Contains(x.Id)).ToList());
        });
    }

    /// <summary>Every part of a published document, read one at a time. A document that could not be read has none.</summary>
    public IEnumerable<PublishedLibraryResource> ReadPublishedLibraryParts(string libraryId, string publicationId, string resourceId,
        string sourceSha256, CancellationToken cancellation = default)
    {
        for (int part = 0, parts = 1; part < parts; part++)
        {
            PublishedLibraryResource resource;
            try { resource = ReadPublishedLibraryResource(libraryId, publicationId, resourceId, sourceSha256, cancellation, part); }
            catch (DocumentUnreadableException) { yield break; }
            parts = resource.Parts;
            yield return resource;
        }
    }

    private List<string> IndexedResourceEvidenceIds(DocumentLibraryState library, LibraryCheckpoint item)
    {
        var store = LibraryIndex(library);
        if (item.Parts is not null) return store.EvidenceIds(CheckpointVersions(item));
        if (item.Unreadable is not null) return [];
        var bundle = store.ReadVersions([item.Document.VersionId])[item.Document.VersionId];
        Wire.Require(bundle.Result.Id == item.ResultId, "La versión indexada no coincide con la publicación.");
        return bundle.Result.Resources.Single().Segments.Select(s => s.EvidenceId).ToList();
    }

    // ---------------------------------------------------------------- review dependencies

    /// <summary>
    /// Verifies a document a review depends on. Legacy libraries hash every file on every review. An indexed library
    /// can hold tens of thousands, so a file is hashed again only when its size or timestamps differ from the last
    /// successful verification in this process; a changed file is always hashed again before any review text is shown.
    /// </summary>
    private static void VerifyLibraryDependency(DocumentLibraryState library, string root, LibraryDocument document, string relative)
    {
        if (!IsIndexedLibrary(library))
        {
            ReadLibraryBytes(root, document, relative, CancellationToken.None);
            return;
        }
        Wire.Require(Paths.SafeRelative(relative), "Ruta de documento inválida.");
        var path = Paths.Full(Path.Combine(root, relative));
        var before = ObserveLibraryFile(path, document.Sha256);
        if (before is not null && VerifiedLibraryFiles.TryGetValue(path, out var known) && known == before) return;
        VerifyLibraryBytes(root, document, relative, CancellationToken.None);
        var after = ObserveLibraryFile(path, document.Sha256);
        // Only a file that did not change while it was hashed is remembered.
        if (before is not null && before == after)
        {
            // Two files per document. Replaced versions stay here, so start over instead of growing with every edit.
            if (VerifiedLibraryFiles.Count >= 4 * LibraryIndexedMaximumDocuments) VerifiedLibraryFiles.Clear();
            VerifiedLibraryFiles[path] = after;
        }
        else VerifiedLibraryFiles.TryRemove(path, out _);
    }

    private static VerifiedLibraryFile? ObserveLibraryFile(string path, string sha256)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        return new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc, sha256);
    }

    // ---------------------------------------------------------------- migration

    /// <summary>
    /// Moves a legacy library to the index without re-extracting or re-embedding: version bundles come from the
    /// staging workspace and vectors from the published index. The publication ID, access and audiences stay.
    /// </summary>
    public DocumentLibraryStatus MigrateDocumentLibraryToIndex(string libraryId, CancellationToken cancellation = default)
    {
        Wire.Require(ValidLibraryId(libraryId), "Identificador de biblioteca inválido.");
        using var producer = HoldDocumentLibraryPublish(libraryId);
        using var synchronization = OpenLibraryLock("sync", create: true);
        using var access = OpenLibraryLock("access");
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        if (IsIndexedLibrary(library)) return LibraryStatus(library);
        Wire.Require(library.ProductPublish is null, "Hay un trabajo de publicación guardado; revísalo antes de migrar.");
        return MigrateLibraryToIndexLocked(library, cancellation);
    }

    // Caller holds producer, synchronization and access locks. The old manifest remains authoritative until atomic replacement.
    private DocumentLibraryStatus MigrateLibraryToIndexLocked(DocumentLibraryState library, CancellationToken cancellation,
        LibraryIndexMigrationReceipt? receipt = null, long? expectedRevision = null)
    {
        var libraryId=library.Id;
        Wire.Require(library.Pending is null, "Termina la sincronización pendiente antes de migrar la biblioteca.");
        var store = LibraryIndex(library);
        if (library.Published is { } published && published.Manifest.Completed.Count > 0)
        {
            var space = published.Manifest.Space;
            var staging = LibraryWorkspace();
            foreach (var step in published.Manifest.Completed)
            {
                cancellation.ThrowIfCancellationRequested();
                var bundle = staging.ReadLibraryVersionBundle(step.Document.VersionId, step.ResultId);
                Wire.Require(bundle.Result.Resources.Single().Segments.Select(s => s.Id).SequenceEqual(step.SegmentIds),
                    "La extracción guardada no coincide con la publicación.");
                store.PutVersion(bundle, cancellation);
            }
            if (ReadLibraryIndex(published) is { } index)
            {
                Wire.Require(index.Spec.Space == space, "El índice publicado pertenece a otro espacio vectorial.");
                store.PutVectors(space, index.Spec.Vectors.Select(v => (v.SegmentSha256, v.Values)).ToList(), cancellation);
            }
            var indexed = store.Publish(published.Manifest.Id, space,
                published.Manifest.Completed.Select(x => x.Document.VersionId).ToList(), published.PublishedUtc, cancellation);
            if (indexed.Segments > 0) store.Warm(published.Manifest.Id, cancellation);
        }
        var expected = Wire.Encode(library);
            library = _store.Update(state =>
            {
                var current=RequireLibrary(state,libraryId);
                Wire.Require(expectedRevision is null || state.Revision==expectedRevision,"El estado cambió durante la migración; revisa una nueva vista previa.");
                Wire.Require(Wire.Encode(current) == expected, "La biblioteca cambió durante la migración; vuelve a intentarlo.");
                var converted = current with
                {
                    Storage = LibraryIndexStorage,
                    Published = current.Published is { } p ? p with
                    {
                        Index = null, IndexFile = null,
                        Manifest = p.Manifest with
                        {
                            Completed = p.Manifest.Completed.Select(step =>
                                step with { SegmentIds = [], SegmentCount = step.SegmentIds.Count }).ToList()
                        }
                    } : null
                };
                cancellation.ThrowIfCancellationRequested();
                LibraryMigrationCheckpoint?.Invoke("BeforeSeal");
                cancellation.ThrowIfCancellationRequested();
                return state.DocumentLibraries![libraryId]=receipt is null ? converted : converted with{IndexMigration=receipt with{AfterSha256=MigrationFingerprint(converted)}};
            });
        // No destructive pruning or cancellable operation after the atomic switch. Retain legacy dependencies for guarded rollback.
        return LibraryStatus(library);
    }
}
