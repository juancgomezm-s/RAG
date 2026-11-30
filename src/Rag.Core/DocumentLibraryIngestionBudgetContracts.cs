namespace Rag.Core;

public sealed record LibraryIngestionBudgetProfile(string Id, string Version, int MaxSegmentsPerDocument);
public sealed record LibraryIngestionBudgetChange(int ExpectedRevision, Guid OperationId, int MaxSegmentsPerDocument);
public sealed record LibraryIngestionBudgetEvent(int Revision, Guid OperationId, string RequestSha256,
    string PreviewId, DateTimeOffset AtUtc, LibraryIngestionBudgetProfile Profile);
public sealed record LibraryIngestionBudgetConfiguration(int Revision, LibraryIngestionBudgetProfile Profile,
    List<LibraryIngestionBudgetEvent> History);
public sealed record LibraryIngestionBudgetView(string LibraryId, int Revision,
    LibraryIngestionBudgetProfile Configured, LibraryIngestionBudgetProfile? Published,
    LibraryIngestionBudgetProfile? Pending, bool RequiresReingestion,
    int MaxDocuments, long MaxFileBytes, int MaxSegmentBytes, long MaxTotalBytes,
    int GlobalMaxSegments, int GlobalMaxVectorComponents,
    int? PublishedSpaceDimensions, int? PublishedSpaceMaxSegments);
public sealed record LibraryIngestionBudgetPreview(string Id, int Revision, string? PublicationId, string? PendingId,
    LibraryIngestionBudgetProfile Current, LibraryIngestionBudgetProfile Proposed,
    bool RequiresReingestion, List<string> Warnings);
public sealed record LibraryIngestionBudgetApplyResult(LibraryIngestionBudgetEvent Applied, bool Replayed,
    LibraryIngestionBudgetView Current);

public sealed class LibraryIngestionBudgetException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}
