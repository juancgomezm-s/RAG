using Rag.Core;
using Rag.Web;

static class FigureCases
{
    internal static async Task Run(string root)
    {
        if (Directory.Exists(root)) throw new Exception("New synthetic root required");
        var rows = new List<object>(); var failures = 0;
        void Check(string name, bool pass) { rows.Add(new { name, pass }); if (!pass) failures++; Console.WriteLine($"{(pass ? "PASS" : "FAIL")} {name}"); }
        void Reject(string name, Action action) { try { action(); Check(name, false); } catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException) { Check(name, true); } }
        var prepared = FigureFixture.Prepare(Path.Combine(root, "v1")); var section = prepared.Sections[0]; var figure = section.Figure!.Metadata;
        var input = Path.Combine(root, "input"); Directory.CreateDirectory(input);
        foreach (var file in Directory.GetFiles(Path.Combine(root, "v1", "prepared", "documents"))) File.Copy(file, Path.Combine(input, Path.GetFileName(file)));
        var core = new Workspace(Path.Combine(root, "state")); await core.SyncDocumentLibraryAsync("water", input, new Fixture.Constant());
        var manifest = Path.Combine(root, "v1", "prepared", "wikipedia.json");
        Reject("read-only-workspace-cannot-seal", () => Workspace.OpenReadOnly(Path.Combine(root, "state")).SealWikipediaEvidence("water", manifest));
        Check("read-only-attempt-does-not-write-media-or-seals", !Directory.Exists(Path.Combine(root, "state", "document-library", "wikipedia-images"))
            && !Directory.Exists(Path.Combine(root, "state", "document-library", "wikipedia-evidence")));
        core.SealWikipediaEvidence("water", manifest);
        var work = Fixture.Work(root, "water"); var response = await work.ProductSearchAsync("evaporación", default); var cite = response.Citations.First(c => c.UnitPath == section.Path);
        var origin = work.Evidence(cite.ResultId, cite.Id, default).View.Wikipedia!;
        Check("v2-origin-bound-to-section-and-publication", origin.Figure?.Id == figure.Id && origin.OldId == 101 && origin.Section == "Proceso_del_agua");
        Check("exact-local-PNG-bytes", FigureFixture.Sha(work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default)) == figure.Sha256);
        Check("thumbnail-provider-SHA1-distinct-from-downloaded-SHA256", origin.Figure is { Variant: "thumbnail", Width: 128, Height: 80, OriginalSha1: not null } && origin.Figure.OriginalSha1 != figure.Sha256 && origin.Figure.CommonsCaptureSha256 == prepared.Capture.Articles[0].Figures![0].CommonsCaptureSha256);
        Check("credit-and-license-preserved", origin.Figure!.Author == "Autor sintético del ensayo" && origin.Figure.Credit == "Imagen ficticia propia" && origin.Figure.License == "CC0-1.0");
        var absent = (await work.ProductSearchAsync("Sin imagen disponible", default)).Citations.First(c => c.UnitPath == prepared.Sections[1].Path);
        Check("section-without-figure-remains-empty", work.Evidence(absent.ResultId, absent.Id, default).View.Wikipedia?.Figure is null);
        Reject("cannot-borrow-another-sections-image", () => work.WikipediaFigureBytes(absent.ResultId, absent.Id, figure.Id, default));
        Reject("wrong-occurrence-ID", () => work.WikipediaFigureBytes(cite.ResultId, cite.Id, new string('b', 64), default));
        var image = Path.Combine(root, "state", "document-library", "wikipedia-images", figure.Sha256 + ".png"); var bytes = File.ReadAllBytes(image);
        File.WriteAllBytes(image, FigureFixture.Png(20, 30, 200)); Reject("stored-bytes-changed", () => work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default)); File.WriteAllBytes(image, bytes);
        core.SetDocumentLibraryAccess("water", section.Path, false);
        Reject("revoked-image-endpoint", () => work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default));
        Reject("revoked-credit-and-metadata", () => work.Evidence(cite.ResultId, cite.Id, default));
        core.SetDocumentLibraryAccess("water", section.Path, true);
        Check("restored-access-gets-original-image", FigureFixture.Sha(work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default)) == figure.Sha256);
        var resourceId = core.DocumentLibraryDocuments("water").Single(d => d.Path == section.Path).ResourceId;
        core.SetPublishedDocumentReadAudiences("water", cite.ResultId, resourceId, [], ["curator"]);
        using (DocumentReaderScope.Enter(new(new HashSet<string> { "reader" })))
            Reject("reader-without-source-role-cannot-read-image", () => work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default));
        using (DocumentReaderScope.Enter(new(new HashSet<string> { "curator" })))
            Check("source-role-can-read-exact-image", FigureFixture.Sha(work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default)) == figure.Sha256);
        core.SetPublishedDocumentReadAudiences("water", cite.ResultId, resourceId, ["curator"], []);
        var packageFile = Path.Combine(root, "v1", "package.json"); var package = Wire.Decode<WikipediaCapturePackage>(File.ReadAllText(packageFile));
        var original = package.Articles[0].Figures![0];
        void Bad(string name, WikipediaCaptureFigure value, string? schema = null)
        {
            var bad = package with { Schema = schema ?? package.Schema, Articles = [package.Articles[0] with { Figures = [value] }] };
            var path = Path.Combine(root, "v1", name + ".json"); File.WriteAllText(path, Wire.Encode(bad));
            Reject(name, () => WikipediaOffline.Prepare(path, Path.Combine(root, name)));
        }
        Bad("v1-cannot-import-figures", original, WikipediaOffline.Schema);
        Bad("wrong-section-reference-rejected", original with { Anchor = "Otra_sección" });
        Bad("unreferenced-commons-file-rejected", original with { CommonsFile = "Other.png" });
        Bad("unsupported-license-rejected", original with { License = "unknown" });
        Bad("credit-not-matching-Commons-rejected", original with { Author = "Another author" });
        Bad("original-cannot-be-a-thumbnail", original with { Variant = "original" });
        Bad("provider-version-conflict-rejected", original with { OriginalSha1 = new string('b', 40) });
        Bad("path-escape-rejected", original with { File = "../image.png" });
        var pngPath = Path.Combine(root, "v1", "image.png");
        var commonsPath = Path.Combine(root, "v1", "commons.json"); var commonsBytes = File.ReadAllBytes(commonsPath);
        File.AppendAllText(commonsPath, " "); Bad("Commons-capture-bytes-altered-rejected", original); File.WriteAllBytes(commonsPath, commonsBytes);
        var badFilter = FigureFixture.Png(220, 30, 40, 5); File.WriteAllBytes(pngPath, badFilter);
        Bad("PNG-invalid-filter-with-valid-CRC-rejected", original with { Sha256 = FigureFixture.Sha(badFilter) }); File.WriteAllBytes(pngPath, bytes);
        var extraRows = FigureFixture.Png(220, 30, 40, extraRows: 1); File.WriteAllBytes(pngPath, extraRows);
        Bad("PNG-inflated-row-budget-rejected", original with { Sha256 = FigureFixture.Sha(extraRows) }); File.WriteAllBytes(pngPath, bytes);
        var large = new byte[1048577]; bytes.CopyTo(large, 0); File.WriteAllBytes(pngPath, large);
        Bad("PNG-over-one-MiB-rejected", original with { Sha256 = FigureFixture.Sha(large) }); File.WriteAllBytes(pngPath, bytes);
        var corrupt = bytes.ToArray(); corrupt[^1] ^= 1; File.WriteAllBytes(pngPath, corrupt);
        Bad("rehashed-invalid-PNG-rejected", original with { Sha256 = FigureFixture.Sha(corrupt) }); File.WriteAllBytes(pngPath, bytes);
        var svg = System.Text.Encoding.UTF8.GetBytes("<svg xmlns='http://www.w3.org/2000/svg'><script>blocked</script></svg>"); File.WriteAllBytes(pngPath, svg);
        Bad("SVG-disguised-as-PNG-rejected", original with { Sha256 = FigureFixture.Sha(svg) }); File.WriteAllBytes(pngPath, bytes);
        // A media-only update with the same article bytes and heading still creates a new version.
        var second = FigureFixture.Prepare(Path.Combine(root, "v2"), 101, 20, 200);
        Check("media-only-change-keeps-text-hash-and-changes-occurrence", second.Sections[0].Sha256 == section.Sha256 && second.Sections[0].Path != section.Path && second.Sections[0].Figure!.Metadata.Id != figure.Id);
        foreach (var document in prepared.Sections) File.Delete(Path.Combine(input, document.Path)); // only this harness's known synthetic documents
        foreach (var file in Directory.GetFiles(Path.Combine(root, "v2", "prepared", "documents"))) File.Copy(file, Path.Combine(input, Path.GetFileName(file)));
        await core.SyncDocumentLibraryAsync("water", input, new Fixture.Constant()); core.SealWikipediaEvidence("water", Path.Combine(root, "v2", "prepared", "wikipedia.json"));
        var next = (await work.ProductSearchAsync("evaporación", default)).Citations.First(c => c.UnitPath == second.Sections[0].Path); var nextFigure = second.Sections[0].Figure!.Metadata;
        Check("new-publication-has-new-image", next.ResultId != cite.ResultId && FigureFixture.Sha(work.WikipediaFigureBytes(next.ResultId, next.Id, nextFigure.Id, default)) == nextFigure.Sha256);
        Reject("old-URL-never-substitutes-new-image", () => work.WikipediaFigureBytes(cite.ResultId, cite.Id, figure.Id, default));
        Reject("cross-version-image-ID-rejected", () => work.WikipediaFigureBytes(next.ResultId, next.Id, figure.Id, default));
        var third = FigureFixture.Prepare(Path.Combine(root, "v3"), 102, 20, 200);
        Check("same-PNG-across-revisions-has-distinct-occurrence", third.Sections[0].Figure!.Metadata.Sha256 == nextFigure.Sha256 && third.Sections[0].Figure!.Metadata.Id != nextFigure.Id);
        var originalPackage = FigureFixture.Prepare(Path.Combine(root, "original"), original: true);
        await core.SyncDocumentLibraryAsync("original", Path.Combine(root, "original", "prepared", "documents"), new Fixture.Constant());
        core.SealWikipediaEvidence("original", Path.Combine(root, "original", "prepared", "wikipedia.json"));
        var originalWork = Fixture.Work(root, "original"); var originalCite = (await originalWork.ProductSearchAsync("evaporación", default)).Citations.First(c => c.UnitPath == originalPackage.Sections[0].Path);
        var originalFigure = originalWork.Evidence(originalCite.ResultId, originalCite.Id, default).View.Wikipedia!.Figure!;
        Check("original-variant-verified-against-provider-SHA1", originalFigure.Variant == "original"
            && Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(originalWork.WikipediaFigureBytes(originalCite.ResultId, originalCite.Id, originalFigure.Id, default))) == originalFigure.OriginalSha1);
        File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(rows)); File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = rows.Count - failures, total = rows.Count, failures, synthetic = true }));
        if (failures > 0) Environment.ExitCode = 1;
    }
}
