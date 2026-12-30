namespace Rag.Core;

public sealed record LibraryDocument(string ResourceId, string VersionId, string Path, long Bytes, string Sha256)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryIngestionBudgetProfile? IngestionBudget { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? IdentityPath { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PdfExtractor { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DocxExtractor { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CsvExtractor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? XlsxExtractor { get; init; }

    /// <summary>How plain text is cut; null keeps the cut by size of the documents published before.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TextSegmenter { get; init; }
}
public sealed record LibraryCheckpoint(LibraryDocument Document, string ResultId, List<string> SegmentIds)
{
    /// <summary>F7-H6: in an indexed library the segment IDs live in the index; only their count stays here.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SegmentCount { get; init; }

    /// <summary>Set when the document is stored as this many consecutive parts; their versions derive from the document's.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? Parts { get; init; }

    /// <summary>Why the document has no text in the publication. It stays listed, without fragments, until its file changes.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Unreadable { get; init; }
}
/// <summary>F7-H6: a published document extraction with only its published segments.</summary>
public sealed record PublishedLibraryResource(string PublicationId, string ResultId, bool Complete, DocumentResource Resource,
    List<DocumentSegment> Segments)
{
    /// <summary>Parts of the document; this value holds one of them.</summary>
    public int Parts { get; init; } = 1;
}
public sealed record LibrarySync(string Id, DocumentVectorSpace Space, List<LibraryDocument> Documents,
    List<LibraryCheckpoint> Completed)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryIngestionBudgetProfile? IngestionBudget { get; init; }
}
public sealed record LibraryIndexFile(string Sha256, long Bytes, string IndexSha256, string LibraryId);
public sealed record LibraryPublication(LibrarySync Manifest, DocumentHybridIndex? Index, DateTimeOffset PublishedUtc)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryIndexFile? IndexFile { get; init; }
}
public sealed record DocumentLibraryState(string Id, string Root, LibrarySync? Pending, LibraryPublication? Published,
    List<string> Revoked, string? Blocked)
{
    // Explicit opt-in compatibility fence. Older strict readers must reject, never drop it.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryGenerationBatchIntent? RetirementBatch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? WikipediaEvidenceSeals { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WikipediaLibraryImport? WikipediaImport { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryIndexMigrationReceipt? IndexMigration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? IndexGeneration { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryGenerationReceipt? IndexCompaction { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<LibraryGenerationReceipt>? IndexGenerationJournal { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long AccessRevision { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public long PublicationSequence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryProductPublishJob? ProductPublish { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryIngestionBudgetConfiguration? IngestionBudget { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryMaintenance? Maintenance { get; init; }

    /// <summary>Audiencias que pueden leer cada recurso (SEG-010). Ausente o vacío: legible por cualquier lector.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SortedDictionary<string, List<string>>? ReadAudiences { get; init; }

    /// <summary>F7-H6: null keeps versions and the index in workspace.json (up to eight documents); the index format otherwise.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Storage { get; init; }
}

public enum LibraryMaintenanceAction { Register = 1, Title, Add, Move, Edit, Retire, Restore, Disable, Enable }
public sealed record LibraryPresentation(string? Title, string? Summary, string? Language, List<string>? Aliases, List<string>? Contributors);
public sealed record MaintainedDocument(string ResourceId, string IdentityPath, string Path, bool Moved, bool Retired, LibraryPresentation? Presentation);
public sealed record LibraryMaintenanceEvent(int Revision, Guid OperationId, string RequestSha256, string PreviewId,
    DateTimeOffset AtUtc, LibraryMaintenanceAction Action, string Title, bool Active, string? From, MaintainedDocument? Document)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LibraryArchiveOrigin? Archive { get; init; }
}
public sealed record LibraryArchiveOrigin(string ArchiveSha256, string ArchivePath, string ContentSha256);
public sealed record LibraryMaintenance(int Revision, string Title, bool Active, Dictionary<string, MaintainedDocument> Documents,
    Dictionary<string, string> KnownPaths, List<LibraryMaintenanceEvent> History);
public sealed record LibraryMaintenanceChange(LibraryMaintenanceAction Action, int ExpectedRevision, Guid OperationId,
    string? Title = null, string? ResourceId = null, string? Path = null, LibraryPresentation? Presentation = null);
public sealed record LibraryMaintenancePreview(string Id, int Revision, LibraryMaintenanceAction Action, string? From,
    MaintainedDocument? Document, string Title, bool Active, bool? AccessRevoked);
public sealed record LibraryMaintenanceView(string Id, bool CanRegister, LibraryMaintenance? Maintenance, DocumentLibraryStatus? Status);
public sealed record LibraryRefreshPreview(string Id, int Configuration, string? Publication, List<UnitChange> Changes, List<string> Unregistered)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<LibraryPdfPreviewCandidate>? PdfPreviewCandidates { get; init; }
}
public sealed record LibraryUploadFile(string Name, string Language, byte[] Bytes);
public sealed record LibraryUploadReceipt(string Path, long Bytes, string Sha256, string Language);
public sealed record LibraryArchiveImportReceipt(string ArchivePath, string Path, long Bytes, string Sha256, string Language, string ResourceId);

public enum LibrarySyncOutcome { Pending = 1, Published, Unchanged, Blocked }
public sealed record DocumentLibraryStatus(string Id, string? PublishedId, DateTimeOffset? PublishedUtc,
    int PublishedDocuments, int AccessibleDocuments, string? PendingId, int Completed, int Remaining, string? Blocked);
public sealed record DocumentLibrarySyncReport(LibrarySyncOutcome Outcome, DocumentLibraryStatus Library);
public sealed record LibraryAccessDocument(LibraryDocument Document, bool Allowed, string? Exclusion = null)
{
    public List<string> Audiences { get; init; } = [];

    /// <summary>Code of the reason why the file has no fragments, when it is published but could not be read.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Unreadable { get; init; }
}
public sealed record DocumentLibraryAdministration(DocumentLibraryStatus Library, List<LibraryAccessDocument> Documents, bool Maintained = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentVectorSpace? PublishedSpace { get; init; }
}
public sealed record DocumentLibraryReviewScope(string PublicationId, string AccessSha256);
public sealed record DocumentLibraryQuery(string Generation, DocumentHybridContextReport? Context, DocumentAnswerReport? Answer)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentVectorSpace? EmbeddingSpace { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentLibraryReviewScope? ReviewScope { get; init; }
}
public sealed record DocumentLibraryCitation(string Generation, LibraryDocument Document, DocumentSegment Segment,
    byte[]? PdfBytes)
{
    /// <summary>Verified original of a document over 1 MiB, which is served from disk instead of memory.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? OriginalPath { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? TextBytes { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? DocxBytes { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? CsvBytes { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public byte[]? XlsxBytes { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentCsvOrigin? CsvOrigin { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentXlsxOrigin? XlsxOrigin { get; init; }
}
