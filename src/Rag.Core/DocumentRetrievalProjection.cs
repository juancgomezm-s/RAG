using System.Text;

namespace Rag.Core;

internal static class DocumentRetrievalProjection
{
    internal const string Version = "document-retrieval/1";
    private static readonly string[] Fields = ["Concept", "Alias", "Definition", "Condition", "Effect", "Exception", "Scope", "Validity"];
    internal static DocumentRetrievalSpec Validate(DocumentRetrievalSpec spec)
    {
        Wire.Require(spec is not null && spec.ResultIds is { Count: >= 1 and <= 8 }
            && spec.ResultIds.All(id => !string.IsNullOrWhiteSpace(id)) && spec.ResultIds.Distinct(StringComparer.Ordinal).Count() == spec.ResultIds.Count,
            "Seleccione de 1 a 8 expedientes distintos.");
        Wire.Text(spec.Query, "consulta de conocimiento");
        var terms = DocumentLexicalSearch.Terms(spec.Query);
        Wire.Require(spec.Query.Length <= 2048 && terms.Count is >= 1 and <= 16 && terms.All(t => t.Length <= 64)
            && spec.Match is "all" or "any" && spec.MaxHits is >= 1 and <= 50, "Consulta o ventana de recuperación fuera de rango.");
        Wire.Require(spec.Fields is null || spec.Fields is { Count: >= 1 and <= 8 }
            && spec.Fields.Distinct(StringComparer.Ordinal).Count() == spec.Fields.Count && spec.Fields.All(Fields.Contains), "Campos de recuperación inválidos o duplicados.");
        return spec with { ResultIds = spec.ResultIds.Order(StringComparer.Ordinal).ToList(), Fields = (spec.Fields ?? Fields.ToList()).Order(StringComparer.Ordinal).ToList() };
    }
    internal static DocumentRetrievalReport Search(DocumentRetrievalSpec spec, List<DocumentProposalResult> results,
        List<DocumentKnowledgeHeader> models, CancellationToken cancellation)
    {
        var terms = DocumentLexicalSearch.Terms(spec.Query);
        var hits = new List<DocumentRetrievalHit>();
        foreach (var result in results)
        foreach (var concept in result.Report.Concepts)
        {
            cancellation.ThrowIfCancellationRequested();
            var components = new List<(string Field, string Text)> { ("Concept", concept.Concept) };
            components.AddRange(concept.Aliases.Select(a => ("Alias", a)));
            components.AddRange(concept.Fields.Where(f => f.Proposal is not null).Select(f => (f.Kind, f.Proposal!)));
            var matches = new List<DocumentRetrievalMatch>();
            foreach (var group in components.Where(c => spec.Fields!.Contains(c.Field)).GroupBy(c => c.Field).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var words = group.SelectMany(c => DocumentLexicalSearch.Terms(c.Text)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var matched = terms.Where(words.Contains).ToList();
                if (matched.Count > 0) matches.Add(new(group.Key, matched));
            }
            var union = terms.Where(t => matches.Any(m => m.Terms.Contains(t, StringComparer.OrdinalIgnoreCase))).ToList();
            if (spec.Match == "all" ? union.Count != terms.Count : union.Count == 0) continue;
            hits.Add(new(0, result.Id, concept, union, matches));
        }
        cancellation.ThrowIfCancellationRequested();
        var selected = hits.OrderByDescending(h => h.MatchedTerms.Count).ThenBy(h => h.ResultId, StringComparer.Ordinal)
            .ThenBy(h => h.Concept.Key, StringComparer.Ordinal).Take(spec.MaxHits).Select((h, i) => h with { Rank = i + 1 }).ToList();
        return new(Version, spec, models, terms, hits.Count, selected,
            "Recuperación léxica de propuestas documentales declaradas. Ranking por términos distintos coincidentes, sin puntuación de verdad, "
                + "fusión RRF, reranking semántico o generación. Las citas siguen sujetas a revisión.");
    }
    private sealed class Candidate(string resultId, DocumentConcept concept)
    {
        internal string ResultId { get; } = resultId;
        internal DocumentConcept Concept { get; } = concept;
        internal bool Anchor { get; set; }
        internal List<DocumentRetrievalRequest> Requests { get; } = [];
    }
    internal static DocumentRetrievalContext Context(WorkspaceState state, DocumentRetrievalContextSpec spec,
        DocumentRetrievalReport search, List<DocumentProposalResult> results, CancellationToken cancellation)
    {
        Wire.Require(spec.Direction is "dependencies" or "dependents" && spec.NeighborDepth is >= 0 and <= 5 && spec.MaxConcepts is >= 1 and <= 100
            && spec.MaxQuoteUses is >= 0 and <= 2000 && spec.MaxUtf8Bytes is >= 1 and <= 1048576, "Presupuesto de contexto de conocimiento fuera de rango.");
        var byResult = results.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var nodes = results.ToDictionary(r => r.Id, r => r.Report.Concepts.ToDictionary(c => c.Id, StringComparer.Ordinal), StringComparer.Ordinal);
        var edges = results.ToDictionary(r => r.Id, DocumentKnowledgeProjection.Edges, StringComparer.Ordinal);
        var candidates = new Dictionary<(string Result, string Concept), Candidate>(); var order = new List<Candidate>();
        var boundary = new List<DocumentRetrievalBoundary>();
        void Add(string resultId, DocumentConcept concept, bool anchor, DocumentRetrievalRequest request)
        {
            if (!candidates.TryGetValue((resultId, concept.Id), out var item))
            {
                item = new(resultId, concept); candidates.Add((resultId, concept.Id), item); order.Add(item);
            }
            item.Anchor |= anchor;
            if (!item.Requests.Contains(request)) item.Requests.Add(request);
        }
        foreach (var hit in search.Hits) Add(hit.ResultId, hit.Concept, true, new(hit.Rank, null, null, 0));
        foreach (var hit in search.Hits)
        {
            var queue = new Queue<(string Id, int Depth)>(); var visited = new HashSet<string>(StringComparer.Ordinal) { hit.Concept.Id };
            queue.Enqueue((hit.Concept.Id, 0));
            while (queue.TryDequeue(out var visit))
            {
                cancellation.ThrowIfCancellationRequested();
                var adjacent = edges[hit.ResultId].Where(e => (spec.Direction == "dependencies" ? e.FromConceptId : e.ToConceptId) == visit.Id)
                    .OrderBy(e => nodes[hit.ResultId][spec.Direction == "dependencies" ? e.ToConceptId : e.FromConceptId].Key, StringComparer.Ordinal);
                foreach (var edge in adjacent)
                {
                    var next = spec.Direction == "dependencies" ? edge.ToConceptId : edge.FromConceptId;
                    if (visited.Contains(next)) continue;
                    if (visit.Depth == spec.NeighborDepth) { boundary.Add(new(hit.ResultId, visit.Id, next, edge.Id, hit.Rank)); continue; }
                    visited.Add(next);
                    Add(hit.ResultId, nodes[hit.ResultId][next], false, new(hit.Rank, visit.Id, edge.Id, visit.Depth + 1));
                    queue.Enqueue((next, visit.Depth + 1));
                }
            }
        }
        var included = new List<DocumentRetrievalItem>(); var exclusions = new List<DocumentRetrievalExclusion>();
        var includedKeys = new HashSet<(string Result, string Concept)>(); int quoteUses = 0, bytes = 0;
        foreach (var candidate in order)
        {
            cancellation.ThrowIfCancellationRequested();
            var quotePage = DocumentKnowledgeProjection.Citations(state, byResult[candidate.ResultId], search.Models.Single(m => m.ResultId == candidate.ResultId),
                candidate.Concept.Key, null, null, 0, 200);
            var body = new DocumentRetrievalBody(candidate.Concept, quotePage.Items);
            var cost = Encoding.UTF8.GetByteCount(Wire.Encode(body));
            var reason = !candidate.Anchor && !candidate.Requests.Any(r => r.ParentConceptId is not null && includedKeys.Contains((candidate.ResultId, r.ParentConceptId)))
                ? "PredecessorNotIncluded" : included.Count == spec.MaxConcepts ? "ConceptBudget"
                : body.Citations.Count > spec.MaxQuoteUses - quoteUses ? "QuoteBudget" : cost > spec.MaxUtf8Bytes - bytes ? "Utf8ByteBudget" : null;
            if (reason is not null) { exclusions.Add(new(candidate.ResultId, candidate.Concept.Id, reason, candidate.Requests)); continue; }
            includedKeys.Add((candidate.ResultId, candidate.Concept.Id)); quoteUses += body.Citations.Count; bytes += cost;
            included.Add(new("K" + (included.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), candidate.ResultId, body,
                candidate.Anchor, candidate.Requests, cost));
        }
        cancellation.ThrowIfCancellationRequested();
        return new(Version, spec, search.Models, search.Terms, search.TotalMatches,
            search.Hits.Select(h => new DocumentRetrievalAnchor(h.Rank, h.ResultId, h.Concept.Id, h.MatchedTerms, h.Matches)).ToList(), included,
            exclusions, boundary, quoteUses, bytes, included.Sum(i => i.Body.Concept.Fields.Count(f => f.State == "Unknown")),
            included.Sum(i => i.Body.Concept.Fields.Count(f => f.State == "DeclaredUncited")),
            search.Models.Any(m => m.LimitedContext) || search.TotalMatches == 0 || search.TotalMatches > search.Hits.Count || exclusions.Count > 0 || boundary.Count > 0,
            "Contexto estructurado de propuestas y citas, sin respuesta generada ni aprobación. Dependencias declaradas no acreditan causalidad. "
                + "El presupuesto UTF-8 mide cuerpos serializados de elementos incluidos; metadatos, anclas y fronteras quedan fuera de ese conteo.");
    }
}
