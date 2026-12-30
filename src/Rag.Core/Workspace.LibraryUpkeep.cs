using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace Rag.Core;

/// <summary>What a check found in one part of the installation. Detail is null when the part is right.</summary>
public sealed record LibraryCheckFinding(string Part, bool Ok, string? Detail, long Items = 0);
/// <summary>Where a long operation is. Total is zero while it is unknown.</summary>
public sealed record LibraryUpkeepProgress(string Part, long Done, long Total);

public sealed partial class Workspace
{
    /// <summary>
    /// Reads everything a library needs to answer and to be restored: the state, its databases and the kept copy of every
    /// published document, compared with the digest it was published with. It changes nothing, and a damaged part does not
    /// stop the review of the others.
    /// </summary>
    public IReadOnlyList<LibraryCheckFinding> CheckLibrary(string libraryId, Action<LibraryUpkeepProgress>? progress = null, CancellationToken cancellation = default)
    {
        Wire.Require(ValidLibraryId(libraryId), "Biblioteca inválida.");
        var findings = new List<LibraryCheckFinding>();
        void Part(string part, Func<(string? Problem, long Items)> check)
        {
            cancellation.ThrowIfCancellationRequested();
            progress?.Invoke(new(part, 0, 0));
            try { var (problem, items) = check(); findings.Add(new(part, problem is null, problem, items)); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or SqliteException)
            { findings.Add(new(part, false, ex.Message)); }
        }

        DocumentLibraryState? library = null;
        Part("estado", () =>
        {
            library = _store.Read(state => RequireLibrary(state, libraryId));
            return (CheckDatabaseFile(Path.Combine(_store.DirectoryPath, WorkspaceCatalog.FileName), cancellation), 1);
        });
        if (library is not null && IsIndexedLibrary(library))
        {
            Part("indice", () => (LibraryIndex(library).CheckContent(cancellation), library.Published?.Manifest.Documents.Count ?? 0));
            Part("vectores", () => (LibraryIndex(library).CheckVectorCopy(cancellation), 0));
        }
        if (library?.Published is { } published)
            Part("originales", () =>
            {
                var documents = published.Manifest.Documents;
                var damaged = new System.Collections.Concurrent.ConcurrentBag<string>();
                var done = 0;
                FileReaders.InParallel(documents.Count, cancellation, i =>
                {
                    var document = documents[i];
                    try { VerifyLibraryBytes(LibraryVersionRoot(document), document, Path.GetFileName(document.Path), cancellation); }
                    catch (Exception ex) when (ex is LibrarySourceChangedException or IOException or UnauthorizedAccessException) { damaged.Add(document.Path); }
                    if (Interlocked.Increment(ref done) is var count && (count % 100 == 0 || count == documents.Count)) progress?.Invoke(new("originales", count, documents.Count));
                });
                if (damaged.IsEmpty) return (null, documents.Count);
                var first = damaged.Order(StringComparer.Ordinal).Take(5).ToList();
                return ($"{damaged.Count} de {documents.Count} copias faltan o no coinciden con lo publicado: {string.Join(", ", first)}{(damaged.Count > first.Count ? "…" : "")}", documents.Count);
            });
        Part("memoria", () => (CheckDatabaseFile(Path.Combine(_store.DirectoryPath, TeamMemoryStore.FileName), cancellation), 0));
        Part("calidad", () => (CheckDatabaseFile(Path.Combine(_store.DirectoryPath, QualityStore.FileName), cancellation), 0));
        return findings;
    }

    /// <summary>
    /// Builds again the copy of the vectors that searches read, from the index. It frees the space of publications and models
    /// that are no longer used. Searches by meaning wait until it ends; if it is stopped, the next one completes it.
    /// </summary>
    public void RebuildLibraryVectorCopy(string libraryId, CancellationToken cancellation = default)
    {
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        Wire.Require(!_store.IsReadOnly && IsIndexedLibrary(library), "Esta biblioteca no usa una copia de vectores.");
        Wire.Require(library.Published is not null, "La biblioteca no tiene una publicación.");
        LibraryIndex(library).RebuildVectorCopy(library.Published!.Manifest.Id, cancellation);
    }

    /// <summary>Problem of a database that is optional, or null when it is right or does not exist.</summary>
    private static string? CheckDatabaseFile(string path, CancellationToken cancellation)
    {
        if (!File.Exists(path)) return null;
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        return DatabaseCheck.Problem(connection, cancellation);
    }
}

internal static class DatabaseCheck
{
    /// <summary>SQLite's own review of the pages and tables of a database; null when it finds nothing.</summary>
    internal static string? Problem(SqliteConnection connection, CancellationToken cancellation)
    {
        // The review of a large index takes a while and SqliteCommand.Cancel does nothing.
        using var stop = cancellation.Register(() => raw.sqlite3_interrupt(connection.Handle));
        cancellation.ThrowIfCancellationRequested();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout=30000";
            command.ExecuteNonQuery();
            command.CommandText = "PRAGMA quick_check(3)";
            command.CommandTimeout = 0;
            var problems = new List<string>();
            using var reader = command.ExecuteReader();
            while (reader.Read()) if (reader.GetString(0) is var line && line != "ok") problems.Add(line);
            return problems.Count == 0 ? null : string.Join(" · ", problems);
        }
        catch (SqliteException) when (cancellation.IsCancellationRequested) { throw new OperationCanceledException(cancellation); }
    }
}
