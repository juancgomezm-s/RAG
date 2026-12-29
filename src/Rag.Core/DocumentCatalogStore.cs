using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>The JSON envelope publishes exactly one catalog revision. Rows written before a failed envelope
/// replacement are invisible and discarded before the next write. Older committed revisions are retained for
/// admission readers that captured an earlier envelope without the workspace lock.</summary>
public sealed record DocumentCatalogReference(string Id, long Revision, string Sha256, int Rows);
public sealed record DocumentCatalogMigration(bool Migrated, long Revision, int Libraries, int Rows);
public sealed record DocumentLibraryPage(string LibraryId, string? PublicationId, long AccessRevision, int Total,
    int Offset, int Limit, List<LibraryDocument> Documents);
public sealed record DocumentLibraryAdministrationPage(bool Maintained, bool Active, int All, int Total,
    List<LibraryAccessDocument> Documents);

internal static class DocumentCatalogStore
{
    private sealed record Row(string Library, string Kind, int Ordinal, string Payload, string Digest);
    private sealed record Header(DocumentLibraryState Library, bool Audiences);
    private const string Format = "document-catalog/1";
    internal static string RelativePath(DocumentCatalogReference reference)
    {
        Wire.Require(Guid.TryParseExact(reference.Id, "N", out _) && reference.Revision >= 0
            && Workspace.LibraryDigest(reference.Sha256) && reference.Rows >= 0, "Referencia de catálogo inválida.");
        return "document-library/catalog/" + reference.Id + ".sqlite";
    }

    private static SqliteConnection Open(string root, DocumentCatalogReference reference, bool create = false, bool write = false)
    {
        var path = Path.Combine(root, RelativePath(reference));
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        foreach (var file in new[] { path, path + "-journal", path + "-wal", path + "-shm" })
            Wire.Require(new FileInfo(file).LinkTarget is null && (!File.Exists(file) || !File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)), "El catálogo no admite enlaces.");
        if (create) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Wire.Require(create || File.Exists(path), "Falta el catálogo SQLite publicado.");
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = create ? SqliteOpenMode.ReadWriteCreate : write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false, Cache = SqliteCacheMode.Private
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = write || create ? "PRAGMA busy_timeout=30000; PRAGMA synchronous=FULL;" : "PRAGMA busy_timeout=30000;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Key, object Value)[] parameters)
    {
        var command = connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql;
        foreach (var (key, value) in parameters) command.Parameters.AddWithValue(key, value);
        return command;
    }
    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql,
        params (string Key, object Value)[] parameters)
    { using var command = Command(connection, transaction, sql, parameters); command.ExecuteNonQuery(); }
    private static string Digest(string library, string kind, int ordinal, string payload)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Encoding.UTF8.GetBytes(library + "\n" + kind + "\n" + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture) + "\n"));
        hash.AppendData(Encoding.UTF8.GetBytes(payload));
        return Finish(hash);
    }
    private static void AddDigest(IncrementalHash hash, string digest) => hash.AppendData(Convert.FromHexString(digest));
    private static string Finish(IncrementalHash hash) => Convert.ToHexStringLower(hash.GetHashAndReset());

    private static IEnumerable<Row> Rows(Dictionary<string, DocumentLibraryState> libraries)
    {
        foreach (var (id, library) in libraries.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var header = library with
            {
                Pending = library.Pending is { } p ? p with { Documents = [], Completed = [] } : null,
                Published = library.Published is { } pub ? pub with { Manifest = pub.Manifest with { Documents = [], Completed = [] } } : null,
                Revoked = [], ReadAudiences = null,
                Maintenance = library.Maintenance is { } m ? m with { Documents = [], KnownPaths = [], History = [] } : null
            };
            // Kinds ordered ordinally, header first. List ordering is preserved, including maintenance dictionary order.
            foreach (var row in Make("0-header", new[] { new Header(header, library.ReadAudiences is not null) })) yield return row;
            foreach (var row in Make("audiences", library.ReadAudiences ?? [])) yield return row;
            if (library.Maintenance is { } maintenance)
            {
                foreach (var row in Make("maintenance-docs", maintenance.Documents)) yield return row;
                foreach (var row in Make("maintenance-history", maintenance.History)) yield return row;
                foreach (var row in Make("maintenance-paths", maintenance.KnownPaths)) yield return row;
            }
            if (library.Pending is { } pending)
            {
                foreach (var row in Make("pending-checkpoints", pending.Completed)) yield return row;
                foreach (var row in Make("pending-docs", pending.Documents)) yield return row;
            }
            if (library.Published is { } publication)
            {
                foreach (var row in Make("published-checkpoints", publication.Manifest.Completed)) yield return row;
                foreach (var row in Make("published-docs", publication.Manifest.Documents)) yield return row;
            }
            foreach (var row in Make("revoked", library.Revoked)) yield return row;

            IEnumerable<Row> Make<T>(string kind, IEnumerable<T> values)
            {
                var ordinal = 0;
                foreach (var value in values)
                {
                    var payload = Wire.Encode(value);
                    yield return new(id, kind, ordinal, payload, Digest(id, kind, ordinal, payload));
                    ordinal++;
                }
            }
        }
    }

    internal static DocumentCatalogReference Stage(string root, DocumentCatalogReference prior, long revision,
        Dictionary<string, DocumentLibraryState> libraries, CancellationToken cancellation = default, bool create = false)
    {
        Wire.Require(revision > prior.Revision, "Revisión de catálogo no incremental.");
        using var connection = Open(root, prior, create, write: true);
        using var transaction = connection.BeginTransaction();
        if (create)
        {
            Execute(connection, transaction, """
                CREATE TABLE meta(format TEXT NOT NULL);
                INSERT INTO meta VALUES('document-catalog/1');
                CREATE TABLE rows(library TEXT NOT NULL,kind TEXT NOT NULL,ordinal INTEGER NOT NULL,
                    first_revision INTEGER NOT NULL, last_revision INTEGER, payload TEXT NOT NULL, digest TEXT NOT NULL,
                    PRIMARY KEY(library,kind,ordinal,first_revision)) WITHOUT ROWID;
                CREATE UNIQUE INDEX row_current ON rows(library,kind,ordinal) WHERE last_revision IS NULL;
                CREATE TABLE revisions(revision INTEGER PRIMARY KEY,sha256 TEXT NOT NULL,row_count INTEGER NOT NULL);
                """);
        }
        else VerifyReference(connection, transaction, prior);
        // A crash between catalog commit and atomic JSON replacement can only leave a speculative future revision.
        Execute(connection, transaction, "DELETE FROM rows WHERE first_revision>$old; UPDATE rows SET last_revision=NULL WHERE last_revision>$old; DELETE FROM revisions WHERE revision>$old;",
            ("$old", prior.Revision));
        Execute(connection, transaction, "CREATE TEMP TABLE seen(library TEXT,kind TEXT,ordinal INTEGER,PRIMARY KEY(library,kind,ordinal)) WITHOUT ROWID;");
        using var seen = Command(connection, transaction, "INSERT INTO seen VALUES($l,$k,$o)", ("$l", ""), ("$k", ""), ("$o", 0));
        using var end = Command(connection, transaction, "UPDATE rows SET last_revision=$r WHERE library=$l AND kind=$k AND ordinal=$o AND last_revision IS NULL AND digest<>$d",
            ("$r", revision), ("$l", ""), ("$k", ""), ("$o", 0), ("$d", ""));
        using var insert = Command(connection, transaction, "INSERT INTO rows(library,kind,ordinal,first_revision,payload,digest) SELECT $l,$k,$o,$r,$p,$d WHERE NOT EXISTS(SELECT 1 FROM rows WHERE library=$l AND kind=$k AND ordinal=$o AND last_revision IS NULL)",
            ("$l", ""), ("$k", ""), ("$o", 0), ("$r", revision), ("$p", ""), ("$d", ""));
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count = 0;
        foreach (var row in Rows(libraries))
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var cmd in new[] { seen, end, insert })
            { cmd.Parameters["$l"].Value = row.Library; cmd.Parameters["$k"].Value = row.Kind; cmd.Parameters["$o"].Value = row.Ordinal; }
            end.Parameters["$d"].Value = row.Digest;
            insert.Parameters["$p"].Value = row.Payload; insert.Parameters["$d"].Value = row.Digest;
            seen.ExecuteNonQuery(); end.ExecuteNonQuery(); insert.ExecuteNonQuery();
            AddDigest(hash, row.Digest); count++;
        }
        Execute(connection, transaction, "UPDATE rows SET last_revision=$r WHERE last_revision IS NULL AND NOT EXISTS(SELECT 1 FROM seen WHERE seen.library=rows.library AND seen.kind=rows.kind AND seen.ordinal=rows.ordinal)", ("$r", revision));
        var reference = new DocumentCatalogReference(prior.Id, revision, Finish(hash), count);
        Execute(connection, transaction, "INSERT INTO revisions VALUES($r,$s,$n)", ("$r", revision), ("$s", reference.Sha256), ("$n", count));
        cancellation.ThrowIfCancellationRequested(); transaction.Commit(); return reference;
    }

    internal static void VerifyRoundTrip(Dictionary<string,DocumentLibraryState> libraries, DocumentCatalogReference reference, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); int count=0;
        foreach(var row in Rows(libraries))
        { cancellation.ThrowIfCancellationRequested(); AddDigest(hash,row.Digest); count++; }
        Wire.Require(count==reference.Rows && Finish(hash)==reference.Sha256,"La reconstrucción del catálogo difiere del original.");
    }

    private static void VerifyReference(SqliteConnection connection, SqliteTransaction transaction, DocumentCatalogReference reference)
    {
        using var format = Command(connection, transaction, "SELECT format FROM meta");
        Wire.Require(format.ExecuteScalar() as string == Format, "Formato de catálogo incompatible.");
        using var revision = Command(connection, transaction, "SELECT sha256,row_count FROM revisions WHERE revision=$r", ("$r", reference.Revision));
        using var reader = revision.ExecuteReader();
        Wire.Require(reader.Read() && reader.GetString(0) == reference.Sha256 && reader.GetInt32(1) == reference.Rows,
            "Revisión de catálogo ausente o incompatible.");
    }

    private static IEnumerable<Row> ReadRows(SqliteConnection connection, SqliteTransaction transaction, DocumentCatalogReference reference)
    {
        using var command = Command(connection, transaction, "SELECT library,kind,ordinal,payload,digest FROM rows WHERE first_revision<=$r AND (last_revision IS NULL OR last_revision>$r) ORDER BY library,kind,ordinal", ("$r", reference.Revision));
        using var reader = command.ExecuteReader();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); int count = 0;
        while (reader.Read())
        {
            var row = new Row(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetString(3), reader.GetString(4));
            Wire.Require(row.Digest == Digest(row.Library, row.Kind, row.Ordinal, row.Payload), "Checksum de fila del catálogo incorrecto.");
            AddDigest(hash, row.Digest); count++; yield return row;
        }
        Wire.Require(count == reference.Rows && Finish(hash) == reference.Sha256, "Checksum o cantidad del catálogo incorrectos.");
    }

    internal static Dictionary<string, DocumentLibraryState> Read(string root, DocumentCatalogReference reference, bool recover = false)
    {
        using var connection = Open(root, reference, write: recover);
        using var transaction = connection.BeginTransaction(deferred: true);
        VerifyReference(connection, transaction, reference);
        var libraries = new Dictionary<string, DocumentLibraryState>(StringComparer.Ordinal);
        foreach (var row in ReadRows(connection, transaction, reference))
        {
            if (row.Kind == "0-header")
            {
                var header = Wire.Decode<Header>(row.Payload);
                Wire.Require(header.Library.Id == row.Library && row.Ordinal == 0, "Cabecera del catálogo inválida.");
                libraries.Add(row.Library, header.Library with { ReadAudiences = header.Audiences ? new(StringComparer.Ordinal) : null });
                continue;
            }
            Wire.Require(libraries.TryGetValue(row.Library, out var library), "Fila del catálogo sin biblioteca.");
            switch (row.Kind)
            {
                case "audiences": var audience = Wire.Decode<KeyValuePair<string,List<string>>>(row.Payload); library.ReadAudiences!.Add(audience.Key,audience.Value); break;
                case "maintenance-docs": var doc = Wire.Decode<KeyValuePair<string,MaintainedDocument>>(row.Payload); library.Maintenance!.Documents.Add(doc.Key,doc.Value); break;
                case "maintenance-history": library.Maintenance!.History.Add(Wire.Decode<LibraryMaintenanceEvent>(row.Payload)); break;
                case "maintenance-paths": var path = Wire.Decode<KeyValuePair<string,string>>(row.Payload); library.Maintenance!.KnownPaths.Add(path.Key,path.Value); break;
                case "pending-checkpoints": library.Pending!.Completed.Add(Wire.Decode<LibraryCheckpoint>(row.Payload)); break;
                case "pending-docs": library.Pending!.Documents.Add(Wire.Decode<LibraryDocument>(row.Payload)); break;
                case "published-checkpoints": library.Published!.Manifest.Completed.Add(Wire.Decode<LibraryCheckpoint>(row.Payload)); break;
                case "published-docs": library.Published!.Manifest.Documents.Add(Wire.Decode<LibraryDocument>(row.Payload)); break;
                case "revoked": library.Revoked.Add(Wire.Decode<string>(row.Payload)); break;
                default: throw new InvalidDataException("Tipo de fila de catálogo desconocido.");
            }
        }
        return libraries;
    }
    private sealed record PageScope(Header Header, HashSet<string> Revoked,
        Dictionary<string, MaintainedDocument> Routes, Dictionary<string, List<string>> Audiences)
    {
        internal string? Exclusion(string id, string path) => Header.Library.Maintenance is { } m
            ? !m.Active ? "SourceRetired" : !Routes.TryGetValue(id,out var route) || route.Path != path ? "HistoricalPath"
                : route.Retired ? "DocumentRetired" : Revoked.Contains(id) ? "Revoked" : null
            : Revoked.Contains(id) ? "Revoked" : null;
        internal bool Visible(string id, string path) => Exclusion(id,path) is null
            && DocumentReaderScope.Allows(Audiences.GetValueOrDefault(id)) && DocumentQueryPrefilter.Allows(id);
    }

    // Verify the full immutable reference before serving any page. Only access state and one page of documents
    // are materialized. The SQL snapshot remains pinned through count and page selection.
    private static PageScope? ReadPageScope(SqliteConnection connection, SqliteTransaction transaction, DocumentCatalogReference reference, string id)
    {
        VerifyReference(connection,transaction,reference);
        Header? header = null;
        var revoked = new HashSet<string>(StringComparer.Ordinal);
        var routes = new Dictionary<string, MaintainedDocument>(StringComparer.Ordinal);
        var audiences = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var row in ReadRows(connection, transaction, reference))
        {
            if (row.Library != id) continue;
            switch (row.Kind)
            {
                case "0-header": header = Wire.Decode<Header>(row.Payload); break;
                case "revoked": revoked.Add(Wire.Decode<string>(row.Payload)); break;
                case "audiences": var audience = Wire.Decode<KeyValuePair<string,List<string>>>(row.Payload); audiences.Add(audience.Key, audience.Value); break;
                case "maintenance-docs": var route = Wire.Decode<KeyValuePair<string,MaintainedDocument>>(row.Payload); routes.Add(route.Key,route.Value); break;
            }
        }
        return header is null ? null : new(header,revoked,routes,audiences);
    }
    private const string AtRevision = "library=$l AND kind=$kind AND first_revision<=$r AND (last_revision IS NULL OR last_revision>$r)";
    internal static DocumentLibraryPage Page(string root, DocumentCatalogReference reference, string id, int offset, int limit, bool recover = false)
    {
        using var connection = Open(root, reference, write: recover);
        using var transaction = connection.BeginTransaction(deferred: true);
        var scope = ReadPageScope(connection,transaction,reference,id) ?? throw new KeyNotFoundException("Biblioteca documental desconocida.");
        connection.CreateFunction<string,string,bool>("visible_reader", scope.Visible);
        var where = AtRevision + " AND visible_reader(json_extract(payload,'$.document.resourceId'),json_extract(payload,'$.document.path'))";
        const string kind = "published-checkpoints";
        using var count = Command(connection,transaction,"SELECT COUNT(*) FROM rows WHERE " + where,("$l",id),("$kind",kind),("$r",reference.Revision));
        var total = checked((int)(long)count.ExecuteScalar()!);
        using var command = Command(connection,transaction,"SELECT payload FROM rows WHERE " + where + " ORDER BY ordinal LIMIT $limit OFFSET $offset",("$l",id),("$kind",kind),("$r",reference.Revision),("$limit",limit),("$offset",offset));
        using var reader = command.ExecuteReader(); var documents = new List<LibraryDocument>(limit);
        while(reader.Read()) documents.Add(Wire.Decode<LibraryCheckpoint>(reader.GetString(0)).Document);
        return new(id,scope.Header.Library.Published?.Manifest.Id,scope.Header.Library.AccessRevision,total,offset,limit,documents);
    }

    internal static DocumentLibraryAdministrationPage? AdministrationPage(string root, DocumentCatalogReference reference, string id, int offset, int limit, string? filter, bool recover = false)
    {
        using var connection = Open(root,reference, write: recover);
        using var transaction = connection.BeginTransaction(deferred:true);
        var scope = ReadPageScope(connection,transaction,reference,id);
        if(scope is null) return null;
        const string kind = "published-docs";
        connection.CreateCollation("ordinal_cs",StringComparer.Ordinal.Compare);
        connection.CreateFunction<string,bool>("path_matches",path=>string.IsNullOrWhiteSpace(filter) || path.Contains(filter.Trim(),StringComparison.OrdinalIgnoreCase));
        var where = AtRevision + " AND path_matches(json_extract(payload,'$.path'))";
        using var countAll = Command(connection,transaction,"SELECT COUNT(*) FROM rows WHERE " + AtRevision,("$l",id),("$kind",kind),("$r",reference.Revision));
        using var count = Command(connection,transaction,"SELECT COUNT(*) FROM rows WHERE " + where,("$l",id),("$kind",kind),("$r",reference.Revision));
        var all = checked((int)(long)countAll.ExecuteScalar()!); var total = checked((int)(long)count.ExecuteScalar()!);
        using var command = Command(connection,transaction,"SELECT payload FROM rows WHERE " + where + " ORDER BY json_extract(payload,'$.path') COLLATE ordinal_cs LIMIT $limit OFFSET $offset",("$l",id),("$kind",kind),("$r",reference.Revision),("$limit",limit),("$offset",offset));
        using var reader = command.ExecuteReader(); var documents = new List<LibraryAccessDocument>(limit);
        while(reader.Read())
        {
            var document=Wire.Decode<LibraryDocument>(reader.GetString(0)); var exclusion=scope.Exclusion(document.ResourceId,document.Path);
            documents.Add(new(document,exclusion is null,exclusion) { Audiences=scope.Audiences.GetValueOrDefault(document.ResourceId) ?? [] });
        }
        return new(scope.Header.Library.Maintenance is not null,scope.Header.Library.Maintenance?.Active ?? true,all,total,documents);
    }
}
