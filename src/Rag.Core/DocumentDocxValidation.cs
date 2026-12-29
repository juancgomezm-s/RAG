namespace Rag.Core;

internal static class DocumentDocxValidation
{
    internal static bool IsValidLocator(DocumentDocxLocator? locator, int maxOrdinal = 5000)
    {
        if (locator is null || locator.PartPath != "word/document.xml" || locator.BlockOrdinal < 1 || locator.BlockOrdinal > maxOrdinal
            || locator.ParagraphOrdinal < 1 || locator.ParagraphOrdinal > maxOrdinal || locator.TextUtf8Start < 0
            || locator.TextUtf8Length is < 1 or > 8192 || locator.TextUtf8Start > 4 * 1024 * 1024 - locator.TextUtf8Length
            || locator.BlockSha256 is not { Length: 64 } || !IsLowerHex(locator.BlockSha256)) return false;
        if (locator.Kind == "paragraph")
            return locator.TableOrdinal is null && locator.RowOrdinal is null && locator.CellOrdinal is null;
        return locator.Kind == "table_cell_paragraph"
            && locator.TableOrdinal > 0 && locator.TableOrdinal <= maxOrdinal && locator.RowOrdinal > 0 && locator.RowOrdinal <= maxOrdinal
            && locator.CellOrdinal > 0 && locator.CellOrdinal <= maxOrdinal;
    }

    internal static bool IsLowerHex(string? value) => value is { Length: > 0 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static void RequireValidPackage(ReadOnlyMemory<byte> bytes, CancellationToken cancellation)
    {
        var code = DocumentDocxExtraction.ValidatePackage(bytes, cancellation);
        if (code is not null) throw new DocumentDocxInputException(code);
    }
}
