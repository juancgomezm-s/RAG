using Microsoft.Data.Sqlite;

namespace Rag.Core;

public sealed record LibraryCompactionMetrics(string SqliteVersion, long PageSize, long PageCount,
    long ReusablePages, long LogicalBytes, long ReusablePageBytes, long DatabaseBytes, long WalBytes, long SharedMemoryBytes);
public sealed record LibraryCompactionPreview(string Library, long StateRevision, string? Publication,
    LibraryCompactionMetrics? Metrics, List<string> Warnings)
{
    public string Version => "library-compaction-preview/1";
    public bool CanApply => false;
    public long ReclaimedBytes => 0;
}

internal sealed partial class LibraryIndexStore
{
    internal LibraryCompactionMetrics CompactionMetrics(CancellationToken ct = default)
    {
        using var c = Connect(); using var tx = c.BeginTransaction(deferred: true);
        using var q = c.CreateCommand(); q.Transaction = tx; q.CommandTimeout = 5; using var cancelled = ct.Register(q.Cancel);
        long Number(string pragma) { ct.ThrowIfCancellationRequested(); q.CommandText = "PRAGMA " + pragma; return Convert.ToInt64(q.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture); }
        var size = Number("page_size"); var count = Number("page_count"); var free = Number("freelist_count");
        q.CommandText = "SELECT sqlite_version()"; var version = (string)q.ExecuteScalar()!;
        long Bytes(string path) { Paths.NoLinks(path); return File.Exists(path) ? new FileInfo(path).Length : 0; }
        return new(version, size, count, free, checked(size * count), checked(size * free), Bytes(_path), Bytes(_path + "-wal"), Bytes(_path + "-shm"));
    }
}

public sealed partial class Workspace
{
    /// <summary>Read-only advisory metrics, never VACUUM, checkpoint or an authorization to replace an index.</summary>
    public LibraryCompactionPreview PreviewDocumentLibraryCompaction(string id, CancellationToken ct = default)
    {
        Wire.Require(ValidLibraryId(id), "Biblioteca inválida.");
        using var sync = OpenLibraryLock("sync", sharedRead: true, cancellation: ct);
        using var access = OpenLibraryLock("access", sharedRead: true, cancellation: ct);
        return _store.Read(s =>
        {
            var library = RequireLibrary(s, id);
            var warnings = new List<string> {
                "Sólo medición: no compacta, no elimina versiones ni archivos y no confirma ahorro.",
                "Páginas reutilizables son espacio interno; los bytes del archivo principal, WAL y memoria compartida se miden por separado.",
                "Los tamaños físicos son observaciones y pueden variar con conexiones/checkpoints. No se fuerza un checkpoint.",
                "Esta medición no autoriza cambios. La promoción por generación requiere otro plan y confirmación explícita; conserva el anterior y no libera espacio neto."
            };
            if (!IsIndexedLibrary(library)) return new LibraryCompactionPreview(id, s.Revision, library.Published?.Manifest.Id, null,
                ["La medición sólo admite SQLite. El formato actual se conserva."]);
            using var index = LibraryIndexStore.OpenReadOnly(LibraryIndexPath(library), pooling: false);
            return new LibraryCompactionPreview(id, s.Revision, library.Published?.Manifest.Id, index.CompactionMetrics(ct), warnings);
        });
    }
}
