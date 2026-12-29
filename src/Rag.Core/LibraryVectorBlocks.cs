using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Rag.Core;

/// <summary>
/// RAM that every open library of this process may use to keep int8 vectors between queries. What does not fit is read from
/// disk in each query with the same result, so the limit only changes the time of a search.
/// </summary>
public static class LibraryVectorMemory
{
    public const int DefaultMebibytes = 256;
    public const int MaximumMebibytes = 65536;
    private static long _limit = Configured() * 1048576L;
    private static long _used;

    private static int Configured() => int.TryParse(Environment.GetEnvironmentVariable("RAG_VECTOR_MEMORY_MIB"), out var value)
        && value is >= 0 and <= MaximumMebibytes ? value : DefaultMebibytes;

    /// <summary>Limit in MiB; 0 keeps nothing between queries. A lower limit applies to what is loaded from now on.</summary>
    public static int LimitMebibytes
    {
        get => (int)(Volatile.Read(ref _limit) / 1048576);
        set
        {
            Wire.Require(value is >= 0 and <= MaximumMebibytes, $"La memoria para vectores debe estar entre 0 y {MaximumMebibytes} MiB.");
            Volatile.Write(ref _limit, value * 1048576L);
        }
    }

    public static long UsedBytes => Volatile.Read(ref _used);

    internal static bool TryReserve(long bytes)
    {
        if (Interlocked.Add(ref _used, bytes) <= Volatile.Read(ref _limit)) return true;
        Interlocked.Add(ref _used, -bytes);
        return false;
    }

    internal static void Release(long bytes) => Interlocked.Add(ref _used, -bytes);
}

/// <summary>
/// Copy of the int8 vectors of a library ordered for reading: one block per document version, with the scale of each segment
/// followed by its components. Everything here comes from the index and is built again when it is missing, so the file can be
/// deleted, it is not part of a backup and programs that do not know it are not affected.
/// </summary>
internal sealed class LibraryVectorBlocks : IDisposable
{
    internal const string Folder = "vector-blocks";
    private const string Format = "library-vector-blocks/1";
    private readonly string _connectionString;

    private LibraryVectorBlocks(string path, bool readOnly)
    {
        IsReadOnly = readOnly;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate, Pooling = true
        }.ToString();
    }

    internal bool IsReadOnly { get; }

    /// <summary>The folder of these copies, relative to the state. Backups and inventories leave it out.</summary>
    internal static bool IsFolder(string relative) => string.Equals(relative.Replace('\\', '/'), "document-library/" + Folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file of a workspace, or of a package that contains it under "state", is one of these copies.</summary>
    internal static bool IsInside(string root, string file)
    {
        var folder = Path.GetDirectoryName(Path.GetRelativePath(root, file))?.Replace('\\', '/') ?? "";
        return IsFolder(folder) || folder.StartsWith("state/", StringComparison.OrdinalIgnoreCase) && IsFolder(folder["state/".Length..]);
    }

    /// <summary>
    /// File for an index of a managed library, "document-library/index/ID.sqlite" or one of its generations, which hold the
    /// same content. Null for any other index: it is searched without this copy.
    /// </summary>
    internal static string? PathFor(string indexPath)
    {
        var folder = Path.GetDirectoryName(indexPath)!;
        var library = Path.GetFileNameWithoutExtension(indexPath);
        if (folder.EndsWith(".generations", StringComparison.OrdinalIgnoreCase))
        {
            library = Path.GetFileName(folder)[..^".generations".Length];
            folder = Path.GetDirectoryName(folder)!;
        }
        return string.Equals(Path.GetFileName(folder), "index", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.GetFileName(Path.GetDirectoryName(folder)), "document-library", StringComparison.OrdinalIgnoreCase)
            && Workspace.ValidLibraryId(library) ? Path.Combine(Path.GetDirectoryName(folder)!, Folder, library + ".sqlite") : null;
    }

    /// <summary>Opens the copy, or returns null when it cannot be used; the search then reads the index itself.</summary>
    internal static LibraryVectorBlocks? TryOpen(string indexPath, bool readOnly)
    {
        if (PathFor(indexPath) is not { } path) return null;
        try
        {
            Paths.NoLinks(Path.GetDirectoryName(path)!);
            if (readOnly && !File.Exists(path)) return null;
            if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
            if (!readOnly) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return null; }
        for (var attempt = 0; ; attempt++)
            try
            {
                var blocks = new LibraryVectorBlocks(path, readOnly);
                try { blocks.Initialize(); return blocks; }
                catch { blocks.Dispose(); throw; }
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException && !readOnly && attempt == 0 && !Busy(ex))
            {
                // Damaged or from another version: it only holds copies, so it starts again.
                if (!Delete(indexPath)) return null;
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Deletes the copy of an index. False when another program has it open.</summary>
    internal static bool Delete(string indexPath)
    {
        if (PathFor(indexPath) is not { } path) return false;
        foreach (var suffix in new[] { "-wal", "-shm", "" })
            try { File.Delete(path + suffix); } catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        return true;
    }

    private static bool Busy(Exception ex) => ex is SqliteException { SqliteErrorCode: raw.SQLITE_BUSY or raw.SQLITE_LOCKED or raw.SQLITE_FULL or raw.SQLITE_CANTOPEN };

    internal SqliteConnection Connect()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            using var pragma = connection.CreateCommand();
            // Losing the last blocks in a power cut only means building them again.
            pragma.CommandText = "PRAGMA busy_timeout=30000; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private void Initialize()
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        if (!IsReadOnly)
        {
            // Blocks are read whole: large pages need fewer reads. The size only applies to a new file.
            // An identifier is never used twice, not even by the file that replaces this one: a search that started before
            // a copy was built again would take the vectors of another document.
            command.CommandText = """
                PRAGMA page_size=32768; PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
                INSERT OR IGNORE INTO meta(key, value) VALUES('format', 'library-vector-blocks/1');
                CREATE TABLE IF NOT EXISTS blocks(id INTEGER PRIMARY KEY AUTOINCREMENT, space_id TEXT NOT NULL, version_id TEXT NOT NULL,
                    first_seq INTEGER NOT NULL, segments INTEGER NOT NULL, data BLOB NOT NULL);
                CREATE UNIQUE INDEX IF NOT EXISTS blocks_version ON blocks(space_id, version_id, segments, first_seq);
                INSERT INTO sqlite_sequence(name, seq) SELECT 'blocks', $first WHERE NOT EXISTS (SELECT 1 FROM sqlite_sequence WHERE name='blocks');
                """;
            command.Parameters.AddWithValue("$first", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1024);
            command.ExecuteNonQuery();
            command.Parameters.Clear();
        }
        command.CommandText = "SELECT value FROM meta WHERE key='format'";
        Wire.Require(command.ExecuteScalar() as string == Format, "Formato de copia de vectores no admitido.");
    }

    /// <summary>Blocks of a space by version: identifier, first segment and count. It does not read the vectors.</summary>
    internal Dictionary<string, (long Id, long FirstSeq, int Segments)> List(string spaceId, CancellationToken cancellation)
    {
        var result = new Dictionary<string, (long, long, int)>(StringComparer.Ordinal);
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version_id, id, first_seq, segments FROM blocks INDEXED BY blocks_version WHERE space_id=$s";
        command.Parameters.AddWithValue("$s", spaceId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if ((result.Count & 1023) == 0) cancellation.ThrowIfCancellationRequested();
            result[reader.GetString(0)] = (reader.GetInt64(1), reader.GetInt64(2), reader.GetInt32(3));
        }
        return result;
    }

    /// <summary>Saves blocks and returns their identifiers. Two processes that build the same one share the identifier.</summary>
    internal List<long> Add(string spaceId, IReadOnlyList<(string Version, long FirstSeq, int Segments, byte[] Data)> blocks)
    {
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM blocks WHERE space_id=$s AND version_id=$v AND (segments<>$n OR first_seq<>$f);
            INSERT INTO blocks(space_id, version_id, first_seq, segments, data) VALUES($s, $v, $f, $n, $d)
                ON CONFLICT(space_id, version_id, segments, first_seq) DO UPDATE SET data=excluded.data RETURNING id;
            """;
        command.Parameters.AddWithValue("$s", spaceId);
        var version = command.Parameters.Add("$v", SqliteType.Text);
        var first = command.Parameters.Add("$f", SqliteType.Integer);
        var segments = command.Parameters.Add("$n", SqliteType.Integer);
        var data = command.Parameters.Add("$d", SqliteType.Blob);
        var ids = new List<long>(blocks.Count);
        foreach (var block in blocks)
        {
            version.Value = block.Version; first.Value = block.FirstSeq; segments.Value = block.Segments; data.Value = block.Data;
            ids.Add((long)command.ExecuteScalar()!);
        }
        transaction.Commit();
        return ids;
    }

    /// <summary>Removes the blocks that no longer belong to a version of the index, or every block of the space.</summary>
    internal void Remove(string spaceId, IEnumerable<long>? ids)
    {
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ids is null ? "DELETE FROM blocks WHERE space_id=$s" : "DELETE FROM blocks WHERE id=$id";
        if (ids is null) { command.Parameters.AddWithValue("$s", spaceId); command.ExecuteNonQuery(); }
        else
        {
            var id = command.Parameters.Add("$id", SqliteType.Integer);
            foreach (var value in ids) { id.Value = value; command.ExecuteNonQuery(); }
        }
        transaction.Commit();
    }

    /// <summary>Removes every block and returns the space to the disk.</summary>
    internal void Clear()
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM blocks; VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
        command.ExecuteNonQuery();
    }

    /// <summary>Reads blocks by identifier without copying them: the span is valid until the next read.</summary>
    internal sealed class Reader : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly sqlite3_stmt _statement;

        internal Reader(LibraryVectorBlocks blocks)
        {
            _connection = blocks.Connect();
            var code = raw.sqlite3_prepare_v2(_connection.Handle, "SELECT data FROM blocks WHERE id=?1", out _statement);
            if (code == raw.SQLITE_OK) return;
            _statement.Dispose();
            _connection.Dispose();
            throw new SqliteException("No se pudo leer la copia de vectores.", code);
        }

        /// <summary>The block, or an empty span when it is not there any more.</summary>
        internal ReadOnlySpan<byte> Read(long id)
        {
            raw.sqlite3_reset(_statement);
            raw.sqlite3_bind_int64(_statement, 1, id);
            var code = raw.sqlite3_step(_statement);
            return code switch
            {
                raw.SQLITE_ROW => raw.sqlite3_column_blob(_statement, 0),
                raw.SQLITE_DONE => default,
                _ => throw new SqliteException("No se pudo leer la copia de vectores.", code)
            };
        }

        public void Dispose() { _statement.Dispose(); _connection.Dispose(); }
    }

    public void Dispose()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }
}
