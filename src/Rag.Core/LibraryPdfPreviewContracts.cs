namespace Rag.Core;

public sealed record LibraryPdfPreviewExtraction(LibraryDocument Document, DocumentPdfReport Report);

public delegate Task<DocumentPdfReport> LibraryPdfBytesExtractor(
    LibraryDocument document, byte[] verifiedBytes, string extractor, CancellationToken token);

public sealed record LibraryPdfPreviewCandidate(string Path, string ResourceId, string SourceSha256,
    string Mode, string Extractor);

public sealed record LibraryPdfPreviewExpectation(string ResourceId, string SourceSha256,
    string Mode, string Extractor, string ReportSha256);

public sealed class LibraryPdfPreviewNotFoundException() : Exception("El PDF no pertenece a los candidatos de este diff.");

public sealed class LibraryPdfPreviewStaleException() : InvalidOperationException("El diff o el archivo cambió; genera un nuevo diff y vuelve a previsualizar.")
{
    public string Code => "pdf_preview_stale";
}

public sealed class LibraryPdfModeConflictException() : InvalidOperationException("Una operación PDF pendiente conserva otro modo; continúa con el modo persistido sin reemplazarla.")
{
    public string Code => "pdf_mode_conflict";
}

public sealed class LibraryPdfPreviewCheckpointConflictException() : InvalidOperationException("El informe de PDF visto no coincide con un resultado pendiente; genera de nuevo la vista previa antes de continuar.")
{
    public string Code => "pdf_checkpoint_conflict";
}

public sealed class LibraryPdfPreviewExtractionException : Exception
{
    public LibraryPdfPreviewExtractionException() : base("El extractor PDF no devolvió un informe válido.") { }
    public LibraryPdfPreviewExtractionException(Exception innerException)
        : base("El extractor PDF no devolvió un informe válido.", innerException) { }
}
