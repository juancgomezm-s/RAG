using System.Security.Cryptography;
using Rag.Core;

static class RetentionSuite
{
    static readonly List<object> Checks = [];
    static string Output = "";
    static void Check(string name, bool pass)
    {
        Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks));
        if (!pass) throw new Exception(name); Console.WriteLine("PASS " + name);
    }
    static string Hash(string path)
    { using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    static Dictionary<string, string> Files(string root) => Directory.EnumerateFiles(Path.Combine(root, "state"), "*", SearchOption.AllDirectories)
        .Where(p => !p.EndsWith(".lock") && !p.EndsWith("-shm"))
        .ToDictionary(p => Path.GetRelativePath(root, p), Hash, StringComparer.Ordinal);
    static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(x => b.GetValueOrDefault(x.Key) == x.Value);
    static bool Reject(Action action) { try { action(); return false; } catch (Exception e) when (e is InvalidOperationException or IOException or OperationCanceledException or KeyNotFoundException) { return true; } }
    internal static async Task<Workspace> Seed(string root, bool replayOlder = false)
    {
        if (Directory.Exists(root)) throw new Exception("Fresh fixture root required");
        var source = Path.Combine(root, "input-one"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "stable.txt"), "FICTICIO estable tokenestable para cita autorizada.");
        var core = new Workspace(Path.Combine(root, "state")); core.RegisterIndexedDocumentLibrary("one", source);
        foreach (var revision in replayOlder ? new[] { 1, 2, 3, 1 } : new[] { 1, 2, 3 })
        {
            File.WriteAllText(Path.Combine(source, "version.txt"), $"FICTICIO cambioversion edición {revision}.");
            // Real sealed publications with the existing interruption seam before automatic Prune.
            // Retains history as after an interrupted post-seal cleanup; no product behavior is changed.
            core.ProductPublishCheckpoint = p => { if (p == "AfterSeal") throw new IOException("synthetic-after-seal"); };
            try { await core.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant()); }
            catch (IOException e) when (e.Message == "synthetic-after-seal") { }
            finally { core.ProductPublishCheckpoint = null; }
        }
        return core;
    }
    internal static async Task Run(string output)
    {
        Output = output; if (Directory.Exists(output)) throw new Exception("Fresh output required"); Directory.CreateDirectory(output);
        var root = Path.Combine(output, "versions"); var core = await Seed(root);
        var citation = core.SearchDocumentLibraryLexical("one", new("tokenestable", DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
        var before = Files(root); var first = core.PreviewDocumentLibraryRetention("one", 1);
        File.WriteAllText(Path.Combine(output, "preview.json"), Wire.Encode(first));
        Check("metadata-inventory-has-four-versions-and-no-deletion", first.InventoryComplete && first.TotalVersions == 4 && first.Versions.Count == 4 && !first.CanApply && first.WouldRemove == 0 && first.ReclaimableBytes == 0);
        Check("older-published-versions-outside-policy-are-protected", first.Versions.Count(x => x.OutsidePolicy == true) == 2 && first.Versions.All(x => x.Decision == "Keep" && x.Reasons.Any(y => y.Contains("publicación"))));
        Check("active-manifest-versions-protected", first.Versions.Count(x => x.Reasons.Contains("Publicación activa.")) == 2);
        Check("preview-does-not-change-any-persistent-bytes", Same(before, Files(root)));
        Check("repeated-preview-is-stable", core.PreviewDocumentLibraryRetention("one", 1).PreviewId == first.PreviewId);
        Check("changing-policy-changes-preview-not-access", core.PreviewDocumentLibraryRetention("one", 3) is var expanded && expanded.PreviewId != first.PreviewId && expanded.Versions.All(x => x.OutsidePolicy == false));
        Check("current-authorized-citation-still-opens", core.ResolveDocumentLibraryCitation("one", citation).Segment.Text.Contains("tokenestable"));
        Check("invalid-policy-and-unknown-library-rejected", Reject(() => core.PreviewDocumentLibraryRetention("one", 0)) && Reject(() => core.PreviewDocumentLibraryRetention("one", 21)) && Reject(() => core.PreviewDocumentLibraryRetention("other", 1)));
        using (var cancelled = new CancellationTokenSource()) { cancelled.Cancel(); Check("cancelled-preview-preserves-state", Reject(() => core.PreviewDocumentLibraryRetention("one", cancellation: cancelled.Token)) && Same(before, Files(root))); }
        using (var locked = new FileStream(Path.Combine(root, "state/document-library/sync.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Check("competing-sync-rejects-preview-without-partial-success", Reject(() => core.PreviewDocumentLibraryRetention("one")));
            Check("prior-query-remains-available-during-sync-contention", core.SearchDocumentLibraryLexical("one", new("tokenestable", DocumentHybridMode.Lexical)).Search!.Hits.Count == 1);
        }
        Check("fresh-workspace-keeps-same-preview", new Workspace(Path.Combine(root, "state")).PreviewDocumentLibraryRetention("one").PreviewId == first.PreviewId);
        var proofFile = Directory.GetFiles(Path.Combine(root, "state/document-library/publication-proofs"), "*.json").First();
        File.Move(proofFile, proofFile + ".held");
        try
        {
            var missingProof = core.PreviewDocumentLibraryRetention("one");
            Check("missing-history-does-not-group-versions-by-filename", missingProof.Versions.Any(x => x.Path == "version.txt" && x.Resource is null && x.OutsidePolicy is null && x.Decision == "Keep") && missingProof.Warnings.Any(x => x.Contains("comprobante histórico")));
        }
        finally { File.Move(proofFile + ".held", proofFile); }
        var old = first.PreviewId; core.SetDocumentLibraryAccess("one", "stable.txt", false);
        var revoked = core.PreviewDocumentLibraryRetention("one");
        Check("revocation-changes-preview-and-never-grants-access", revoked.PreviewId != old && Reject(() => core.ResolveDocumentLibraryCitation("one", citation)) && revoked.Versions.All(x => x.Decision == "Keep"));
        var source = Path.Combine(root, "input-one"); File.WriteAllText(Path.Combine(source, "pending-a.txt"), "FICTICIO pendiente a."); File.WriteAllText(Path.Combine(source, "pending-b.txt"), "FICTICIO pendiente b.");
        var blocked = await core.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant(), maxDocuments: 1);
        Check("new-paths-with-revocations-remain-blocked", blocked.Outcome == LibrarySyncOutcome.Blocked);
        var pendingRoot = Path.Combine(output, "pending"); var pendingCore = await Seed(pendingRoot);
        var pendingSource = Path.Combine(pendingRoot, "input-one");
        File.WriteAllText(Path.Combine(pendingSource, "pending-a.txt"), "FICTICIO pendiente a."); File.WriteAllText(Path.Combine(pendingSource, "pending-b.txt"), "FICTICIO pendiente b.");
        await pendingCore.SyncDocumentLibraryAsync("one", pendingSource, new MigrationFixture.Constant(), maxDocuments: 1);
        var pending = pendingCore.PreviewDocumentLibraryRetention("one");
        Check("pending-checkpoint-is-protected", pending.Pending is not null && pending.Versions.Any(x => x.Reasons.Contains("Manifiesto pendiente.") && x.LastPublicationCreated is null && x.OutsidePolicy is null));
        Check("unpublished-version-remains-unclassified-and-kept", pending.Versions.Where(x => x.LastPublicationCreated is null).All(x => x.Decision == "Keep" && x.Reasons.Any(r => r.Contains("no clasificadas"))));
        var large = Path.Combine(output, "bounded"); var manySource = Path.Combine(large, "input-one"); Directory.CreateDirectory(manySource);
        for (var i = 0; i < 201; i++) File.WriteAllText(Path.Combine(manySource, $"own-{i:000}.txt"), $"FICTICIO control acotado {i}.");
        var many = new Workspace(Path.Combine(large, "state")); many.RegisterIndexedDocumentLibrary("one", manySource); await many.SyncDocumentLibraryAsync("one", manySource, new MigrationFixture.Constant(), maxDocuments: 250);
        var limited = many.PreviewDocumentLibraryRetention("one");
        Check("bounded-inventory-does-not-classify-unseen-versions", limited.TotalVersions == 201 && limited.Versions.Count == 200 && !limited.InventoryComplete && limited.Versions.All(x => x.OutsidePolicy is null) && limited.WouldRemove == 0);
        var migration = Path.Combine(output, "recovery"); var migrated = await MigrationFixture.Seed(migration);
        var plan = migrated.PreviewDocumentLibraryMigration("one"); migrated.ApplyDocumentLibraryMigration("one", plan.PreviewId!, true);
        var receipt = MigrationFixture.Library(migrated).IndexMigration!;
        var backup = Path.Combine(migration, "state/document-library/migrations", receipt.Id.ToString("N") + ".json");
        var backupHash = Hash(backup); var preserved = Files(migration); var protectedPlan = migrated.PreviewDocumentLibraryRetention("one");
        Check("migration-point-and-dependencies-verified-and-retained", protectedPlan.RecoveryPoint == "VerifiedRetained" && protectedPlan.Versions.All(x => x.Reasons.Any(r => r.Contains("migración/reversión")))) ;
        Check("migration-originals-and-backup-bytes-unchanged", Same(preserved, Files(migration)) && Hash(backup) == backupHash);
        File.Move(backup, backup + ".held");
        try { Check("missing-recovery-point-keeps-everything-with-warning", migrated.PreviewDocumentLibraryRetention("one") is { RecoveryPoint: "UnverifiedRetained", CanApply: false, WouldRemove: 0 } missing && missing.Warnings.Any(x => x.Contains("punto de migración"))); }
        finally { File.Move(backup + ".held", backup); }
        var rollback = migrated.PreviewDocumentLibraryMigration("one", true); migrated.ApplyDocumentLibraryMigration("one", rollback.PreviewId!, true, true);
        Check("existing-rollback-still-operates-after-preview", !migrated.IsIndexedDocumentLibrary("one"));
        var legacy = migrated.PreviewDocumentLibraryRetention("one");
        Check("legacy-preview-is-honestly-unclassified", legacy.TotalVersions is null && !legacy.InventoryComplete && legacy.Versions.Count == 0 && !legacy.CanApply);
        File.WriteAllText(Path.Combine(source, "unknown.txt"), "FICTICIO dependencia externa no administrada.");
        var unknown = Path.Combine(root, "state/document-library/migrations"); Directory.CreateDirectory(unknown); File.WriteAllText(Path.Combine(unknown, "unclassified.json"), "{\"synthetic\":true}");
        var unclassified = Hash(Path.Combine(unknown, "unclassified.json")); var unregistered = core.PreviewDocumentLibraryRetention("one");
        Check("unregistered-recovery-does-not-mean-no-backups", unregistered.RecoveryPoint == "Unregistered" && unregistered.Protections.Any(x => x.Contains("No se buscan respaldos externos")) && Hash(Path.Combine(unknown, "unclassified.json")) == unclassified);
        var replay = await Seed(Path.Combine(output, "active-replay"), replayOlder: true);
        var replayPlan = replay.PreviewDocumentLibraryRetention("one", 1);
        Check("reused-older-publication-is-active-and-inside-policy", replayPlan.Versions.Where(x => x.Reasons.Contains("Publicación activa.")).All(x => x.OutsidePolicy == false) && replayPlan.Versions.Count(x => x.OutsidePolicy == true) == 2);
        File.WriteAllText(Path.Combine(output, "result.json"), Wire.Encode(new { passed = Checks.Count, synthetic = true, deletionImplemented = false }));
        Workspace.ReleaseLibraryIndexes();
    }
}
