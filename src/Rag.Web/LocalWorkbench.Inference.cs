using Rag.Core;

namespace Rag.Web;

internal sealed partial class LocalWorkbench
{
    private const int ReindexBatch = 8; // documents per library sync round (fixed library limit)
    private readonly SemaphoreSlim _inferenceSwitch = new(1, 1);

    internal DocumentEmbeddingConfiguration? EmbeddingsConfiguration => _embeddings;
    internal DocumentGenerationConfiguration? GenerationConfiguration => _generator;
    internal string? LibraryId => _library;

    /// <summary>True when this process may re-index its own library (managed library, not a fixed index or fixture).</summary>
    internal bool CanReindexLibrary => ManagesLibrary && _library is not null && _snapshotFixtures is null && _index is null;

    internal DocumentVectorSpace? PublishedSpace =>
        _library is null ? null : _workspace.GetDocumentLibraryAdministration(_library)?.PublishedSpace;

    /// <summary>Generation has no persisted vectors, so it switches immediately.</summary>
    internal void UseGeneration(DocumentGenerationConfiguration configuration) => _generator = configuration;

    /// <summary>Only for restoring a stored profile whose vector space already matches the published library.</summary>
    internal void UseEmbeddingsMatchingPublication(DocumentEmbeddingConfiguration configuration)
    {
        var published = PublishedSpace;
        Wire.Require(published is null || configuration.ResolvesExecutionAtUse || configuration.Space == published,
            "El perfil no coincide con el espacio vectorial de la publicación vigente.");
        _embeddings = configuration;
    }

    /// <summary>
    /// Re-indexes the managed library with the new embeddings provider and switches only after the new publication is
    /// committed. On any failure the previous provider and publication stay in place.
    /// </summary>
    internal async Task<DocumentLibrarySyncReport?> ReindexWithAsync(DocumentEmbeddingConfiguration configuration, CancellationToken cancellation)
    {
        await _inferenceSwitch.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (_library is null || _workspace.GetDocumentLibraryAdministration(_library) is null)
            {
                Wire.Require(_index is null && _snapshotFixtures is null,
                    "Esta Web usa un índice fijo; cambia el perfil de embeddings al arrancar y reconstruye el índice.");
                _embeddings = configuration;
                return null;
            }
            Wire.Require(CanReindexLibrary,
                "La biblioteca de esta Web no se administra aquí (--manage-library true); no se puede reindexar desde la interfaz.");
            using var embeddings = configuration.Create();
            DocumentLibrarySyncReport report;
            var rounds = 0;
            do
            {
                report = _extractPdfByExtractor is { } extract
                    ? _librarySource is null
                        ? await _workspace.SyncRegisteredDocumentLibraryWithExtractionAsync(_library, embeddings, extract, ReindexBatch,
                            cancellation, extractPdfFromVerifiedBytes: _extractPdfFromBytes).ConfigureAwait(false)
                        : await _workspace.SyncDocumentLibraryWithExtractionAsync(_library, _librarySource, embeddings, extract, ReindexBatch,
                            cancellation, extractPdfFromVerifiedBytes: _extractPdfFromBytes).ConfigureAwait(false)
                    : _librarySource is null
                        ? await _workspace.SyncRegisteredDocumentLibraryAsync(_library, embeddings, _extractPdf, ReindexBatch, cancellation).ConfigureAwait(false)
                        : await _workspace.SyncDocumentLibraryAsync(_library, _librarySource, embeddings, _extractPdf, ReindexBatch, cancellation).ConfigureAwait(false);
            } while (report.Outcome == LibrarySyncOutcome.Pending && ++rounds < 20);
            Wire.Require(report.Outcome is LibrarySyncOutcome.Published or LibrarySyncOutcome.Unchanged,
                "No se pudo reindexar la biblioteca con el nuevo proveedor: " + (report.Library.Blocked ?? report.Outcome.ToString())
                + ". Se mantiene el proveedor anterior.");
            Wire.Require(configuration.ResolvesExecutionAtUse || PublishedSpace == configuration.Space,
                "La publicación no quedó en el espacio vectorial del nuevo proveedor; se mantiene el anterior.");
            _embeddings = configuration;
            return report;
        }
        finally { _inferenceSwitch.Release(); }
    }
}
