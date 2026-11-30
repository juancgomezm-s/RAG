namespace Rag.Core;

public sealed record DocumentRetrievalSpec(List<string> ResultIds, string Query, string Match = "all", List<string>? Fields = null,
    int MaxHits = 10, bool AllowLimitedContext = false);
public sealed record DocumentRetrievalMatch(string Field, List<string> Terms);
public sealed record DocumentRetrievalHit(int Rank, string ResultId, DocumentConcept Concept, List<string> MatchedTerms,
    List<DocumentRetrievalMatch> Matches);
public sealed record DocumentRetrievalReport(string Version, DocumentRetrievalSpec Spec, List<DocumentKnowledgeHeader> Models,
    List<string> Terms, int TotalMatches, List<DocumentRetrievalHit> Hits, string ScopeStatement);
public sealed record DocumentRetrievalContextSpec(DocumentRetrievalSpec Search, string Direction = "dependencies", int NeighborDepth = 1,
    int MaxConcepts = 12, int MaxQuoteUses = 64, int MaxUtf8Bytes = 65536);
public sealed record DocumentRetrievalAnchor(int Rank, string ResultId, string ConceptId, List<string> MatchedTerms, List<DocumentRetrievalMatch> Matches);
public sealed record DocumentRetrievalRequest(int AnchorRank, string? ParentConceptId, string? EdgeId, int Depth);
public sealed record DocumentRetrievalBody(DocumentConcept Concept, List<DocumentKnowledgeCitation> Citations);
public sealed record DocumentRetrievalItem(string CitationId, string ResultId, DocumentRetrievalBody Body, bool Anchor,
    List<DocumentRetrievalRequest> Requests, int Utf8Bytes);
public sealed record DocumentRetrievalExclusion(string ResultId, string ConceptId, string Reason, List<DocumentRetrievalRequest> Requests);
public sealed record DocumentRetrievalBoundary(string ResultId, string FromConceptId, string NextConceptId, string EdgeId, int AnchorRank);
public sealed record DocumentRetrievalContext(string Version, DocumentRetrievalContextSpec Spec, List<DocumentKnowledgeHeader> Models,
    List<string> Terms, int TotalMatches, List<DocumentRetrievalAnchor> Anchors, List<DocumentRetrievalItem> Items,
    List<DocumentRetrievalExclusion> Exclusions, List<DocumentRetrievalBoundary> ExpansionFrontier, int QuoteUses, int Utf8Bytes,
    int UnknownFields, int UncitedFields, bool Limited, string ScopeStatement);
