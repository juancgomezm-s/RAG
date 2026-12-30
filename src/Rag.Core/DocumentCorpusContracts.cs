using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record DocumentCorpusSpec(string Key, List<string> Units, int MaxFileBytes = 262144, int MaxTotalBytes = 1048576,
    int MaxSegmentBytes = 2048, int MaxSegments = 2000)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PdfExtractor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DocxExtractor { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CsvExtractor { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? XlsxExtractor { get; init; }

    /// <summary>How plain text is cut; null keeps the cut by size of the documents published before.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextSegmenter { get; init; }

    /// <summary>Set only when the plan covers one part of a document stored in several versions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentCorpusPart? Part { get; init; }
}
public sealed record DocumentCorpusPlan(string Id, string Version, string SnapshotId, long Generation, DocumentCorpusSpec Spec,
    string TaskId, long RegisteredRevision);
public enum DocumentTextState { Ready, Empty, Unavailable, EncodingUnknown, EncodingMismatch, InvalidText, SegmentBudget, PdfNoText, UnsupportedDocx, UnsupportedCsv, UnsupportedXlsx }
public sealed record DocumentSegment(string Id, int Number, string Text, EvidenceLocation Location, string Sha256, string EvidenceId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentPdfSegmentStructure? PdfStructure { get; init; }
}
public sealed record DocumentResource(string Id, string UnitPath, string SourceSha256, EvidenceAuditObservation Observation,
    DocumentTextState TextState, int BomBytes, List<DocumentSegment> Segments)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentPdfOrigin? Pdf { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentDocxOrigin? Docx { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentCsvOrigin? Csv { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentXlsxOrigin? Xlsx { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DiagnosticCode { get; init; }
}
public sealed record DocumentPdfBlock(int Order, string Kind, string Text, int TextUtf8Start, int TextUtf8Length,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HeadingLevel);
public sealed record DocumentPdfPage(int Page, string Text)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DocumentPdfBlock>? StructuredBlocks { get; init; }
}
public sealed record DocumentPdfReport(string Extractor, string SourceSha256, List<DocumentPdfPage> Pages);
public sealed record DocumentPdfBlockSpan(int Order, string Kind, int TextUtf8Start, int TextUtf8Length,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HeadingLevel);
public sealed record DocumentPdfPageStructure(int Page, List<DocumentPdfBlockSpan> Blocks);
public sealed record DocumentPdfSegmentBlock(int Order, string Kind, int TextUtf8Start, int TextUtf8Length,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? HeadingLevel);
public sealed record DocumentPdfSegmentStructure(int PageTextUtf8Start, List<DocumentPdfSegmentBlock> Blocks);
public sealed record DocumentPdfOrigin(string StableResourceId, string ContentVersionId, int PageCount, string ExtractionSha256)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DocumentPdfPageStructure>? StructuredPages { get; init; }
}
public sealed record DocumentPdfCitation(string EvidenceId, string SourceId, string SnapshotId, string UnitPath, string SourceSha256,
    string StableResourceId, string ContentVersionId, int Page, string OriginalUri);
public sealed record DocumentCorpusResult(string Id, string Version, string PlanId, string TaskId, int Attempt, bool Complete,
    List<DocumentResource> Resources);
public sealed record DocumentCorpusRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled);
public sealed record DocumentSearchHit(string ResourceId, string UnitPath, DocumentSegment Segment, List<string> MatchedTerms,
    EvidenceRecord Citation);
public sealed record DocumentSearchReport(string ResultId, List<string> Terms, string Match, int TotalMatches,
    List<DocumentSearchHit> Hits, bool PartialCorpus, string ScopeStatement);
