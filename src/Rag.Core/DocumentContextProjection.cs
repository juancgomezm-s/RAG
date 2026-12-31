using System.Text;

namespace Rag.Core;

internal static class DocumentContextProjection
{
    internal const string Version = "document-context/1";
    internal const string Kind = "local.document-context.v1";

    internal static void Validate(WorkspaceState state, DocumentContextSpec spec, int corpusLimit = 8)
    {
        Wire.Require(spec is not null && spec.Key is { Length: >= 1 and <= 128 }
            && spec.Key.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'), "Clave de contexto inválida.");
        Wire.Require(spec.CorpusResultIds is { Count: >= 1 } && spec.CorpusResultIds.Count <= corpusLimit
            && spec.CorpusResultIds.SequenceEqual(spec.CorpusResultIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
            && spec.CorpusResultIds.All(state.DocumentCorpusResults.ContainsKey), $"Seleccione de 1 a {corpusLimit} resultados documentales distintos y ordenados.");
        ValidateBudget(spec);
        var corpora = spec.CorpusResultIds.Select(id => Corpus(state, state.DocumentCorpusResults[id])).ToList();
        Wire.Require(corpora.Select(c => c.SourceId).Distinct(StringComparer.Ordinal).Count() == corpora.Count,
            "Seleccione un resultado de corpus por fuente.");
        Wire.Require(spec.AllowPartial || corpora.All(c => c.Complete), "La entrada parcial requiere aceptación explícita.");
    }

    /// <summary>Query and budget rules, without the corpus selection (F7-H6 indexed libraries select from the index).</summary>
    internal static void ValidateBudget(DocumentContextSpec spec)
    {
        Wire.Require(spec is not null && spec.Key is { Length: >= 1 and <= 128 }
            && spec.Key.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'), "Clave de contexto inválida.");
        Wire.Text(spec.Query, "consulta de contexto");
        Wire.Require(spec.Query.Length <= 2048 && spec.Match is "all" or "any" && spec.MaxHits is >= 1 and <= 50
            && spec.NeighborRadius is >= 0 and <= 5 && spec.MaxResources is >= 1 and <= 32
            && spec.MaxSegments is >= 1 and <= 200 && spec.MaxUtf8Bytes is >= 1 and <= 1048576, "Presupuesto de contexto fuera de rango.");
        var terms = DocumentLexicalSearch.Terms(spec.Query);
        var maxTerms = spec.MaxQueryTerms ?? 16;
        Wire.Require(maxTerms is >= 1 and <= 64, "El presupuesto de consulta admite de 1 a 64 términos distintos.");
        Wire.Require(terms.Count > 0, "La consulta debe contener al menos un término alfanumérico.");
        Wire.Require(terms.Count <= maxTerms, $"La consulta contiene {terms.Count} términos distintos; el presupuesto configurado admite {maxTerms}.");
        Wire.Require(terms.All(t => t.Length <= 64), "Cada término de consulta admite como máximo 64 caracteres.");
    }

    internal static DocumentContextCorpus Corpus(WorkspaceState state, DocumentCorpusResult result)
    {
        var plan = state.DocumentCorpusPlans[result.PlanId];
        var snapshot = state.Snapshots[plan.SnapshotId];
        return new(result.Id, snapshot.SourceId, snapshot.Id, snapshot.Profile.Fingerprint, plan.Generation, result.Complete);
    }

    private sealed class Candidate(string corpusId, DocumentResource resource, DocumentSegment segment)
    {
        internal string CorpusId { get; } = corpusId;
        internal DocumentResource Resource { get; } = resource;
        internal DocumentSegment Segment { get; } = segment;
        internal bool Anchor { get; set; }
        /// <summary>Added in case it helps: without room for it nothing that was found is missing.</summary>
        internal bool Optional { get; init; }
        internal List<int> Ranks { get; } = [];
    }

    internal static DocumentContextReport Build(WorkspaceState state, DocumentContextSpec spec, CancellationToken cancellation = default)
    {
        Validate(state, spec);
        var terms = DocumentLexicalSearch.Terms(spec.Query);
        var corpora = spec.CorpusResultIds.Select(id => Corpus(state, state.DocumentCorpusResults[id])).ToList();
        var retrieval = corpora.Select(c =>
        {
            cancellation.ThrowIfCancellationRequested();
            return (Corpus: c, Report: DocumentLexicalSearch.Search(state, state.DocumentCorpusResults[c.ResultId], terms, spec.Match, spec.MaxHits, cancellation));
        }).ToList();
        var anchors = retrieval.SelectMany(r => r.Report.Hits.Select(hit => (r.Corpus, Hit: hit)))
            .OrderByDescending(x => x.Hit.MatchedTerms.Count).ThenBy(x => x.Corpus.SourceId, StringComparer.Ordinal)
            .ThenBy(x => x.Hit.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Hit.Segment.Number)
            .Take(spec.MaxHits).Select((a, i) =>
                new DocumentContextAnchor(i + 1, a.Corpus.ResultId, a.Hit.ResourceId, a.Hit.Segment.Id, a.Hit.MatchedTerms)).ToList();
        return Assemble(state, spec, corpora, terms, retrieval.Sum(r => r.Report.TotalMatches), anchors,
            "Contexto documental de evaluación local, con citas y selección explícita. Los bytes contados corresponden al texto UTF-8 incluido. "
            + "La interpretación, generación, autorización empresarial y publicación requieren etapas posteriores.", cancellation);
    }

    // Los productores validan el alcance y entregan anclas ordenadas de esos mismos corpus.
    internal static DocumentContextReport Assemble(WorkspaceState state, DocumentContextSpec spec,
        List<DocumentContextCorpus> corpora, List<string> terms, int total, List<DocumentContextAnchor> anchors,
        string scopeStatement, CancellationToken cancellation, bool expandDocxTableRows = false, List<string>? names = null)
    {
        var candidates = new Dictionary<string, Candidate>(StringComparer.Ordinal);
        var order = new List<Candidate>();
        var resources = corpora.SelectMany(c => state.DocumentCorpusResults[c.ResultId].Resources)
            .ToDictionary(r => r.Id, StringComparer.Ordinal);
        var segments = resources.Values.SelectMany(r => r.Segments).ToDictionary(s => s.Id, StringComparer.Ordinal);
        void Add(string corpusId, DocumentResource resource, DocumentSegment segment, int rank, bool anchor, bool optional = false)
        {
            if (!candidates.TryGetValue(segment.Id, out var candidate))
            {
                candidate = new(corpusId, resource, segment) { Optional = optional };
                candidates.Add(segment.Id, candidate);
                order.Add(candidate);
            }
            candidate.Anchor |= anchor;
            if (!candidate.Ranks.Contains(rank)) candidate.Ranks.Add(rank);
        }
        foreach (var anchor in anchors)
        {
            cancellation.ThrowIfCancellationRequested();
            Add(anchor.CorpusResultId, resources[anchor.ResourceId], segments[anchor.SegmentId], anchor.Rank, true);
        }
        foreach (var anchor in anchors)
        {
            cancellation.ThrowIfCancellationRequested();
            var resource = resources[anchor.ResourceId];
            var anchorSegment = segments[anchor.SegmentId];
            if (expandDocxTableRows && anchorSegment.Location.Docx is
                { Kind: "table_cell_paragraph", TableOrdinal: > 0, RowOrdinal: > 0 } row)
            {
                // Never infer structure from text, nor include a neighboring row/table/resource.
                foreach (var segment in resource.Segments)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (segment.Location.Docx is { Kind: "table_cell_paragraph" } cell
                        && cell.PartPath == row.PartPath && cell.TableOrdinal == row.TableOrdinal
                        && cell.RowOrdinal == row.RowOrdinal)
                        Add(anchor.CorpusResultId, resource, segment, anchor.Rank, false);
                }
                continue;
            }
            var number = anchorSegment.Number;
            if (names is not null && spec.NeighborRadius == 0 && number + 1 < resource.Segments.Count
                && InformativeRanking.Continues(resource, anchorSegment, resource.Segments[number + 1], names))
                Add(anchor.CorpusResultId, resource, resource.Segments[number + 1], anchor.Rank, false, optional: true);
            for (var distance = 1; distance <= spec.NeighborRadius; distance++)
            {
                if (number - distance >= 0) Add(anchor.CorpusResultId, resource, resource.Segments[number - distance], anchor.Rank, false);
                if (number + distance < resource.Segments.Count) Add(anchor.CorpusResultId, resource, resource.Segments[number + distance], anchor.Rank, false);
            }
        }
        var included = new List<Candidate>();
        var excluded = new List<DocumentContextExclusion>();
        var includedResources = new HashSet<string>(StringComparer.Ordinal);
        var includedRanks = new HashSet<int>();
        var byteCount = 0;
        foreach (var candidate in order)
        {
            cancellation.ThrowIfCancellationRequested();
            candidate.Ranks.Sort();
            var bytes = Encoding.UTF8.GetByteCount(candidate.Segment.Text);
            DocumentContextExclusionReason? reason = null;
            if (!candidate.Anchor && !candidate.Ranks.Any(includedRanks.Contains)) reason = DocumentContextExclusionReason.AnchorNotIncluded;
            else if (!includedResources.Contains(candidate.Resource.Id) && includedResources.Count == spec.MaxResources) reason = DocumentContextExclusionReason.ResourceBudget;
            else if (included.Count == spec.MaxSegments) reason = DocumentContextExclusionReason.SegmentBudget;
            else if (bytes > spec.MaxUtf8Bytes - byteCount) reason = DocumentContextExclusionReason.Utf8ByteBudget;
            if (reason is { } omitted)
            {
                if (candidate.Optional) continue;
                excluded.Add(new(candidate.CorpusId, candidate.Resource.Id, candidate.Segment.Id, candidate.Anchor, candidate.Ranks, omitted));
                continue;
            }
            included.Add(candidate);
            includedResources.Add(candidate.Resource.Id);
            byteCount += bytes;
            if (candidate.Anchor)
            {
                var rank = anchors.First(a => a.SegmentId == candidate.Segment.Id).Rank;
                includedRanks.Add(rank);
            }
        }
        var resourceOrder = included.Select(c => c.Resource.Id).Distinct(StringComparer.Ordinal)
            .Select((id, position) => (id, position)).ToDictionary(x => x.id, x => x.position, StringComparer.Ordinal);
        var fragments = included.OrderBy(c => resourceOrder[c.Resource.Id]).ThenBy(c => c.Segment.Number)
            .Select((candidate, i) => new DocumentContextFragment("C" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                candidate.CorpusId, candidate.Resource.Id, candidate.Resource.UnitPath, candidate.Segment, candidate.Anchor, candidate.Ranks)).ToList();
        return new(corpora, terms, total, anchors.Count, total - anchors.Count, includedResources.Count, byteCount,
            corpora.Any(c => !c.Complete), anchors, fragments, excluded, scopeStatement);
    }
}
