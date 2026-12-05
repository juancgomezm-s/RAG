using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Rag.Core;

internal sealed record LibraryGenerationSnapshot(string Digest, string Match, LibraryCompactionMetrics Metrics);
internal sealed partial class LibraryIndexStore
{
    internal IDisposable HoldGenerationConnection()
    {
        var c = Connect();
        try { using var q = c.CreateCommand(); q.CommandText = "SELECT value FROM meta WHERE key='format'"; Wire.Require(q.ExecuteScalar() as string == Format, "Formato de generación incompatible."); return c; }
        catch { c.Dispose(); throw; }
    }
    internal IDisposable HoldGenerationWriterFence()
    {
        var c = Connect();
        try { Execute(c, null!, "PRAGMA busy_timeout=1000"); return new GenerationFence(c, c.BeginTransaction(deferred: false)); }
        catch { c.Dispose(); throw; }
    }
    private sealed class GenerationFence(SqliteConnection c, SqliteTransaction tx) : IDisposable
    { public void Dispose() { try { tx.Dispose(); } finally { c.Dispose(); } } }

    internal LibraryGenerationSnapshot GenerationSnapshot(CancellationToken ct = default)
    {
        var metrics = CompactionMetrics(ct); Wire.Require(metrics.LogicalBytes <= 32L * 1024 * 1024 && metrics.WalBytes <= 64L * 1024 * 1024, "Este corte admite índices de hasta 32 MiB y WAL de hasta 64 MiB.");
        _ = RetentionState(ct); // Same bounded 200-version / 32-publication first cut.
        using var c = Connect(); using var tx = c.BeginTransaction(deferred: true); using var q = c.CreateCommand();
        q.Transaction = tx; q.CommandTimeout = 5; using var cancelled = ct.Register(q.Cancel);
        q.CommandText = "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
        var schema = new List<string[]>(); using (var r = q.ExecuteReader()) while (r.Read()) schema.Add(Enumerable.Range(0, 4).Select(i => r.IsDBNull(i) ? "" : r.GetString(i)).ToArray());
        Wire.Require(schema.Count <= 128, "Esquema fuera del corte verificable.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); long bytes = 0;
        void Append(string value) { var b = Encoding.UTF8.GetBytes(value); hash.AppendData(BitConverter.GetBytes(b.Length)); hash.AppendData(b); }
        foreach (var item in schema) Append(Wire.Encode(item));
        foreach (var definition in schema.Where(x => x[0] == "table"))
        {
            ct.ThrowIfCancellationRequested(); var table = "\"" + definition[1].Replace("\"", "\"\"") + "\"";
            var withoutRowid = definition[3].Contains("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase);
            q.CommandText = "PRAGMA table_xinfo(" + table + ")";
            using (var columns = q.ExecuteReader()) while (columns.Read())
                Wire.Require(withoutRowid || !new[] { "rowid", "_rowid_", "oid" }.Contains(columns.GetString(1), StringComparer.OrdinalIgnoreCase), "ROWID ambiguo: no se compacta.");
            q.CommandText = "SELECT " + (withoutRowid ? "*" : "_rowid_,*") + " FROM " + table; var rows = new List<string>();
            using (var r = q.ExecuteReader()) while (r.Read())
            {
                ct.ThrowIfCancellationRequested(); var values = Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "null" : r.GetValue(i) is byte[] blob ? "blob:" + Convert.ToBase64String(blob) : r.GetValue(i).GetType().Name + ":" + Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var value = Wire.Encode(values); bytes = checked(bytes + value.Length); Wire.Require(bytes <= 64L * 1024 * 1024 && rows.Count < 100000, "Comparación fuera de presupuesto."); rows.Add(value);
            }
            Append("table:" + definition[1]); Append(rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (var row in rows.Order(StringComparer.Ordinal)) Append(row);
        }
        q.CommandText = "SELECT text FROM segments ORDER BY seq LIMIT 1"; var text = q.ExecuteScalar() as string;
        var term = text is null ? null : DocumentLexicalSearch.Terms(text).FirstOrDefault(); long matches = 0;
        if (term is not null) { q.CommandText = "SELECT COUNT(*) FROM segments_fts WHERE segments_fts MATCH $term"; q.Parameters.AddWithValue("$term", "\"" + term.Replace("\"", "\"\"") + "\""); matches = (long)q.ExecuteScalar()!; Wire.Require(matches > 0, "MATCH no verificable."); }
        return new(Convert.ToHexStringLower(hash.GetHashAndReset()), Wire.Hash(Wire.Encode(new { term, matches })), metrics);
    }

    internal static string GenerationFileSha(string file)
    { Paths.NoLinks(file); using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexStringLower(SHA256.HashData(input)); }
    internal static LibraryGenerationSnapshot VerifyGeneration(string file, LibraryGenerationSnapshot expected, CancellationToken ct)
    {
        var before = GenerationFileSha(file);
        using (var index = OpenRetentionWritable(file))
        {
            using var c = index.Connect(); using var tx = c.BeginTransaction(); VerifyRetentionIntegrity(c, tx, ct); tx.Rollback();
        }
        using var verified = OpenReadOnly(file, pooling: false); var actual = verified.GenerationSnapshot(ct);
        Wire.Require(actual.Digest == expected.Digest, "La generación no conserva contenido/ROWIDs.");
        Wire.Require(actual.Match == expected.Match, "La generación no conserva MATCH.");
        Wire.Require(GenerationFileSha(file) == before, "El archivo de generación cambió físicamente al verificar.");
        return actual;
    }
    internal void BuildGeneration(string backup, string candidate, LibraryGenerationSnapshot expected, CancellationToken ct)
    {
        RetentionBackup(backup, ct); _ = VerifyGeneration(backup, expected, ct);
        Paths.NoLinks(candidate); Wire.Require(!File.Exists(candidate), "La generación destino ya existe.");
        using (var copy = OpenRetentionWritable(backup))
        using (var c = copy.Connect())
        {
            using var q = c.CreateCommand(); q.CommandTimeout = 10; using var cancelled = ct.Register(q.Cancel);
            q.CommandText = "PRAGMA synchronous=FULL"; q.ExecuteNonQuery(); q.CommandText = "VACUUM INTO $path"; q.Parameters.AddWithValue("$path", candidate); q.ExecuteNonQuery();
        }
        _ = VerifyGeneration(candidate, expected, ct);
        foreach (var file in new[] { backup, candidate }) { using var durable = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); durable.Flush(true); }
    }
}
