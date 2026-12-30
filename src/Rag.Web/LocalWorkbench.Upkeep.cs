using System.IO.Enumeration;
using Rag.Core;

namespace Rag.Web;

/// <summary>Bytes y archivos de una parte del almacenamiento.</summary>
internal sealed record StorageUse(string Part, long Bytes, long Files);
internal sealed record StorageMeasure(DateTimeOffset MeasuredUtc, List<StorageUse> State, List<StorageUse> Documents);
internal sealed record DiskSpace(long FreeBytes, long TotalBytes);

// Bloque 6: uso de espacio, comprobación y mantenimiento de la biblioteca que sirve esta instalación.
internal sealed partial class LocalWorkbench
{
    public bool HasVectorCopy => _library is not null && _workspace.IsIndexedDocumentLibrary(_library);
    public string? DocumentsFolder => _librarySource;

    /// <summary>
    /// Recorre el almacenamiento y la carpeta de documentos y suma por partes. No abre ningún archivo. Con muchos documentos
    /// tarda segundos, así que corre como trabajo de fondo y la pantalla muestra la última medida con su hora.
    /// </summary>
    public StorageMeasure MeasureStorage(Action<LibraryUpkeepProgress> progress, CancellationToken token)
    {
        var files = 0;
        List<StorageUse> Measure(string root, Func<string, string> partOf)
        {
            var parts = new Dictionary<string, (long Bytes, long Files)>(StringComparer.Ordinal);
            // Los enlaces no se siguen: su contenido no pertenece a esta instalación.
            var walk = new FileSystemEnumerable<(string Path, long Length)>(root, (ref FileSystemEntry entry) => (entry.ToFullPath(), entry.Length),
                new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
            { ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory };
            foreach (var (path, listed) in walk)
            {
                if (++files % 1000 == 0) { token.ThrowIfCancellationRequested(); progress(new("espacio", files, 0)); }
                var length = listed;
                // La carpeta no se entera de lo que crece una base abierta hasta que se cierra.
                if (IsDatabase(path)) try { length = new FileInfo(path).Length; } catch (IOException) { }
                var part = partOf(Path.GetRelativePath(root, path).Replace('\\', '/'));
                var sum = parts.GetValueOrDefault(part);
                parts[part] = (sum.Bytes + length, sum.Files + 1);
            }
            return [.. parts.OrderByDescending(x => x.Value.Bytes).Select(x => new StorageUse(x.Key, x.Value.Bytes, x.Value.Files))];
        }
        static bool IsDatabase(string path) => path.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".sqlite-wal", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".db", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase);
        var state = Measure(_store.DirectoryPath, relative => relative switch
        {
            _ when Under(relative, "document-library/index") => "indice",
            _ when Under(relative, "document-library/vector-blocks") => "vectores",
            _ when Under(relative, "document-library/originals") => "originales",
            _ when Under(relative, "document-library/publication-proofs") => "comprobantes",
            _ when relative.StartsWith("team-memory.sqlite", StringComparison.OrdinalIgnoreCase) => "memoria",
            _ when relative.StartsWith(QualityStore.FileName, StringComparison.OrdinalIgnoreCase) => "calidad",
            _ when relative.StartsWith("workspace", StringComparison.OrdinalIgnoreCase) && !relative.Contains('/') => "estado",
            _ => "otros"
        });
        var documents = _librarySource is not { } source || !Directory.Exists(source) ? [] : Measure(source, relative =>
            Under(relative, ".rag-state/uploads") ? "cargas" : Under(relative, ".rag-state/replaced") ? "reemplazados" : Under(relative, ".rag-state") ? "otros" : "documentos");
        return new(DateTimeOffset.UtcNow, state, documents);
        static bool Under(string relative, string folder) => relative.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase);
    }

    public DiskSpace? StateDisk() => Disk(_store.DirectoryPath);
    public DiskSpace? DocumentsDisk() => _librarySource is null ? null : Disk(_librarySource);

    private static DiskSpace? Disk(string path)
    {
        try { return Path.GetPathRoot(path) is { Length: > 0 } root && new DriveInfo(root) is { IsReady: true } drive ? new(drive.AvailableFreeSpace, drive.TotalSize) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    public IReadOnlyList<LibraryCheckFinding> CheckLibrary(Action<LibraryUpkeepProgress> progress, CancellationToken token) =>
        _workspace.CheckLibrary(_library!, progress, token);

    public void RebuildVectorCopy(CancellationToken token) => _workspace.RebuildLibraryVectorCopy(_library!, token);
}
