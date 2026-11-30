namespace Rag.Core;

public sealed partial class Workspace
{
    private static (DocumentProposalResult Result, DocumentKnowledgeHeader Header) DocumentKnowledgeInput(WorkspaceState state, string resultId, bool historical)
    {
        Wire.Require(state.DocumentProposalResults.TryGetValue(resultId, out var result), "Expediente documental desconocido.");
        var current = CurrentDocumentProposal(state, result);
        Wire.Require(current || historical, "Expediente histórico; seleccione consulta explícita.");
        var context = state.DocumentContextResults[result.Report.ContextResultId];
        var header = new DocumentKnowledgeHeader(DocumentKnowledgeProjection.Version, result.Id, context.Id, Wire.Hash(Wire.Encode(result.Report)),
            current, result.Report.LimitedContext, result.Report.UnknownFields, result.Report.UncitedFields, context.Report.Corpora,
            "Vistas del mismo expediente de propuestas declaradas. Citas literales no acreditan soporte semántico o vigencia física continua. "
                + "Dependencias y discrepancias son declaraciones, sin causalidad, ejecución o aprobación empresarial. "
                + "Complete limita el grafo o recorrido conocido; no acredita exhaustividad de conocimiento.");
        return (result, header);
    }
    public DocumentKnowledgeCard DescribeDocumentKnowledge(string resultId, string key, bool historical = false) => _store.Read(state =>
    {
        var input = DocumentKnowledgeInput(state, resultId, historical);
        var concept = DocumentKnowledgeProjection.Concept(input.Result, key); var edges = DocumentKnowledgeProjection.Edges(input.Result);
        return new DocumentKnowledgeCard(input.Header, concept, edges.Where(e => e.FromConceptId == concept.Id).ToList(),
            edges.Where(e => e.ToConceptId == concept.Id).ToList(), input.Result.Report.Discrepancies.Where(d => d.LeftConceptId == concept.Id || d.RightConceptId == concept.Id).ToList(),
            input.Result.Report.DependencyCycles.Where(cycle => cycle.Contains(concept.Id)).ToList());
    });
    public DocumentKnowledgeDictionary DocumentKnowledgeDictionary(string resultId, string? term = null, string match = "exact", int offset = 0,
        int limit = 100, bool historical = false) => _store.Read(state =>
    {
        var input = DocumentKnowledgeInput(state, resultId, historical);
        return DocumentKnowledgeProjection.Dictionary(input.Result, input.Header, term, match, offset, limit);
    });
    public DocumentKnowledgeGraph DocumentKnowledgeGraph(string resultId, int maxNodes = 100, int maxEdges = 1000, bool historical = false) => _store.Read(state =>
    {
        var input = DocumentKnowledgeInput(state, resultId, historical);
        return DocumentKnowledgeProjection.Graph(input.Result, input.Header, maxNodes, maxEdges);
    });
    public DocumentKnowledgeTrace TraceDocumentKnowledge(string resultId, string key, string direction = "dependencies", int maxDepth = 20,
        int maxNodes = 100, int maxEdges = 1000, bool historical = false, CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = DocumentKnowledgeInput(state, resultId, historical);
        return DocumentKnowledgeProjection.Trace(input.Result, input.Header, key, direction, maxDepth, maxNodes, maxEdges, cancellation);
    });
    public DocumentKnowledgeRoute RouteDocumentKnowledge(string resultId, string from, string to, string direction = "dependencies", int maxDepth = 20,
        int maxNodes = 100, int maxEdges = 1000, bool historical = false, CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = DocumentKnowledgeInput(state, resultId, historical);
        return DocumentKnowledgeProjection.Route(input.Result, input.Header, from, to, direction, maxDepth, maxNodes, maxEdges, cancellation);
    });
    public DocumentKnowledgeCitationPage DocumentKnowledgeCitations(string resultId, string? key = null, string? field = null, string? evidenceId = null,
        int offset = 0, int limit = 100, bool historical = false) => _store.Read(state =>
    {
        var input = DocumentKnowledgeInput(state, resultId, historical);
        return DocumentKnowledgeProjection.Citations(state, input.Result, input.Header, key, field, evidenceId, offset, limit);
    });
}
