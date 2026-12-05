using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

internal sealed record RetentionPublication(string Id, string Space, string Created, long Versions, long Segments,
    string Digest, List<string> Members);
internal sealed record RetentionIndexState(string Digest, long Generation, List<RetentionPublication> Publications);
internal sealed record RetentionOperation(string Operation, string Plan, string Library, string Guard, string BackupSha256,
    string Before, string After, string State, List<string> Removed);

internal sealed partial class LibraryIndexStore
{
    internal static LibraryIndexStore OpenRetentionWritable(string path)
    {
        using var verified = OpenReadOnly(path, pooling: false);
        return new(path, readOnly: false, pooling: false, existingOnly: true);
    }

    private static bool HasRetentionJournal(SqliteConnection c, SqliteTransaction? tx)
    {
        using var q = c.CreateCommand(); q.Transaction = tx;
        q.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='retention_operations'";
        return q.ExecuteScalar() is not null;
    }

    internal RetentionIndexState RetentionState(CancellationToken ct = default)
    { using var c = Connect(); using var tx = c.BeginTransaction(deferred: true); return RetentionState(c, tx, ct); }

    private static RetentionIndexState RetentionState(SqliteConnection c, SqliteTransaction? tx, CancellationToken ct)
    {
        using var q = c.CreateCommand(); q.Transaction = tx; q.CommandTimeout = 5;
        using var cancelled = ct.Register(q.Cancel);
        q.CommandText = "SELECT version_id,resource_id,unit_path,source_sha256,result_id,segment_count,bundle_sha256 FROM versions ORDER BY version_id LIMIT 201";
        var versions = new List<string[]>();
        using (var r = q.ExecuteReader()) while (r.Read())
        { ct.ThrowIfCancellationRequested(); versions.Add(Enumerable.Range(0, 7).Select(i => Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)!).ToArray()); }
        Wire.Require(versions.Count <= 200, "La aplicación acotada admite hasta 200 versiones; conserva el índice sin aplicar.");
        q.CommandText = "SELECT publication_id,space_id,created_utc,version_count,segment_count,digest FROM publications ORDER BY publication_id LIMIT 33";
        var publications = new List<RetentionPublication>();
        using (var r = q.ExecuteReader()) while (r.Read())
            publications.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetInt64(4), r.GetString(5), []));
        Wire.Require(publications.Count <= 32, "Historial fuera del subconjunto de aplicación; conserva el índice.");
        foreach (var p in publications)
        {
            ct.ThrowIfCancellationRequested(); q.CommandText = "SELECT version_id FROM publication_versions WHERE publication_id=$p ORDER BY version_id";
            q.Parameters.Clear(); q.Parameters.AddWithValue("$p", p.Id);
            using var r = q.ExecuteReader(); while (r.Read()) p.Members.Add(r.GetString(0));
            Wire.Require(p.Members.Count <= 200 && p.Members.Count == p.Versions, "Publicación incompleta.");
        }
        q.Parameters.Clear(); long generation = 0;
        if (HasRetentionJournal(c, tx))
        {
            q.CommandText = "SELECT COALESCE(SUM(CASE state WHEN 'RolledBack' THEN 2 ELSE 1 END),0) FROM retention_operations";
            generation = (long)q.ExecuteScalar()!;
        }
        return new(Wire.Hash(Wire.Encode(new { versions, publications })), generation, publications);
    }

    internal RetentionOperation? RetentionReceipt(string? plan = null, string? operation = null)
    {
        using var c = Connect(); if (!HasRetentionJournal(c, null)) return null;
        using var q = c.CreateCommand();
        q.CommandText = "SELECT operation,plan,library,guard,backup_sha,before_sha,after_sha,state,removed FROM retention_operations"
            + (plan is not null ? " WHERE plan=$key" : operation is not null ? " WHERE operation=$key" : " ORDER BY seq DESC LIMIT 1");
        if (plan is not null || operation is not null) q.Parameters.AddWithValue("$key", plan ?? operation!);
        using var r = q.ExecuteReader();
        return !r.Read() ? null : new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
            r.GetString(5), r.GetString(6), r.GetString(7), Wire.Decode<List<string>>(r.GetString(8)));
    }

    internal void RetentionBackup(string destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Wire.Require(new FileInfo(_path).Length <= 32L * 1024 * 1024, "Índice fuera del presupuesto del respaldo acotado.");
        Paths.NoLinks(destination); Wire.Require(!File.Exists(destination), "El respaldo ya existe.");
        using var c = Connect();
        using var backup = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destination,
            Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString());
        backup.Open(); c.BackupDatabase(backup);
        VerifyRetentionIntegrity(backup, null, ct);
    }

    internal static void VerifyRetentionIntegrity(SqliteConnection c, SqliteTransaction? tx, CancellationToken ct)
    {
        using var q = c.CreateCommand(); q.Transaction = tx; q.CommandTimeout = 5; using var cancelled = ct.Register(q.Cancel);
        q.CommandText = "PRAGMA integrity_check"; Wire.Require(q.ExecuteScalar() as string == "ok", "Integridad SQLite no verificada.");
        q.CommandText = "PRAGMA foreign_key_check"; using (var r = q.ExecuteReader()) Wire.Require(!r.Read(), "Claves foráneas no verificadas.");
        q.CommandText = "INSERT INTO segments_fts(segments_fts, rank) VALUES('integrity-check', 1)"; q.ExecuteNonQuery();
        ct.ThrowIfCancellationRequested();
    }

    internal RetentionOperation ApplyRetention(string operation, string plan, string library, string guard, string backupSha,
        RetentionIndexState expected, List<string> remove, Action<string>? checkpoint, CancellationToken ct)
    {
        using var c = Connect(); using var tx = c.BeginTransaction();
        var actual = RetentionState(c, tx, ct);
        Wire.Require(actual.Digest == expected.Digest && actual.Generation == expected.Generation, "Cambió el índice desde la revisión.");
        Execute(c, tx, """
            CREATE TABLE IF NOT EXISTS retention_operations(seq INTEGER PRIMARY KEY AUTOINCREMENT,
              operation TEXT NOT NULL UNIQUE, plan TEXT NOT NULL UNIQUE, library TEXT NOT NULL, guard TEXT NOT NULL,
              backup_sha TEXT NOT NULL,before_sha TEXT NOT NULL,after_sha TEXT NOT NULL,state TEXT NOT NULL,removed TEXT NOT NULL);
            """);
        using var q = c.CreateCommand(); q.Transaction = tx;
        foreach (var id in remove)
        {
            ct.ThrowIfCancellationRequested();
            q.CommandText = "DELETE FROM publication_versions WHERE publication_id=$p; DELETE FROM publications WHERE publication_id=$p";
            q.Parameters.Clear(); q.Parameters.AddWithValue("$p", id); q.ExecuteNonQuery();
        }
        checkpoint?.Invoke("BeforeIndexCommit");
        VerifyRetentionIntegrity(c, tx, ct);
        var after = RetentionState(c, tx, ct);
        q.Parameters.Clear(); q.CommandText = "INSERT INTO retention_operations(operation,plan,library,guard,backup_sha,before_sha,after_sha,state,removed) VALUES($op,$plan,$lib,$guard,$backup,$before,$after,'Applied',$removed)";
        foreach (var pair in new[] { ("$op", operation), ("$plan", plan), ("$lib", library), ("$guard", guard), ("$backup", backupSha), ("$before", actual.Digest), ("$after", after.Digest), ("$removed", Wire.Encode(remove)) }) q.Parameters.AddWithValue(pair.Item1, pair.Item2);
        q.ExecuteNonQuery(); ct.ThrowIfCancellationRequested(); tx.Commit(); checkpoint?.Invoke("AfterIndexCommit");
        return new(operation, plan, library, guard, backupSha, actual.Digest, after.Digest, "Applied", remove);
    }

    internal RetentionOperation RollbackRetention(RetentionOperation receipt, RetentionIndexState before, Action<string>? checkpoint, CancellationToken ct)
    {
        using var c = Connect(); using var tx = c.BeginTransaction();
        Wire.Require(RetentionState(c, tx, ct).Digest == receipt.After, "El índice cambió; no se puede revertir este corte.");
        using var q = c.CreateCommand(); q.Transaction = tx;
        foreach (var p in before.Publications.Where(p => receipt.Removed.Contains(p.Id, StringComparer.Ordinal)))
        {
            q.Parameters.Clear(); q.CommandText = "INSERT INTO publications(publication_id,space_id,created_utc,version_count,segment_count,digest) VALUES($p,$sp,$at,$n,$s,$d)";
            foreach (var pair in new (string, object)[] { ("$p", p.Id), ("$sp", p.Space), ("$at", p.Created), ("$n", p.Versions), ("$s", p.Segments), ("$d", p.Digest) }) q.Parameters.AddWithValue(pair.Item1, pair.Item2);
            q.ExecuteNonQuery();
            foreach (var version in p.Members)
            { q.Parameters.Clear(); q.CommandText = "INSERT INTO publication_versions(publication_id,version_id) VALUES($p,$v)"; q.Parameters.AddWithValue("$p", p.Id); q.Parameters.AddWithValue("$v", version); q.ExecuteNonQuery(); }
        }
        Wire.Require(RetentionState(c, tx, ct).Digest == receipt.Before, "La reversión no coincide con el corte respaldado.");
        VerifyRetentionIntegrity(c, tx, ct); checkpoint?.Invoke("BeforeRollbackCommit");
        q.Parameters.Clear(); q.CommandText = "UPDATE retention_operations SET state='RolledBack' WHERE operation=$op AND state='Applied'"; q.Parameters.AddWithValue("$op", receipt.Operation);
        Wire.Require(q.ExecuteNonQuery() == 1, "Comprobante de operación desplazado."); ct.ThrowIfCancellationRequested(); tx.Commit(); checkpoint?.Invoke("AfterRollbackCommit");
        return receipt with { State = "RolledBack" };
    }
}
