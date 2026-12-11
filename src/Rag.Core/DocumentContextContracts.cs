namespace Rag.Core;

public sealed record DocumentContextSpec(string Key, List<string> CorpusResultIds, string Query, string Match = "all",
    int MaxHits = 10, int NeighborRadius = 1, int MaxResources = 5, int MaxSegments = 24, int MaxUtf8Bytes = 32768,
    bool AllowPartial = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxQueryTerms { get; init; }
}
public sealed record DocumentContextPlan(string Id, string Version, DocumentContextSpec Spec, string TaskId, long RegisteredRevision);
public sealed record DocumentContextCorpus(string ResultId, string SourceId, string SnapshotId, string ProfileId, long Generation,
    bool Complete);
public sealed record DocumentContextFragment(string CitationId, string CorpusResultId, string ResourceId, string UnitPath,
    DocumentSegment Segment, bool Anchor, List<int> RequestedByRanks);
public enum DocumentContextExclusionReason { ResourceBudget, SegmentBudget, Utf8ByteBudget, AnchorNotIncluded }
public sealed record DocumentContextExclusion(string CorpusResultId, string ResourceId, string SegmentId, bool Anchor,
    List<int> RequestedByRanks, DocumentContextExclusionReason Reason);
public sealed record DocumentContextAnchor(int Rank, string CorpusResultId, string ResourceId, string SegmentId, List<string> MatchedTerms);
public sealed record DocumentContextReport(List<DocumentContextCorpus> Corpora, List<string> Terms, int TotalMatches, int AnchorCount,
    int MatchesOutsideWindow, int IncludedResources, int Utf8Bytes, bool PartialInput,
    List<DocumentContextAnchor> Anchors, List<DocumentContextFragment> Fragments, List<DocumentContextExclusion> Exclusions, string ScopeStatement);
public sealed record DocumentContextResult(string Id, string Version, string PlanId, string TaskId, int Attempt, DocumentContextReport Report);
public sealed record DocumentContextRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled);
public sealed record DocumentContextCitation(DocumentContextCorpus Corpus, DocumentContextFragment Fragment, EvidenceRecord Evidence)
{
    // Filled only by Workspace from the admitted resource. Never supplied by wire/state clients.
    [System.Text.Json.Serialization.JsonIgnore]
    internal DocumentPdfPageStructure? SourcePdfPage { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    internal string? PdfSourceStamp { get; init; }
}
