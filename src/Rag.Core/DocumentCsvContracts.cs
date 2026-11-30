using System.Text.Json.Serialization;

namespace Rag.Core;

/// <summary>A row-level location in parsed CSV values, not a byte range in the source file.</summary>
public sealed record DocumentCsvLocator(int RowOrdinal, int ColumnStart, int ColumnEnd,
    string HeaderSha256, string RowSha256, int TextUtf8Start, int TextUtf8Length);

public sealed record DocumentCsvOrigin(string StableResourceId, string ContentVersionId, string Extractor,
    string ExtractionSha256, int DataRowCount, int ColumnCount, string HeaderSha256);

public sealed record DocumentCsvCitation(string ResultId, string EvidenceId, string SourceId, string SnapshotId,
    string UnitPath, string SourceSha256, string Text, DocumentCsvLocator Locator,
    [property: JsonIgnore] byte[] OriginalBytes);

internal sealed record DocumentCsvExtractionResult(DocumentTextState State, List<DocumentSegment> Segments,
    DocumentCsvOrigin? Origin, string? DiagnosticCode);

/// <summary>A safe rejection code for CSV content rejected before it is persisted.</summary>
public sealed class DocumentCsvInputException : InvalidOperationException
{
    public string Code { get; }

    internal DocumentCsvInputException(string code) : base("El archivo CSV fue rechazado (" + code + ").")
    {
        if (code is not ("CSV_INVALID_FORMAT" or "CSV_UNSUPPORTED_ENCODING" or "CSV_BUDGET_EXCEEDED"))
            throw new ArgumentOutOfRangeException(nameof(code));
        Code = code;
    }
}
