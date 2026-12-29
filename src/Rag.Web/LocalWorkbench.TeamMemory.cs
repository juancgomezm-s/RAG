using Rag.Core;

namespace Rag.Web;

/// <summary>A cited passage as the current publication has it. The publication changes; the citation of an unchanged document does not.</summary>
internal sealed record CurrentCitation(string ResultId, string CitationId, string Document, int? Page, string? Link);

internal sealed partial class LocalWorkbench
{
    /// <summary>Null when the document changed, was withdrawn or is not visible to who asks: the three look the same on purpose.</summary>
    public CurrentCitation? FindCurrentCitation(string citationId, CancellationToken cancellation)
    {
        if (_library is null) return null;
        try
        {
            ValidateId(citationId);
            var resolved = _workspace.ResolveDocumentLibraryCitation(_library, citationId, cancellation);
            var location = resolved.Segment.Location; var table = location.Csv is not null || location.Xlsx is not null;
            return new(resolved.Generation, citationId, resolved.Document.Path, table ? null : location.PdfPage,
                OriginalLink(resolved.Generation, citationId, location.PdfPage, location.Docx is not null, location.Csv is not null, location.Xlsx is not null));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException or IOException or UnauthorizedAccessException) { return null; }
    }
}
