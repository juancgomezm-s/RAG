using Rag.Core;

namespace Rag.Web;

internal sealed record ProductUploadFilesInput(List<LibraryUploadEntry>? Files);
internal sealed record ProductUploadCommitInput(string? Conflicts, List<int>? Files);

// Bloque 3: cargas de archivos y carpetas que continúan después de recargar la página o reiniciar el programa.
internal sealed partial class LocalWorkbench
{
    /// <summary>Tiempo que una petición dedica a guardar archivos antes de contestar; la pantalla repite hasta terminar.</summary>
    private static readonly TimeSpan UploadCommitSlice = TimeSpan.FromSeconds(10);

    private object UploadView(LibraryUploadSession session, string owner) => new
    {
        session.Id, session.State, session.CreatedUtc, session.UpdatedUtc, session.Files, session.Bytes, session.Received, session.States,
        mine = session.Owner == owner, owner = session.Owner == owner ? null : session.Owner
    };

    public object ProductUploads(string owner, bool everyone)
    {
        if (!ProductManageable || _workspace.DocumentMaintenance(_library!, _librarySource).Maintenance is null) return new { uploads = Array.Empty<object>() };
        return new { uploads = _workspace.ListLibraryUploads(_library!, _librarySource!, everyone ? null : owner).Select(session => UploadView(session, owner)).ToList() };
    }

    public object StartProductUpload(string owner, CancellationToken token)
    {
        EnsureProductSourceRegistered(token);
        return UploadView(_workspace.CreateLibraryUpload(_library!, _librarySource!, owner), owner);
    }

    public object ProductUpload(string session, string owner, bool everyone, IReadOnlyCollection<string>? states, int offset, int limit)
    {
        RequireProductUploads();
        var page = _workspace.ListLibraryUploadFiles(_library!, _librarySource!, session, everyone ? null : owner, states, offset, limit);
        return new { upload = UploadView(page.Session, owner), total = page.Total, offset, limit, files = page.Files };
    }

    public object DeclareProductUpload(string session, string owner, List<LibraryUploadEntry> files, CancellationToken token)
    {
        RequireProductUploads();
        var declared = _workspace.DeclareLibraryUploadFiles(_library!, _librarySource!, session, owner, files, _extractPdf is not null, token);
        return new { upload = UploadView(declared.Session, owner), files = declared.Files };
    }

    public Task<LibraryUploadItem> ReceiveProductUpload(string session, string owner, int number, long offset, long length, Stream content, string? sha256, CancellationToken token)
    {
        RequireProductUploads();
        return _workspace.ReceiveLibraryUploadAsync(_library!, _librarySource!, session, owner, number, offset, length, content, sha256, token);
    }

    public object CommitProductUpload(string session, string owner, ProductUploadCommitInput input, CancellationToken token)
    {
        RequireProductUploads();
        return UploadView(_workspace.CommitLibraryUpload(_library!, _librarySource!, session, owner, input.Conflicts, input.Files, UploadCommitSlice, token), owner);
    }

    public void DiscardProductUpload(string session, string owner, bool everyone)
    {
        RequireProductUploads();
        _workspace.DiscardLibraryUpload(_library!, _librarySource!, session, everyone ? null : owner);
    }

    private void RequireProductUploads() => Wire.Require(ProductManageable, "Esta instalación no administra una carpeta de documentos.");
}
