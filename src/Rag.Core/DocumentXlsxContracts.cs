using System.Text.Json.Serialization;
namespace Rag.Core;

/// <summary>Location in a verified worksheet; never a byte offset in the ZIP.</summary>
public sealed record DocumentXlsxLocator(string Sheet, string Part, int RowOrdinal, int ColumnEnd,
    string HeaderSha256, string RowSha256, int TextUtf8Length)
{
    public string Range => "A" + RowOrdinal + ":" + ColumnName(ColumnEnd) + RowOrdinal;
    internal static string ColumnName(int column) => column <= 26 ? ((char)('A' + column - 1)).ToString()
        : ColumnName((column - 1) / 26) + (char)('A' + (column - 1) % 26);
}
public sealed record DocumentXlsxOrigin(string StableResourceId, string ContentVersionId, string Extractor,
    string ExtractionSha256, int DataRowCount, int SheetCount);
public sealed record DocumentXlsxCitation(string ResultId, string EvidenceId, string SourceId, string SnapshotId,
    string UnitPath, string SourceSha256, string Text, DocumentXlsxLocator Locator,
    [property: JsonIgnore] byte[] OriginalBytes);
internal sealed record DocumentXlsxExtractionResult(DocumentTextState State, List<DocumentSegment> Segments,
    DocumentXlsxOrigin? Origin, string? DiagnosticCode);
public sealed class DocumentXlsxInputException(string code) : InvalidOperationException("El archivo XLSX fue rechazado (" + code + ").")
{
    public string Code { get; } = code;
}
internal static class DocumentXlsxValidation
{
    internal static bool IsValidLocator(DocumentXlsxLocator? value, bool large = false) => value is not null
        && value.Sheet.Length is >= 1 and <= 31 && value.Sheet.All(c => !char.IsControl(c))
        && System.Text.RegularExpressions.Regex.IsMatch(value.Part, large ? @"\Axl/worksheets/sheet[1-9][0-9]?\.xml\z" : @"\Axl/worksheets/sheet[1-8]\.xml\z")
        && value.RowOrdinal >= 2 && value.RowOrdinal <= (large ? DocumentXlsxExtraction.LastSheetRow : 5001) && value.ColumnEnd is >= 1 and <= 64
        && value.TextUtf8Length is >= 1 and <= 8192
        && DocumentCsvValidation.IsLowerSha256(value.HeaderSha256) && DocumentCsvValidation.IsLowerSha256(value.RowSha256);
    internal static void RequireValidContent(ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
    {
        var failure = DocumentXlsxExtraction.ValidateContent(bytes, cancellation);
        if (failure is not null) throw new DocumentXlsxInputException(failure);
    }
}

