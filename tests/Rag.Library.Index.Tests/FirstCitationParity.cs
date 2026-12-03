using Rag.Core;

internal static class FirstCitationParity
{
    internal static async Task Run(string output, Action<string, bool, string> check)
    {
        var root = Path.Combine(output, "first-citation");
        var input = Path.Combine(root, "input");
        Directory.CreateDirectory(input);
        string[] texts = ["FICTICIO facturación año MX-02 repetición empate.",
            "FICTICIO facturacion ano MX 02 repetición empate.",
            "FICTICIO facturación facturación año año MX-02 repetición repetición empate.",
            "FICTICIO facturación año MX-02 repetición empate."];
        for (var n = 0; n < texts.Length; n++) File.WriteAllText(Path.Combine(input, $"ficha-{n}.txt"), texts[n]);
        using var embeddings = new BagOfWordsEmbeddings(64);
        var legacy = new Workspace(Path.Combine(root, "legacy"));
        var indexed = new Workspace(Path.Combine(root, "indexed"));
        const string id = "parity";
        await legacy.SyncDocumentLibraryAsync(id, input, embeddings);
        indexed.RegisterIndexedDocumentLibrary(id, input);
        await indexed.SyncDocumentLibraryAsync(id, input, embeddings);
        string[] queries = ["facturación", "facturacion", "año", "ano", "MX-02", "MX 02", "repetición repetición", "empate"];
        async Task Compare(string stage)
        {
            foreach (var query in queries)
            foreach (var mode in new[] { DocumentHybridMode.Lexical, DocumentHybridMode.Hybrid })
            {
                var spec = new DocumentHybridContextSpec(new(query, mode, Match: "all", TopK: 8));
                var left = await legacy.SearchDocumentLibraryAsync(id, spec, embeddings);
                var right = await indexed.SearchDocumentLibraryAsync(id, spec, embeddings);
                var a = left.Context?.Search.Hits.FirstOrDefault();
                var b = right.Context?.Search.Hits.FirstOrDefault();
                // Independent ingestions have independent snapshot/evidence IDs. Compare the selected source and
                // literal bytes, and resolve each citation in its own store. Migration below must retain the ID itself.
                var same = a?.UnitPath == b?.UnitPath && a?.Segment.Sha256 == b?.Segment.Sha256;
                if (a is not null && b is not null)
                    same &= legacy.ResolveDocumentLibraryCitation(id, a.Citation.Id).Segment.Sha256 == a.Segment.Sha256
                        && indexed.ResolveDocumentLibraryCitation(id, b.Citation.Id).Segment.Sha256 == b.Segment.Sha256;
                check($"first-citation-{stage}-{mode}-{query}", same && (stage != "visible" || a is not null),
                    $"legacy={a?.UnitPath}/{a?.Segment.Sha256}; indexed={b?.UnitPath}/{b?.Segment.Sha256}");
            }
        }
        await Compare("visible");
        var first = legacy.SearchDocumentLibraryLexical(id, new("empate", DocumentHybridMode.Lexical)).Search!.Hits[0];
        var indexedCitation = indexed.SearchDocumentLibraryLexical(id, new("empate", DocumentHybridMode.Lexical)).Search!.Hits[0].Citation.Id;
        var publication = legacy.GetDocumentLibraryStatus(id).PublishedId!;
        var resource = new WorkspaceStore(Path.Combine(root, "legacy")).Read(s =>
            s.DocumentLibraries![id].Published!.Manifest.Documents.Single(d => d.Path == first.UnitPath).ResourceId);
        legacy.SetPublishedDocumentLibraryAccess(id, publication, resource, true, false);
        indexed.SetPublishedDocumentLibraryAccess(id, publication, resource, true, false);
        await Compare("revoked");
        bool denied = false;
        try { indexed.ResolveDocumentLibraryCitation(id, indexedCitation); }
        catch (InvalidOperationException) { denied = true; }
        check("first-citation-revocation-denies-direct-link", denied, "no ACL bypass through the saved evidence ID");

        var external = new Workspace(Path.Combine(root, "external"));
        external.Initialize();
        external.CreateExternalIndexDocumentLibrary(id, input);
        await external.SyncDocumentLibraryAsync(id, input, embeddings);
        var before = external.SearchDocumentLibraryLexical(id, new("año", DocumentHybridMode.Lexical));
        var migrated = external.MigrateDocumentLibraryToIndex(id);
        var after = external.SearchDocumentLibraryLexical(id, new("año", DocumentHybridMode.Lexical));
        check("external-32-explicit-migration-preserves-citation", migrated.PublishedId == before.PublicationId
            && after.Search!.Hits[0].Citation.Id == before.Search!.Hits[0].Citation.Id
            && external.ResolveDocumentLibraryCitation(id, before.Search.Hits[0].Citation.Id).Segment.Sha256 == before.Search.Hits[0].Segment.Sha256,
            "external-v1 remains readable and migrates only on explicit invocation");
    }
}
