using System.Text.Json.Serialization;

namespace Rag.Core;

/// <summary>A location in the extracted WordprocessingML body, never a byte range in the ZIP.</summary>
public sealed record DocumentDocxLocator(string PartPath, int BlockOrdinal, string Kind, int ParagraphOrdinal,
    int? TableOrdinal, int? RowOrdinal, int? CellOrdinal, string BlockSha256, int TextUtf8Start, int TextUtf8Length);

public sealed record DocumentDocxOrigin(string StableResourceId, string ContentVersionId, string Extractor,
    string ExtractionSha256, int BlockCount);

public sealed record DocumentDocxCitation(string ResultId, string EvidenceId, string SourceId, string SnapshotId,
    string UnitPath, string SourceSha256, string Text, DocumentDocxLocator Locator,
    [property: JsonIgnore] byte[] OriginalBytes);

/// <summary>Safe, stable rejection for a DOCX package rejected before it is persisted.</summary>
public sealed class DocumentDocxInputException : InvalidOperationException
{
    public string Code { get; }

    internal DocumentDocxInputException(string code) : base("El archivo DOCX fue rechazado (" + code + ").")
    {
        if (code is not ("DOCX_INVALID_PACKAGE" or "DOCX_UNSUPPORTED_STRUCTURE" or "DOCX_BUDGET_EXCEEDED"))
            throw new ArgumentOutOfRangeException(nameof(code));
        Code = code;
    }
}

internal sealed record DocumentDocxBlock(int BlockOrdinal, string Kind, int ParagraphOrdinal,
    int? TableOrdinal, int? RowOrdinal, int? CellOrdinal, string Text);

internal sealed record DocumentDocxReport(string Extractor, string SourceSha256, List<DocumentDocxBlock> Blocks);

internal sealed record DocumentDocxExtractionResult(DocumentTextState State, List<DocumentSegment> Segments,
    DocumentDocxOrigin? Origin, string? DiagnosticCode);
