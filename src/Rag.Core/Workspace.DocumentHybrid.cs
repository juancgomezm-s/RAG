namespace Rag.Core;

public sealed partial class Workspace
{
    private const string HybridVersion = "document-hybrid/1";
    internal const int HybridMaxSegments = 1024;
    internal const int HybridMaxComponents = 262144;
    private const int ReciprocalRankConstant = 60;

    private sealed record HybridSegment(string CorpusResultId, string SourceId, string ResourceId, string UnitPath, DocumentSegment Segment);
    private sealed record HybridInput(DocumentHybridIndexSpec Spec, List<DocumentContextCorpus> Corpora,
        Dictionary<string, HybridSegment> Segments, int CorpusLimit);

    public DocumentHybridIndex BuildDocumentHybridIndex(DocumentHybridIndexSpec spec, CancellationToken cancellation = default) =>
        _store.Read(state =>
        {
            var input = ValidateHybridInput(state, spec, cancellation);
            var index = new DocumentHybridIndex(HybridVersion, HybridDigest(input.Spec), input.Spec);
            cancellation.ThrowIfCancellationRequested();
            return index;
        });

    public DocumentHybridReport SearchDocumentHybrid(DocumentHybridIndex index, DocumentHybridSearchSpec spec,
        CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = RequireHybridIndex(state, index, cancellation);
        var scope = HybridContextScope(input, spec);
        DocumentContextProjection.Validate(state, scope, input.CorpusLimit);
        return RankHybrid(state, index.Sha256, input, spec, cancellation);
    });

    public DocumentHybridContextReport BuildDocumentHybridContext(DocumentHybridIndex index, DocumentHybridContextSpec spec,
        CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = RequireHybridIndex(state, index, cancellation);
        return AssembleHybridContext(state, index.Sha256, input, spec, cancellation);
    });

    private static DocumentHybridContextReport AssembleHybridContext(WorkspaceState state, string indexSha256,
        HybridInput input, DocumentHybridContextSpec spec, CancellationToken cancellation)
    {
        Wire.Require(spec is not null, "Falta la especificación de contexto híbrido.");
        var scope = WithContextLimits(HybridContextScope(input, spec.Search), spec);
        DocumentContextProjection.Validate(state, scope, input.CorpusLimit);
        var search = RankHybrid(state, indexSha256, input, spec.Search, cancellation);
        return ProjectHybridContext(state, scope, search, spec, cancellation);
    }

    /// <summary>Turns a ranking into the cited context. Shared by the legacy index and the F7-H6 library index.</summary>
    private static DocumentHybridContextReport ProjectHybridContext(WorkspaceState state, DocumentContextSpec scope,
        DocumentHybridReport search, DocumentHybridContextSpec spec, CancellationToken cancellation)
    {
        var lexicalTerms = search.Lexical.ToDictionary(h => h.SegmentId, h => h.MatchedTerms, StringComparer.Ordinal);
        if (spec.Search.PreferredLexicalTerm is { } term)
        {
            Wire.Require(spec.NeighborRadius == 0 && !spec.ExpandDocxTableRows
                && DocumentQuerySupport.SingleContentTerm(search.Query) is { } single
                && single.Equals(term, StringComparison.OrdinalIgnoreCase), "Preferencia de soporte incompatible con la pregunta o el contexto.");
        }
        var anchors = search.Hits.Select(h => new DocumentContextAnchor(h.Rank, h.CorpusResultId, h.ResourceId, h.Segment.Id,
            lexicalTerms.GetValueOrDefault(h.Segment.Id) ?? [])).ToList();
        var context = DocumentContextProjection.Assemble(state, scope, search.Corpora, search.Terms, search.TotalCandidates,
            anchors, "Contexto técnico local a partir del ranking documental, con presupuestos de texto UTF-8 y citas de ingesta.", cancellation, spec.ExpandDocxTableRows,
            spec.Search.FocusTerms ? InformativeRanking.Subjects(search) : null);
        var corpora = search.Corpora.ToDictionary(c => c.ResultId, StringComparer.Ordinal);
        var citations = context.Fragments.Select(f =>
            CiteDocumentFragment(state, corpora[f.CorpusResultId], f)).ToList();
        cancellation.ThrowIfCancellationRequested();
        return new DocumentHybridContextReport(search, context, citations,
            search.Limited || context.Exclusions.Count > 0 || citations.Count == 0, Wire.Hash(Wire.Encode(spec)),
            spec.NeighborRadius, spec.MaxResources, spec.MaxSegments, spec.MaxUtf8Bytes)
            { ExpandDocxTableRows = spec.ExpandDocxTableRows };
    }

    private static DocumentContextSpec WithContextLimits(DocumentContextSpec scope, DocumentHybridContextSpec spec) => scope with
    {
        NeighborRadius = spec.NeighborRadius, MaxResources = spec.MaxResources,
        MaxSegments = spec.MaxSegments, MaxUtf8Bytes = spec.MaxUtf8Bytes
    };

    private static HybridInput RequireHybridIndex(WorkspaceState state, DocumentHybridIndex index, CancellationToken cancellation)
    {
        Wire.Require(index is not null && index.Version is HybridVersion or LibraryHybridVersion, "Versión de índice híbrido no admitida.");
        var input = ValidateHybridInput(state, index.Spec, cancellation, index.Version == LibraryHybridVersion ? ExternalLibraryDocumentLimit : LibraryMaximumDocuments);
        Wire.Require(index.Sha256 == HybridDigest(input.Spec, index.Version), "Huella del índice híbrido incompatible con su contenido.");
        return input;
    }

    private static string HybridDigest(DocumentHybridIndexSpec spec, string version = HybridVersion) => Wire.Id(version, Wire.Encode(spec));

    private static HybridInput ValidateHybridInput(WorkspaceState state, DocumentHybridIndexSpec spec, CancellationToken cancellation, int corpusLimit = LibraryMaximumDocuments)
    {
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(spec is not null, "Falta la especificación de índice híbrido.");
        Wire.Require(spec.Space is not null && spec.Space.Dimensions is >= 1 and <= 1024, "Dimensión vectorial fuera de rango.");
        Wire.Text(spec.Space.Model, "modelo declarado");
        Wire.Text(spec.Space.Revision, "revisión de modelo declarada");
        Wire.Require(spec.Space.Model.Length <= 128 && spec.Space.Revision.Length <= 128, "Identificación del espacio vectorial demasiado larga.");
        Wire.Require(spec.Vectors is not null && spec.Vectors.Count <= HybridMaxSegments
            && spec.Vectors.Count * spec.Space.Dimensions <= HybridMaxComponents, "Índice vectorial fuera de presupuesto.");

        var (corpusIds, corpora, segments) = CollectHybridScope(state, spec.CorpusResultIds, spec.AllowPartial,
            spec.Vectors.Count, cancellation, corpusLimit);
        Wire.Require(segments.Count == spec.Vectors.Count, "El índice necesita un vector por cada fragmento de los corpus seleccionados.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in spec.Vectors)
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(entry is not null && entry.SegmentId is not null && segments.TryGetValue(entry.SegmentId, out var target)
                && entry.SegmentSha256 == target.Segment.Sha256 && seen.Add(entry.SegmentId),
                "Vector repetido, de fragmento ajeno o con huella incompatible.");
            ValidateHybridVector(entry.Values, spec.Space.Dimensions);
        }
        var normalized = spec with
        {
            CorpusResultIds = corpusIds,
            Vectors = spec.Vectors.OrderBy(v => v.SegmentId, StringComparer.Ordinal).ToList()
        };
        return new(normalized, corpora, segments, corpusLimit);
    }

    private static (List<string> CorpusIds, List<DocumentContextCorpus> Corpora, Dictionary<string, HybridSegment> Segments)
        CollectHybridScope(WorkspaceState state, List<string> selection, bool allowPartial, int maxSegments, CancellationToken cancellation, int corpusLimit = LibraryMaximumDocuments)
    {
        Wire.Require(selection is { Count: >= 1 } && selection.Count <= corpusLimit && selection.All(id => !string.IsNullOrWhiteSpace(id))
            && selection.Distinct(StringComparer.Ordinal).Count() == selection.Count, $"Seleccione de 1 a {corpusLimit} resultados de corpus distintos.");
        var corpusIds = selection.Order(StringComparer.Ordinal).ToList();
        var corpora = new List<DocumentContextCorpus>();
        var segments = new Dictionary<string, HybridSegment>(StringComparer.Ordinal);
        var sources = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in corpusIds)
        {
            var result = RequireDocumentResult(state, id);
            var corpus = DocumentContextProjection.Corpus(state, result);
            Wire.Require(sources.Add(corpus.SourceId), "Seleccione un resultado de corpus por fuente.");
            Wire.Require(corpus.Complete || allowPartial, "La entrada parcial requiere aceptación explícita.");
            corpora.Add(corpus);
            foreach (var resource in result.Resources)
            foreach (var segment in resource.Segments)
            {
                cancellation.ThrowIfCancellationRequested();
                Wire.Require(segments.Count < maxSegments, "La selección supera la cantidad de vectores o el presupuesto de fragmentos.");
                segments.Add(segment.Id, new(id, corpus.SourceId, resource.Id, resource.UnitPath, segment));
            }
        }

        return (corpusIds, corpora, segments);
    }

    internal static void ValidateHybridVector(double[]? values, int dimensions)
    {
        Wire.Require(values is not null && values.Length == dimensions && values.All(double.IsFinite)
            && values.Any(value => value != 0), "Vector con dimensión incorrecta, no finito o de norma cero.");
    }

    private static void ValidateHybridOptions(DocumentHybridSearchSpec spec)
    {
        Wire.Require(spec is not null && Enum.IsDefined(spec.Mode), "Modo de recuperación híbrida inválido.");
        Wire.Require(spec.PreferredLexicalTerm is null || DocumentQuerySupport.SingleContentTerm(spec.Query) is { } term
            && term.Equals(spec.PreferredLexicalTerm,StringComparison.OrdinalIgnoreCase), "Preferencia de soporte ajena a la pregunta.");
        Wire.Require(spec.TermRanking is null or InformativeRanking.Version && (!spec.FocusTerms || spec.TermRanking is not null), "Orden de palabras no admitido.");
        Wire.Require(spec.LexicalWindow is >= 1 and <= 50 && spec.VectorWindow is >= 1 and <= 50
            && double.IsFinite(spec.MinCosine) && spec.MinCosine is >= -1 and <= 1, "Ventana o umbral de similitud fuera de rango.");
    }

    private static DocumentContextSpec HybridContextScope(HybridInput input, DocumentHybridSearchSpec spec)
    {
        ValidateHybridOptions(spec);
        if (spec.Mode == DocumentHybridMode.Lexical)
        {
            Wire.Require(spec.QueryVector is null && spec.Space is null, "El modo léxico no recibe configuración ni vector de consulta.");
        }
        else
        {
            Wire.Require(spec.Space == input.Spec.Space, "Espacio vectorial de consulta incompatible con el índice.");
            ValidateHybridVector(spec.QueryVector, input.Spec.Space.Dimensions);
        }
        return HybridScope(input, spec);
    }

    private static DocumentContextSpec HybridScope(HybridInput input, DocumentHybridSearchSpec spec) =>
        new("hybrid-context", input.Spec.CorpusResultIds, spec.Query, spec.Match, spec.TopK, AllowPartial: input.Spec.AllowPartial)
            { MaxQueryTerms = spec.MaxQueryTerms };

    private static double[] UnitVector(double[] vector)
    {
        // Escalar primero evita el desbordamiento y la pérdida de norma de vectores muy grandes o pequeños.
        var scale = vector.Max(value => Math.Abs(value));
        var unit = new double[vector.Length];
        double squares = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            unit[i] = vector[i] / scale;
            squares += unit[i] * unit[i];
        }
        var norm = Math.Sqrt(squares);
        for (var i = 0; i < unit.Length; i++) unit[i] /= norm;
        return unit;
    }

    private static List<DocumentHybridSignalHit> HybridLexical(WorkspaceState state, HybridInput input, List<string> terms,
        string match, CancellationToken cancellation) => input.Corpora
        .SelectMany(c => DocumentLexicalSearch.Search(state, state.DocumentCorpusResults[c.ResultId], terms, match,
            HybridMaxSegments, cancellation).Hits)
        .OrderByDescending(h => h.MatchedTerms.Count)
        .ThenBy(h => input.Segments[h.Segment.Id].SourceId, StringComparer.Ordinal)
        .ThenBy(h => h.UnitPath, StringComparer.Ordinal).ThenBy(h => h.Segment.Number)
        .Select((h, i) => new DocumentHybridSignalHit(i + 1, h.Segment.Id, h.MatchedTerms.Count, h.MatchedTerms)).ToList();

    /// <summary>The same order as the library index, for the corpora that are still searched in memory.</summary>
    private static (List<DocumentHybridSignalHit> Hits, List<DocumentTermWeight> Weights, List<string> Names, List<string> Qualifiers) HybridInformative(
        HybridInput input, string question, List<string> terms, int window, CancellationToken cancellation)
    {
        var query = new InformativeQuery(terms);
        var found = Find();
        // A word that no passage has is looked for once more by its other forms.
        var absent = query.Ranking.Where(term => DocumentWordForms.For(term).Count > 0 && !found.Any(x => x.Matched.Contains(term))).ToList();
        if (absent.Count > 0) { absent.ForEach(query.Widen); found = Find(); }
        List<(HybridSegment Item, List<string> Matched)> Find()
        {
            var result = new List<(HybridSegment Item, List<string> Matched)>();
            foreach (var item in input.Segments.Values)
            {
                cancellation.ThrowIfCancellationRequested();
                var matched = query.Matched(DocumentLexicalSearch.Terms(item.Segment.Text).ToHashSet(StringComparer.OrdinalIgnoreCase));
                if (matched.Any(query.Ranking.Contains)) result.Add((item, matched));
            }
            return result;
        }
        var weights = query.Ranking.Select(term => (Term: term, Passages: found.Count(x => x.Matched.Contains(term))))
            .Select(x => (x.Term, x.Passages, Weight: InformativeRanking.Weight(x.Passages, input.Segments.Count))).ToList();
        var weightOf = weights.ToDictionary(x => x.Term, x => x.Weight, StringComparer.Ordinal);
        var ordered = found.Select(x => (x.Item, x.Matched, Score: x.Matched.Sum(t => weightOf.GetValueOrDefault(t)))).OrderByDescending(x => x.Score)
            .ThenBy(x => x.Item.SourceId, StringComparer.Ordinal).ThenBy(x => x.Item.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Item.Segment.Number).ToList();
        var summary = weights.Select(x => new DocumentTermWeight(x.Term, x.Passages, (double)x.Weight / InformativeRanking.Scale) { Related = x.Passages > 0 && absent.Contains(x.Term) }).ToList();
        var written = ordered.Take(window).Select(x => (x.Matched, query.Named(x.Item.Segment.Text, x.Matched))).ToList();
        var names = InformativeRanking.WithOthers(question, InformativeRanking.Names(summary, input.Segments.Count, written), summary, written);
        return (ordered.Select((x, i) => new DocumentHybridSignalHit(i + 1, x.Item.Segment.Id, (double)x.Score / InformativeRanking.Scale, x.Matched)).ToList(),
            summary, names, InformativeRanking.Qualifiers(question, names, written));
    }

    private static List<DocumentHybridSignalHit> HybridVector(HybridInput input, DocumentHybridSearchSpec spec, CancellationToken cancellation)
    {
        var query = UnitVector(spec.QueryVector!);
        var candidates = new List<(HybridSegment Item, double Score)>();
        foreach (var entry in input.Spec.Vectors)
        {
            cancellation.ThrowIfCancellationRequested();
            var vector = UnitVector(entry.Values);
            double dot = 0;
            for (var i = 0; i < query.Length; i++) dot += query[i] * vector[i];
            var cosine = query.AsSpan().SequenceEqual(vector) ? 1 : Math.Clamp(dot, -1, 1);
            if (cosine >= spec.MinCosine) candidates.Add((input.Segments[entry.SegmentId], cosine));
        }
        return candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Item.SourceId, StringComparer.Ordinal)
            .ThenBy(c => c.Item.UnitPath, StringComparer.Ordinal).ThenBy(c => c.Item.Segment.Number)
            .Select((c, i) => new DocumentHybridSignalHit(i + 1, c.Item.Segment.Id, c.Score, [])).ToList();
    }

    private static double RankContribution(int? rank) => rank is { } present ? 1d / (ReciprocalRankConstant + present) : 0;

    private static DocumentHybridReport RankHybrid(WorkspaceState state, string digest, HybridInput input, DocumentHybridSearchSpec spec,
        CancellationToken cancellation)
    {
        var terms = DocumentLexicalSearch.Terms(spec.Query);
        List<DocumentTermWeight>? weights = null;
        List<string> names = [], qualifiers = [];
        List<DocumentHybridSignalHit> lexical;
        if (spec.TermRanking is not null && spec.Match == "any" && spec.Mode != DocumentHybridMode.Vector)
            (lexical, weights, names, qualifiers) = HybridInformative(input, spec.Query, terms, spec.LexicalWindow, cancellation);
        else lexical = spec.Mode == DocumentHybridMode.Vector ? [] : HybridLexical(state, input, terms, spec.Match, cancellation);
        List<DocumentHybridSignalHit> vector = spec.Mode == DocumentHybridMode.Lexical ? [] : HybridVector(input, spec, cancellation);
        var lexicalWindow = lexical.Take(spec.LexicalWindow).ToList();
        var vectorWindow = vector.Take(spec.VectorWindow).ToList();
        var lexicalRanks = lexicalWindow.ToDictionary(h => h.SegmentId, h => h.Rank, StringComparer.Ordinal);
        var vectorRanks = vectorWindow.ToDictionary(h => h.SegmentId, h => h.Rank, StringComparer.Ordinal);
        var covering = InformativeRanking.Covering(weights, lexicalWindow);
        var total = lexical.Select(h => h.SegmentId).Union(vector.Select(h => h.SegmentId), StringComparer.Ordinal).Count();
        var ranked = lexicalRanks.Keys.Union(vectorRanks.Keys, StringComparer.Ordinal).Select(id =>
        {
            int? lexicalRank = lexicalRanks.TryGetValue(id, out var l) ? l : null;
            int? vectorRank = vectorRanks.TryGetValue(id, out var v) ? v : null;
            return (Item: input.Segments[id], LexicalRank: lexicalRank, VectorRank: vectorRank,
                Score: RankContribution(lexicalRank) + RankContribution(vectorRank));
        }).OrderByDescending(x => covering.Contains(x.Item.Segment.Id)).ThenByDescending(x => x.Score).ThenBy(x => x.Item.SourceId, StringComparer.Ordinal)
            .ThenBy(x => x.Item.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Item.Segment.Number).ToList();
        if (spec.PreferredLexicalTerm is { } preferred)
        {
            var ids=lexicalWindow.Where(h=>h.MatchedTerms.Contains(preferred,StringComparer.OrdinalIgnoreCase)).Select(h=>h.SegmentId).ToHashSet(StringComparer.Ordinal);
            if(ids.Count>0)ranked=ranked.Where(x=>ids.Contains(x.Item.Segment.Id)).ToList();
        }
        if (!spec.FocusTerms) names = qualifiers = [];
        if (spec.FocusTerms && InformativeRanking.Focus(names, covering, lexicalWindow) is { } focus)
            ranked = ranked.Where(x => focus.Contains(x.Item.Segment.Id)).ToList();
        var hits = ranked.Take(spec.TopK).Select((x, i) => new DocumentHybridHit(i + 1, x.Item.CorpusResultId,
            x.Item.ResourceId, x.Item.UnitPath, x.Item.Segment, state.Evidence[x.Item.Segment.EvidenceId],
            x.LexicalRank, x.VectorRank, spec.Mode == DocumentHybridMode.Hybrid ? x.Score : null)).ToList();
        cancellation.ThrowIfCancellationRequested();
        return new(HybridVersion, digest, Wire.Hash(Wire.Encode(spec)), input.Corpora, input.Spec.Space, spec.Query,
            spec.Mode, spec.Match, terms, spec.LexicalWindow, spec.VectorWindow, spec.TopK, spec.MinCosine,
            lexical.Count, vector.Count, spec.Mode == DocumentHybridMode.Lexical ? 0 : input.Segments.Count - vector.Count,
            lexicalWindow, vectorWindow, total, ranked.Count, hits, total == 0 || input.Corpora.Any(c => !c.Complete)
                || lexical.Count > lexicalWindow.Count || vector.Count > vectorWindow.Count || ranked.Count > hits.Count)
            { TermWeights = weights, Names = names.Count == 0 ? null : names, Qualifiers = qualifiers.Count == 0 ? null : qualifiers,
                AbsentSubject = spec.FocusTerms ? DocumentQuerySupport.AbsentSubject(spec.Query, weights, input.Segments.Count, hits.Select(h => h.Segment.Text), names) : null };
    }
}
