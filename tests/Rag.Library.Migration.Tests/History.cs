using Rag.Core;

static class LibraryHistorySuite
{
    static readonly List<object> Checks = [];
    static string Output = "";
    static void Check(string name, bool pass)
    { Checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(Output, "checks.json"), Wire.Encode(Checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
    static bool Reject(Action action) { try { action(); return false; } catch (Exception e) when (e is IOException or InvalidOperationException) { return true; } }
    internal static async Task Run(string root)
    {
        if (Directory.Exists(root)) throw new Exception("Fresh synthetic root required"); Output = root; Directory.CreateDirectory(root);
        var source = Path.Combine(root, "input-one"); Directory.CreateDirectory(source); var file = Path.Combine(source, "version.txt");
        File.WriteAllText(file, "FICTICIO historico rojo ZX30.");
        var core = new Workspace(Path.Combine(root, "state")); core.RegisterIndexedDocumentLibrary("one", source);
        await core.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
        var first = core.SearchDocumentLibraryLexical("one", new("ZX30", DocumentHybridMode.Lexical));
        var evidence = first.Search!.Hits.Single().Citation.Id; var publication = first.PublicationId;
        var original = core.ResolveDocumentLibraryCitation("one", evidence, default, publication);
        File.WriteAllText(file, "FICTICIO actual azul ZX45."); await core.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
        var fresh = new Workspace(Path.Combine(root, "state"));
        DocumentLibraryCitation? historical = null;
        try { historical = fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication); } catch (InvalidOperationException) { }
        Check("historical-citation-opens-after-normal-publication-without-new-query", historical is not null && Wire.Encode(historical) == Wire.Encode(original));
        var current = fresh.SearchDocumentLibraryLexical("one", new("ZX45", DocumentHybridMode.Lexical));
        Check("new-query-uses-only-current-version", current.Search!.Hits.Single().Citation.Id != evidence && current.PublicationId != publication);
        Check("old-text-not-in-current-search", fresh.SearchDocumentLibraryLexical("one", new("ZX30", DocumentHybridMode.Lexical)).Search!.Hits.Count == 0);
        fresh.SetDocumentLibraryAccess("one", "version.txt", false);
        Check("revocation-denies-historical-and-current", Reject(() => fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication)) && (fresh.SearchDocumentLibraryLexical("one", new("ZX45", DocumentHybridMode.Lexical)).Search?.Hits.Count ?? 0) == 0);
        Check("restart-keeps-historical-denial", Reject(() => new Workspace(Path.Combine(root, "state")).ResolveDocumentLibraryCitation("one", evidence, default, publication)));
        fresh.SetDocumentLibraryAccess("one", "version.txt", true);
        var proof = Path.Combine(root, "state/document-library/publication-proofs", publication + ".json"); File.Move(proof, proof + ".held");
        try
        {
            File.WriteAllText(file, "FICTICIO actual verde ZX60."); await fresh.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
            Check("unclassified-history-is-not-resolved-by-name", Reject(() => fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication)));
            using var retained = LibraryIndexStore.OpenReadOnly(Path.Combine(root, "state/document-library/index/one.sqlite"), pooling: false);
            Check("normal-publication-does-not-prune-unclassified-history", retained.RetentionState().Publications.Count == 3);
        }
        finally { File.Move(proof + ".held", proof); }
        Check("restored-proof-resolves-exact-old-version", fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication).Document.VersionId == original.Document.VersionId);
        Check("invented-publication-is-not-resolved", Reject(() => fresh.ResolveDocumentLibraryCitation("one", evidence, default, new string('b', 64))));
        var archived = Path.Combine(root, "state/document-library/originals", original.Document.VersionId, "version.txt"); var bytes = File.ReadAllBytes(archived);
        File.WriteAllText(archived, "FICTICIO archivo alterado.");
        try { Check("modified-archived-original-is-rejected", Reject(() => fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication))); }
        finally { File.WriteAllBytes(archived, bytes); }
        fresh.SetPublishedDocumentReadAudiences("one", fresh.GetDocumentLibraryStatus("one").PublishedId!, original.Document.ResourceId, [], ["staff"]);
        using (DocumentReaderScope.Enter(new(new HashSet<string> { "other" })))
            Check("historical-citation-obeys-current-audience-denial", Reject(() => fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication)));
        using (DocumentReaderScope.Enter(new(new HashSet<string> { "staff" })))
            Check("authorized-current-audience-reads-exact-history", fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication).Document.VersionId == original.Document.VersionId);
        using (var index = LibraryIndexStore.OpenReadOnly(Path.Combine(root, "state/document-library/index/one.sqlite"), pooling: false))
            Check("all-publications-and-versions-are-retained", index.RetentionState().Publications.Count == 3);
        File.WriteAllText(file, ""); await fresh.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
        Check("authorized-empty-current-document-does-not-erase-history", fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication).Document == original.Document);
        File.Delete(file); await fresh.SyncDocumentLibraryAsync("one", source, new MigrationFixture.Constant());
        Check("removed-source-denies-historical-citation", Reject(() => fresh.ResolveDocumentLibraryCitation("one", evidence, default, publication)));
        File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = Checks.Count, synthetic = true, sqlite = true }));
        Workspace.ReleaseLibraryIndexes();
    }
}
