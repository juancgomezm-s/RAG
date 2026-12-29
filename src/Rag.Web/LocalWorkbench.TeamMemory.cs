using Rag.Core;

namespace Rag.Web;

/// <summary>A cited passage as the current publication has it. The publication changes; the citation of an unchanged document does not.</summary>
/// <param name="Text">Texto del pasaje: sirve para comprobarlo y no se copia a la memoria.</param>
internal sealed record CurrentCitation(string ResultId, string CitationId, string Document, int? Page, string? Link, string Text, string Passage);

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
                OriginalLink(resolved.Generation, citationId, location.PdfPage, location.Docx is not null, location.Csv is not null, location.Xlsx is not null),
                resolved.Segment.Text, resolved.Segment.Sha256);
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    private static bool Unavailable(Exception ex) => ex is InvalidOperationException or ArgumentException or KeyNotFoundException or IOException or UnauthorizedAccessException;

    /// <summary>
    /// Busca en la versión publicada de un documento un pasaje que se citó en otra. <c>Readable</c> es falso si quien pide no puede
    /// abrir el documento o ya no está; con <c>Readable</c> y sin cita, el documento cambió y no conserva ese pasaje.
    /// </summary>
    public (bool Readable, CurrentCitation? Citation) FindPassage(string document, string passage, CancellationToken cancellation)
    {
        if (_library is null) return (false, null);
        try
        {
            if (_workspace.ReadCurrentLibraryDocument(_library, document, cancellation) is not { } current) return (false, null);
            var segment = current.Parts.SelectMany(part => part.Segments).FirstOrDefault(x => x.Sha256 == passage);
            return (true, segment is null ? null : FindCurrentCitation(segment.EvidenceId, cancellation));
        }
        catch (Exception ex) when (Unavailable(ex)) { return (false, null); }
    }

    public bool CanReadDocument(string document, CancellationToken cancellation) => _library is not null && _workspace.ReadCurrentLibraryDocument(_library, document, cancellation) is not null;

    /// <summary>Identificador de la publicación vigente; null sin biblioteca publicada.</summary>
    public string? Publication => _library is null ? null : _workspace.PublishedDocumentLibraryId(_library);

    public TeamMemoryDatum? CompareDocument(string document, string says, string shouldSay, TeamMemoryPlace? place, CancellationToken cancellation)
    {
        try { return _library is null ? null : _workspace.CompareLibraryDocument(_library, document, says, shouldSay, place, cancellation); }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }
}
