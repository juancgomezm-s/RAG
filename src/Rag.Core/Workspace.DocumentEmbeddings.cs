namespace Rag.Core;

public sealed partial class Workspace
{
    public async Task<DocumentHybridIndex> BuildDocumentEmbeddingIndexAsync(DocumentEmbeddingIndexSpec spec,
        IDocumentEmbeddings provider, CancellationToken cancellation = default) =>
        await BuildDocumentEmbeddingIndexAsync(spec, provider, expected: null, cancellation).ConfigureAwait(false);

    private async Task<DocumentHybridIndex> BuildDocumentEmbeddingIndexAsync(DocumentEmbeddingIndexSpec spec,
        IDocumentEmbeddings provider, DocumentVectorSpace? expected, CancellationToken cancellation)
    {
        Wire.Require(spec is not null && provider is not null, "Falta la selección documental o el proveedor de embeddings.");
        var scope = _store.Read(state => CollectHybridScope(state, spec.CorpusResultIds, spec.AllowPartial,
            Math.Min(HybridMaxSegments, HybridMaxComponents / provider.Space.Dimensions), cancellation));
        var segments = scope.Segments.Values.Select(s => s.Segment).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var batch = await DocumentEmbeddingRouting.EmbedAsync(provider, segments.Select(s => s.Text).ToList(),
            query: false, expected, cancellation).ConfigureAwait(false);
        Wire.Require(batch.Vectors.Count == segments.Count, "Cantidad de vectores incompatible con los fragmentos.");
        return BuildDocumentHybridIndex(new(scope.CorpusIds, batch.Space, segments.Select((segment, i) =>
            new DocumentSegmentVector(segment.Id, segment.Sha256, batch.Vectors[i])).ToList(), spec.AllowPartial), cancellation);
    }

    // Library publication reuses only byte-identical segment vectors from the same selected space.
    // New or changed segments still require the real configured provider; no placeholder vectors.
    private async Task<DocumentHybridIndex> BuildIncrementalLibraryEmbeddingIndexAsync(List<string> corpusResultIds,
        IDocumentEmbeddings provider, DocumentVectorSpace space, DocumentHybridIndex? previous,
        CancellationToken cancellation, bool external = false)
    {
        var scope = _store.Read(state => CollectHybridScope(state, corpusResultIds, false,
            Math.Min(HybridMaxSegments, HybridMaxComponents / space.Dimensions), cancellation,
            external ? ExternalLibraryDocumentLimit : LibraryMaximumDocuments));
        var segments = scope.Segments.Values.Select(s => s.Segment).OrderBy(s => s.Id, StringComparer.Ordinal).ToList();
        var old = previous is not null && previous.Spec.Space == space
            ? _store.Read(state => RequireHybridIndex(state, previous, cancellation).Spec.Vectors)
                .ToDictionary(v => v.SegmentId, StringComparer.Ordinal)
            : new Dictionary<string, DocumentSegmentVector>(StringComparer.Ordinal);
        var missing = segments.Where(s => !old.TryGetValue(s.Id, out var v) || v.SegmentSha256 != s.Sha256).ToList();
        var added = new Dictionary<string, DocumentSegmentVector>(StringComparer.Ordinal);
        if (missing.Count > 0)
        {
            var batch = await DocumentEmbeddingRouting.EmbedAsync(provider, missing.Select(s => s.Text).ToList(),
                query: false, space, cancellation).ConfigureAwait(false);
            Wire.Require(batch.Space == space && batch.Vectors.Count == missing.Count,
                "El proveedor no devolvio el espacio o todos los vectores nuevos esperados.");
            for (var i = 0; i < missing.Count; i++)
                added.Add(missing[i].Id, new(missing[i].Id, missing[i].Sha256, batch.Vectors[i]));
        }
        cancellation.ThrowIfCancellationRequested();
        return BuildLibraryHybridIndex(new(scope.CorpusIds, space, segments.Select(s =>
            added.TryGetValue(s.Id, out var v) ? v : old[s.Id] with { Values = old[s.Id].Values.ToArray() }).ToList()), external, cancellation);
    }

    public async Task<DocumentHybridContextReport> BuildDocumentEmbeddingContextAsync(DocumentHybridIndex index,
        DocumentHybridContextSpec spec, IDocumentEmbeddings provider, CancellationToken cancellation = default)
    {
        Wire.Require(provider is not null, "Falta el proveedor de embeddings.");
        var space = _store.Read(state =>
        {
            var input = RequireHybridIndex(state, index, cancellation);
            ValidateEmbeddingContext(state, input, spec);
            return input.Spec.Space;
        });
        if (spec.Search.Mode == DocumentHybridMode.Lexical)
            return BuildDocumentHybridContext(index, spec, cancellation);
        var batch = await DocumentEmbeddingRouting.EmbedAsync(provider, [spec.Search.Query],
            query: true, space, cancellation).ConfigureAwait(false);
        return BuildDocumentHybridContext(index, WithQueryVector(spec, batch.Space, batch.Vectors.Single()), cancellation);
    }

    private static DocumentHybridContextSpec WithQueryVector(DocumentHybridContextSpec spec, DocumentVectorSpace space, double[] vector) =>
        spec with { Search = spec.Search with { Space = space, QueryVector = vector } };

    private static void ValidateEmbeddingContext(WorkspaceState state, HybridInput input, DocumentHybridContextSpec spec)
    {
        Wire.Require(spec is not null, "Falta el contexto de embeddings.");
        ValidateHybridOptions(spec.Search);
        Wire.Require(spec.Search.Space is null && spec.Search.QueryVector is null, "La consulta de embeddings recibe texto, sin vectores ni espacio manual.");
        DocumentContextProjection.Validate(state, WithContextLimits(HybridScope(input, spec.Search), spec), input.CorpusLimit);
    }

    public async Task<DocumentEmbeddingBenchmarkReport> EvaluateDocumentEmbeddingsAsync(DocumentHybridIndex index,
        DocumentEmbeddingBenchmarkSpec spec, IDocumentEmbeddings provider, CancellationToken cancellation = default)
    {
        Wire.Require(provider is not null, "Falta el proveedor de evaluación.");
        var reference = CopyDocumentBenchmark(spec);
        var targets = _store.Read(state =>
        {
            var input = RequireHybridIndex(state, index, cancellation);
            return BindDocumentBenchmark(state, input, reference, DocumentHybridMode.Hybrid,
                provider is IRoutedDocumentEmbeddings ? input.Spec.Space : provider.Space);
        });
        var batch = await DocumentEmbeddingRouting.EmbedAsync(provider, reference.Cases.Select(c => c.Query).ToList(),
            query: true, index.Spec.Space, cancellation).ConfigureAwait(false);
        var vectors = batch.Vectors;
        Wire.Require(vectors.Count == reference.Cases.Count, "Cantidad de vectores incompatible con las preguntas.");
        return _store.Read(state =>
        {
            var input = RequireHybridIndex(state, index, cancellation);
            var modes = new[] { DocumentHybridMode.Lexical, DocumentHybridMode.Vector, DocumentHybridMode.Hybrid };
            var results = reference.Cases.Select((question, i) =>
            {
                var measurements = modes.Select(mode =>
                {
                    var context = BenchmarkContext(reference, question.Query, mode);
                    if (mode != DocumentHybridMode.Lexical) context = WithQueryVector(context, batch.Space, vectors[i]);
                    return MeasureEmbeddingRetrieval(AssembleHybridContext(state, index.Sha256, input, context, cancellation), targets[i]);
                }).ToList();
                return new DocumentBenchmarkQuestionResult(question.Key, Wire.Hash(Wire.Encode(vectors[i])), targets[i], measurements);
            }).ToList();
            var summary = modes.Select(mode =>
            {
                var rows = results.Select(q => q.Modes.Single(m => m.Mode == mode)).ToList();
                var withEvidence = rows.Count(r => r.RecallAtK.HasValue);
                return new DocumentBenchmarkSummary(mode, withEvidence, rows.Count - withEvidence,
                    rows.Average(r => r.RecallAtK), rows.Average(r => r.ReciprocalRank), rows.Average(r => r.CitationRecall),
                    rows.Count(r => r.RecallAtK is null && r.RankedSegmentIds.Count > 0));
            }).ToList();
            cancellation.ThrowIfCancellationRequested();
            return new DocumentEmbeddingBenchmarkReport("document-embedding-benchmark/1", index.Sha256, Wire.Hash(Wire.Encode(reference)),
                batch.Space, reference, results, summary);
        });
    }

    private static DocumentEmbeddingBenchmarkSpec CopyDocumentBenchmark(DocumentEmbeddingBenchmarkSpec spec)
    {
        Wire.Require(spec is not null && spec.Cases is { Count: >= 1 and <= 24 }, "La evaluación requiere de 1 a 24 preguntas.");
        Wire.Require(BenchmarkKey(spec.Key) && spec.Cases.All(c => c is not null && BenchmarkKey(c.Key)
            && c.Expected is { Count: <= 16 }) && spec.Cases.Select(c => c.Key).Distinct(StringComparer.Ordinal).Count() == spec.Cases.Count,
            "Claves de evaluación o referencias inválidas o repetidas.");
        return spec with { Cases = spec.Cases.Select(c => c with { Expected = c.Expected.ToList() }).ToList() };
    }

    private static List<List<DocumentBenchmarkTarget>> BindDocumentBenchmark(WorkspaceState state, HybridInput input,
        DocumentEmbeddingBenchmarkSpec reference, DocumentHybridMode mode, DocumentVectorSpace space)
    {
        Wire.Require(mode == DocumentHybridMode.Lexical || input.Spec.Space == space,
            "Modelo, huella o dimensión del proveedor incompatible con el índice.");
        var byLocation = input.Segments.Values.ToDictionary(s => (s.SourceId, s.UnitPath, s.Segment.Number));
        return reference.Cases.Select(question =>
        {
            ValidateEmbeddingContext(state, input, BenchmarkContext(reference, question.Query, mode));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var resolved = new List<DocumentBenchmarkTarget>();
            foreach (var item in question.Expected)
            {
                Wire.Require(item is not null && Enum.IsDefined(item.Role), "Rol de referencia de evaluación inválido.");
                Wire.Require(byLocation.TryGetValue((item.SourceId, item.UnitPath, item.SegmentNumber), out var target)
                    && seen.Add(target.Segment.Id), "Referencia esperada ajena al índice o repetida.");
                resolved.Add(new(item, target.Segment.Id, target.Segment.EvidenceId));
            }
            return resolved;
        }).ToList();
    }

    private static bool BenchmarkKey(string key) => key is { Length: >= 1 and <= 128 }
        && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static DocumentHybridContextSpec BenchmarkContext(DocumentEmbeddingBenchmarkSpec spec, string query, DocumentHybridMode mode) =>
        new(new(query, mode, Match: spec.Match, TopK: spec.TopK, LexicalWindow: spec.LexicalWindow,
            VectorWindow: spec.VectorWindow, MinCosine: spec.MinCosine), spec.NeighborRadius, spec.MaxResources, spec.MaxSegments, spec.MaxUtf8Bytes);

    private static DocumentBenchmarkModeResult MeasureEmbeddingRetrieval(DocumentHybridContextReport report, List<DocumentBenchmarkTarget> expected)
    {
        var ranked = report.Search.Hits.Select(h => h.Segment.Id).ToList();
        var cited = report.Citations.Select(c => c.Evidence.Id).ToList();
        var missing = expected.Where(e => !cited.Contains(e.EvidenceId, StringComparer.Ordinal)).ToList();
        var relevant = expected.Select(e => e.SegmentId).ToHashSet(StringComparer.Ordinal);
        var first = ranked.FindIndex(relevant.Contains);
        return new(report.Search.Mode, ranked, cited,
            expected.Count == 0 ? null : (double)ranked.Count(relevant.Contains) / expected.Count,
            expected.Count == 0 ? null : first < 0 ? 0 : 1d / (first + 1),
            expected.Count == 0 ? null : (double)(expected.Count - missing.Count) / expected.Count, missing, report.Limited);
    }
}
