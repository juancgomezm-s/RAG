using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;

static class RetentionActionSuite
{
    static readonly List<object> Checks = [];
    static string Output = "";
    static void Check(string name, bool pass)
    { Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
    static bool Reject(Action action) { try { action(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException or OperationCanceledException or SqliteException) { return true; } }
    static string Hash(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    static string State(string root) => Hash(Path.Combine(root, "state/workspace.json"));
    static async Task WaitLibraryLockRelease(string root)
    {
        // Process exit and final Windows handle release are separate observations.
        // Wait on the actual resource, bounded; never order the test with a delay.
        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try { using var probe = new FileStream(Path.Combine(root, "state/document-library/sync.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None); return; }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 && deadline.Elapsed < TimeSpan.FromSeconds(5)) { await Task.Yield(); }
        }
    }
    static string IndexPath(string root) => Path.Combine(root, "state/document-library/index/one.sqlite");
    static RetentionIndexState Index(string root) { using var i = LibraryIndexStore.OpenReadOnly(IndexPath(root), pooling: false); return i.RetentionState(); }
    sealed class Constant(string revision) : IDocumentEmbeddings
    {
        public DocumentVectorSpace Space => new("synthetic-migration", revision, 2);
        public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text, CancellationToken ct) => Task.FromResult(text.Select(_ => new double[] { 1, 0 }).ToList());
        public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text, CancellationToken ct) => EmbedDocumentsAsync(text, ct);
        public void Dispose() { }
    }
    internal static async Task<Workspace> Seed(string root)
    {
        if (Directory.Exists(root)) throw new Exception("Fresh own synthetic root required");
        var source = Path.Combine(root, "input-one"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "stable.txt"), "FICTICIO tokenstable evidencia autorizada."); File.WriteAllText(Path.Combine(source, "control.txt"), "FICTICIO tokencontrol segunda evidencia.");
        var core = new Workspace(Path.Combine(root, "state")); core.RegisterIndexedDocumentLibrary("one", source);
        foreach (var profile in new[] { "previous", "fixture-1" })
        {
            if (core.GetDocumentLibraryStatus("one").PublishedId is not null)
            {
                // Fixture cache for both spaces. This does not validate changing a live embedding provider.
                using var cache = LibraryIndexStore.OpenRetentionWritable(IndexPath(root)); var space = new Constant(profile).Space;
                var versions = MigrationFixture.Library(core).Published!.Manifest.Documents.Select(d => d.VersionId);
                cache.PutVectors(space, cache.MissingVectors(space, versions).Select(x => (x.Sha256, new double[] { 1, 0 })).ToList());
            }
            core.ProductPublishCheckpoint = s => { if (s == "AfterSeal") throw new IOException("seed-after-seal"); };
            try { await core.SyncDocumentLibraryAsync("one", source, new Constant(profile)); }
            catch (IOException e) when (e.Message == "seed-after-seal") { }
            finally { core.ProductPublishCheckpoint = null; }
        }
        return core;
    }
    static string Cite(Workspace core, string term) => core.SearchDocumentLibraryLexical("one", new(term, DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
    static bool Opens(Workspace core, string id, string? publication = null)
    { try { return core.ResolveDocumentLibraryCitation("one", id, default, publication).Segment.Text.Length > 0; } catch (InvalidOperationException) { return false; } }
    static void Integrity(string root)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath(root), Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()); c.Open();
        LibraryIndexStore.VerifyRetentionIntegrity(c, null, default);
        using var q = c.CreateCommand(); q.CommandText = "SELECT COUNT(*) FROM segments_fts WHERE segments_fts MATCH 'tokenstable'";
        Check("MATCH-keeps-shared-version", (long)q.ExecuteScalar()! == 1);
    }
    internal static void Child(string root, string checkpoint)
    {
        var core = new Workspace(Path.Combine(root, "state")); var plan = core.PlanDocumentLibraryRetention("one");
        core.RetentionActionCheckpoint = s =>
        {
            if (s != checkpoint) return;
            File.WriteAllText(Path.Combine(root, "ready.tmp"), Wire.Encode(new { pid = Environment.ProcessId, checkpoint, plan = plan.PlanId }));
            File.Move(Path.Combine(root, "ready.tmp"), Path.Combine(root, "ready.json"));
            using var wait = new ManualResetEventSlim(); if (!wait.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException("Parent did not terminate owned test child");
        };
        if (checkpoint.Contains("Rollback", StringComparison.Ordinal))
            core.RollbackDocumentLibraryRetention("one", plan.LastOperation!.Operation, plan.RollbackPlanId!, true);
        else core.ApplyDocumentLibraryRetention("one", plan.PlanId, 1, true);
    }
    internal static async Task Run(string output)
    {
        Output = output; if (Directory.Exists(output)) throw new Exception("Fresh output required"); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "success"); var core = await Seed(root); var before = Index(root); var oldPublication = before.Publications.Single(p => p.Id != core.GetDocumentLibraryStatus("one").PublishedId).Id;
        var cite = Cite(core, "tokenstable"); var control = Cite(core, "tokencontrol"); var plan = core.PlanDocumentLibraryRetention("one"); var initialState = State(root);
        Check("plan-has-one-verified-redundant-publication", plan.CanApply && plan.RedundantPublications.SequenceEqual(new[] { oldPublication }) && plan.RemovedVersions == 0);
        Check("historical-citation-before-application", Opens(core, cite, oldPublication));
        Check("separate-confirmation-required", Reject(() => core.ApplyDocumentLibraryRetention("one", plan.PlanId, 1, false)) && State(root) == initialState);
        core.SetDocumentLibraryAccess("one", "stable.txt", true);
        Check("stale-state-plan-rejected", Reject(() => core.ApplyDocumentLibraryRetention("one", plan.PlanId, 1, true)) && Index(root).Digest == before.Digest);
        plan = core.PlanDocumentLibraryRetention("one"); var state = State(root); var applied = core.ApplyDocumentLibraryRetention("one", plan.PlanId, 1, true);
        Check("transaction-removes-only-redundant-publication-metadata", applied.State == "Applied" && applied.RemovedPublications == 1 && applied.RemovedVersions == 0 && Index(root).Publications.Count == 1 && State(root) == state);
        Check("shared-current-and-historical-citations-still-open", Opens(core, cite) && Opens(core, cite, oldPublication)); Integrity(root);
        var replay = new Workspace(Path.Combine(root, "state")).ApplyDocumentLibraryRetention("one", plan.PlanId, 1, true);
        Check("fresh-workspace-replay-is-idempotent", replay.Replayed && replay.Operation == applied.Operation && Index(root).Publications.Count == 1);
        var backup = Path.Combine(root, "state/document-library/retention", applied.Operation + ".sqlite");
        Check("backup-is-hash-verified", Hash(backup) == applied.BackupSha256);
        var oldUndo = core.PlanDocumentLibraryRetention("one"); core.SetDocumentLibraryAccess("one", "stable.txt", false); var revokedState = State(root);
        Check("stale-rollback-plan-after-revocation-is-rejected", Reject(() => core.RollbackDocumentLibraryRetention("one", applied.Operation, oldUndo.RollbackPlanId!, true)) && State(root) == revokedState);
        var undo = core.PlanDocumentLibraryRetention("one"); Check("rollback-preview-after-new-revocation", undo.RollbackPlanId is not null);
        var restored = core.RollbackDocumentLibraryRetention("one", applied.Operation, undo.RollbackPlanId!, true);
        Check("rollback-does-not-resurrect-access-or-rewrite-state", restored.State == "RolledBack" && State(root) == revokedState && !Opens(core, cite) && Opens(core, control) && Index(root).Digest == before.Digest);
        Check("rollback-replay-is-idempotent", core.RollbackDocumentLibraryRetention("one", applied.Operation, undo.RollbackPlanId!, true).Replayed);
        Check("old-apply-is-not-reapplied-after-rollback", Reject(() => core.ApplyDocumentLibraryRetention("one", plan.PlanId, 1, true)));

        foreach (var phase in new[] { "BackupVerified", "BeforeIndexCommit", "AfterIndexCommit" })
        {
            var interrupted = Path.Combine(output, phase); var c = await Seed(interrupted); var expected = Index(interrupted); var expectedState = State(interrupted); var expectedPlan = c.PlanDocumentLibraryRetention("one").PlanId; var sensitiveCite = Cite(c, "tokenstable");
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var watcher = new FileSystemWatcher(interrupted, "ready.json") { EnableRaisingEvents = true }; watcher.Created += (_, _) => ready.TrySetResult(); watcher.Renamed += (_, _) => ready.TrySetResult();
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { Assembly.GetExecutingAssembly().Location, "retention-action-child", interrupted, phase }) psi.ArgumentList.Add(a);
            using var child = Process.Start(psi)!;
            try { if (File.Exists(Path.Combine(interrupted, "ready.json"))) ready.TrySetResult(); await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)); Check(phase + "-other-process-excluded", Reject(() => c.ApplyDocumentLibraryRetention("one", expectedPlan, 1, true))); }
            finally { if (!child.HasExited) child.Kill(); await child.WaitForExitAsync(); }
            var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(interrupted, "ready.json"))).RootElement;
            var key = data.GetProperty("plan").GetString()!; var fresh = new Workspace(Path.Combine(interrupted, "state"));
            Check(phase + "-child-closed-and-workspace-unchanged", child.HasExited && State(interrupted) == expectedState);
            if (phase != "AfterIndexCommit") Check(phase + "-no-partial-publication-or-false-receipt", Index(interrupted).Digest == expected.Digest && fresh.PlanDocumentLibraryRetention("one").LastOperation is null);
            if (phase == "AfterIndexCommit") fresh.SetDocumentLibraryAccess("one", "stable.txt", false);
            var beforeReplay = State(interrupted);
            var result = fresh.ApplyDocumentLibraryRetention("one", key, 1, true);
            Check(phase + "-explicit-recovery-succeeds-once", result.State == "Applied" && result.Replayed == (phase == "AfterIndexCommit") && Index(interrupted).Publications.Count == 1);
            Check(phase + "-replay-preserves-current-state-and-access", State(interrupted) == beforeReplay && (phase != "AfterIndexCommit" || !Opens(fresh, sensitiveCite)));
            Integrity(interrupted);
        }

        foreach (var phase in new[] { "BeforeRollbackCommit", "AfterRollbackCommit" })
        {
            var interrupted = Path.Combine(output, phase); var c = await Seed(interrupted); var beforeRollback = Index(interrupted);
            var planToApply = c.PlanDocumentLibraryRetention("one"); var appliedBeforeCrash = c.ApplyDocumentLibraryRetention("one", planToApply.PlanId, 1, true);
            var sensitive = Cite(c, "tokenstable"); c.SetDocumentLibraryAccess("one", "stable.txt", false); var revoked = State(interrupted);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var watcher = new FileSystemWatcher(interrupted, "ready.json") { EnableRaisingEvents = true }; watcher.Created += (_, _) => ready.TrySetResult(); watcher.Renamed += (_, _) => ready.TrySetResult();
            var psi = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { Assembly.GetExecutingAssembly().Location, "retention-action-child", interrupted, phase }) psi.ArgumentList.Add(a);
            using var child = Process.Start(psi)!;
            try { if (File.Exists(Path.Combine(interrupted, "ready.json"))) ready.TrySetResult(); await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
            finally { if (!child.HasExited) child.Kill(); await child.WaitForExitAsync(); }
            await WaitLibraryLockRelease(interrupted);
            var fresh = new Workspace(Path.Combine(interrupted, "state")); var recovered = fresh.PlanDocumentLibraryRetention("one");
            Check(phase + "-atomic-state-after-child-termination", child.HasExited && State(interrupted) == revoked
                && recovered.LastOperation!.State == (phase == "BeforeRollbackCommit" ? "Applied" : "RolledBack")
                && Index(interrupted).Publications.Count == (phase == "BeforeRollbackCommit" ? 1 : 2));
            var result = fresh.RollbackDocumentLibraryRetention("one", appliedBeforeCrash.Operation, recovered.RollbackPlanId ?? new string('0', 64), true);
            Check(phase + "-fresh-recovery-preserves-revocation", result.State == "RolledBack"
                && result.Replayed == (phase == "AfterRollbackCommit") && Index(interrupted).Digest == beforeRollback.Digest
                && State(interrupted) == revoked && !Opens(fresh, sensitive));
            Integrity(interrupted);
        }

        var concurrent = Path.Combine(output, "concurrent"); var owner = await Seed(concurrent); var review = owner.PlanDocumentLibraryRetention("one");
        using var atBackup = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        owner.RetentionActionCheckpoint = p => { if (p == "BackupVerified") { atBackup.Set(); if (!release.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException(); } };
        var competitor = new Workspace(Path.Combine(concurrent, "state"));
        var writing = Task.Run(() => owner.ApplyDocumentLibraryRetention("one", review.PlanId, 1, true));
        try { Check("first-producer-reaches-backup-barrier", atBackup.Wait(TimeSpan.FromSeconds(10))); Check("second-producer-is-excluded", Reject(() => competitor.ApplyDocumentLibraryRetention("one", review.PlanId, 1, true))); Check("migration-is-excluded-during-retention", Reject(() => competitor.PreviewDocumentLibraryMigration("one"))); Check("publication-is-excluded-during-retention", Reject(() => competitor.SyncDocumentLibraryAsync("one", Path.Combine(concurrent, "input-one"), new Constant("fixture-1")).GetAwaiter().GetResult())); }
        finally { release.Set(); }
        var completed = await writing; Check("concurrency-leaves-one-sealed-operation", completed.State == "Applied" && Index(concurrent).Publications.Count == 1);
        var final = owner.PlanDocumentLibraryRetention("one"); var backupFile = Path.Combine(concurrent, "state/document-library/retention", completed.Operation + ".sqlite");
        var bytes = File.ReadAllBytes(backupFile); File.WriteAllBytes(backupFile, [1, 2, 3]);
        try { Check("corrupt-backup-blocks-rollback-without-state-change", Reject(() => owner.RollbackDocumentLibraryRetention("one", completed.Operation, final.RollbackPlanId!, true)) && Index(concurrent).Publications.Count == 1); }
        finally { File.WriteAllBytes(backupFile, bytes); }
        var cancelledRoot = Path.Combine(output, "cancelled"); var cancellationCore = await Seed(cancelledRoot); var cancellationPlan = cancellationCore.PlanDocumentLibraryRetention("one"); var cancellationIndex = Index(cancelledRoot).Digest;
        using (var cancel = new CancellationTokenSource())
        {
            cancellationCore.RetentionActionCheckpoint = p => { if (p == "BeforeIndexCommit") cancel.Cancel(); };
            Check("cancellation-rolls-back-metadata-and-receipt", Reject(() => cancellationCore.ApplyDocumentLibraryRetention("one", cancellationPlan.PlanId, 1, true, cancel.Token)) && Index(cancelledRoot).Digest == cancellationIndex && cancellationCore.PlanDocumentLibraryRetention("one").LastOperation is null);
        }
        var unknownRoot = Path.Combine(output, "unknown-proof"); var unknown = await Seed(unknownRoot); var unknownPlan = unknown.PlanDocumentLibraryRetention("one");
        var proof = Directory.GetFiles(Path.Combine(unknownRoot, "state/document-library/publication-proofs"), "*.json").Single(); File.Move(proof, proof + ".held");
        try { Check("unclassified-historical-reference-blocks-its-removal", !unknown.PlanDocumentLibraryRetention("one").CanApply && Reject(() => unknown.ApplyDocumentLibraryRetention("one", unknownPlan.PlanId, 1, true))); }
        finally { File.Move(proof + ".held", proof); }
        var marker = Path.Combine(unknownRoot, "state/portable-code-bindings.json"); File.WriteAllText(marker, "synthetic read-only marker");
        try { Check("recovered-read-only-marker-rejects-before-index-write", Reject(() => unknown.ApplyDocumentLibraryRetention("one", unknownPlan.PlanId, 1, true))); }
        finally { File.Delete(marker); }
        var corruptRoot = Path.Combine(output, "fts-inconsistent"); var corrupt = await Seed(corruptRoot); var corruptPlan = corrupt.PlanDocumentLibraryRetention("one");
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = IndexPath(corruptRoot), Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString()))
        { c.Open(); using var q = c.CreateCommand(); q.CommandText = "INSERT INTO segments_fts(segments_fts,rowid,text) SELECT 'delete',seq,text FROM segments WHERE text LIKE '%tokenstable%'"; q.ExecuteNonQuery(); }
        Check("FTS-content-inconsistency-rejected-before-application", Reject(() => corrupt.ApplyDocumentLibraryRetention("one", corruptPlan.PlanId, 1, true)) && Index(corruptRoot).Publications.Count == 2 && corrupt.PlanDocumentLibraryRetention("one").LastOperation is null);
        var migrationRoot = Path.Combine(output, "migration-point"); var migrationCore = await MigrationFixture.Seed(migrationRoot); var migrationPlan = migrationCore.PreviewDocumentLibraryMigration("one"); migrationCore.ApplyDocumentLibraryMigration("one", migrationPlan.PreviewId!, true);
        var retentionWithRecovery = migrationCore.PlanDocumentLibraryRetention("one");
        Check("existing-migration-point-blocks-index-retention", !retentionWithRecovery.CanApply && retentionWithRecovery.Blockers.Any(x => x.Contains("migración/reversión")));
        var laterRoot = Path.Combine(output, "later-publication"); var later = await Seed(laterRoot); var originalPublication = later.GetDocumentLibraryStatus("one").PublishedId!; var savedCitation = Cite(later, "tokenstable");
        var revokedCitation = Cite(later, "tokencontrol");
        var retention = later.PlanDocumentLibraryRetention("one"); var retained = later.ApplyDocumentLibraryRetention("one", retention.PlanId, 1, true); var rollbackBeforePublish = later.PlanDocumentLibraryRetention("one").RollbackPlanId!;
        File.WriteAllText(Path.Combine(laterRoot, "input-one/new.txt"), "FICTICIO publicación posterior."); await later.SyncDocumentLibraryAsync("one", Path.Combine(laterRoot, "input-one"), new Constant("fixture-1"));
        var newReader = new Workspace(Path.Combine(laterRoot, "state"));
        Check("normal-later-publication-keeps-current-shared-citation", Opens(newReader, savedCitation));
        Check("old-publication-scope-is-explicitly-unavailable-not-substituted", !Opens(newReader, savedCitation, originalPublication));
        later.SetDocumentLibraryAccess("one", "control.txt", false);
        File.WriteAllText(Path.Combine(laterRoot, "input-one/after-revocation.txt"), "FICTICIO corte posterior a revocación.");
        await later.SyncDocumentLibraryAsync("one", Path.Combine(laterRoot, "input-one"), new Constant("fixture-1"));
        Check("normal-later-publication-keeps-revoked-citation-denied", !Opens(new Workspace(Path.Combine(laterRoot, "state")), revokedCitation));
        Check("later-publication-blocks-old-rollback-without-changing-state", Reject(() => newReader.RollbackDocumentLibraryRetention("one", retained.Operation, rollbackBeforePublish, true)));
        File.WriteAllText(Path.Combine(output, "result.json"), Wire.Encode(new { passed = Checks.Count, synthetic = true, metadataOnly = true, noVersionsDeleted = true, independentProcesses = true }));
        Workspace.ReleaseLibraryIndexes();
    }
}
