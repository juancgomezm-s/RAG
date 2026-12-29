using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;

static class GenerationSuite
{
    static readonly List<object> Checks = []; static string Output = "";
    static void Check(string name, bool pass) { Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
    static bool Reject(Action action) { try { action(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException or SqliteException or OperationCanceledException) { return true; } }
    static string Index(string root) => Path.Combine(root, "state/document-library/index/one.sqlite");
    static string Generation(string root, string id) => Path.Combine(root, "state/document-library/index/one.generations", id + ".sqlite");
    internal static async Task<Workspace> Seed(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "input-one")); var file = Path.Combine(root, "input-one/record.txt");
        var core = new Workspace(Path.Combine(root, "state")); core.RegisterIndexedDocumentLibrary("one", Path.Combine(root, "input-one"));
        File.WriteAllText(file, "FICTICIO historico rojo ZX30."); await core.SyncDocumentLibraryAsync("one", Path.Combine(root, "input-one"), new MigrationFixture.Constant());
        File.WriteAllText(file, "FICTICIO actual azul ZX45."); await core.SyncDocumentLibraryAsync("one", Path.Combine(root, "input-one"), new MigrationFixture.Constant());
        CompactionSuite.Fragment(root); return core;
    }
    // Paths of the index stores this process keeps open for a fixture.
    static List<string> OpenIndexes(string root) => ((System.Collections.IDictionary)typeof(Workspace).GetField("LibraryIndexStores", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!)
        .Keys.Cast<string>().Where(key => key.Contains(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
    static bool Opens(Workspace core, string evidence, string publication)
    { try { return core.ResolveDocumentLibraryCitation("one", evidence, default, publication).Segment.Text.Length > 0; } catch (InvalidOperationException) { return false; } }
    internal static void Child(string root, string phase)
    {
        if (phase == "Writer")
        {
            var blocked = false; using var c = CompactionSuite.Open(Index(root), true); using var q = c.CreateCommand(); q.CommandText = "PRAGMA busy_timeout=250"; q.ExecuteNonQuery();
            try { using var tx = c.BeginTransaction(deferred: false); } catch (SqliteException e) when (e.SqliteErrorCode is 5 or 6) { blocked = true; }
            File.WriteAllText(Path.Combine(root, "writer.json"), Wire.Encode(new { pid = Environment.ProcessId, blocked })); return;
        }
        var core = new Workspace(Path.Combine(root, "state")); var plan = core.PlanDocumentLibraryGeneration("one");
        core.LibraryGenerationCheckpoint = point =>
        {
            if (point != phase) return;
            File.WriteAllText(Path.Combine(root, "ready.tmp"), Wire.Encode(new { pid = Environment.ProcessId, phase, plan = plan.PlanId })); File.Move(Path.Combine(root, "ready.tmp"), Path.Combine(root, "ready.json"));
            using var wait = new ManualResetEventSlim(); if (!wait.Wait(TimeSpan.FromSeconds(30))) throw new TimeoutException();
        };
        core.ApplyDocumentLibraryGeneration("one", plan.PlanId!, true);
    }
    static Process Spawn(string root, string phase)
    {
        var p = new ProcessStartInfo("dotnet") { UseShellExecute = false, CreateNoWindow = true }; foreach (var a in new[] { Assembly.GetExecutingAssembly().Location, "generation-child", root, phase }) p.ArgumentList.Add(a); return Process.Start(p)!;
    }
    internal static async Task Run(string output)
    {
        if (Directory.Exists(output)) throw new Exception("Fresh output required"); Directory.CreateDirectory(output); Output = output;
        var root = Path.Combine(output, "success"); var core = await Seed(root); var before = MigrationFixture.Library(core);
        var historical = before.Published!.Manifest; // Save the source and evidence of the first version from its proof.
        using var original = LibraryIndexStore.OpenReadOnly(Index(root), pooling: false);
        var oldPub = original.RetentionState().Publications.Single(p => p.Id != historical.Id).Id;
        var oldVersion = original.RetentionState().Publications.Single(p => p.Id == oldPub).Members.Single();
        var bundle = original.ReadVersions([oldVersion])[oldVersion]; var evidence = bundle.Result.Resources.Single().Segments.Single().EvidenceId;
        var initial = core.PlanDocumentLibraryGeneration("one");
        Check("plan-binds-state-generation-and-full-index", initial.CanApply && initial.Generation is null && initial.Metrics!.ReusablePages > 0);
        Check("separate-confirmation-required", Reject(() => core.ApplyDocumentLibraryGeneration("one", initial.PlanId!, false)));
        core.SetDocumentLibraryAccess("one", "record.txt", true);
        Check("stale-plan-rejected", Reject(() => core.ApplyDocumentLibraryGeneration("one", initial.PlanId!, true)));
        var plan = core.PlanDocumentLibraryGeneration("one");
        using var reader = CompactionSuite.Open(Index(root)); using var read = reader.BeginTransaction(deferred: true); using var query = reader.CreateCommand(); query.Transaction = read;
        query.CommandText = "SELECT text FROM segments WHERE evidence_id=$id"; query.Parameters.AddWithValue("$id", evidence); var pinned = (string)query.ExecuteScalar()!;
        var competitor = new Workspace(Path.Combine(root, "state")); var writersChecked = false;
        core.LibraryGenerationCheckpoint = phase =>
        {
            if (phase != "CandidateVerified") return;
            Check("cooperative-publisher-is-excluded", Reject(() => competitor.SyncDocumentLibraryAsync("one", Path.Combine(root, "input-one"), new MigrationFixture.Constant()).GetAwaiter().GetResult()));
            using var writer = Spawn(root, "Writer"); if (!writer.WaitForExit(5000)) { writer.Kill(); writer.WaitForExit(); throw new Exception("Writer timeout"); }
            Check("native-writer-in-independent-process-is-fenced", JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "writer.json"))).RootElement.GetProperty("blocked").GetBoolean()); writersChecked = true;
        };
        var result = core.ApplyDocumentLibraryGeneration("one", plan.PlanId!, true); core.LibraryGenerationCheckpoint = null;
        Check("promotion-is-one-durable-state-update", writersChecked && MigrationFixture.Library(core).IndexGeneration == result.Generation && MigrationFixture.Library(core).Storage == "sqlite-index-generation/2");
        var selectedFile = Generation(root, result.Generation); File.Move(selectedFile, selectedFile + ".held");
        try { Check("missing-selected-generation-does-not-fall-back-or-create-index", Reject(() => core.SearchDocumentLibraryLexical("one", new("ZX45", DocumentHybridMode.Lexical))) && !File.Exists(selectedFile)); }
        finally { File.Move(selectedFile + ".held", selectedFile); }
        Check("active-file-smaller-but-old-and-backup-retained", result.ActiveFileDeltaBytes > 0 && result.NetReclaimedBytes == 0 && result.PreparedObservedBytes > result.BeforeObservedBytes && File.Exists(Index(root)) && File.Exists(Generation(root, result.Generation) + ".before.sqlite"));
        Check("concurrent-native-reader-keeps-exact-old-version", (string)query.ExecuteScalar()! == pinned && pinned.Contains("ZX30"));
        var fresh = new Workspace(Path.Combine(root, "state"));
        Check("fresh-and-existing-workspaces-read-exact-history-on-new-generation", Opens(fresh, evidence, oldPub) && Opens(core, evidence, oldPub));
        Check("superseded-index-and-its-vectors-are-released", OpenIndexes(root) is [var only] && only.EndsWith(result.Generation + ".sqlite", StringComparison.OrdinalIgnoreCase));
        Check("read-only-reader-selects-new-generation", Opens(Workspace.OpenReadOnly(Path.Combine(root, "state")), evidence, oldPub));
        Check("read-only-host-cannot-promote", Reject(() => Workspace.OpenReadOnly(Path.Combine(root, "state")).ApplyDocumentLibraryGeneration("one", plan.PlanId!, true)));
        Check("current-query-does-not-switch-to-old-version", fresh.SearchDocumentLibraryLexical("one", new("ZX45", DocumentHybridMode.Lexical)).Search!.Hits.Count == 1 && fresh.SearchDocumentLibraryLexical("one", new("ZX30", DocumentHybridMode.Lexical)).Search!.Hits.Count == 0);
        Check("replay-does-not-build-another-generation", fresh.ApplyDocumentLibraryGeneration("one", plan.PlanId!, true).Operation == result.Operation);
        var backup = Generation(root, result.Generation) + ".before.sqlite"; File.Move(backup, backup + ".held");
        try { Check("missing-backup-disables-rollback-with-active-data-kept", fresh.PlanDocumentLibraryGeneration("one").RollbackPlanId is null && Opens(fresh, evidence, oldPub)); }
        finally { File.Move(backup + ".held", backup); }
        var undo = fresh.PlanDocumentLibraryGeneration("one"); fresh.SetDocumentLibraryAccess("one", "record.txt", false);
        Check("revocation-denies-history-and-stale-rollback", !Opens(fresh, evidence, oldPub) && Reject(() => fresh.RollbackDocumentLibraryGeneration("one", result.Operation, undo.RollbackPlanId!, true)));
        var revised = fresh.PlanDocumentLibraryGeneration("one"); fresh.RollbackDocumentLibraryGeneration("one", result.Operation, revised.RollbackPlanId!, true);
        Check("rollback-changes-pointer-with-current-ACL", MigrationFixture.Library(fresh).IndexGeneration is null && !Opens(new Workspace(Path.Combine(root, "state")), evidence, oldPub));
        Check("rollback-replay-does-not-change-access", fresh.RollbackDocumentLibraryGeneration("one", result.Operation, revised.RollbackPlanId!, true).State == "RolledBack");
        foreach (var phase in new[] { "CandidateVerified", "AfterPromotion" })
        {
            var interrupted = Path.Combine(output, phase); var c = await Seed(interrupted); var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var watcher = new FileSystemWatcher(interrupted, "ready.json") { EnableRaisingEvents = true }; watcher.Created += (_, _) => ready.TrySetResult(); watcher.Renamed += (_, _) => ready.TrySetResult();
            using var child = Spawn(interrupted, phase);
            try { if (File.Exists(Path.Combine(interrupted, "ready.json"))) ready.TrySetResult(); await ready.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
            finally { if (!child.HasExited) child.Kill(); await child.WaitForExitAsync(); }
            var key = JsonDocument.Parse(File.ReadAllText(Path.Combine(interrupted, "ready.json"))).RootElement.GetProperty("plan").GetString()!;
            var restart = new Workspace(Path.Combine(interrupted, "state")); var l = MigrationFixture.Library(restart);
            Check(phase + "-restart-observes-only-committed-generation", (l.IndexGeneration is not null) == (phase == "AfterPromotion"));
            var review = restart.ReviewDocumentLibraryGenerations("one");
            Check(phase + "-review-after-interruption-keeps-unknown-or-protected-generations", !review.CanRetire && review.Artifacts.All(x => !x.CanRetire)
                && review.ActiveGeneration == l.IndexGeneration && (phase != "CandidateVerified" || review.Artifacts.Any(x => x.Classification == "Unclassified")));
            var receipt = restart.ApplyDocumentLibraryGeneration("one", key, true);
            Check(phase + "-registry-commits-with-the-pointer-once", MigrationFixture.Library(restart).IndexGenerationJournal is { Count: 1 } registry && registry[0].Operation == receipt.Operation);
            Check(phase + "-retry-recovers-with-no-false-or-duplicate-success", MigrationFixture.Library(restart).IndexGeneration == receipt.Generation && restart.SearchDocumentLibraryLexical("one", new("ZX45", DocumentHybridMode.Lexical)).Search!.Hits.Count == 1 && (phase != "AfterPromotion" || receipt.Operation == l.IndexGeneration));
        }
        var badRoot = Path.Combine(output, "incomplete"); var bad = await Seed(badRoot); var badPlan = bad.PlanDocumentLibraryGeneration("one");
        bad.LibraryGenerationCheckpoint = phase => { if (phase == "CandidateVerified") File.WriteAllBytes(Directory.GetFiles(Path.Combine(badRoot, "state/document-library/index/one.generations"), "*.sqlite").Single(f => !f.EndsWith(".before.sqlite")), [1, 2, 3]); };
        Check("incomplete-candidate-rejected-before-pointer-publication", Reject(() => bad.ApplyDocumentLibraryGeneration("one", badPlan.PlanId!, true)) && MigrationFixture.Library(bad).IndexGeneration is null);
        var boundaryRoot = Path.Combine(output, "table-boundaries"); var boundary = await Seed(boundaryRoot);
        using (var db = CompactionSuite.Open(Index(boundaryRoot), true))
        { using var q = db.CreateCommand(); q.CommandText = "CREATE TABLE own_a(value TEXT); CREATE TABLE own_b(value TEXT); INSERT INTO own_a VALUES('FICTICIO');"; q.ExecuteNonQuery(); }
        var boundaryPlan = boundary.PlanDocumentLibraryGeneration("one");
        boundary.LibraryGenerationCheckpoint = phase =>
        {
            if (phase != "CandidateVerified") return;
            var candidate = Directory.GetFiles(Path.Combine(boundaryRoot, "state/document-library/index/one.generations"), "*.sqlite").Single(f => !f.EndsWith(".before.sqlite"));
            using var db = CompactionSuite.Open(candidate, true); using var q = db.CreateCommand(); q.CommandText = "INSERT INTO own_b SELECT * FROM own_a; DELETE FROM own_a;"; q.ExecuteNonQuery();
        };
        Check("same-shaped-table-row-move-is-not-content-parity", Reject(() => boundary.ApplyDocumentLibraryGeneration("one", boundaryPlan.PlanId!, true)) && MigrationFixture.Library(boundary).IndexGeneration is null);
        var cancelledRoot = Path.Combine(output, "cancelled"); var cancelled = await Seed(cancelledRoot); var cancelledPlan = cancelled.PlanDocumentLibraryGeneration("one");
        using (var token = new CancellationTokenSource())
        {
            cancelled.LibraryGenerationCheckpoint = phase => { if (phase == "BeforePromotion") token.Cancel(); };
            Check("cancellation-before-state-promotion-keeps-original", Reject(() => cancelled.ApplyDocumentLibraryGeneration("one", cancelledPlan.PlanId!, true, token.Token)) && MigrationFixture.Library(cancelled).IndexGeneration is null);
        }
        var failedRoot = Path.Combine(output, "state-save-failed"); var failed = await Seed(failedRoot); var failedPlan = failed.PlanDocumentLibraryGeneration("one");
        MigrationFixture.Store(failed).BeforeStateReplace = _ => throw new IOException("synthetic-state-save-failed");
        Check("state-save-failure-cannot-publish-a-partial-pointer", Reject(() => failed.ApplyDocumentLibraryGeneration("one", failedPlan.PlanId!, true)) && MigrationFixture.Library(failed).IndexGeneration is null);
        MigrationFixture.Store(failed).BeforeStateReplace = null;
        var movedRoot = Path.Combine(output, "later-publication"); var moved = await Seed(movedRoot); var movedPlan = moved.PlanDocumentLibraryGeneration("one"); var promoted = moved.ApplyDocumentLibraryGeneration("one", movedPlan.PlanId!, true); var rollback = moved.PlanDocumentLibraryGeneration("one").RollbackPlanId!;
        File.WriteAllText(Path.Combine(movedRoot, "input-one/new.txt"), "FICTICIO destino nuevo tokennuevo."); await moved.SyncDocumentLibraryAsync("one", Path.Combine(movedRoot, "input-one"), new MigrationFixture.Constant());
        using (var old = LibraryIndexStore.OpenReadOnly(Index(movedRoot), pooling: false))
        using (var active = LibraryIndexStore.OpenReadOnly(Generation(movedRoot, promoted.Generation), pooling: false))
            Check("normal-publication-writes-only-selected-generation", old.RetentionState().Publications.Count == 2 && active.RetentionState().Publications.Count == 3);
        Check("later-publication-blocks-rollback-without-data-loss", Reject(() => moved.RollbackDocumentLibraryGeneration("one", promoted.Operation, rollback, true)) && moved.SearchDocumentLibraryLexical("one", new("tokennuevo", DocumentHybridMode.Lexical)).Search!.Hits.Count == 1);
        File.WriteAllText(Path.Combine(output, "result.json"), Wire.Encode(new { passed = Checks.Count, synthetic = true, generationPointer = true, physicalFilesRetained = true })); Workspace.ReleaseLibraryIndexes();
    }
}
