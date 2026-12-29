using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>Scalars of a manifest whose documents live in the catalog.</summary>
public sealed record LibraryCatalogSync(string Id, DocumentVectorSpace Space, int Documents, int Completed)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LibraryIngestionBudgetProfile? IngestionBudget { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? PublishedUtc { get; init; }
}
public sealed record LibraryCatalogMaintenance(int Revision, string Title, bool Active, int Documents, int KnownPaths, int Events);

/// <summary>
/// What workspace.json keeps of a library stored in the catalog. Replacing workspace.json is the commit point:
/// rows of a newer revision than the pointer were never committed and are discarded by the next write.
/// </summary>
public sealed record LibraryCatalogPointer(string Format, long Revision, string Digest, long Rows, int Revoked)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LibraryCatalogSync? Published { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LibraryCatalogSync? Pending { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LibraryCatalogMaintenance? Maintenance { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Audiences { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WikipediaSeals { get; init; }

    internal static LibraryCatalogPointer New { get; } = new(WorkspaceCatalog.Format, 0, new string('0', 64), 0, 0);
}

/// <summary>
/// Bloque 2: SQLite rows for the parts of a library that grow with its documents (manifests, checkpoints, access,
/// audiences, maintenance and publication job lists). Each row is valid from one catalog revision until another, so
/// the revision named by workspace.json stays readable while the next one is being written.
/// One validated, immutable instance per library is shared by every read in the process.
/// </summary>
internal sealed class WorkspaceCatalog
{
    internal const string Format = "workspace-catalog/1";
    internal const string FileName = "workspace-catalog.sqlite";
    private const long OrderGap = 1L << 20;

    // Published manifest, pending manifest (only its differences with the published one), maintenance and access.
    private const string PublishedDocuments = "d", PublishedCompleted = "c", PendingDocuments = "p", PendingCompleted = "q",
        MaintainedDocuments = "m", KnownPaths = "k", History = "h", Revoked = "r", Audiences = "a", Seals = "s",
        JobAdded = "j1", JobUpdated = "j2", JobRemoved = "j3", JobRegistration = "j4";
    private static readonly string[] Kinds = [PublishedDocuments, PublishedCompleted, PendingDocuments, PendingCompleted,
        MaintainedDocuments, KnownPaths, History, Revoked, Audiences, Seals, JobAdded, JobUpdated, JobRemoved, JobRegistration];

    private static readonly JsonSerializerOptions Compact = new(Wire.Json) { WriteIndented = false };
    private static readonly ConcurrentDictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<DocumentLibraryState, object> ValidatedLibraries = new();

    /// <summary>A committed library: its pointer, the shared instance and the row order of each collection.</summary>
    internal sealed record Entry(LibraryCatalogPointer Pointer, string LightJson, DocumentLibraryState Library, Dictionary<string, long[]> Orders);
    private readonly record struct Item(string Key, object Value);
    private readonly record struct Row(long Order, object? Value);
    private sealed record Completed(string ResultId, int? SegmentCount, List<string>? SegmentIds,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Parts = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Unreadable = null);
    private sealed record Change(string Kind, string Key, Row? Before, Row? After);

    private readonly string _directory;
    private readonly bool _readOnly;
    private string FilePath => Path.Combine(_directory, FileName);
    private string CacheKey(string library) => _directory + "\n" + library;

    internal WorkspaceCatalog(string directory, bool readOnly) { _directory = directory; _readOnly = readOnly; }

    internal static bool IsValidated(DocumentLibraryState library) => ValidatedLibraries.TryGetValue(library, out _);
    internal static void MarkValidated(DocumentLibraryState library) => ValidatedLibraries.AddOrUpdate(library, ValidatedLibraries);

    internal static void ReleaseCache() => Cache.Clear();

    // ---------------------------------------------------------------- light record

    /// <summary>The library as workspace.json stores it when its rows are in the catalog.</summary>
    internal static DocumentLibraryState Light(DocumentLibraryState library) => library with
    {
        Published = null, Pending = null, Maintenance = null, Revoked = [], ReadAudiences = null, WikipediaEvidenceSeals = null,
        ProductPublish = library.ProductPublish is { } job ? job with { Added = [], Updated = [], Removed = [], Registration = [] } : null
    };

    internal static bool IsLight(DocumentLibraryState library) => library is { Published: null, Pending: null, Maintenance: null, ReadAudiences: null,
        WikipediaEvidenceSeals: null, Revoked.Count: 0 } && library.ProductPublish is null or { Added.Count: 0, Updated.Count: 0, Removed.Count: 0, Registration.Count: 0 };

    private static DocumentLibraryState Compose(DocumentLibraryState light, DocumentLibraryState rows) => light with
    {
        Published = rows.Published, Pending = rows.Pending, Maintenance = rows.Maintenance, Revoked = rows.Revoked,
        ReadAudiences = rows.ReadAudiences, WikipediaEvidenceSeals = rows.WikipediaEvidenceSeals,
        ProductPublish = light.ProductPublish is { } job ? job with
        {
            Added = rows.ProductPublish?.Added ?? [], Updated = rows.ProductPublish?.Updated ?? [],
            Removed = rows.ProductPublish?.Removed ?? [], Registration = rows.ProductPublish?.Registration ?? []
        } : null
    };

    internal static void ValidatePointer(LibraryCatalogPointer pointer, bool allowNew) =>
        Wire.Require(pointer is { Format: Format, Rows: >= 0, Revoked: >= 0 } && Workspace.LibraryDigest(pointer.Digest)
            && (pointer.Revision >= 1 || allowNew && pointer == LibraryCatalogPointer.New)
            && pointer.Published is null or { Documents: >= 0, Completed: >= 0, PublishedUtc: not null, Space: not null }
            && pointer.Pending is null or { Documents: >= 0, Completed: >= 0, PublishedUtc: null, Space: not null }
            && pointer.Maintenance is null or { Documents: >= 0, KnownPaths: >= 0, Events: >= 1, Title: not null },
            "Puntero de catálogo documental inválido.");

    // ---------------------------------------------------------------- read

    /// <summary>Replaces the light libraries of a loaded state with their shared, complete instances.</summary>
    internal void Hydrate(WorkspaceState state)
    {
        // Another process may have moved a library out of the catalog: its shared copy is no longer read.
        foreach (var (key, _) in Cache)
            if (key.StartsWith(_directory + "\n", StringComparison.OrdinalIgnoreCase)
                && state.DocumentCatalog?.ContainsKey(key[(_directory.Length + 1)..]) != true) Cache.TryRemove(key, out _);
        if (state.DocumentCatalog is not { Count: > 0 } pointers) return;
        Wire.Require(File.Exists(FilePath), "Falta el catálogo documental de este almacenamiento; restaura el respaldo completo. No se crea otro.");
        foreach (var (id, pointer) in pointers)
        {
            var light = state.DocumentLibraries?.GetValueOrDefault(id);
            Wire.Require(light is not null && IsLight(light), "El catálogo documental no corresponde a la biblioteca guardada.");
            ValidatePointer(pointer, allowNew: false);
            var json = JsonSerializer.Serialize(light, Compact);
            var known = Cache.GetValueOrDefault(CacheKey(id));
            Entry entry;
            if (known is not null && known.Pointer == pointer)
                entry = known.LightJson == json ? known : known with { LightJson = json, Library = Compose(light, known.Library) };
            else
            {
                var (rows, orders) = Read(id, pointer);
                entry = new(pointer, json, Compose(light, rows), orders);
            }
            Cache[CacheKey(id)] = entry;
            state.DocumentLibraries![id] = entry.Library;
            (state.CatalogEntries ??= new(StringComparer.Ordinal))[id] = entry;
        }
    }

    /// <summary>Reads every referenced revision and checks its digest, without the shared cache (backups and restores).</summary>
    internal static void Verify(string directory, WorkspaceState state)
    {
        if (state.DocumentCatalog is not { Count: > 0 } pointers) return;
        var catalog = new WorkspaceCatalog(directory, readOnly: true);
        Wire.Require(File.Exists(catalog.FilePath), "Falta el catálogo documental que acompaña a workspace.json.");
        foreach (var (id, pointer) in pointers) catalog.Read(id, pointer);
    }

    private (DocumentLibraryState Rows, Dictionary<string, long[]> Orders) Read(string id, LibraryCatalogPointer pointer)
    {
        var sections = Kinds.ToDictionary(kind => kind, _ => new List<(string Key, long Order, string Json)>(), StringComparer.Ordinal);
        var digest = new RowDigest();
        long count = 0;
        try
        {
            using var connection = Connect(create: false);
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT kind, key, ord, json FROM entries WHERE library=$l AND from_rev<=$r AND (to_rev IS NULL OR to_rev>$r)";
            command.Parameters.AddWithValue("$l", id);
            command.Parameters.AddWithValue("$r", pointer.Revision);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var kind = reader.GetString(0);
                Wire.Require(sections.TryGetValue(kind, out var section), "Fila de catálogo documental desconocida.");
                var row = (Key: reader.GetString(1), Order: reader.GetInt64(2), Json: reader.GetString(3));
                section.Add(row);
                digest.Add(kind, row.Key, row.Order, row.Json);
                count++;
            }
        }
        catch (SqliteException ex) { throw new IOException("No se pudo leer el catálogo documental; se conserva para revisión.", ex); }
        Wire.Require(count == pointer.Rows && digest.ToString() == pointer.Digest,
            "El catálogo documental no coincide con workspace.json; no se recupera ni se reinicia silenciosamente.");
        foreach (var section in sections.Values) section.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Key, b.Key));
        return Build(id, pointer, sections);
    }

    private static (DocumentLibraryState Rows, Dictionary<string, long[]> Orders) Build(string id, LibraryCatalogPointer pointer,
        Dictionary<string, List<(string Key, long Order, string Json)>> sections)
    {
        // Paths and resource IDs repeat in every section; one string instance per value is enough.
        var strings = new Dictionary<string, string>(StringComparer.Ordinal);
        string Shared(string value) { if (strings.TryGetValue(value, out var known)) return known; strings.Add(value, value); return value; }
        static T Decode<T>(string json) => JsonSerializer.Deserialize<T>(json, Compact) ?? throw new InvalidDataException("Fila de catálogo documental vacía.");
        LibraryDocument Document(string key, string json)
        {
            var value = Decode<LibraryDocument>(json);
            Wire.Require(value.ResourceId == key, "Documento de catálogo ajeno a su clave.");
            return value with { ResourceId = Shared(key), Path = Shared(value.Path), IdentityPath = value.IdentityPath is null ? null : Shared(value.IdentityPath) };
        }
        LibraryCheckpoint Checkpoint(string key, string json, Dictionary<string, LibraryDocument> documents)
        {
            var value = Decode<Completed>(json);
            return new(documents.GetValueOrDefault(key) ?? throw new InvalidDataException("Paso de catálogo sin su documento."), value.ResultId, value.SegmentIds ?? [])
            { SegmentCount = value.SegmentCount, Parts = value.Parts, Unreadable = value.Unreadable };
        }
        var orders = new Dictionary<string, long[]>(StringComparer.Ordinal);
        long[] Orders(string kind) => orders[kind] = sections[kind].Select(row => row.Order).ToArray();

        LibraryPublication? published = null;
        LibrarySync? pending = null;
        if (pointer.Published is { } publication)
        {
            Orders(PublishedDocuments); Orders(PublishedCompleted);
            var documents = sections[PublishedDocuments].Select(row => Document(row.Key, row.Json)).ToList();
            var byId = documents.ToDictionary(item => item.ResourceId, StringComparer.Ordinal);
            var completed = sections[PublishedCompleted].Select(row => Checkpoint(row.Key, row.Json, byId)).ToList();
            published = new(new(publication.Id, publication.Space, documents, completed) { IngestionBudget = publication.IngestionBudget }, null, publication.PublishedUtc!.Value);
        }
        else Wire.Require(sections[PublishedDocuments].Count == 0 && sections[PublishedCompleted].Count == 0, "Filas publicadas sin publicación.");
        if (pointer.Pending is { } synchronization)
        {
            // The pending manifest is the published one plus its differences; a null row removes a published item.
            var merged = Overlay(sections[PublishedDocuments], sections[PendingDocuments]);
            var shared = published?.Manifest.Documents.ToDictionary(item => item.ResourceId, StringComparer.Ordinal) ?? [];
            var changed = sections[PendingDocuments].Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
            var documents = merged.Select(row =>
            {
                if (!changed.Contains(row.Key)) return shared[row.Key];
                var value = Document(row.Key, row.Json);
                return shared.TryGetValue(row.Key, out var same) && same == value ? same : value;
            }).ToList();
            var byId = documents.ToDictionary(item => item.ResourceId, StringComparer.Ordinal);
            var steps = Overlay(sections[PublishedCompleted], sections[PendingCompleted]);
            pending = new(synchronization.Id, synchronization.Space, documents, steps.Select(row => Checkpoint(row.Key, row.Json, byId)).ToList())
            { IngestionBudget = synchronization.IngestionBudget };
            orders[PendingDocuments] = merged.Select(row => row.Order).ToArray();
            orders[PendingCompleted] = steps.Select(row => row.Order).ToArray();
        }
        else Wire.Require(sections[PendingDocuments].Count == 0 && sections[PendingCompleted].Count == 0, "Filas pendientes sin sincronización.");

        LibraryMaintenance? maintenance = null;
        if (pointer.Maintenance is { } header)
        {
            Orders(MaintainedDocuments); Orders(KnownPaths);
            var documents = new Dictionary<string, MaintainedDocument>(sections[MaintainedDocuments].Count, StringComparer.Ordinal);
            foreach (var row in sections[MaintainedDocuments])
            {
                var value = Decode<MaintainedDocument>(row.Json);
                documents.Add(Shared(row.Key), value with { ResourceId = Shared(value.ResourceId), Path = Shared(value.Path), IdentityPath = Shared(value.IdentityPath) });
            }
            var paths = new Dictionary<string, string>(sections[KnownPaths].Count, StringComparer.Ordinal);
            foreach (var row in sections[KnownPaths]) paths.Add(Shared(row.Key), Shared(Decode<string>(row.Json)));
            maintenance = new(header.Revision, header.Title, header.Active, documents, paths,
                sections[History].Select(row => Decode<LibraryMaintenanceEvent>(row.Json)).ToList());
        }
        else Wire.Require(sections[MaintainedDocuments].Count == 0 && sections[KnownPaths].Count == 0 && sections[History].Count == 0, "Filas de mantenimiento sin fuente registrada.");

        Orders(Revoked); Orders(Audiences); Orders(Seals);
        SortedDictionary<string, List<string>>? audiences = null;
        if (pointer.Audiences is not null)
        {
            audiences = new(StringComparer.Ordinal);
            foreach (var row in sections[Audiences]) audiences.Add(Shared(row.Key), Decode<List<string>>(row.Json));
        }
        Dictionary<string, string>? seals = null;
        if (pointer.WikipediaSeals is not null)
        {
            seals = new(StringComparer.Ordinal);
            foreach (var row in sections[Seals]) seals.Add(row.Key, Decode<string>(row.Json));
        }
        List<string> Paths(string kind) => sections[kind].Select(row => Shared(Decode<string>(row.Json))).ToList();
        var job = new[] { JobAdded, JobUpdated, JobRemoved, JobRegistration }.Any(kind => sections[kind].Count > 0)
            ? new LibraryProductPublishJob("", Guid.Empty, "", "", "", false, Paths(JobAdded), Paths(JobUpdated), Paths(JobRemoved), Paths(JobRegistration), 0, 0, null, 0, "", "", default)
            : null;
        var library = new DocumentLibraryState(id, "", pending, published, sections[Revoked].Select(row => Shared(row.Key)).ToList(), null)
        { Maintenance = maintenance, ReadAudiences = audiences, WikipediaEvidenceSeals = seals, ProductPublish = job };
        var counts = Header(library, pointer);
        Wire.Require(counts == pointer && (pointer.Audiences ?? 0) == sections[Audiences].Count && (pointer.WikipediaSeals ?? 0) == sections[Seals].Count,
            "Los conteos del catálogo documental no coinciden con workspace.json.");
        return (library, orders);
    }

    private static List<(string Key, long Order, string Json)> Overlay(List<(string Key, long Order, string Json)> published,
        List<(string Key, long Order, string Json)> differences)
    {
        if (differences.Count == 0) return published;
        var changed = differences.Select(row => row.Key).ToHashSet(StringComparer.Ordinal);
        var result = published.Where(row => !changed.Contains(row.Key)).Concat(differences.Where(row => row.Json != "null")).ToList();
        result.Sort((a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : string.CompareOrdinal(a.Key, b.Key));
        return result;
    }

    private static LibraryCatalogPointer Header(DocumentLibraryState library, LibraryCatalogPointer position) => position with
    {
        Revoked = library.Revoked.Count,
        Published = library.Published is { } p ? Sync(p.Manifest) with { PublishedUtc = p.PublishedUtc } : null,
        Pending = library.Pending is { } s ? Sync(s) : null,
        Maintenance = library.Maintenance is { } m ? new(m.Revision, m.Title, m.Active, m.Documents.Count, m.KnownPaths.Count, m.History.Count) : null,
        Audiences = library.ReadAudiences?.Count,
        WikipediaSeals = library.WikipediaEvidenceSeals?.Count
    };
    private static LibraryCatalogSync Sync(LibrarySync sync) =>
        new(sync.Id, sync.Space, sync.Documents.Count, sync.Completed.Count) { IngestionBudget = sync.IngestionBudget };

    // ---------------------------------------------------------------- write

    /// <summary>Entries to publish in the shared cache once workspace.json names them.</summary>
    internal sealed record Prepared(Dictionary<string, LibraryCatalogPointer> Pointers, List<(string Id, Entry Entry)> Entries, List<string> Dropped);

    /// <summary>Stores the changed rows of every catalogued library as a new, not yet committed, revision.</summary>
    internal Prepared Prepare(WorkspaceState state)
    {
        var pointers = new Dictionary<string, LibraryCatalogPointer>(StringComparer.Ordinal);
        var entries = new List<(string, Entry)>();
        foreach (var id in state.DocumentCatalog?.Keys.ToList() ?? [])
        {
            var library = state.DocumentLibraries![id];
            var known = state.CatalogEntries?.GetValueOrDefault(id);
            if (known is not null && ReferenceEquals(known.Library, library)) { pointers.Add(id, known.Pointer); entries.Add((id, known)); continue; }
            var (changes, orders) = Compare(known, library);
            var position = known?.Pointer ?? LibraryCatalogPointer.New;
            if (changes.Count > 0 || known is null) position = Write(id, position, changes);
            var entry = new Entry(Header(library, position), JsonSerializer.Serialize(Light(library), Compact), library, orders);
            if (known is null) RequireRoundTrip(id, entry);
            pointers.Add(id, entry.Pointer);
            entries.Add((id, entry));
        }
        var dropped = (state.CatalogEntries?.Keys ?? Enumerable.Empty<string>()).Where(id => !pointers.ContainsKey(id)).ToList();
        return new(pointers, entries, dropped);
    }

    // The first time a library enters the catalog its rows are read back and compared before workspace.json names them.
    private void RequireRoundTrip(string id, Entry entry)
    {
        var (rows, _) = Read(id, entry.Pointer);
        Wire.Require(Wire.Encode(Compose(Light(entry.Library), rows)) == Wire.Encode(entry.Library),
            "El catálogo documental no conserva la biblioteca exacta; no se cambió workspace.json.");
    }

    internal void Commit(Prepared prepared)
    {
        foreach (var (id, entry) in prepared.Entries) Cache[CacheKey(id)] = entry;
        foreach (var id in prepared.Dropped)
        {
            Cache.TryRemove(CacheKey(id), out _);
            // workspace.json no longer names these rows: a failure here only leaves unused rows behind.
            try { Purge(id); } catch (Exception ex) when (ex is IOException or SqliteException or UnauthorizedAccessException) { }
        }
    }

    private void Purge(string id)
    {
        if (!File.Exists(FilePath)) return;
        using var connection = Connect(create: false);
        using var transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, "DELETE FROM entries WHERE library=$l; DELETE FROM heads WHERE library=$l;", id, 0);
        transaction.Commit();
    }

    private LibraryCatalogPointer Write(string id, LibraryCatalogPointer current, List<Change> changes)
    {
        Wire.Require(!_readOnly, "El almacenamiento montado está en solo lectura.");
        var digest = new RowDigest(current.Digest);
        var rows = current.Rows;
        var next = checked(current.Revision + 1);
        try
        {
            using var connection = Connect(create: current.Revision == 0);
            using var transaction = connection.BeginTransaction(deferred: false);
            if (current.Revision == 0) Execute(connection, transaction, "DELETE FROM entries WHERE library=$l; DELETE FROM heads WHERE library=$l;", id, 0);
            else
            {
                RequireHead(connection, transaction, id, current);
                Execute(connection, transaction, """
                    DELETE FROM entries WHERE library=$l AND from_rev>$r;
                    UPDATE entries SET to_rev=NULL WHERE library=$l AND to_rev>$r;
                    DELETE FROM entries WHERE library=$l AND to_rev<=$r;
                    """, id, current.Revision);
            }
            using var close = connection.CreateCommand();
            close.Transaction = transaction;
            close.CommandText = "UPDATE entries SET to_rev=$n WHERE library=$l AND kind=$k AND key=$i AND to_rev IS NULL";
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO entries(library, kind, key, from_rev, to_rev, ord, json) VALUES($l, $k, $i, $n, NULL, $o, $j)";
            foreach (var command in new[] { close, insert })
            {
                command.Parameters.AddWithValue("$l", id); command.Parameters.AddWithValue("$n", next);
                command.Parameters.Add("$k", SqliteType.Text); command.Parameters.Add("$i", SqliteType.Text);
            }
            insert.Parameters.Add("$o", SqliteType.Integer); insert.Parameters.Add("$j", SqliteType.Text);
            foreach (var change in changes)
            {
                if (change.Before is { } before)
                {
                    close.Parameters["$k"].Value = change.Kind; close.Parameters["$i"].Value = change.Key;
                    Wire.Require(close.ExecuteNonQuery() == 1, "El catálogo documental no contiene la fila que se iba a sustituir.");
                    digest.Remove(change.Kind, change.Key, before.Order, Encode(before.Value));
                    rows--;
                }
                if (change.After is { } after)
                {
                    var json = Encode(after.Value);
                    insert.Parameters["$k"].Value = change.Kind; insert.Parameters["$i"].Value = change.Key;
                    insert.Parameters["$o"].Value = after.Order; insert.Parameters["$j"].Value = json;
                    insert.ExecuteNonQuery();
                    digest.Add(change.Kind, change.Key, after.Order, json);
                    rows++;
                }
            }
            using (var head = connection.CreateCommand())
            {
                head.Transaction = transaction;
                head.CommandText = "INSERT OR REPLACE INTO heads(library, revision, digest, prior_revision, prior_digest) VALUES($l, $n, $d, $r, $p)";
                head.Parameters.AddWithValue("$l", id); head.Parameters.AddWithValue("$n", next); head.Parameters.AddWithValue("$d", digest.ToString());
                head.Parameters.AddWithValue("$r", current.Revision); head.Parameters.AddWithValue("$p", current.Digest);
                head.ExecuteNonQuery();
            }
            transaction.Commit();
        }
        catch (SqliteException ex) { throw new IOException("No se pudo guardar el catálogo documental; se conserva la revisión anterior.", ex); }
        return current with { Revision = next, Digest = digest.ToString(), Rows = rows };
    }

    // The stored head is this revision, or an uncommitted one that a dead process prepared on top of it.
    private static void RequireHead(SqliteConnection connection, SqliteTransaction transaction, string id, LibraryCatalogPointer current)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT revision, digest, prior_revision, prior_digest FROM heads WHERE library=$l";
        command.Parameters.AddWithValue("$l", id);
        using var reader = command.ExecuteReader();
        Wire.Require(reader.Read() && (reader.GetInt64(0) == current.Revision && reader.GetString(1) == current.Digest
            || reader.GetInt64(2) == current.Revision && reader.GetString(3) == current.Digest),
            "El catálogo documental pertenece a otra revisión de workspace.json; restaura ambos del mismo respaldo.");
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql, string library, long revision)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$l", library);
        command.Parameters.AddWithValue("$r", revision);
        command.ExecuteNonQuery();
    }

    private SqliteConnection Connect(bool create)
    {
        Paths.NoLinks(_directory);
        var exists = File.Exists(FilePath);
        Wire.Require(exists || create, "Falta el catálogo documental de este almacenamiento.");
        if (exists && File.GetAttributes(FilePath).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("El catálogo documental no puede ser un enlace.");
        // Not pooled: the workspace lock already serializes access, and backups need the file closed between uses.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = FilePath, Pooling = false, Cache = SqliteCacheMode.Private,
            Mode = _readOnly ? SqliteOpenMode.ReadOnly : create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout=30000;";
            command.ExecuteNonQuery();
            if (create && !_readOnly)
            {
                command.CommandText = """
                    CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
                    CREATE TABLE IF NOT EXISTS heads(library TEXT PRIMARY KEY, revision INTEGER NOT NULL, digest TEXT NOT NULL,
                        prior_revision INTEGER NOT NULL, prior_digest TEXT NOT NULL) WITHOUT ROWID;
                    CREATE TABLE IF NOT EXISTS entries(library TEXT NOT NULL, kind TEXT NOT NULL, key TEXT NOT NULL, from_rev INTEGER NOT NULL,
                        to_rev INTEGER, ord INTEGER NOT NULL, json TEXT NOT NULL, PRIMARY KEY(library, kind, key, from_rev)) WITHOUT ROWID;
                    CREATE INDEX IF NOT EXISTS entries_from ON entries(library, from_rev);
                    CREATE INDEX IF NOT EXISTS entries_to ON entries(library, to_rev) WHERE to_rev IS NOT NULL;
                    """;
                command.ExecuteNonQuery();
                command.CommandText = $"INSERT OR IGNORE INTO meta(key, value) VALUES('format', '{Format}')";
                command.ExecuteNonQuery();
            }
            // Rollback journal and full sync: the rows are durable before workspace.json points to them.
            command.CommandText = "PRAGMA synchronous=FULL;";
            command.ExecuteNonQuery();
            command.CommandText = "SELECT value FROM meta WHERE key='format'";
            Wire.Require(command.ExecuteScalar() as string == Format, "Formato de catálogo documental no admitido.");
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    // ---------------------------------------------------------------- rows of a library

    private static object? Source(DocumentLibraryState library, string kind) => kind switch
    {
        PublishedDocuments => library.Published?.Manifest.Documents, PublishedCompleted => library.Published?.Manifest.Completed,
        PendingDocuments => library.Pending?.Documents, PendingCompleted => library.Pending?.Completed,
        MaintainedDocuments => library.Maintenance?.Documents, KnownPaths => library.Maintenance?.KnownPaths, History => library.Maintenance?.History,
        Revoked => library.Revoked, Audiences => library.ReadAudiences, Seals => library.WikipediaEvidenceSeals,
        JobAdded => library.ProductPublish?.Added, JobUpdated => library.ProductPublish?.Updated,
        JobRemoved => library.ProductPublish?.Removed, JobRegistration => library.ProductPublish?.Registration,
        _ => throw new InvalidOperationException("Sección de catálogo desconocida.")
    };

    private static List<Item> Items(object? source) => source switch
    {
        null => [],
        List<LibraryDocument> list => list.ConvertAll(x => new Item(x.ResourceId, x)),
        List<LibraryCheckpoint> list => list.ConvertAll(x => new Item(x.Document.ResourceId, x)),
        Dictionary<string, MaintainedDocument> map => map.Select(x => new Item(x.Key, x.Value)).ToList(),
        Dictionary<string, string> map => map.Select(x => new Item(x.Key, x.Value)).ToList(),
        SortedDictionary<string, List<string>> map => map.Select(x => new Item(x.Key, x.Value)).ToList(),
        List<LibraryMaintenanceEvent> list => list.ConvertAll(x => new Item(x.Revision.ToString("D10", CultureInfo.InvariantCulture), x)),
        _ => throw new InvalidOperationException("Colección de catálogo desconocida.")
    };

    private static bool Numbered(string kind) => kind is History or JobAdded or JobUpdated or JobRemoved or JobRegistration;

    // History and job lists are identified by position; revoked documents by their ID.
    private static List<Item> Items(string kind, object? source) => source is not List<string> strings ? Items(source)
        : kind == Revoked ? strings.ConvertAll(x => new Item(x, ""))
        : strings.Select((x, i) => new Item(i.ToString("D10", CultureInfo.InvariantCulture), x)).ToList();

    private static (List<Change> Changes, Dictionary<string, long[]> Orders) Compare(Entry? known, DocumentLibraryState library)
    {
        var before = known?.Library;
        var orders = new Dictionary<string, long[]>(StringComparer.Ordinal);
        bool Same(string kind) => before is not null && ReferenceEquals(Source(before, kind), Source(library, kind));
        long[] Previous(string kind) => known?.Orders.GetValueOrDefault(kind) ?? [];

        foreach (var kind in Kinds)
        {
            if (Numbered(kind)) continue;
            if (Same(kind)) { orders[kind] = Previous(kind); continue; }
            var items = Items(kind, Source(library, kind));
            // A manifest that is being published keeps the order it had while pending, so only its differences are written.
            var counterpart = kind switch { PublishedDocuments => PendingDocuments, PublishedCompleted => PendingCompleted,
                PendingDocuments => PublishedDocuments, PendingCompleted => PublishedCompleted, _ => null };
            Dictionary<string, long> prior;
            if (counterpart is not null && before is not null && kind is PublishedDocuments or PublishedCompleted
                && ReferenceEquals(Source(before!, counterpart!), Source(library, kind))) { orders[kind] = Previous(counterpart!); continue; }
            if (before is not null && Source(before, kind) is { } own) prior = OrdersByKey(Items(kind, own), Previous(kind));
            else if (kind is PendingDocuments or PendingCompleted && Source(library, counterpart!) is { } published)
                prior = OrdersByKey(Items(counterpart!, published), orders[counterpart!]);
            else prior = [];
            orders[kind] = Assign(items, prior);
        }

        var changes = new List<Change>();
        foreach (var kind in Kinds)
        {
            var counterpart = kind switch { PendingDocuments => PublishedDocuments, PendingCompleted => PublishedCompleted, _ => null };
            if (Same(kind) && (counterpart is null || Same(counterpart) || Source(library, kind) is null)) continue;
            var old = before is null ? [] : Rows(before, known!.Orders, kind, counterpart);
            var current = Rows(library, orders, kind, counterpart);
            foreach (var (key, row) in old)
                if (!current.TryGetValue(key, out var after)) changes.Add(new(kind, key, row, null));
                else if (after.Order != row.Order || !SameValue(row.Value, after.Value)) changes.Add(new(kind, key, row, after));
            foreach (var (key, row) in current)
                if (!old.ContainsKey(key)) changes.Add(new(kind, key, null, row));
        }
        return (changes, orders);
    }

    private static Dictionary<string, long> OrdersByKey(List<Item> items, long[] orders)
    {
        var result = new Dictionary<string, long>(items.Count, StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++) result.Add(items[i].Key, orders[i]);
        return result;
    }

    private static Dictionary<string, Row> Rows(DocumentLibraryState library, Dictionary<string, long[]> orders, string kind, string? counterpart)
    {
        var source = Source(library, kind);
        var items = Items(kind, source);
        var result = new Dictionary<string, Row>(StringComparer.Ordinal);
        if (Numbered(kind))
        {
            foreach (var item in items) result.Add(item.Key, new(long.Parse(item.Key, CultureInfo.InvariantCulture), item.Value));
            return result;
        }
        var own = orders.GetValueOrDefault(kind) ?? []; // a library read without this section has no order for it
        if (counterpart is null || source is null)
        {
            for (var i = 0; i < items.Count; i++) result.Add(items[i].Key, new(own[i], items[i].Value));
            return result;
        }
        // Pending manifest: only what differs from the published one, plus a null row for each published item it lacks.
        var published = Items(counterpart, Source(library, counterpart));
        var reference = new Dictionary<string, Row>(published.Count, StringComparer.Ordinal);
        for (var i = 0; i < published.Count; i++) reference.Add(published[i].Key, new(orders[counterpart][i], published[i].Value));
        for (var i = 0; i < items.Count; i++)
        {
            if (reference.Remove(items[i].Key, out var row) && row.Order == own[i] && SameValue(row.Value, items[i].Value)) continue;
            result.Add(items[i].Key, new(own[i], items[i].Value));
        }
        foreach (var (key, row) in reference) result.Add(key, new(row.Order, null));
        return result;
    }

    /// <summary>
    /// Order numbers for a list, keeping the previous ones while they stay ascending. New items take a free number between
    /// their neighbours, so an insertion does not rewrite the rows that follow it.
    /// </summary>
    private static long[] Assign(List<Item> items, Dictionary<string, long> prior)
    {
        var result = new long[items.Count];
        long last = 0;
        var kept = new bool[items.Count];
        for (var i = 0; i < items.Count; i++)
            if (prior.TryGetValue(items[i].Key, out var order) && order > last) { result[i] = last = order; kept[i] = true; }
        long left = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (kept[i]) { left = result[i]; continue; }
            var end = i;
            while (end < items.Count && !kept[end]) end++;
            var count = end - i;
            var step = end == items.Count ? OrderGap : (result[end] - left) / (count + 1);
            if (step == 0)
            {
                for (var j = 0; j < items.Count; j++) result[j] = (j + 1) * OrderGap;
                return result;
            }
            for (var j = i; j < end; j++) result[j] = left += step;
            i = end - 1;
        }
        return result;
    }

    private static bool SameValue(object? left, object? right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left is null || right is null) return false;
        if (left is LibraryCheckpoint a && right is LibraryCheckpoint b)
            return a.ResultId == b.ResultId && a.SegmentCount == b.SegmentCount && a.Parts == b.Parts && a.Unreadable == b.Unreadable
                && a.SegmentIds.SequenceEqual(b.SegmentIds, StringComparer.Ordinal);
        // Records that hold lists compare them by reference; their JSON decides.
        return left.Equals(right) || left is not (string or LibraryDocument) && Encode(left) == Encode(right);
    }

    private static string Encode(object? value) => value switch
    {
        null => "null",
        LibraryCheckpoint step => JsonSerializer.Serialize(new Completed(step.ResultId, step.SegmentCount, step.SegmentIds.Count == 0 ? null : step.SegmentIds,
            step.Parts, step.Unreadable), Compact),
        _ => JsonSerializer.Serialize(value, value.GetType(), Compact)
    };

    /// <summary>Order-independent digest (sum of row SHA-256 modulo 2^256): a write updates it from the changed rows alone.</summary>
    private sealed class RowDigest
    {
        private readonly ulong[] _sum = new ulong[4];
        private byte[] _buffer = new byte[4096];
        internal RowDigest() { }
        internal RowDigest(string hex)
        {
            var bytes = Convert.FromHexString(hex);
            for (var i = 0; i < 4; i++) _sum[i] = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(i * 8));
        }
        internal void Add(string kind, string key, long order, string json) => Apply(kind, key, order, json, subtract: false);
        internal void Remove(string kind, string key, long order, string json) => Apply(kind, key, order, json, subtract: true);
        private void Apply(string kind, string key, long order, string json, bool subtract)
        {
            Span<byte> hash = stackalloc byte[32];
            // The reused buffer matters when tens of thousands of rows are read.
            var needed = Encoding.UTF8.GetMaxByteCount(kind.Length + key.Length + json.Length + 40);
            if (_buffer.Length < needed) _buffer = new byte[Math.Max(needed, _buffer.Length * 2)];
            var length = Encoding.UTF8.GetBytes(kind, _buffer);
            _buffer[length++] = (byte)'\n';
            key.Length.TryFormat(_buffer.AsSpan(length), out var written, default, CultureInfo.InvariantCulture); length += written;
            _buffer[length++] = (byte)'\n';
            length += Encoding.UTF8.GetBytes(key, _buffer.AsSpan(length));
            _buffer[length++] = (byte)'\n';
            order.TryFormat(_buffer.AsSpan(length), out written, default, CultureInfo.InvariantCulture); length += written;
            _buffer[length++] = (byte)'\n';
            length += Encoding.UTF8.GetBytes(json, _buffer.AsSpan(length));
            SHA256.HashData(_buffer.AsSpan(0, length), hash);
            UInt128 carry = subtract ? 1u : 0u;
            for (var i = 0; i < 4; i++)
            {
                var part = BinaryPrimitives.ReadUInt64LittleEndian(hash[(i * 8)..]);
                var total = (UInt128)_sum[i] + (subtract ? ~part : part) + carry;
                _sum[i] = (ulong)total;
                carry = total >> 64;
            }
        }
        public override string ToString()
        {
            var bytes = new byte[32];
            for (var i = 0; i < 4; i++) BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * 8), _sum[i]);
            return Convert.ToHexStringLower(bytes);
        }
    }

    /// <summary>Engineering check: the shared instance still matches the rows it was built from (nobody changed it in place).</summary>
    internal static bool SharedInstanceIntact(string directory, string library)
    {
        var catalog = new WorkspaceCatalog(Paths.Full(directory), readOnly: true);
        if (!Cache.TryGetValue(catalog.CacheKey(library), out var entry)) return true;
        var (rows, _) = catalog.Read(library, entry.Pointer);
        return Wire.Encode(Compose(Light(entry.Library), rows)) == Wire.Encode(entry.Library);
    }
}
