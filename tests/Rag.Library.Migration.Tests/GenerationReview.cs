using Rag.Core;

static class GenerationReviewSuite
{
    static readonly List<object> Checks = []; static string Output = "";
    static void Check(string name, bool pass) { Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
    static bool Reject(Action action) { try { action(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException) { return true; } }
    static string Tree(string root) => Wire.Hash(Wire.Encode(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => new { path = Path.GetRelativePath(root, f), sha = LibraryIndexStore.GenerationFileSha(f) }).ToList()));
    internal static async Task Run(string output)
    {
        if (Directory.Exists(output)) throw new Exception("Fresh synthetic output required"); Directory.CreateDirectory(output); Output = output;
        var core = await GenerationSuite.Seed(output); var state = Path.Combine(output, "state");
        var before = Tree(state); var initial = core.ReviewDocumentLibraryGenerations("one");
        Check("review-does-not-change-state-index-or-WAL-files", Tree(state) == before);
        Check("original-selected-and-no-retirement-claim", initial.Artifacts.Any(x => x.Kind == "Index" && x.Classification == "Active") && !initial.CanRetire && initial.Artifacts.All(x => !x.CanRetire) && initial.MovedBytes == 0 && initial.NetReclaimedBytes == 0);
        Check("incomplete-reader-and-history-registries-explicit", !initial.ReaderRegistryComplete && !initial.HistoryRegistryComplete && initial.RegisteredOperations == 0);
        Check("same-review-can-be-revalidated-without-mutation", core.ReviewDocumentLibraryGenerations("one", initial.ReviewId).ReviewId == initial.ReviewId && Tree(state) == before);
        core.SetDocumentLibraryAccess("one", "record.txt", true);
        Check("revision-change-invalidates-saved-review", Reject(() => core.ReviewDocumentLibraryGenerations("one", initial.ReviewId)));
        var folder = Path.Combine(state, "document-library/index/one.generations"); Directory.CreateDirectory(folder);
        var unknown = Path.Combine(folder, "private-unrecognized.fixture"); File.WriteAllText(unknown, "FICTICIO artefacto sin procedencia");
        File.WriteAllText(Path.Combine(folder, "original"), "FICTICIO homónimo del identificador lógico");
        var orphan = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".sqlite"); File.WriteAllBytes(orphan, [1, 2, 3]);
        var unclassified = core.ReviewDocumentLibraryGenerations("one"); before = Tree(state);
        Check("orphan-and-unknown-names-never-authorize-retirement", unclassified.Artifacts.Count(x => x.Kind == "Unclassified" && x.Classification == "Unclassified") == 3 && unclassified.Artifacts.All(x => !x.CanRetire) && !Wire.Encode(unclassified).Contains("private-unrecognized") && !Wire.Encode(unclassified).Contains(Path.GetFullPath(output)));
        File.AppendAllText(unknown, "."); Check("artifact-change-invalidates-saved-review", Reject(() => core.ReviewDocumentLibraryGenerations("one", unclassified.ReviewId)));
        var plan = core.PlanDocumentLibraryGeneration("one");
        core.LibraryGenerationCheckpoint = phase => { if (phase == "CandidateVerified") Check("review-during-promotion-fails-closed-with-no-false-empty-inventory", Reject(() => new Workspace(state).ReviewDocumentLibraryGenerations("one"))); };
        var first = core.ApplyDocumentLibraryGeneration("one", plan.PlanId!, true); core.LibraryGenerationCheckpoint = null;
        var fresh = new Workspace(state); var promoted = fresh.ReviewDocumentLibraryGenerations("one"); before = Tree(state);
        Check("promotion-record-durable-on-restart", promoted.RegisteredOperations == 1 && MigrationFixture.Library(fresh).IndexGenerationJournal![0] == first);
        Check("active-rollback-target-and-backup-are-distinguished", promoted.Artifacts.Any(x => x.Classification == "Active" && x.Generation == first.Generation && x.Kind == "Index") && promoted.Artifacts.Count(x => x.Classification == "RecoveryDependency" && x.Kind is "Index" or "Backup") == 2);
        Check("review-keeps-snapshot-and-candidate-bytes-separate-from-moved-and-net", promoted.CandidateBytes == first.CandidateBytes && promoted.MovedBytes == 0 && promoted.NetReclaimedBytes == 0 && promoted.Artifacts.Single(x => x.Kind == "Backup").Bytes == first.SnapshotBytes);
        _ = Workspace.OpenReadOnly(state).ReviewDocumentLibraryGenerations("one"); Check("review-readonly-workspace-does-not-write", Tree(state) == before);
        var undo = fresh.PlanDocumentLibraryGeneration("one"); fresh.RollbackDocumentLibraryGeneration("one", first.Operation, undo.RollbackPlanId!, true);
        Check("rollback-updates-same-record-without-dropping-provenance", MigrationFixture.Library(fresh).IndexGenerationJournal is [{ State: "RolledBack" }] && fresh.ReviewDocumentLibraryGenerations("one").RegisteredOperations == 1);
        // Own fixture: emulate a valid state produced before the journal existed.
        MigrationFixture.Store(fresh).Update(s => s.DocumentLibraries!["one"] = s.DocumentLibraries["one"] with { IndexGenerationJournal = null });
        var legacy = fresh.ReviewDocumentLibraryGenerations("one");
        Check("pre-journal-receipt-is-protected-without-inventing-history", legacy.RegisteredOperations == 0 && !legacy.HistoryRegistryComplete && legacy.Artifacts.Any(x => x.Generation == first.Generation && x.Classification == "RegisteredRetained"));
        var nextPlan = fresh.PlanDocumentLibraryGeneration("one"); var second = fresh.ApplyDocumentLibraryGeneration("one", nextPlan.PlanId!, true);
        var twice = new Workspace(state).ReviewDocumentLibraryGenerations("one");
        Check("next-promotion-keeps-prior-provenance-and-unknown-references", twice.RegisteredOperations == 2 && twice.Artifacts.Any(x => x.Generation == first.Generation && x.Classification == "RegisteredRetained") && twice.Artifacts.Where(x => x.Generation == first.Generation).All(x => !x.CanRetire));
        var registered = MigrationFixture.Library(fresh);
        Check("duplicate-provenance-record-rejected", Reject(() => Workspace.ValidateLibraryGeneration(registered with { IndexGenerationJournal = [first, first] })));
        Check("registry-disagreeing-with-latest-receipt-rejected", Reject(() => Workspace.ValidateLibraryGeneration(registered with { IndexGenerationJournal = [first] })));
        Workspace.ValidateLibraryGeneration(registered with { IndexGenerationJournal = null });
        Check("pre-journal-state-remains-compatible-without-inventing-complete-history", !twice.HistoryRegistryComplete);
        var library = MigrationFixture.Library(fresh); var publication = library.Published!.Manifest.Id;
        using var index = LibraryIndexStore.OpenReadOnly(Path.Combine(folder, second.Generation + ".sqlite"), pooling: false); var past = index.RetentionState().Publications.Single(x => x.Id != publication); var bundle = index.ReadVersions([past.Members.Single()])[past.Members.Single()]; var evidence = bundle.Result.Resources.Single().Segments.Single().EvidenceId;
        Check("historical-citation-opens-before-review", fresh.ResolveDocumentLibraryCitation("one", evidence, default, past.Id).Segment.Text.Contains("ZX30"));
        _ = fresh.ReviewDocumentLibraryGenerations("one"); fresh.SetDocumentLibraryAccess("one", "record.txt", false);
        Check("review-cannot-resurrect-revoked-history", Reject(() => new Workspace(state).ResolveDocumentLibraryCitation("one", evidence, default, past.Id)) && Reject(() => fresh.ReviewDocumentLibraryGenerations("one", twice.ReviewId)));
        using (var cancel = new CancellationTokenSource()) { cancel.Cancel(); Check("cancelled-review-keeps-all-artifacts", RejectCancelled(() => fresh.ReviewDocumentLibraryGenerations("one", ct: cancel.Token)) && File.Exists(orphan) && File.Exists(unknown)); }
        File.WriteAllText(Path.Combine(output, "result.json"), Wire.Encode(new { passed = Checks.Count, synthetic = true, readOnlyReview = true, retirementSupported = false, journalDurable = true })); Workspace.ReleaseLibraryIndexes();
    }
    static bool RejectCancelled(Action action) { try { action(); return false; } catch (OperationCanceledException) { return true; } }
}
