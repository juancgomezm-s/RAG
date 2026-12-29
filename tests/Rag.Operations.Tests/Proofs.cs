using System.IO.Compression;
using System.Text;
using Rag.Core;

/// <summary>Comprobantes de publicaciones anteriores en una biblioteca con muchos documentos: comprimidos, legibles y verificados.</summary>
internal static class Proofs
{
    private const string Id = "biblioteca"; private const int Documents = 1050;

    internal static async Task Run(string root, Action<string, bool, string?> check)
    {
        void Check(string name, bool pass, string? detail = null) => check(name, pass, detail);
        using var embeddings = new BagOfWordsEmbeddings(32); using var others = new BagOfWordsEmbeddings(16);
        var input = Path.Combine(root, "fuente"); var state = Path.Combine(root, "estado"); Directory.CreateDirectory(input); var core = new Workspace(state); core.RegisterIndexedDocumentLibrary(Id, input);
        string Text(int i) => $"El folio{i:0000} ficticio sigue vigente."; for (var i = 0; i < Documents; i++) File.WriteAllText(Path.Combine(input, $"d{i:0000}.md"), Text(i));
        var register = new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: "Pruebas"); core.ApplyDocumentMaintenance(Id, input, register, core.PreviewDocumentMaintenance(Id, input, register).Id);
        foreach (var chunk in Enumerable.Range(0, Documents).Select(i => $"d{i:0000}.md").Chunk(Workspace.MaintenanceBatchMaximumDocuments)) core.AddDocumentMaintenanceBatch(Id, input, core.DocumentMaintenance(Id, input).Maintenance!.Revision, Guid.NewGuid(), [.. chunk]);
        async Task<string> Publish(IDocumentEmbeddings with, bool first = false)
        {
            var report = await core.SyncDocumentLibraryAsync(Id, input, with, maxDocuments: Workspace.IndexedLibraryDocumentLimit, previewId: core.PreviewLibraryRefresh(Id).Id);
            if (report.Outcome != LibrarySyncOutcome.Published) throw new InvalidOperationException("No se publicó: " + report.Outcome);
            var published = core.GetDocumentLibraryStatus(Id)!.PublishedId!;
            if (first) core.SetPublishedDocumentLibraryAccessBatch(Id, published, [.. core.GetDocumentLibraryAdministration(Id)!.Documents.Select(d => d.Document.ResourceId)], true);
            return published;
        }
        string Proof(string publication) => Path.Combine(state, "document-library", "publication-proofs", publication + ".json");
        static string Rejection(Action action) { try { action(); return ""; } catch (InvalidOperationException error) { return error.Message; } }
        string Equivalent() => string.Join(' ', core.DocumentLibraryHistoricalReviewScopes(Id).Select(s => s.PublicationId).Order(StringComparer.Ordinal));

        var original = await Publish(embeddings, first: true); var evidence = core.SearchDocumentLibraryLexical(Id, new("folio0500", DocumentHybridMode.Lexical)).Search!.Hits.Single().Citation.Id;
        var citation = core.ResolveDocumentLibraryCitation(Id, evidence); File.WriteAllText(Path.Combine(input, "d0500.md"), "Texto ficticio cambiado."); var changed = await Publish(embeddings);
        var file = Proof(original); var saved = File.ReadAllBytes(file); string plain; using (var reader = new StreamReader(new GZipStream(new MemoryStream(saved), CompressionMode.Decompress))) plain = reader.ReadToEnd();
        var text = Wire.Encode(System.Text.Json.JsonDocument.Parse(plain).RootElement);
        Check("comprobante-comprimido", saved[0] == 0x1f && saved[1] == 0x8b && saved.Length * 2 < text.Length, $"{saved.Length >> 10} KiB en vez de {text.Length >> 10}");
        Check("cita-de-la-publicacion-anterior", core.ResolveDocumentLibraryCitation(Id, evidence, default, original) == citation || Wire.Encode(core.ResolveDocumentLibraryCitation(Id, evidence, default, original)) == Wire.Encode(citation));
        Check("otro-contenido-no-es-equivalente", Equivalent() == "");

        // Las publicaciones con otro modelo y los mismos documentos sí lo son.
        async Task<string> Best(IDocumentEmbeddings with) => (await core.SearchDocumentLibraryAsync(Id, new(new DocumentHybridSearchSpec("folio0700 ficticio", DocumentHybridMode.Vector, VectorWindow: 20, TopK: 20)), with)).Context!.Search is var found ? found.Hits.Count + " " + found.Hits.Exists(h => h.Segment.Text.Contains("folio0700", StringComparison.Ordinal)) : "";
        var earlier = await Best(embeddings); var model = await Publish(others); Check("cambiar-de-modelo-recalcula-los-vectores", model != changed && await Best(others) == earlier, earlier);
        Check("otro-modelo-con-los-mismos-documentos-es-equivalente", Equivalent() == changed && core.DocumentLibraryHistoricalReviewScopes(Id, changed).Count == 1 && core.DocumentLibraryHistoricalReviewScopes(Id, original).Count == 0);

        // Volver a una publicación que ya tenía comprobante, y salir otra vez de ella.
        var back = await Publish(embeddings); var again = await Publish(others); Check("volver-a-una-publicacion-con-comprobante", back == changed && again == model && Equivalent() == changed);

        // Formato anterior, en texto con sangría.
        File.WriteAllText(file, text); Check("comprobante-en-texto-de-antes", File.ReadAllBytes(file)[0] == '{' && Wire.Encode(core.ResolveDocumentLibraryCitation(Id, evidence, default, original)) == Wire.Encode(citation));

        // Alterados o cortados: no se usan.
        static byte[] Pack(string text) { using var stream = new MemoryStream(); using (var packed = new GZipStream(stream, CompressionLevel.Fastest)) packed.Write(Encoding.UTF8.GetBytes(text)); return stream.ToArray(); }
        var broken = new List<string>();
        foreach (var bytes in new[] { saved[..(saved.Length / 2)], [0x1f, 0x8b, 1, 2, 3], Pack(plain.Replace("d0007.md", "d9007.md", StringComparison.Ordinal)), Pack(plain[..^40]), [] })
        { File.WriteAllBytes(file, bytes); broken.Add(Rejection(() => core.ResolveDocumentLibraryCitation(Id, evidence, default, original))); }
        Check("comprobante-alterado-se-rechaza", broken.All(m => m is "El comprobante de publicación no es legible." or "El comprobante no acredita esa publicación."), string.Join(" · ", broken.Distinct()));
        File.WriteAllBytes(file, saved); Check("comprobante-repuesto", Wire.Encode(core.ResolveDocumentLibraryCitation(Id, evidence, default, original)) == Wire.Encode(citation));

        // El de una equivalente, dañado, no pasa por bueno.
        var equivalent = File.ReadAllBytes(Proof(changed)); File.WriteAllBytes(Proof(changed), equivalent[..(equivalent.Length / 2)]); Check("equivalente-cortado-se-rechaza", Rejection(() => core.DocumentLibraryHistoricalReviewScopes(Id)).Length > 0); File.WriteAllBytes(Proof(changed), equivalent);
        Check("equivalente-repuesto", Equivalent() == changed);
    }
}
