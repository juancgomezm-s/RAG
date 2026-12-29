using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

/// <summary>
/// F7-H6: everything a published document version needs to be queried and cited, frozen at ingestion.
/// The bundle is the same data the legacy staging workspace kept in workspace.json, one version at a time.
/// </summary>
internal sealed record LibraryVersionBundle(string VersionId, DocumentCorpusResult Result, DocumentCorpusPlan Plan,
    Snapshot Snapshot, List<EvidenceRecord> Evidence);

internal sealed record LibraryIndexSegmentHit(long Sequence, string SegmentId, string VersionId, string UnitPath, int Number,
    double Score, List<string> MatchedTerms);

internal sealed record LibraryIndexSearchResult(string PublicationId, List<string> Terms, int LexicalMatches, bool LexicalCapped,
    List<LibraryIndexSegmentHit> Lexical, int VectorMatches, int BelowCosine, List<LibraryIndexSegmentHit> Vector,
    int SearchedSegments);

internal sealed record LibraryIndexPublication(string Id, DocumentVectorSpace Space, int Versions, int Segments, string Digest,
    DateTimeOffset CreatedUtc);

/// <summary>
/// Per-library SQLite store (F7-H6). Immutable, content-addressed rows: versions and their segments are written
/// once and shared by every publication that contains them; a publication is only a list of version IDs.
/// Lexical retrieval uses FTS5 for candidates and keeps the legacy whole-word ranking (matched terms, then
/// source, path and segment number). Vector retrieval scans int8-quantized unit vectors in memory and reranks
/// the best candidates with the stored float32 vectors.
/// </summary>
internal sealed partial class LibraryIndexStore : IDisposable
{
    internal const string Format = "library-index/3";
    internal const int MaxQueryTerms = 64;
    internal const int MaxLexicalCandidates = 200000;
    private const int RerankFactor = 8;
    private const int MinRerank = 200;
    private readonly string _path;
    private readonly string _connectionString;
    private readonly bool _pooled;
    private readonly string? _admissionSeal;
    private readonly bool _inspection;
    private readonly IDisposable? _inspectionHold;
    private readonly object _cacheGate = new();
    private VectorCache? _cache;

    private LibraryIndexStore(string path, bool readOnly, bool pooling = true, bool existingOnly = false, bool inspection = false)
    {
        _path = path;
        _inspection = inspection;
        IsReadOnly = readOnly;
        _pooled = pooling && !LibraryGenerationAdmission.IsGenerationPath(path);
        _admissionSeal = LibraryGenerationAdmission.PinIfPresent(path);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = inspection ? new Uri(path).AbsoluteUri + "?immutable=1" : path, Mode = readOnly ? SqliteOpenMode.ReadOnly : existingOnly || LibraryGenerationAdmission.IsGenerationPath(path) ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private, Pooling = _pooled
        }.ToString();
        if (inspection) _inspectionHold = LibraryGenerationAdmission.HoldInspectionFile(path);
    }

    // Explicit, bounded Windows-local inventory only. Never used for ordinary queries.
    // Pin the main file against direct writes/deletion and refuse uncheckpointed WAL; immutable
    // then avoids native WAL/SHM creation. Every connection additionally holds its pin.
    internal static LibraryIndexStore OpenInspectionReadOnly(string path)
    {
        path = Paths.Full(path); var store = new LibraryIndexStore(path, readOnly: true, pooling: false, inspection: true);
        try
        {
            using var c = store.Connect(); using var q = c.CreateCommand(); q.CommandText = "SELECT value FROM meta WHERE key='format'";
            Wire.Require(q.ExecuteScalar() as string == Format, "Formato no cubierto por la revisión."); return store;
        }
        catch { store.Dispose(); throw; }
    }

    internal string FilePath => _path;
    internal bool IsReadOnly { get; }

    /// <summary>
    /// Opens an existing index without creating or changing it, for read-only workspaces (MCP hosts, review readers).
    /// The writer may be running at the same time: WAL lets this reader see only committed publications.
    /// </summary>
    internal static LibraryIndexStore OpenReadOnly(string path, bool pooling = true)
    {
        path = Paths.Full(path);
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        if (!File.Exists(path)) throw new InvalidOperationException("Falta el índice de la biblioteca.");
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("El índice de biblioteca no puede ser un enlace.");
        var store = new LibraryIndexStore(path, readOnly: true, pooling: pooling);
        using var connection = store.Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key='format'";
        Wire.Require(command.ExecuteScalar() as string == Format, "Formato de índice de biblioteca no admitido.");
        return store;
    }

    internal static LibraryIndexStore Open(string path)
    {
        path = Paths.Full(path);
        var folder = Path.GetDirectoryName(path)!;
        Paths.NoLinks(folder);
        Directory.CreateDirectory(folder);
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("El índice de biblioteca no puede ser un enlace.");
        var store = new LibraryIndexStore(path, readOnly: false);
        store.Initialize();
        return store;
    }

    private SqliteConnection Connect()
    {
        SqliteConnection connection = new LibraryGenerationAdmission.Connection(_path, _connectionString, _admissionSeal, _inspection ? new Uri(_path).AbsoluteUri + "?immutable=1" : null);
        try
        {
            connection.Open();
            using var pragma = connection.CreateCommand();
            pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=30000; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery(); return connection;
        }
        catch { connection.Dispose(); throw; }
    }

    private void Initialize()
    {
        using var connection = Connect();
        using (var wal = connection.CreateCommand()) { wal.CommandText = "PRAGMA journal_mode=WAL;"; wal.ExecuteScalar(); }
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, """
            CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS versions(
                version_id TEXT PRIMARY KEY, resource_id TEXT NOT NULL, unit_path TEXT NOT NULL, source_sha256 TEXT NOT NULL,
                result_id TEXT NOT NULL, segment_count INTEGER NOT NULL, bundle_sha256 TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS version_bundles(version_id TEXT PRIMARY KEY REFERENCES versions(version_id),
                bundle BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS segments(
                seq INTEGER PRIMARY KEY, segment_id TEXT NOT NULL UNIQUE,
                version_id TEXT NOT NULL REFERENCES versions(version_id), number INTEGER NOT NULL,
                sha256 TEXT NOT NULL, evidence_id TEXT NOT NULL, text TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS segments_version ON segments(version_id, number);
            CREATE INDEX IF NOT EXISTS segments_evidence ON segments(evidence_id);
            CREATE INDEX IF NOT EXISTS segments_sha ON segments(sha256);
            CREATE VIRTUAL TABLE IF NOT EXISTS segments_fts USING fts5(
                text, content='segments', content_rowid='seq', tokenize="unicode61 remove_diacritics 0");
            CREATE TABLE IF NOT EXISTS spaces(space_id TEXT PRIMARY KEY, model TEXT NOT NULL, revision TEXT NOT NULL,
                dimensions INTEGER NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS vectors(space_id TEXT NOT NULL REFERENCES spaces(space_id), segment_sha256 TEXT NOT NULL,
                scale REAL NOT NULL, q8 BLOB NOT NULL, PRIMARY KEY(space_id, segment_sha256)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS vectors_exact(space_id TEXT NOT NULL, segment_sha256 TEXT NOT NULL, f32 BLOB NOT NULL,
                PRIMARY KEY(space_id, segment_sha256)) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS publications(publication_id TEXT PRIMARY KEY, space_id TEXT NOT NULL REFERENCES spaces(space_id),
                created_utc TEXT NOT NULL, version_count INTEGER NOT NULL, segment_count INTEGER NOT NULL, digest TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE IF NOT EXISTS publication_versions(publication_id TEXT NOT NULL REFERENCES publications(publication_id),
                version_id TEXT NOT NULL REFERENCES versions(version_id), PRIMARY KEY(publication_id, version_id)) WITHOUT ROWID;
            """);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = "SELECT value FROM meta WHERE key='format'";
            var format = command.ExecuteScalar() as string;
            if (format is null)
            {
                command.CommandText = "INSERT INTO meta(key, value) VALUES('format', $f)";
                command.Parameters.AddWithValue("$f", Format);
                command.ExecuteNonQuery();
            }
            else Wire.Require(format == Format, "Formato de índice de biblioteca no admitido.");
        }
        transaction.Commit();
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static string SpaceId(DocumentVectorSpace space) =>
        Wire.Id("library-index-space/1", space.Model, space.Revision, space.Dimensions.ToString(System.Globalization.CultureInfo.InvariantCulture));

    // ---------------------------------------------------------------- versions

    internal static void ValidateBundle(LibraryVersionBundle bundle)
    {
        Wire.Require(bundle is not null && Workspace.LibraryDigest(bundle.VersionId) && bundle.Result is { Complete: true }
            && bundle.Result.Resources is [not null] && bundle.Plan is not null && bundle.Result.PlanId == bundle.Plan.Id
            && bundle.Snapshot is not null && bundle.Plan.SnapshotId == bundle.Snapshot.Id && bundle.Evidence is not null,
            "Paquete de versión documental incompleto.");
        var resource = bundle.Result.Resources[0];
        var evidence = bundle.Evidence.ToDictionary(item => item.Id, StringComparer.Ordinal);
        Wire.Require(evidence.Count == bundle.Evidence.Count, "Evidencia repetida en el paquete de versión.");
        for (var i = 0; i < resource.Segments.Count; i++)
        {
            var segment = resource.Segments[i];
            Wire.Require(segment.Number == i && evidence.ContainsKey(segment.EvidenceId)
                && segment.Sha256 == Wire.Hash(segment.Text), "Fragmento sin evidencia, fuera de orden o con huella incompatible.");
        }
    }

    internal bool HasVersion(string versionId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM versions WHERE version_id=$v";
        command.Parameters.AddWithValue("$v", versionId);
        return command.ExecuteScalar() is not null;
    }

    /// <summary>Result and segment count of a stored version, or null when the store does not hold it.</summary>
    internal (string ResultId, int Segments)? VersionInfo(string versionId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT result_id, segment_count FROM versions WHERE version_id=$v";
        command.Parameters.AddWithValue("$v", versionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetInt32(1)) : null;
    }

    /// <summary>Evidence IDs of the given versions, in the order of the versions and of their segments.</summary>
    internal List<string> EvidenceIds(IEnumerable<string> versionIds)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT evidence_id FROM segments WHERE version_id=$v ORDER BY number";
        var version = command.Parameters.Add("$v", SqliteType.Text);
        var result = new List<string>();
        foreach (var id in versionIds)
        {
            version.Value = id;
            using var reader = command.ExecuteReader();
            while (reader.Read()) result.Add(reader.GetString(0));
        }
        return result;
    }

    /// <summary>Versions holding a segment cited by the evidence ID (normally one).</summary>
    internal List<string> EvidenceVersions(string evidenceId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT version_id FROM segments WHERE evidence_id=$e ORDER BY version_id";
        command.Parameters.AddWithValue("$e", evidenceId);
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>Loads the in-memory vector scan of a publication ahead of the first query.</summary>
    internal void Warm(string publicationId, CancellationToken cancellation = default)
    {
        var publication = ReadPublication(publicationId) ?? throw new InvalidOperationException("Publicación de índice desconocida.");
        VectorsFor(publication, cancellation);
    }

    /// <summary>Stores a version once; storing the same version again must carry byte-identical content.</summary>
    internal void PutVersion(LibraryVersionBundle bundle, CancellationToken cancellation = default)
    {
        ValidateBundle(bundle);
        var json = Encoding.UTF8.GetBytes(Wire.Encode(bundle));
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json));
        var resource = bundle.Result.Resources.Single();
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT bundle_sha256 FROM versions WHERE version_id=$v";
            existing.Parameters.AddWithValue("$v", bundle.VersionId);
            if (existing.ExecuteScalar() is string prior)
            {
                Wire.Require(prior == sha, "La versión documental ya existe con otro contenido.");
                return;
            }
        }
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO versions(version_id, resource_id, unit_path, source_sha256, result_id, segment_count, bundle_sha256)
                VALUES($v, $r, $p, $s, $res, $n, $h);
                INSERT INTO version_bundles(version_id, bundle) VALUES($v, $b);
                """;
            insert.Parameters.AddWithValue("$v", bundle.VersionId);
            insert.Parameters.AddWithValue("$r", resource.Id);
            insert.Parameters.AddWithValue("$p", resource.UnitPath);
            insert.Parameters.AddWithValue("$s", resource.SourceSha256);
            insert.Parameters.AddWithValue("$res", bundle.Result.Id);
            insert.Parameters.AddWithValue("$n", resource.Segments.Count);
            insert.Parameters.AddWithValue("$b", Compress(json));
            insert.Parameters.AddWithValue("$h", sha);
            insert.ExecuteNonQuery();
        }
        using (var segment = connection.CreateCommand())
        using (var fts = connection.CreateCommand())
        {
            segment.Transaction = transaction;
            segment.CommandText = """
                INSERT INTO segments(segment_id, version_id, number, sha256, evidence_id, text) VALUES($id, $v, $n, $s, $e, $t) RETURNING seq
                """;
            var id = segment.Parameters.Add("$id", SqliteType.Text);
            var evidenceId = segment.Parameters.Add("$e", SqliteType.Text);
            segment.Parameters.AddWithValue("$v", bundle.VersionId);
            var number = segment.Parameters.Add("$n", SqliteType.Integer);
            var hash = segment.Parameters.Add("$s", SqliteType.Text);
            var text = segment.Parameters.Add("$t", SqliteType.Text);
            fts.Transaction = transaction;
            fts.CommandText = "INSERT INTO segments_fts(rowid, text) VALUES($seq, $t)";
            var seq = fts.Parameters.Add("$seq", SqliteType.Integer);
            var ftsText = fts.Parameters.Add("$t", SqliteType.Text);
            foreach (var item in resource.Segments)
            {
                cancellation.ThrowIfCancellationRequested();
                id.Value = item.Id; evidenceId.Value = item.EvidenceId; number.Value = item.Number; hash.Value = item.Sha256; text.Value = item.Text;
                seq.Value = (long)segment.ExecuteScalar()!;
                ftsText.Value = item.Text;
                fts.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    internal Dictionary<string, LibraryVersionBundle> ReadVersions(IEnumerable<string> versionIds, CancellationToken cancellation = default)
    {
        var result = new Dictionary<string, LibraryVersionBundle>(StringComparer.Ordinal);
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT b.bundle, v.bundle_sha256 FROM versions v CROSS JOIN version_bundles b ON b.version_id=v.version_id WHERE v.version_id=$v";
        var parameter = command.Parameters.Add("$v", SqliteType.Text);
        foreach (var id in versionIds.Distinct(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            parameter.Value = id;
            using var reader = command.ExecuteReader();
            Wire.Require(reader.Read(), "Versión documental ausente del índice de biblioteca.");
            var json = Decompress((byte[])reader.GetValue(0));
            Wire.Require(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(json)) == reader.GetString(1),
                "La versión documental del índice no coincide con su huella.");
            var bundle = Wire.Decode<LibraryVersionBundle>(Encoding.UTF8.GetString(json));
            Wire.Require(bundle.VersionId == id, "Versión documental ajena a su clave.");
            result.Add(id, bundle);
        }
        return result;
    }

    // ---------------------------------------------------------------- vectors

    /// <summary>Segment texts (by hash) of the given versions that still lack a vector in the space.</summary>
    internal List<(string Sha256, string Text)> MissingVectors(DocumentVectorSpace space, IEnumerable<string> versionIds,
        CancellationToken cancellation = default)
    {
        var spaceId = SpaceId(space);
        var missing = new Dictionary<string, string>(StringComparer.Ordinal);
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.sha256, s.text FROM segments s
            WHERE s.version_id=$v AND NOT EXISTS (SELECT 1 FROM vectors x WHERE x.space_id=$space AND x.segment_sha256=s.sha256)
            ORDER BY s.number
            """;
        command.Parameters.AddWithValue("$space", spaceId);
        var version = command.Parameters.Add("$v", SqliteType.Text);
        foreach (var id in versionIds.Distinct(StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            version.Value = id;
            using var reader = command.ExecuteReader();
            while (reader.Read()) missing.TryAdd(reader.GetString(0), reader.GetString(1));
        }
        return missing.Select(item => (item.Key, item.Value)).ToList();
    }

    internal void PutVectors(DocumentVectorSpace space, IReadOnlyList<(string Sha256, double[] Values)> vectors,
        CancellationToken cancellation = default)
    {
        Wire.Require(space is not null && space.Dimensions is >= 1 and <= 8192, "Espacio vectorial inválido.");
        var spaceId = SpaceId(space);
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();
        using (var register = connection.CreateCommand())
        {
            register.Transaction = transaction;
            register.CommandText = "INSERT OR IGNORE INTO spaces(space_id, model, revision, dimensions) VALUES($id, $m, $r, $d)";
            register.Parameters.AddWithValue("$id", spaceId);
            register.Parameters.AddWithValue("$m", space.Model);
            register.Parameters.AddWithValue("$r", space.Revision);
            register.Parameters.AddWithValue("$d", space.Dimensions);
            register.ExecuteNonQuery();
        }
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        // The compact int8 rows are what the scan loads; float32 rows are read only to rerank the best candidates.
        insert.CommandText = """
            INSERT OR IGNORE INTO vectors(space_id, segment_sha256, scale, q8) VALUES($space, $sha, $scale, $q);
            INSERT OR IGNORE INTO vectors_exact(space_id, segment_sha256, f32) VALUES($space, $sha, $f);
            """;
        insert.Parameters.AddWithValue("$space", spaceId);
        var sha = insert.Parameters.Add("$sha", SqliteType.Text);
        var scale = insert.Parameters.Add("$scale", SqliteType.Real);
        var q = insert.Parameters.Add("$q", SqliteType.Blob);
        var f = insert.Parameters.Add("$f", SqliteType.Blob);
        foreach (var (hash, values) in vectors)
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(Workspace.LibraryDigest(hash), "Huella de fragmento inválida.");
            Workspace.ValidateHybridVector(values, space.Dimensions);
            var unit = Unit(values);
            var (quantized, factor) = Quantize(unit);
            sha.Value = hash; scale.Value = factor; q.Value = MemoryMarshal.AsBytes(quantized.AsSpan()).ToArray();
            f.Value = MemoryMarshal.AsBytes(unit.AsSpan()).ToArray();
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // ---------------------------------------------------------------- publications

    internal static string PublicationDigest(DocumentVectorSpace space, IEnumerable<string> versionIds) =>
        WireIdentity.Of(versionIds.Order(StringComparer.Ordinal).ToList(), "library-index-publication/1", SpaceId(space));

    /// <summary>Records a publication. Every version must exist and every segment must have a vector in the space.</summary>
    internal LibraryIndexPublication Publish(string publicationId, DocumentVectorSpace space, IReadOnlyCollection<string> versionIds,
        DateTimeOffset createdUtc, CancellationToken cancellation = default)
    {
        Wire.Require(Workspace.LibraryDigest(publicationId) && versionIds.Count >= 1
            && versionIds.Distinct(StringComparer.Ordinal).Count() == versionIds.Count, "Publicación de índice inválida.");
        var spaceId = SpaceId(space);
        var digest = PublicationDigest(space, versionIds);
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = "SELECT digest FROM publications WHERE publication_id=$p";
            existing.Parameters.AddWithValue("$p", publicationId);
            if (existing.ExecuteScalar() is string prior)
            {
                Wire.Require(prior == digest, "La publicación ya existe con otro contenido.");
                transaction.Rollback();
                return ReadPublication(publicationId) ?? throw new InvalidOperationException("Publicación ilegible.");
            }
        }
        long segments = 0;
        using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = """
                SELECT v.segment_count,
                       (SELECT COUNT(*) FROM segments s WHERE s.version_id=v.version_id
                          AND NOT EXISTS (SELECT 1 FROM vectors x WHERE x.space_id=$space AND x.segment_sha256=s.sha256))
                FROM versions v WHERE v.version_id=$v
                """;
            count.Parameters.AddWithValue("$space", spaceId);
            var version = count.Parameters.Add("$v", SqliteType.Text);
            foreach (var id in versionIds)
            {
                cancellation.ThrowIfCancellationRequested();
                version.Value = id;
                using var reader = count.ExecuteReader();
                Wire.Require(reader.Read(), "La publicación incluye una versión que el índice no contiene.");
                Wire.Require(reader.GetInt64(1) == 0, "La publicación incluye fragmentos sin vector en el espacio seleccionado.");
                segments += reader.GetInt64(0);
            }
        }
        Wire.Require(segments <= int.MaxValue, "La publicación supera la cantidad de fragmentos admitida.");
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO publications(publication_id, space_id, created_utc, version_count, segment_count, digest)
                VALUES($p, $space, $at, $n, $s, $d)
                """;
            insert.Parameters.AddWithValue("$p", publicationId);
            insert.Parameters.AddWithValue("$space", spaceId);
            insert.Parameters.AddWithValue("$at", createdUtc.ToString("O"));
            insert.Parameters.AddWithValue("$n", versionIds.Count);
            insert.Parameters.AddWithValue("$s", segments);
            insert.Parameters.AddWithValue("$d", digest);
            insert.ExecuteNonQuery();
        }
        using (var member = connection.CreateCommand())
        {
            member.Transaction = transaction;
            member.CommandText = "INSERT INTO publication_versions(publication_id, version_id) VALUES($p, $v)";
            member.Parameters.AddWithValue("$p", publicationId);
            var version = member.Parameters.Add("$v", SqliteType.Text);
            foreach (var id in versionIds) { version.Value = id; member.ExecuteNonQuery(); }
        }
        transaction.Commit();
        return new(publicationId, space, versionIds.Count, (int)segments, digest, createdUtc);
    }

    internal LibraryIndexPublication? ReadPublication(string publicationId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.model, s.revision, s.dimensions, p.version_count, p.segment_count, p.digest, p.created_utc
            FROM publications p JOIN spaces s ON s.space_id=p.space_id WHERE p.publication_id=$p
            """;
        command.Parameters.AddWithValue("$p", publicationId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new(publicationId, new(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)),
            reader.GetInt32(3), reader.GetInt32(4), reader.GetString(5), DateTimeOffset.Parse(reader.GetString(6),
                System.Globalization.CultureInfo.InvariantCulture));
    }

    internal List<string> PublicationVersions(string publicationId)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT version_id FROM publication_versions WHERE publication_id=$p ORDER BY version_id";
        command.Parameters.AddWithValue("$p", publicationId);
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>Removes versions, segments and vectors that no kept publication references.</summary>
    internal int Prune(IReadOnlyCollection<string> keepPublications, CancellationToken cancellation = default)
    {
        using var connection = Connect();
        using var transaction = connection.BeginTransaction();
        Execute(connection, transaction, "CREATE TEMP TABLE keep_publications(id TEXT PRIMARY KEY) WITHOUT ROWID;");
        using (var keep = connection.CreateCommand())
        {
            keep.Transaction = transaction;
            keep.CommandText = "INSERT INTO keep_publications(id) VALUES($p)";
            var p = keep.Parameters.Add("$p", SqliteType.Text);
            foreach (var id in keepPublications) { p.Value = id; keep.ExecuteNonQuery(); }
        }
        cancellation.ThrowIfCancellationRequested();
        Execute(connection, transaction, """
            DELETE FROM publication_versions WHERE publication_id NOT IN (SELECT id FROM keep_publications);
            DELETE FROM publications WHERE publication_id NOT IN (SELECT id FROM keep_publications);
            CREATE TEMP TABLE drop_versions AS SELECT version_id FROM versions
                WHERE version_id NOT IN (SELECT version_id FROM publication_versions);
            INSERT INTO segments_fts(segments_fts, rowid, text)
                SELECT 'delete', seq, text FROM segments WHERE version_id IN (SELECT version_id FROM drop_versions);
            DELETE FROM segments WHERE version_id IN (SELECT version_id FROM drop_versions);
            DELETE FROM vectors WHERE segment_sha256 NOT IN (SELECT sha256 FROM segments);
            DELETE FROM vectors_exact WHERE segment_sha256 NOT IN (SELECT sha256 FROM segments);
            """);
        int removed;
        using (var count = connection.CreateCommand())
        {
            count.Transaction = transaction;
            count.CommandText = "SELECT COUNT(*) FROM drop_versions";
            removed = Convert.ToInt32(count.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }
        Execute(connection, transaction, """
            DELETE FROM version_bundles WHERE version_id IN (SELECT version_id FROM drop_versions);
            DELETE FROM versions WHERE version_id IN (SELECT version_id FROM drop_versions);
            DROP TABLE drop_versions; DROP TABLE keep_publications;
            """);
        transaction.Commit();
        lock (_cacheGate) { if (_cache is not null && !keepPublications.Contains(_cache.PublicationId)) _cache = null; }
        return removed;
    }

    // ---------------------------------------------------------------- search

    /// <summary>
    /// Ranks the visible segments of a publication. <paramref name="excludedVersions"/> removes versions the reader may
    /// not see (revoked, retired or outside their audiences) before any count or window is computed.
    /// </summary>
    internal LibraryIndexSearchResult Search(string publicationId, IReadOnlySet<string> excludedVersions, string query, string match,
        int lexicalWindow, double[]? queryVector, int vectorWindow, double minCosine, bool lexical, bool vector,
        CancellationToken cancellation = default)
    {
        Wire.Require(match is "all" or "any" && lexicalWindow is >= 1 and <= 50 && vectorWindow is >= 1 and <= 50
            && double.IsFinite(minCosine) && minCosine is >= -1 and <= 1 && (lexical || vector), "Búsqueda de índice inválida.");
        cancellation.ThrowIfCancellationRequested(); using var tenure = LibraryGenerationAdmission.Enter(_path, _admissionSeal);
        var publication = ReadPublication(publicationId) ?? throw new InvalidOperationException("Publicación de índice desconocida.");
        var terms = DocumentLexicalSearch.Terms(query);
        Wire.Require(terms.Count is >= 1 and <= MaxQueryTerms && terms.All(t => t.Length <= 64),
            "La consulta debe contener entre 1 y 64 términos de hasta 64 caracteres.");
        var cache = vector ? VectorsFor(publication, cancellation) : null;
        var searchable = cache is not null ? cache.CountVisible(excludedVersions) : CountVisibleSegments(publicationId, excludedVersions);
        var lexicalHits = new List<LibraryIndexSegmentHit>();
        var lexicalTotal = 0;
        var capped = false;
        if (lexical) (lexicalHits, lexicalTotal, capped) = SearchLexical(publicationId, excludedVersions, terms, match, lexicalWindow, cancellation);
        var vectorHits = new List<LibraryIndexSegmentHit>();
        var vectorTotal = 0;
        if (vector)
        {
            Wire.Require(queryVector is not null, "Falta el vector de consulta.");
            Workspace.ValidateHybridVector(queryVector, publication.Space.Dimensions);
            (vectorHits, vectorTotal) = SearchVector(cache!, excludedVersions, queryVector, vectorWindow, minCosine, cancellation);
        }
        return new(publicationId, terms, lexicalTotal, capped, lexicalHits, vectorTotal,
            vector ? searchable - vectorTotal : 0, vectorHits, searchable);
    }

    private int CountVisibleSegments(string publicationId, IReadOnlySet<string> excluded)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT v.version_id, v.segment_count FROM publication_versions p CROSS JOIN versions v ON v.version_id=p.version_id
            WHERE p.publication_id=$p
            """;
        command.Parameters.AddWithValue("$p", publicationId);
        using var reader = command.ExecuteReader();
        long total = 0;
        while (reader.Read()) if (!excluded.Contains(reader.GetString(0))) total += reader.GetInt64(1);
        return (int)Math.Min(total, int.MaxValue);
    }

    private static string FtsPhrase(string term) => "\"" + term.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private (List<LibraryIndexSegmentHit> Hits, int Total, bool Capped) SearchLexical(string publicationId,
        IReadOnlySet<string> excluded, List<string> terms, string match, int window, CancellationToken cancellation)
    {
        using var connection = Connect();
        using var command = connection.CreateCommand();
        // One FTS lookup per term; the count of distinct matching terms reproduces the legacy ranking key.
        var union = string.Join(" UNION ALL ", terms.Select((_, i) =>
            $"SELECT rowid AS seq FROM segments_fts WHERE segments_fts MATCH $t{i}"));
        command.CommandText = $"""
            WITH hits AS ({union}), counted AS (SELECT seq, COUNT(*) AS c FROM hits GROUP BY seq)
            SELECT c.seq, c.c, s.segment_id, s.version_id, v.unit_path, s.number, s.text
            FROM counted c CROSS JOIN segments s ON s.seq=c.seq
            CROSS JOIN publication_versions p ON p.publication_id=$p AND p.version_id=s.version_id
            CROSS JOIN versions v ON v.version_id=s.version_id
            {(match == "all" ? "WHERE c.c = $n" : "")}
            ORDER BY c.c DESC, s.version_id, v.unit_path, s.number
            """;
        for (var i = 0; i < terms.Count; i++) command.Parameters.AddWithValue("$t" + i, FtsPhrase(terms[i]));
        command.Parameters.AddWithValue("$p", publicationId);
        command.Parameters.AddWithValue("$n", terms.Count);
        using var reader = command.ExecuteReader();
        var verified = new List<LibraryIndexSegmentHit>();
        var total = 0;
        var capped = false;
        var currentBand = int.MaxValue;
        var band = new List<LibraryIndexSegmentHit>();
        void Flush()
        {
            // Within a band of equal FTS counts, re-sort the exactly verified hits by the legacy key.
            verified.AddRange(band.OrderByDescending(h => h.MatchedTerms.Count).ThenBy(h => h.VersionId, StringComparer.Ordinal)
                .ThenBy(h => h.UnitPath, StringComparer.Ordinal).ThenBy(h => h.Number));
            band.Clear();
        }
        while (reader.Read())
        {
            cancellation.ThrowIfCancellationRequested();
            var version = reader.GetString(3);
            if (excluded.Contains(version)) continue;
            if (total >= MaxLexicalCandidates) { capped = true; break; }
            var ftsCount = reader.GetInt32(1);
            if (verified.Count >= window && ftsCount < currentBand) { total++; continue; }
            if (ftsCount != currentBand) { Flush(); currentBand = ftsCount; }
            // FTS5 proposes candidates; the legacy tokenizer decides the matched terms exactly.
            var words = DocumentLexicalSearch.Terms(reader.GetString(6)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var matched = terms.Where(words.Contains).ToList();
            if (match == "all" ? matched.Count != terms.Count : matched.Count == 0) continue;
            total++;
            band.Add(new(reader.GetInt64(0), reader.GetString(2), version, reader.GetString(4), reader.GetInt32(5),
                matched.Count, matched));
        }
        Flush();
        var hits = verified.OrderByDescending(h => h.MatchedTerms.Count).ThenBy(h => h.VersionId, StringComparer.Ordinal)
            .ThenBy(h => h.UnitPath, StringComparer.Ordinal).ThenBy(h => h.Number).Take(window).ToList();
        return (hits, total, capped);
    }

    private (List<LibraryIndexSegmentHit> Hits, int Total) SearchVector(VectorCache cache, IReadOnlySet<string> excluded,
        double[] queryVector, int window, double minCosine, CancellationToken cancellation)
    {
        var query = Unit(queryVector);
        var (queryQ, queryScale) = Quantize(query);
        var keep = Math.Max(MinRerank, window * RerankFactor);
        var best = new PriorityQueue<int, float>(keep + 1);
        var excludedIndexes = cache.ExcludedVersionIndexes(excluded);
        var dimensions = cache.Dimensions;
        var total = 0;
        // Approximate cosines decide the counts; the threshold has a small margin and exact reranking decides membership.
        var margin = 2.5f / 127f;
        for (var row = 0; row < cache.Count; row++)
        {
            if ((row & 4095) == 0) cancellation.ThrowIfCancellationRequested();
            if (excludedIndexes is not null && excludedIndexes.Contains(cache.VersionIndex[row])) continue;
            var approx = Dot(cache.Quantized.AsSpan(row * dimensions, dimensions), queryQ) * cache.Scales[row] * queryScale;
            if (approx >= minCosine) total++;
            if (approx < minCosine - margin) continue;
            if (best.Count < keep) best.Enqueue(row, approx);
            else if (best.TryPeek(out _, out var lowest) && approx > lowest) best.EnqueueDequeue(row, approx);
        }
        var rows = new List<int>(best.Count);
        while (best.Count > 0) rows.Add(best.Dequeue());
        var exact = ReadExact(cache, rows, cancellation);
        var ranked = rows.Select(row =>
        {
            var vector = exact[row];
            double dot = 0;
            for (var i = 0; i < query.Length; i++) dot += query[i] * vector[i];
            return (Row: row, Cosine: Math.Clamp(dot, -1, 1));
        }).Where(x => x.Cosine >= minCosine)
            .OrderByDescending(x => x.Cosine).ThenBy(x => cache.Versions[cache.VersionIndex[x.Row]], StringComparer.Ordinal)
            .ThenBy(x => cache.Paths[cache.VersionIndex[x.Row]], StringComparer.Ordinal).ThenBy(x => cache.Numbers[x.Row])
            .Take(window).ToList();
        return (ranked.Select(x => new LibraryIndexSegmentHit(cache.Sequences[x.Row], cache.SegmentIds[x.Row],
            cache.Versions[cache.VersionIndex[x.Row]], cache.Paths[cache.VersionIndex[x.Row]], cache.Numbers[x.Row], x.Cosine, [])).ToList(),
            total);
    }

    private Dictionary<int, float[]> ReadExact(VectorCache cache, List<int> rows, CancellationToken cancellation)
    {
        var result = new Dictionary<int, float[]>();
        using var connection = Connect();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT f32 FROM vectors_exact WHERE space_id=$space AND segment_sha256=$sha";
        command.Parameters.AddWithValue("$space", cache.SpaceId);
        var sha = command.Parameters.Add("$sha", SqliteType.Text);
        foreach (var row in rows)
        {
            cancellation.ThrowIfCancellationRequested();
            sha.Value = cache.Hashes[row];
            var bytes = (byte[])command.ExecuteScalar()!;
            Wire.Require(bytes.Length == cache.Dimensions * sizeof(float), "Vector almacenado con dimensión incorrecta.");
            result[row] = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        }
        return result;
    }

    private VectorCache VectorsFor(LibraryIndexPublication publication, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested(); using var tenure = LibraryGenerationAdmission.Enter(_path, _admissionSeal);
        lock (_cacheGate)
        {
            if (_cache?.PublicationId == publication.Id) return _cache;
            _cache = null; // Release the previous publication before loading the next one.
            _cache = VectorCache.Load(this, publication, cancellation);
            return _cache;
        }
    }

    private sealed class VectorCache
    {
        internal required string PublicationId { get; init; }
        internal required string SpaceId { get; init; }
        internal required int Dimensions { get; init; }
        internal required int Count { get; init; }
        internal required sbyte[] Quantized { get; init; }
        internal required float[] Scales { get; init; }
        internal required long[] Sequences { get; init; }
        internal required string[] SegmentIds { get; init; }
        internal required string[] Hashes { get; init; }
        internal required int[] Numbers { get; init; }
        internal required int[] VersionIndex { get; init; }
        internal required string[] Versions { get; init; }
        internal required string[] Paths { get; init; }
        internal required int[] SegmentsPerVersion { get; init; }

        internal HashSet<int>? ExcludedVersionIndexes(IReadOnlySet<string> excluded)
        {
            if (excluded.Count == 0) return null;
            var result = new HashSet<int>();
            for (var i = 0; i < Versions.Length; i++) if (excluded.Contains(Versions[i])) result.Add(i);
            return result;
        }

        internal int CountVisible(IReadOnlySet<string> excluded)
        {
            if (excluded.Count == 0) return Count;
            var total = 0;
            for (var i = 0; i < Versions.Length; i++) if (!excluded.Contains(Versions[i])) total += SegmentsPerVersion[i];
            return total;
        }

        internal static VectorCache Load(LibraryIndexStore store, LibraryIndexPublication publication, CancellationToken cancellation)
        {
            var spaceId = SpaceId(publication.Space);
            var dimensions = publication.Space.Dimensions;
            var count = publication.Segments;
            var quantized = new sbyte[(long)count * dimensions];
            var scales = new float[count];
            var sequences = new long[count];
            var segmentIds = new string[count];
            var hashes = new string[count];
            var numbers = new int[count];
            var versionIndex = new int[count];
            var versions = new List<string>();
            var paths = new List<string>();
            var perVersion = new List<int>();
            using var connection = store.Connect();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.seq, s.segment_id, s.sha256, s.number, s.version_id, v.unit_path, x.scale, x.q8
                FROM publication_versions p
                CROSS JOIN versions v ON v.version_id=p.version_id
                CROSS JOIN segments s ON s.version_id=p.version_id
                CROSS JOIN vectors x ON x.space_id=$space AND x.segment_sha256=s.sha256
                WHERE p.publication_id=$p
                ORDER BY s.version_id, s.number
                """;
            command.Parameters.AddWithValue("$space", spaceId);
            command.Parameters.AddWithValue("$p", publication.Id);
            using var reader = command.ExecuteReader();
            var row = 0;
            string? currentVersion = null;
            while (reader.Read())
            {
                if ((row & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                Wire.Require(row < count, "El índice contiene más fragmentos que su publicación.");
                var version = reader.GetString(4);
                if (version != currentVersion)
                {
                    versions.Add(version); paths.Add(reader.GetString(5)); perVersion.Add(0); currentVersion = version;
                }
                perVersion[^1]++;
                sequences[row] = reader.GetInt64(0);
                segmentIds[row] = reader.GetString(1);
                hashes[row] = reader.GetString(2);
                numbers[row] = reader.GetInt32(3);
                versionIndex[row] = versions.Count - 1;
                scales[row] = (float)reader.GetDouble(6);
                var blob = (byte[])reader.GetValue(7);
                Wire.Require(blob.Length == dimensions, "Vector cuantizado con dimensión incorrecta.");
                MemoryMarshal.Cast<byte, sbyte>(blob).CopyTo(quantized.AsSpan(row * dimensions, dimensions));
                row++;
            }
            Wire.Require(row == count, "El índice no tiene un vector por cada fragmento publicado.");
            return new()
            {
                PublicationId = publication.Id, SpaceId = spaceId, Dimensions = dimensions, Count = count,
                Quantized = quantized, Scales = scales, Sequences = sequences, SegmentIds = segmentIds, Hashes = hashes,
                Numbers = numbers, VersionIndex = versionIndex, Versions = [.. versions], Paths = [.. paths],
                SegmentsPerVersion = [.. perVersion]
            };
        }
    }

    // ---------------------------------------------------------------- numerics

    internal static float[] Unit(double[] vector)
    {
        // Same order as the legacy UnitVector: scale by the largest magnitude first, then normalize.
        var scale = vector.Max(Math.Abs);
        double squares = 0;
        var scaled = new double[vector.Length];
        for (var i = 0; i < vector.Length; i++) { scaled[i] = vector[i] / scale; squares += scaled[i] * scaled[i]; }
        var norm = Math.Sqrt(squares);
        var unit = new float[vector.Length];
        for (var i = 0; i < vector.Length; i++) unit[i] = (float)(scaled[i] / norm);
        return unit;
    }

    private static (sbyte[] Values, float Scale) Quantize(float[] unit)
    {
        var max = 0f;
        foreach (var value in unit) max = Math.Max(max, Math.Abs(value));
        var factor = max == 0 ? 1f : max / 127f;
        var result = new sbyte[unit.Length];
        for (var i = 0; i < unit.Length; i++) result[i] = (sbyte)Math.Clamp(MathF.Round(unit[i] / factor), -127, 127);
        return (result, factor);
    }

    private static float Dot(ReadOnlySpan<sbyte> left, ReadOnlySpan<sbyte> right)
    {
        var i = 0;
        long sum = 0;
        if (Vector.IsHardwareAccelerated && left.Length >= Vector<sbyte>.Count)
        {
            var accumulator = Vector<int>.Zero;
            for (; i <= left.Length - Vector<sbyte>.Count; i += Vector<sbyte>.Count)
            {
                Vector.Widen(new Vector<sbyte>(left[i..]), out var l0, out var l1);
                Vector.Widen(new Vector<sbyte>(right[i..]), out var r0, out var r1);
                Vector.Widen(l0 * r0, out var a, out var b);
                Vector.Widen(l1 * r1, out var c, out var d);
                accumulator += a + b + c + d;
            }
            sum = Vector.Sum(accumulator);
        }
        for (; i < left.Length; i++) sum += left[i] * right[i];
        return sum;
    }

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(data);
        return output.ToArray();
    }

    private static byte[] Decompress(byte[] data)
    {
        using var input = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        input.CopyTo(output);
        return output.ToArray();
    }

    public void Dispose()
    {
        lock (_cacheGate) _cache = null;
        if (_pooled) SqliteConnection.ClearAllPools();
        _inspectionHold?.Dispose();
    }
}
