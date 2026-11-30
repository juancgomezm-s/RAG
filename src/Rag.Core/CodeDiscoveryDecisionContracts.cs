namespace Rag.Core;

public sealed record CodeDiscoveryDecisionRequest(int ExpectedRevision, Guid OperationId,
    string CatalogId, int CatalogRevision, string SourceId, string SnapshotId, string ProfileId,
    long Generation, string ResultId, string TargetType, string TargetId, string Outcome,
    string Reason, string DeclaredAuthor, List<string> EvidenceIds);

public sealed record CodeDiscoveryDecisionEvent(int Revision, Guid OperationId, string RequestSha256,
    DateTimeOffset AtUtc, string CatalogId, int CatalogRevision, string SourceId, string SnapshotId,
    string ProfileId, long Generation, string ResultId, string TargetType, string TargetId,
    string TargetLabel, string Outcome, string Reason, string DeclaredAuthor, List<string> EvidenceIds);

public sealed record CodeDiscoveryDecisionLog(string Id, List<CodeDiscoveryDecisionEvent> Events);
public sealed record CodeDiscoveryDecisionHistory(string TargetType, string TargetId, int Revision,
    List<CodeDiscoveryDecisionEvent> Events);
public sealed record CodeDiscoveryDecisionCommit(int Revision, CodeDiscoveryDecisionEvent Event, bool AlreadyApplied);
public sealed record CodeDiscoveryDecisionOverview(string CatalogId, int CatalogRevision, string SourceId,
    string SnapshotId, string ProfileId, long Generation, string ResultId,
    List<CodeDiscoveryDecisionEvent> Decisions, string ProducerProfileName, string AnalysisStatus);
public sealed record CodeDiscoveryDecisionCatalogItem(string SnapshotId, string ProfileId, long Generation,
    string ResultId, string TargetType, string TargetId, string TargetLabel, int LatestRevision, string Outcome,
    DateTimeOffset AtUtc, string DeclaredAuthor);
public sealed record CodeDiscoverySourceHistoryItem(string SnapshotId, string ProfileId, long Generation,
    string ResultId, string TargetType, string TargetId, string TargetLabel, int LatestRevision, string Outcome,
    DateTimeOffset AtUtc, string DeclaredAuthor, string Reason, IReadOnlyList<string> EvidenceIds,
    string ProducerProfileName, string AnalysisStatus);
public sealed record CodeDiscoverySourceHistoryPage(IReadOnlyList<CodeDiscoverySourceHistoryItem> Items,
    int Offset, int Take, bool HasMore, int? NextOffset, string ViewToken, bool Reset);
