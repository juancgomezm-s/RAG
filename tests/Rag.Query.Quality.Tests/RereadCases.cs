using System.Text;
using Rag.Core;

/// <summary>Una biblioteca publicada con el corte anterior: sigue igual hasta que alguien publica, y entonces se vuelve a leer.</summary>
internal static class RereadCases
{
    internal static async Task Run(string root, Action<string, bool, string> check)
    {
        const string id = "guia";
        var input = Path.Combine(root, "origen"); Directory.CreateDirectory(input);
        // Más de 32 páginas: el documento se guarda por partes en el índice.
        var guide = new StringBuilder("# Guía ficticia\n\n");
        for (var page = 1; page <= 40; page++)
            guide.Append($"## Página original {page}\n\nARTICULO{page}® Descripción del artículo de la página {page}. Sirve para probar la búsqueda. ")
                .Append("Ingredientes: agua, sal y paciencia. Conservar en un lugar fresco, seco y sin luz directa del sol. ").Append("Contiene instrucciones de uso y advertencias.\n\n");
        File.WriteAllText(Path.Combine(input, "guia.md"), guide.ToString());
        File.WriteAllText(Path.Combine(input, "nota.txt"), "Una nota sin páginas que no cambia.\n");
        using var embeddings = new Constant();
        var core = new Workspace(Path.Combine(root, "estado")); core.Initialize();
        core.CreateExternalIndexDocumentLibrary(id, input);
        await core.SyncDocumentLibraryAsync(id, input, embeddings, maxDocuments: 8);
        core.MigrateDocumentLibraryToIndex(id);
        var old = core.GetDocumentLibraryStatus(id).PublishedId!;
        DocumentHybridContextSpec Spec(string query) => new(new(query, DocumentHybridMode.Lexical, Match: "any") { TermRanking = InformativeRanking.Version, FocusTerms = true });
        async Task<DocumentHybridHit> First(string query) => (await core.SearchDocumentLibraryAsync(id, Spec(query), embeddings)).Context!.Search.Hits[0];
        var before = await First("articulo37");
        check("lo-publicado-antes-sigue-consultable", before.Segment.Text.Split("## Página").Length > 2
            && core.ResolveDocumentLibraryCitation(id, before.Citation.Id).Segment.Sha256 == before.Segment.Sha256, "");

        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Guía");
        core.ApplyDocumentMaintenance(id, input, register, core.PreviewDocumentMaintenance(id, input, register).Id);
        var preview = core.PreviewLibraryRefresh(id);
        check("avisa-que-se-vuelve-a-leer", preview.Changes is [{ Path: "guia.md", Kind: Workspace.RereadChange }], string.Join(',', preview.Changes.Select(c => c.Path + ":" + c.Kind)));
        check("nada-cambia-hasta-publicar", core.GetDocumentLibraryStatus(id).PublishedId == old, "");
        var report = await core.SyncDocumentLibraryAsync(id, input, embeddings, maxDocuments: 100, previewId: preview.Id);
        check("se-publica", report.Outcome == LibrarySyncOutcome.Published && core.PreviewLibraryRefresh(id).Changes.Count == 0, report.Outcome.ToString());

        var after = await First("articulo37");
        var citation = core.ResolveDocumentLibraryCitation(id, after.Citation.Id);
        check("un-pasaje-por-pagina", after.Segment.Text.StartsWith("## Página original 37") && after.Segment.Text.Split("## Página").Length == 2, after.Segment.Text[..30]);
        check("la-cita-se-comprueba-contra-el-original", citation.Segment.Text == after.Segment.Text
            && guide.ToString().Contains(after.Segment.Text) && citation.Document.TextSegmenter == DocumentTextExtraction.SectionSegmenter, "");
        check("la-nota-no-se-vuelve-a-leer", new WorkspaceStore(Path.Combine(root, "estado")).Read(s => s.DocumentLibraries![id].Published!.Manifest.Documents)
            .Single(d => d.Path == "nota.txt").TextSegmenter is null, "");
        check("volver-a-publicar-no-hace-nada", (await core.SyncDocumentLibraryAsync(id, input, embeddings, maxDocuments: 100, previewId: core.PreviewLibraryRefresh(id).Id)).Outcome == LibrarySyncOutcome.Unchanged, "");

        // Se abre desde cero: la publicación y su comprobante se validan con el nuevo corte.
        Workspace.ReleaseLibraryIndexes();
        var reopened = new Workspace(Path.Combine(root, "estado"));
        check("se-vuelve-a-abrir", reopened.ResolveDocumentLibraryCitation(id, after.Citation.Id).Segment.Sha256 == after.Segment.Sha256, "");
        File.WriteAllText(Path.Combine(input, "guia.md"), guide.ToString().Replace("ARTICULO37®", "RENOVADO37®"));
        var edited = core.PreviewLibraryRefresh(id);
        check("un-cambio-de-contenido-se-llama-asi", edited.Changes is [{ Kind: "Contenido modificado" }], "");
        await core.SyncDocumentLibraryAsync(id, input, embeddings, maxDocuments: 100, previewId: edited.Id);
        check("la-edicion-se-encuentra", (await First("renovado37")).Segment.Text.Contains("RENOVADO37"), "");
    }
}
