namespace Rag.Core;

internal static class DocumentKnowledgeProjection
{
    internal const string Version = "document-knowledge/1";
    internal static List<DocumentKnowledgeEdge> Edges(DocumentProposalResult result) => result.Report.Concepts.OrderBy(c => c.Key, StringComparer.Ordinal)
        .SelectMany(c => c.DependsOnConceptIds.Order(StringComparer.Ordinal).Select(target => new DocumentKnowledgeEdge(
            Wire.Id(result.Id, "DependsOn", c.Id, target), c.Id, target, "DeclaredDependency"))).ToList();
    internal static DocumentConcept Concept(DocumentProposalResult result, string key)
    {
        Wire.Require(HypothesisProjection.Key(key), "Clave de concepto inválida.");
        var concept = result.Report.Concepts.SingleOrDefault(c => c.Key == key);
        Wire.Require(concept is not null, "Clave ajena al expediente; los alias no eligen un candidato automáticamente.");
        return concept;
    }
    internal static void Page(int offset, int limit) => Wire.Require(offset is >= 0 and <= 1000000 && limit is >= 1 and <= 200,
        "Página fuera de rango.");
    internal static DocumentKnowledgeDictionary Dictionary(DocumentProposalResult result, DocumentKnowledgeHeader header,
        string? term, string match, int offset, int limit)
    {
        Page(offset, limit);
        Wire.Require(match is "exact" or "prefix" or "contains", "Coincidencia de diccionario no admitida.");
        if (term is not null) HypothesisProjection.Text(term, 160);
        var all = result.Report.Concepts.SelectMany(c => new[] { new DocumentKnowledgeTerm(c.Concept, "Concept", c.Id, c.Key, false) }
            .Concat(c.Aliases.Select(a => new DocumentKnowledgeTerm(a, "Alias", c.Id, c.Key, false)))).ToList();
        var ambiguous = all.GroupBy(t => t.Term, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(t => t.ConceptId).Distinct().Count() > 1)
            .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = all.Where(t => term is null || (match switch
        {
            "exact" => t.Term.Equals(term, StringComparison.OrdinalIgnoreCase),
            "prefix" => t.Term.StartsWith(term, StringComparison.OrdinalIgnoreCase),
            _ => t.Term.Contains(term, StringComparison.OrdinalIgnoreCase)
        })).OrderBy(t => t.Term, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Term, StringComparer.Ordinal)
            .ThenBy(t => t.Key, StringComparer.Ordinal).ThenBy(t => t.Kind, StringComparer.Ordinal).ToList();
        var items = selected.Skip(offset).Take(limit).Select(t => t with { Ambiguous = ambiguous.Contains(t.Term) }).ToList();
        return new(header, term, match, selected.Count, offset, items, offset + items.Count < selected.Count);
    }
    internal static DocumentKnowledgeGraph Graph(DocumentProposalResult result, DocumentKnowledgeHeader header, int maxNodes, int maxEdges)
    {
        Wire.Require(maxNodes is >= 1 and <= 100 && maxEdges is >= 0 and <= 10000, "Presupuesto del grafo documental fuera de rango.");
        var nodes = result.Report.Concepts.OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
        var edges = Edges(result);
        var selected = nodes.Take(maxNodes).ToList(); var ids = selected.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var selectedEdges = edges.Where(e => ids.Contains(e.FromConceptId) && ids.Contains(e.ToConceptId)).Take(maxEdges).ToList();
        var discrepancies = result.Report.Discrepancies.Where(d => ids.Contains(d.LeftConceptId) && ids.Contains(d.RightConceptId)).ToList();
        var attached = edges.SelectMany(e => new[] { e.FromConceptId, e.ToConceptId }).ToHashSet(StringComparer.Ordinal);
        var omitted = nodes.Skip(maxNodes).Select(c => c.Id).ToList();
        return new(header, nodes.Count, edges.Count, result.Report.Discrepancies.Count, selected, selectedEdges, discrepancies,
            result.Report.DependencyCycles, nodes.Where(n => !attached.Contains(n.Id)).Select(n => n.Id).ToList(), omitted,
            edges.Count - selectedEdges.Count, result.Report.Discrepancies.Count - discrepancies.Count,
            omitted.Count == 0 && selectedEdges.Count == edges.Count && discrepancies.Count == result.Report.Discrepancies.Count);
    }
    internal static DocumentKnowledgeTrace Trace(DocumentProposalResult result, DocumentKnowledgeHeader header, string key, string direction,
        int maxDepth, int maxNodes, int maxEdges, CancellationToken cancellation)
    {
        Wire.Require(direction is "dependencies" or "dependents" && maxDepth is >= 0 and <= 100 && maxNodes is >= 1 and <= 100
            && maxEdges is >= 1 and <= 10000, "Dirección o presupuesto de recorrido documental fuera de rango.");
        var root = Concept(result, key);
        var nodes = result.Report.Concepts.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var edges = Edges(result);
        string Next(DocumentKnowledgeEdge edge) => direction == "dependencies" ? edge.ToConceptId : edge.FromConceptId;
        var adjacent = nodes.Keys.ToDictionary(id => id, id => edges.Where(e => (direction == "dependencies" ? e.FromConceptId : e.ToConceptId) == id)
            .OrderBy(e => nodes[Next(e)].Key, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var visits = new List<DocumentKnowledgeVisit> { new(root, 0, null, null) };
        var visited = new HashSet<string>(StringComparer.Ordinal) { root.Id };
        var included = new List<DocumentKnowledgeEdge>(); var edgeIds = new HashSet<string>(StringComparer.Ordinal);
        var frontier = new List<DocumentKnowledgeFrontier>();
        for (var position = 0; position < visits.Count; position++)
        {
            cancellation.ThrowIfCancellationRequested();
            var visit = visits[position];
            foreach (var edge in adjacent[visit.Concept.Id])
            {
                cancellation.ThrowIfCancellationRequested();
                if (edgeIds.Contains(edge.Id)) continue;
                var next = Next(edge); var known = visited.Contains(next);
                var reason = !known && visit.Depth == maxDepth ? "DepthBudget" : included.Count == maxEdges ? "EdgeBudget"
                    : !known && visits.Count == maxNodes ? "NodeBudget" : null;
                if (reason is not null) { frontier.Add(new(edge, next, reason)); continue; }
                included.Add(edge); edgeIds.Add(edge.Id);
                if (visited.Add(next)) visits.Add(new(nodes[next], visit.Depth + 1, visit.Concept.Id, edge.Id));
            }
        }
        cancellation.ThrowIfCancellationRequested();
        return new(header, root.Id, direction, visits, included, frontier, frontier.Count == 0, result.Report.DependencyCycles);
    }
    internal static DocumentKnowledgeRoute Route(DocumentProposalResult result, DocumentKnowledgeHeader header, string from, string to,
        string direction, int maxDepth, int maxNodes, int maxEdges, CancellationToken cancellation)
    {
        var destination = Concept(result, to);
        var trace = Trace(result, header, from, direction, maxDepth, maxNodes, maxEdges, cancellation);
        var visits = trace.Visits.ToDictionary(v => v.Concept.Id, StringComparer.Ordinal);
        if (!visits.ContainsKey(destination.Id)) return new(header, direction, trace.Complete ? false : null, trace.Complete, [], [], trace.Frontier);
        var nodes = new List<DocumentConcept>(); var edges = new List<DocumentKnowledgeEdge>();
        var byEdge = trace.Edges.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var current = visits[destination.Id];
        while (true)
        {
            cancellation.ThrowIfCancellationRequested(); nodes.Add(current.Concept);
            if (current.ParentConceptId is null) break;
            edges.Add(byEdge[current.ViaEdgeId!]); current = visits[current.ParentConceptId];
        }
        nodes.Reverse(); edges.Reverse();
        return new(header, direction, true, trace.Complete, nodes, edges, trace.Frontier);
    }
    internal static DocumentKnowledgeCitationPage Citations(WorkspaceState state, DocumentProposalResult result, DocumentKnowledgeHeader header,
        string? key, string? field, string? evidenceId, int offset, int limit)
    {
        Page(offset, limit);
        if (key is not null) Concept(result, key);
        Wire.Require(field is null or "Definition" or "Condition" or "Effect" or "Exception" or "Scope" or "Validity", "Campo documental no admitido.");
        var all = result.Report.Concepts.OrderBy(c => c.Key, StringComparer.Ordinal).SelectMany(c => c.Fields.OrderBy(f => f.Kind, StringComparer.Ordinal)
            .SelectMany(f => f.Quotes.Select(q => new DocumentKnowledgeCitation(Wire.Id(result.Id, c.Id, f.Kind, q.CitationId,
                q.StartUtf16.ToString(System.Globalization.CultureInfo.InvariantCulture), q.Text), c.Id, c.Key, f.Kind, q, state.Evidence[q.EvidenceId])))).ToList();
        Wire.Require(evidenceId is null || all.Any(c => c.Quote.EvidenceId == evidenceId), "Evidencia ajena a las citas del expediente.");
        var selected = all.Where(c => (key is null || c.Key == key) && (field is null || c.FieldKind == field)
            && (evidenceId is null || c.Quote.EvidenceId == evidenceId)).ToList();
        var items = selected.Skip(offset).Take(limit).ToList();
        return new(header, selected.Count, offset, items, offset + items.Count < selected.Count);
    }
}
