namespace Rag.Core;

internal static class DocumentCsvValidation
{
    internal static bool IsValidLocator(DocumentCsvLocator? locator, int maxRow = 5001) => locator is not null
        && locator.RowOrdinal >= 2 && locator.RowOrdinal <= maxRow
        && locator.ColumnStart == 1 && locator.ColumnEnd is >= 1 and <= 64
        && locator.TextUtf8Start == 0 && locator.TextUtf8Length is >= 1 and <= 8192
        && IsLowerSha256(locator.HeaderSha256) && IsLowerSha256(locator.RowSha256);

    private static string? ValidateContent(ReadOnlyMemory<byte> bytes, CancellationToken cancellation) =>
        DocumentCsvExtraction.ValidateContent(bytes, cancellation);

    internal static void RequireValidContent(ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
    {
        var code = ValidateContent(bytes, cancellation);
        if (code is not null) throw new DocumentCsvInputException(code);
    }

    internal static bool IsLowerSha256(string? value) => value is { Length: 64 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
