namespace Rag.Core;

public sealed record DocumentConceptPair(string BeforeKey, string AfterKey);
public sealed record DocumentComparisonSpec(string BeforeResultId, string AfterResultId, List<DocumentConceptPair>? Pairs = null,
    bool MatchUniqueNames = true, bool AllowFamilyChange = false, bool AllowSourceSetChange = false, bool AllowProfileChange = false,
    bool AllowLimitedContext = false, int MaxPairs = 100, int MaxFields = 600, int MaxCitations = 2000);
public sealed record DocumentQuoteChange(string LocatorId, List<DocumentQuote> Before, List<DocumentQuote> After, string Status,
    bool? SourceFileChanged, bool? QuoteTextChanged, bool? QuoteBytesChanged, bool? ProvenanceChanged);
public sealed record DocumentFieldChange(string Kind, DocumentProposalField Before, DocumentProposalField After,
    string Status, bool SupportStateChanged, List<DocumentQuoteChange> Citations);
public sealed record DocumentConceptChange(string BeforeKey, string AfterKey, string MatchKind, List<string> MetadataChanges,
    List<DocumentFieldChange> Fields, List<string> BeforeDependencies, List<string> AfterDependencies,
    string DependencyStatus, List<string> UnmappedBeforeDependencies, List<string> UnmappedAfterDependencies);
public sealed record DocumentComparisonAmbiguity(string Name, List<string> BeforeKeys, List<string> AfterKeys);
public sealed record DocumentComparisonOmission(DocumentConceptPair Pair, string MatchKind, string Reason);
public sealed record DocumentConflictChange(string Key, DocumentDiscrepancy? Before, DocumentDiscrepancy? After, string Status);
public sealed record DocumentReviewSeed(string Key, List<string> Reasons);
public sealed record DocumentComparisonReport(string Version, DocumentComparisonSpec Spec, DocumentKnowledgeHeader Before,
    DocumentKnowledgeHeader After, bool FamilyChanged, List<string> SourceSetChanges, List<string> ProfileChanges, int CandidatePairs,
    List<DocumentConceptChange> Pairs, List<DocumentComparisonOmission> Omissions, List<DocumentComparisonAmbiguity> Ambiguities,
    List<string> UnmatchedBeforeKeys, List<string> UnmatchedAfterKeys, List<DocumentConflictChange> Conflicts,
    List<List<string>> BeforeCycles, List<List<string>> AfterCycles, List<DocumentReviewSeed> ReviewSeeds,
    bool Complete, string ScopeStatement);
public sealed record DocumentImpactLimits(int MaxSeeds = 20, int MaxVisits = 200, int MaxEdges = 1000, int MaxDepth = 10);
public sealed record DocumentImpactSkipped(string Key, string Reason);
public sealed record DocumentComparisonImpact(DocumentComparisonReport Comparison, DocumentImpactLimits Budget,
    List<DocumentKnowledgeTrace> Traces, List<DocumentImpactSkipped> SkippedSeeds, int Visits, int Edges,
    bool Complete, string ScopeStatement);
