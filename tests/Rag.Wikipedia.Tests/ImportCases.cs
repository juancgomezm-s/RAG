using System.Reflection;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

static class ImportFixture
{
    internal static async Task<(LocalWorkbench Work, Workspace Core)> Seed(string root, bool indexed = true)
    {
        if (Directory.Exists(root)) throw new Exception("New test root required");
        var source = Path.Combine(root, "input"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "control.md"), "# Control anterior\nDocumento ficticio previo que debe conservarse.\n");
        var state = Path.Combine(root, "state"); var core = new Workspace(state);
        if (indexed) core.RegisterIndexedDocumentLibrary("wiki", source);
        await core.SyncDocumentLibraryAsync("wiki", source, new Fixture.Constant());
        var file = Path.Combine(root, "embeddings.json"); File.WriteAllText(file, Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible", "http://127.0.0.1:1", Fixture.Space.Model, Fixture.Space.Revision, 2, VerifyModel: false)));
        var work = new LocalWorkbench(state, null, file, null, "wiki", true, source, null, null);
        typeof(LocalWorkbench).GetField("_embeddings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(work,
            new DocumentEmbeddingConfiguration(Fixture.Space, 1, () => new Fixture.Constant(), () => new("synthetic", Fixture.Space.Model, new string('a', 64), "Synthetic")));
        work.EnsureProductSourceRegistered(default);
        return (work, (Workspace)typeof(LocalWorkbench).GetField("_workspace", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(work)!);
    }
    internal static List<WikipediaUploadFile> Files(string packageRoot)
    {
        var packageBytes = File.ReadAllBytes(Path.Combine(packageRoot, "package.json"));
        var package = Wire.Decode<WikipediaCapturePackage>(WikipediaOffline.Utf8.GetString(packageBytes));
        var names = new HashSet<string>(StringComparer.Ordinal) { "package.json" };
        foreach (var article in package.Articles) { names.Add(article.File); foreach (var f in article.Figures ?? []) { names.Add(f.File); names.Add(f.CommonsCaptureFile!); } }
        return names.Select(n => new WikipediaUploadFile(n, File.ReadAllBytes(WikipediaOffline.Child(packageRoot, n)))).ToList();
    }
    internal static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Wire.Json);
    internal static async Task<LibraryProductPublishJob> Wait(Workspace core)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(30))
        {
            var job = core.ReadDocumentLibraryPublishJob("wiki");
            if (job is not null && job.State != "Running" && !core.DocumentLibraryPublishIsRunning("wiki")) return job;
            await Task.Delay(20);
        }
        throw new Exception("Bounded publication did not finish");
    }
}

static class ImportCases
{
    internal static async Task Run(string root)
    {
        if (Directory.Exists(root)) throw new Exception("New output required");
        var rows = new List<object>(); var failed = 0;
        void Check(string name, bool pass) { rows.Add(new { name, pass }); if (!pass) failed++; Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}"); }
        void Reject(string name, Action action) { try { action(); Check(name, false); } catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException) { Check(name, true); } }
        FigureFixture.Prepare(Path.Combine(root, "packet")); var files = ImportFixture.Files(Path.Combine(root, "packet"));
        var (work, core) = await ImportFixture.Seed(Path.Combine(root, "case"));
        var before = core.GetDocumentLibraryStatus("wiki")!.PublishedId;
        var plan = ImportFixture.Json(work.PreviewWikipediaImport(files, default)); var id = plan.GetProperty("id").GetString()!;
        Check("preview-shows-articles-sections-figure-and-no-publication", plan.GetProperty("canConfirm").GetBoolean() && plan.GetProperty("articles").GetArrayLength() == 1
            && plan.GetProperty("sections").GetArrayLength() == 2 && core.GetDocumentLibraryStatus("wiki")!.PublishedId == before);
        var bad = files.Select(f => f.Path == "image.png" ? f with { Bytes = FigureFixture.Png(0, 0, 0) } : f).ToList();
        Reject("bad-integrity-rejected-before-source-change", () => work.PreviewWikipediaImport(bad, default));
        Reject("foreign-file-rejected", () => work.PreviewWikipediaImport(files.Append(new("extra.json", "{}"u8.ToArray())).ToList(), default));
        Reject("traversal-rejected", () => work.PreviewWikipediaImport(files.Select(f => f.Path == "image.png" ? f with { Path = "../image.png" } : f).ToList(), default));
        Reject("deep-JSON-rejected", () => work.PreviewWikipediaImport(files.Select(f => f.Path == "package.json" ? f with { Bytes = System.Text.Encoding.UTF8.GetBytes(new string('[', 18) + "0" + new string(']', 18)) } : f).ToList(), default));
        Reject("file-count-budget-rejected", () => work.PreviewWikipediaImport(Enumerable.Range(0, 65).Select(i => new WikipediaUploadFile($"{i}.json", "{}"u8.ToArray())).ToList(), default));
        Reject("per-file-byte-budget-rejected", () => work.PreviewWikipediaImport([new("package.json", new byte[8 * 1024 * 1024 + 1])], default));
        Reject("path-depth-budget-rejected", () => work.PreviewWikipediaImport(files.Select(f => f.Path == "image.png" ? f with { Path = "a/b/c/d/image.png" } : f).ToList(), default));
        Reject("case-aliases-rejected", () => work.PreviewWikipediaImport(files.Append(new("IMAGE.PNG", files.Single(f => f.Path == "image.png").Bytes)).ToList(), default));
        var store = (WorkspaceStore)typeof(Workspace).GetField("_store", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(core)!;
        var failedAtReplacement = false;
        store.BeforeStateReplace = temporary => {
            using var envelope = JsonDocument.Parse(File.ReadAllBytes(temporary));
            var proposed = Wire.Decode<WorkspaceState>(envelope.RootElement.GetProperty("payload").GetString()!);
            if (proposed.DocumentLibraries?.GetValueOrDefault("wiki")?.WikipediaImport?.State == "Published")
            { store.BeforeStateReplace = null; failedAtReplacement = true; throw new IOException("Synthetic failure after native seal, before atomic state replacement"); }
        };
        await work.ConfirmWikipediaImport(new(id, true), default); var interrupted = await ImportFixture.Wait(core);
        Check("failure-preserves-previous-publication-no-partial-native-seal", failedAtReplacement && interrupted.State == "Failed" && core.GetDocumentLibraryStatus("wiki")!.PublishedId == before
            && core.ReadWikipediaImport("wiki")?.State == "Ready");
        Check("previous-document-still-queryable-during-failed-build", (await work.ProductSearchAsync("Control anterior", default)).Citations.Any(c => c.UnitPath == "control.md"));
        work.ResumeProductPublish(interrupted.Id, default); var completed = await ImportFixture.Wait(core);
        Check("existing-resume-completes-same-job-with-seal", completed.State == "Done" && completed.Id == interrupted.Id && core.ReadWikipediaImport("wiki")?.State == "Published");
        var answer = await work.ProductSearchAsync("evaporación", default); var cite = answer.Citations.First(c => c.UnitPath.Contains("section-"));
        var origin = work.Evidence(cite.ResultId, cite.Id, default).View.Wikipedia;
        Check("published-query-citation-and-image-match", origin?.Figure is not null && FigureFixture.Sha(work.WikipediaFigureBytes(cite.ResultId, cite.Id, origin.Figure.Id, default)) == origin.Figure.Sha256);
        var count = core.DocumentLibraryDocuments("wiki").Count;
        await work.ConfirmWikipediaImport(new(id, true), default);
        Check("confirmation-replay-no-duplicates", core.DocumentLibraryDocuments("wiki").Count == count);
        // A later ordinary publication must carry only exact unchanged native versions.
        work.Upload(Guid.NewGuid(), [new("later.md", "es", "# Posterior\nDocumento ficticio posterior.\n"u8.ToArray())], default);
        var nextPlan = ImportFixture.Json(work.ProductPlanView(default));
        await work.ProductPublishAsync(new(nextPlan.GetProperty("planId").GetString(), true), default); await ImportFixture.Wait(core);
        var retained = (await work.ProductSearchAsync("evaporación", default)).Citations.First(c => c.UnitPath == cite.UnitPath);
        Check("ordinary-publication-preserves-exact-native-evidence", work.Evidence(retained.ResultId, retained.Id, default).View.Wikipedia?.Figure?.Id == origin!.Figure!.Id);
        var (legacy, _) = await ImportFixture.Seed(Path.Combine(root, "legacy"), false);
        var legacyPlan = ImportFixture.Json(legacy.PreviewWikipediaImport(files, default));
        Check("legacy-preview-has-explicit-SQLite-blocker-no-migration", !legacyPlan.GetProperty("canConfirm").GetBoolean() && legacyPlan.GetProperty("blockers").EnumerateArray().Any(b => b.GetString()!.Contains("SQLite")));
        var (stale, staleCore) = await ImportFixture.Seed(Path.Combine(root, "stale"));
        var stalePlan = ImportFixture.Json(stale.PreviewWikipediaImport(files, default));
        staleCore.SetDocumentLibraryAccess("wiki", "control.md", false);
        try { await stale.ConfirmWikipediaImport(new(stalePlan.GetProperty("id").GetString(), true), default); Check("stale-permission-preview-rejected", false); }
        catch (InvalidOperationException) { Check("stale-permission-preview-rejected", true); }
        var (cancel, cancelCore) = await ImportFixture.Seed(Path.Combine(root, "cancel"));
        var cancelPlan = ImportFixture.Json(cancel.PreviewWikipediaImport(files, default)); var cancelId = cancelPlan.GetProperty("id").GetString()!;
        var cancelBefore = cancelCore.GetDocumentLibraryStatus("wiki")!.PublishedId;
        cancelCore.ProductPublishCheckpoint = phase => { if (phase == "BeforeSeal") throw new IOException("Synthetic failed publication"); };
        await cancel.ConfirmWikipediaImport(new(cancelId, true), default); var job = await ImportFixture.Wait(cancelCore);
        cancelCore.SetDocumentLibraryAccess("wiki", "control.md", false);
        try { cancel.ResumeProductPublish(job.Id, default); Check("revocation-during-failed-import-blocks-resume", false); }
        catch (DocumentPublishConflictException) { Check("revocation-during-failed-import-blocks-resume", cancelCore.GetDocumentLibraryStatus("wiki")!.PublishedId == cancelBefore); }
        cancel.CancelProductPublish(job.Id); cancel.DiscardWikipediaImport(cancelId, default);
        Check("discard-failed-upload-preserves-publication-and-original-packet", cancelCore.GetDocumentLibraryStatus("wiki")!.PublishedId == cancelBefore
            && !Directory.GetDirectories(Path.Combine(root, "cancel", "input")).Any(p => Path.GetFileName(p).StartsWith("inbox-", StringComparison.Ordinal))
            && File.Exists(Path.Combine(root, "packet", "image.png")));
        Check("discard-never-restores-an-earlier-grant", cancelCore.GetDocumentLibraryStatus("wiki")!.AccessibleDocuments == 0);
        Directory.CreateDirectory(root); File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(rows));
        File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = rows.Count - failed, total = rows.Count, failed, synthetic = true, noEngine = true }));
        if (failed > 0) Environment.ExitCode = 1;
    }
}
