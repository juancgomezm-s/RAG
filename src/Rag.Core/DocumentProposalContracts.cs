namespace Rag.Core;

public sealed record DocumentQuoteSpec(string CitationId, int StartUtf16, string Text);
public sealed record DocumentProposalFieldSpec(string Kind, string? Proposal, List<DocumentQuoteSpec> Quotes);
public sealed record DocumentConceptSpec(string Key, string Concept, List<string> Aliases,
    List<DocumentProposalFieldSpec> Fields, List<string> DependsOn);
public sealed record DocumentDiscrepancySpec(string Key, string LeftKey, string RightKey, string Category, string Note);
public sealed record DocumentProposalSpec(string Key, string ContextResultId, List<DocumentConceptSpec> Concepts,
    List<DocumentDiscrepancySpec> Discrepancies, bool AllowLimitedContext = false, string? SupersedesResultId = null);
public sealed record DocumentProposalPlan(string Id, string Version, DocumentProposalSpec Spec, string TaskId, long RegisteredRevision);
public sealed record DocumentQuote(string CitationId, string CorpusResultId, string ResourceId, string SegmentId,
    string EvidenceId, string SourceId, string SnapshotId, string ProfileId, long Generation, string UnitPath,
    string SourceSha256, int StartUtf16, string Text, EvidenceLocation Location, string Sha256);
public sealed record DocumentProposalField(string Kind, string? Proposal, string State, List<DocumentQuote> Quotes);
public sealed record DocumentConcept(string Id, string Key, string Concept, List<string> Aliases,
    List<DocumentProposalField> Fields, List<string> DependsOnConceptIds, string Attestation);
public sealed record DocumentDiscrepancy(string Key, string LeftConceptId, string RightConceptId, string Category,
    string Note, string State);
public sealed record DocumentProposalReport(string ContextResultId, bool LimitedContext, int UnknownFields, int UncitedFields,
    List<DocumentConcept> Concepts, List<DocumentDiscrepancy> Discrepancies, List<List<string>> DependencyCycles, string ScopeStatement);
public sealed record DocumentProposalResult(string Id, string Version, string PlanId, string TaskId, int Attempt,
    long RegisteredRevision, DocumentProposalReport Report);
public sealed record DocumentProposalRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled);
public sealed record DocumentProposalCitation(DocumentQuote Quote, EvidenceRecord Evidence);
