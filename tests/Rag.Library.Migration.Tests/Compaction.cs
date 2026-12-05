using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Rag.Core;

// Test-only offline rehearsal. No production replacement API, services or arbitrary SQL input.
static class CompactionSuite
{
    static readonly List<object> Checks = []; static string Output = "";
    static void Check(string name, bool pass) { Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
    static string Index(string root) => Path.Combine(root, "state/document-library/index/one.sqlite");
    static string Sha(string file) { using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexStringLower(SHA256.HashData(input)); }
    internal static SqliteConnection Open(string path, bool write = false)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly, DefaultTimeout = 2 }.ToString());
        c.Open(); Sql(c, "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=2000; PRAGMA synchronous=FULL"); return c;
    }
    static void Sql(SqliteConnection c, string sql) { using var q = c.CreateCommand(); q.CommandText = sql; q.CommandTimeout = 10; q.ExecuteNonQuery(); }
    static long Count(SqliteConnection c, string sql) { using var q = c.CreateCommand(); q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar()); }
    static LibraryCompactionMetrics Metrics(string file) { using var i = LibraryIndexStore.OpenReadOnly(file, pooling: false); return i.CompactionMetrics(); }
    static string Logical(SqliteConnection c)
    {
        using var tx = c.BeginTransaction(deferred: true); using var q = c.CreateCommand(); q.Transaction = tx; q.CommandTimeout = 5;
        q.CommandText = "SELECT type,name,tbl_name,sql FROM sqlite_schema ORDER BY type,name";
        var schema = new List<string[]>(); using (var r = q.ExecuteReader()) while (r.Read()) schema.Add(Enumerable.Range(0, 4).Select(i => r.IsDBNull(i) ? "" : r.GetString(i)).ToArray());
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Append(string s) { var b = Encoding.UTF8.GetBytes(s); digest.AppendData(BitConverter.GetBytes(b.Length)); digest.AppendData(b); }
        foreach (var row in schema) Append(Wire.Encode(row));
        foreach (var definition in schema.Where(x => x[0] == "table"))
        {
            // Table identifiers come only from this bounded, own SQLite fixture's schema.
            var table = definition[1]; var fields = definition[3].Contains("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase) ? "*" : "_rowid_,*";
            q.CommandText = "SELECT " + fields + " FROM \"" + table.Replace("\"", "\"\"") + "\""; var rows = new List<string>(); long bytes = 0;
            using (var r = q.ExecuteReader()) while (r.Read())
            {
                var values = Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "null" : r.GetValue(i) is byte[] blob ? "blob:" + Convert.ToBase64String(blob) : r.GetValue(i).GetType().Name + ":" + Convert.ToString(r.GetValue(i), System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var encoded = Wire.Encode(values); bytes += encoded.Length; if (bytes > 32 * 1024 * 1024 || rows.Count >= 20000) throw new Exception("Bounded rehearsal only"); rows.Add(encoded);
            }
            foreach (var row in rows.Order(StringComparer.Ordinal)) Append(row);
        }
        return Convert.ToHexStringLower(digest.GetHashAndReset());
    }
    static string Match(SqliteConnection c)
    {
        using var q = c.CreateCommand(); q.CommandText = "SELECT text FROM segments ORDER BY seq LIMIT 1";
        var term = DocumentLexicalSearch.Terms((string)q.ExecuteScalar()!).First();
        q.CommandText = "SELECT COUNT(*) FROM segments_fts WHERE segments_fts MATCH $term"; q.Parameters.AddWithValue("$term", "\"" + term.Replace("\"", "\"\"") + "\"");
        var count = (long)q.ExecuteScalar()!; if (count < 1) throw new Exception("MATCH missing"); return Wire.Encode(new { term, count });
    }
    static void Validate(string file, string expected, string match)
    {
        var before = Sha(file);
        using (var c = Open(file, true))
        {
            using (var tx = c.BeginTransaction()) { LibraryIndexStore.VerifyRetentionIntegrity(c, tx, default); tx.Rollback(); }
            if (Logical(c) != expected) throw new Exception("Candidate logical content differs");
            if (Match(c) != match) throw new Exception("MATCH differs");
        }
        if (Sha(file) != before) throw new Exception("Verification changed saved SQLite bytes");
    }
    internal static void Fragment(string root)
    {
        using var c = Open(Index(root), true);
        Sql(c, "PRAGMA wal_autocheckpoint=0; CREATE TABLE compaction_unknown_reference(id TEXT PRIMARY KEY,note TEXT); INSERT INTO compaction_unknown_reference VALUES('unknown','preserve'); CREATE TABLE compaction_scratch(bytes BLOB); INSERT INTO compaction_scratch VALUES(zeroblob(2097152)); DROP TABLE compaction_scratch");
    }
    internal static void Candidate(string root, string directory, bool pause = false)
    {
        if (!File.Exists(Path.Combine(root, "synthetic-compaction.fixture")) || Directory.Exists(directory)) throw new Exception("Fresh own compaction fixture required");
        Directory.CreateDirectory(directory); var backup = Path.Combine(directory, "before.sqlite"); var candidate = Path.Combine(directory, "candidate.sqlite");
        var measured = Metrics(Index(root)); if (measured.LogicalBytes > 32L * 1024 * 1024 || measured.WalBytes > 64L * 1024 * 1024) throw new Exception("Rehearsal budget");
        using (var source = Open(Index(root)))
        using (var copy = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = backup, Pooling = false }.ToString())) { copy.Open(); source.BackupDatabase(copy); }
        string expected, match; using (var copy = Open(backup)) { expected = Logical(copy); match = Match(copy); } var before = Metrics(backup); var beforeSha = Sha(backup);
        using (var copy = Open(backup)) { using var q = copy.CreateCommand(); q.CommandTimeout = 10; q.CommandText = "VACUUM INTO $file"; q.Parameters.AddWithValue("$file", candidate); q.ExecuteNonQuery(); }
        if (pause)
        {
            File.WriteAllText(Path.Combine(root, "ready.tmp"), Wire.Encode(new { pid = Environment.ProcessId, phase = "OutputBeforeVerification" })); File.Move(Path.Combine(root, "ready.tmp"), Path.Combine(root, "ready.json"));
            using var wait = new ManualResetEventSlim(); if (!wait.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
        }
        Validate(candidate, expected, match); if (Sha(backup) != beforeSha) throw new Exception("Snapshot changed");
        var after = Metrics(candidate);
        File.WriteAllText(Path.Combine(directory, "verified.json"), Wire.Encode(new { rehearsalOnly = true, installed = false, sourceReclaimedBytes = 0, measured, snapshot = before, candidate = after, candidateDeltaBytes = before.DatabaseBytes - after.DatabaseBytes, logicalSha256 = expected, beforeSha256 = beforeSha, candidateSha256 = Sha(candidate) }));
    }
    static bool Quiescent(string file) { try { using var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; } catch (IOException) { return false; } }
    static bool Rejected(Action action) { try { action(); return false; } catch (Exception e) when (e is SqliteException or IOException || e.Message == "Candidate logical content differs") { return true; } }
    internal static void Stage(string root, string action)
    {
        if (!File.Exists(Path.Combine(root, "synthetic-compaction.fixture"))) throw new Exception("Own offline fixture required");
        var folder = Path.Combine(root, "compaction-candidate");
        if (action == "prepare") { if (!Quiescent(Index(root))) throw new Exception("Stop own fixture host before preparing"); Fragment(root); Candidate(root, folder); return; }
        if (action != "inspect" || !File.Exists(Path.Combine(folder, "verified.json"))) throw new Exception("Verified rehearsal required; no replacement action exists");
        var before = Sha(Index(root)); var state = Sha(Path.Combine(root, "state/workspace.json"));
        var exclusiveProbe = Quiescent(Index(root)); var walPresent = File.Exists(Index(root) + "-wal"); var shmPresent = File.Exists(Index(root) + "-shm");
        if (Sha(Index(root)) != before || Sha(Path.Combine(root, "state/workspace.json")) != state) throw new Exception("Inspection changed own fixture");
        File.WriteAllText(Path.Combine(folder, "switch-inspection.json"), Wire.Encode(new { canApply = false, operationalSwapVerified = false, exclusiveProbe, walPresent, shmPresent, sourceUnchanged = true, sourceSha256 = before, stateSha256 = state,
            reason = "No in-place file swap: a file probe or zero-length WAL is not sufficient. Durable generation promotion is a separate explicit plan." }));
    }
    internal static async Task Run(string root)
    {
        if (Directory.Exists(root)) throw new Exception("Fresh output required"); Output = root; Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "synthetic-compaction.fixture"), "synthetic-only");
        var source = Path.Combine(root, "input-one"); Directory.CreateDirectory(source); var input = Path.Combine(source, "record.txt"); File.WriteAllText(input, "FICTICIO historico rojo ZX30.");
        var core = new Workspace(Path.Combine(root, "state")); core.RegisterIndexedDocumentLibrary("one", source); await core.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
        var first = core.SearchDocumentLibraryLexical("one", new("ZX30", DocumentHybridMode.Lexical)); var evidence = first.Search!.Hits.Single().Citation.Id; var publication = first.PublicationId;
        File.WriteAllText(input, "FICTICIO actual azul ZX45."); await core.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
        Fragment(root);
        using (var writer = Open(Index(root), true))
        using (var reader = Open(Index(root)))
        using (var tx = reader.BeginTransaction(deferred: true))
        {
            using var q = reader.CreateCommand(); q.Transaction = tx; q.CommandText = "SELECT COUNT(*) FROM compaction_unknown_reference"; var prior = (long)q.ExecuteScalar()!;
            Sql(writer, "PRAGMA wal_autocheckpoint=0; INSERT INTO compaction_unknown_reference VALUES('wal','committed')");
            var fileSha = Sha(Index(root)); var walSha = Sha(Index(root) + "-wal"); var stateSha = Sha(Path.Combine(root, "state/workspace.json"));
            var preview = core.PreviewDocumentLibraryCompaction("one");
            Check("preview-is-read-only-and-not-an-apply-plan", !preview.CanApply && preview.ReclaimedBytes == 0 && preview.Metrics!.ReusablePages > 0 && Sha(Index(root)) == fileSha && Sha(Index(root) + "-wal") == walSha && Sha(Path.Combine(root, "state/workspace.json")) == stateSha);
            Check("physical-WAL-is-reported-separately", preview.Metrics!.WalBytes > 0 && preview.Metrics.LogicalBytes == preview.Metrics.PageSize * preview.Metrics.PageCount);
            Check("held-native-reader-prevents-exclusive-file-probe", !Quiescent(Index(root)));
            Candidate(root, Path.Combine(root, "candidate"));
            Check("held-reader-keeps-old-view", (long)q.ExecuteScalar()! == prior);
            using var compacted = Open(Path.Combine(root, "candidate/candidate.sqlite"));
            Check("candidate-includes-committed-WAL-and-unknown-reference", Count(compacted, "SELECT COUNT(*) FROM compaction_unknown_reference") == prior + 1);
            var report = Metrics(Path.Combine(root, "candidate/candidate.sqlite"));
            Check("candidate-reclaims-measured-free-pages-without-source-savings-claim", report.ReusablePages == 0 && report.DatabaseBytes < preview.Metrics.DatabaseBytes + preview.Metrics.WalBytes);
            Check("source-historical-citation-remains-valid-during-rehearsal", core.ResolveDocumentLibraryCitation("one", evidence, default, publication).Segment.Text.Contains("ZX30"));
        }
        string expected, match; using (var sourceDb = Open(Index(root))) { expected = Logical(sourceDb); match = Match(sourceDb); }
        var changed = Path.Combine(root, "changed-candidate.sqlite"); File.Copy(Path.Combine(root, "candidate/candidate.sqlite"), changed);
        using (var c = Open(changed, true)) Sql(c, "DELETE FROM compaction_unknown_reference WHERE id='unknown'");
        Check("logically-changed-candidate-is-rejected-with-source-kept", Rejected(() => Validate(changed, expected, match)));
        var corrupt = Path.Combine(root, "corrupt-candidate.sqlite"); File.WriteAllBytes(corrupt, [1, 2, 3]);
        Check("corrupt-candidate-is-rejected-without-installation", Rejected(() => Validate(corrupt, expected, match)));
        using (var cancel = new CancellationTokenSource())
        {
            cancel.Cancel(); var cancelled = false; try { core.PreviewDocumentLibraryCompaction("one", cancel.Token); } catch (OperationCanceledException) { cancelled = true; }
            Check("cancelled-preview-does-not-produce-an-apply-plan", cancelled);
        }
        var beforeCrash = Sha(Index(root));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); using var watcher = new FileSystemWatcher(root, "ready.json") { EnableRaisingEvents = true }; watcher.Created += (_, _) => ready.TrySetResult(); watcher.Renamed += (_, _) => ready.TrySetResult();
        var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true }; foreach (var a in new[] { Assembly.GetExecutingAssembly().Location, "compaction-child", root }) psi.ArgumentList.Add(a); using var child = Process.Start(psi)!;
        try { if (File.Exists(Path.Combine(root, "ready.json"))) ready.TrySetResult(); await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)); } finally { if (!child.HasExited) child.Kill(); await child.WaitForExitAsync(); }
        Check("interrupted-unverified-output-is-never-installed", child.HasExited && !File.Exists(Path.Combine(root, "interrupted/verified.json")) && Sha(Index(root)) == beforeCrash);
        Check("fresh-reader-after-interruption-keeps-history", new Workspace(Path.Combine(root, "state")).ResolveDocumentLibraryCitation("one", evidence, default, publication).Segment.Text.Contains("ZX30"));
        using (var final = Open(Index(root))) Check("all-rows-and-ROWIDs-kept-after-rejected-and-interrupted-candidates", Logical(final) == expected && Count(final, "SELECT COUNT(*) FROM versions") == 2);
        File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = Checks.Count, synthetic = true, candidateOnly = true, operationalSwapVerified = false })); Workspace.ReleaseLibraryIndexes();
    }
}
