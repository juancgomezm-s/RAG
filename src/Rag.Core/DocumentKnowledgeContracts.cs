namespace Rag.Core;

public sealed record DocumentKnowledgeHeader(string Version, string ResultId, string ContextResultId, string ModelSha256, bool Current,
    bool LimitedContext, int UnknownFields, int UncitedFields, List<DocumentContextCorpus> Corpora, string ScopeStatement);
public sealed record DocumentKnowledgeEdge(string Id, string FromConceptId, string ToConceptId, string Kind);
public sealed record DocumentKnowledgeCard(DocumentKnowledgeHeader Header, DocumentConcept Concept,
    List<DocumentKnowledgeEdge> Dependencies, List<DocumentKnowledgeEdge> Dependents, List<DocumentDiscrepancy> Discrepancies,
    List<List<string>> KnownCycles);
public sealed record DocumentKnowledgeTerm(string Term, string Kind, string ConceptId, string Key, bool Ambiguous);
public sealed record DocumentKnowledgeDictionary(DocumentKnowledgeHeader Header, string? Term, string Match, int Total, int Offset,
    List<DocumentKnowledgeTerm> Items, bool HasMore);
public sealed record DocumentKnowledgeGraph(DocumentKnowledgeHeader Header, int TotalNodes, int TotalEdges, int TotalDiscrepancies,
    List<DocumentConcept> Nodes, List<DocumentKnowledgeEdge> Edges, List<DocumentDiscrepancy> Discrepancies,
    List<List<string>> KnownCycles, List<string> IsolatedConceptIds, List<string> OmittedNodeIds, int OmittedEdges,
    int OmittedDiscrepancies, bool Complete);
public sealed record DocumentKnowledgeVisit(DocumentConcept Concept, int Depth, string? ParentConceptId, string? ViaEdgeId);
public sealed record DocumentKnowledgeFrontier(DocumentKnowledgeEdge Edge, string NextConceptId, string Reason);
public sealed record DocumentKnowledgeTrace(DocumentKnowledgeHeader Header, string RootConceptId, string Direction,
    List<DocumentKnowledgeVisit> Visits, List<DocumentKnowledgeEdge> Edges, List<DocumentKnowledgeFrontier> Frontier,
    bool Complete, List<List<string>> KnownCycles);
public sealed record DocumentKnowledgeRoute(DocumentKnowledgeHeader Header, string Direction, bool? Reachable, bool CompleteSearch,
    List<DocumentConcept> Nodes, List<DocumentKnowledgeEdge> Edges, List<DocumentKnowledgeFrontier> Frontier);
public sealed record DocumentKnowledgeCitation(string Id, string ConceptId, string Key, string FieldKind, DocumentQuote Quote, EvidenceRecord Evidence);
public sealed record DocumentKnowledgeCitationPage(DocumentKnowledgeHeader Header, int Total, int Offset,
    List<DocumentKnowledgeCitation> Items, bool HasMore);
