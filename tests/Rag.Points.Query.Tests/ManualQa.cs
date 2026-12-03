using Rag.Core;
using Rag.Web;

internal static class ManualQa
{
    internal static async Task<LocalWorkbench> Prepare(string evidence, string fixture)
    {
        var state = Path.Combine(evidence, "state");
        var profile = Path.Combine(evidence, "embeddings.json");
        var json = Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible", "http://127.0.0.1:1", "synthetic-manual", "synthetic-1", 2, VerifyModel: false));
        File.WriteAllText(profile, json);
        using var fake = new ManualEmbeddings(DocumentInferenceProviders.Default.ReadEmbeddings(json).Space);
        var report = Wire.Decode<DocumentPdfReport>(File.ReadAllText(Path.Combine(fixture, "text.json")));
        var workspace = new Workspace(state); workspace.Initialize();
        await workspace.SyncDocumentLibraryAsync("manual", Path.Combine(fixture, "input"), fake, (_, _) => Task.FromResult(report));
        var work = new LocalWorkbench(state, null, profile, null, "manual", false, null, null, null);
        var found = await work.SearchWithSourcePagesAsync(new SearchInput("Manual de criterios de fidelizacion", "lexical", null), CancellationToken.None);
        if (found.Citations.Count == 0) throw new InvalidOperationException("Synthetic manual not retrieved");
        var figure = Wire.Decode<PdfFigureReport>(File.ReadAllText(Path.Combine(fixture, "figures.json")));
        var store = new PdfFigureEvidenceStore(Path.Combine(state, "pdf-figure-evidence"));
        foreach (var citation in found.Citations)
        {
            var view = work.Evidence(citation.ResultId, citation.Id, CancellationToken.None).View;
            var bound = figure with { PublicationId = view.ResultId, ContentVersionId = view.SnapshotId };
            store.Publish(PdfFigureEvidenceStore.LayoutKey(view.ResultId, view.SourceSha256!, view.SnapshotId), bound, view.SourceSha256!, CancellationToken.None);
        }
        File.WriteAllText(Path.Combine(evidence, "manual-result.json"), Wire.Encode(found));
        return work;
    }
    internal static void Map(WebApplication app, LocalWorkbench work)
    {
        VisualEvidenceEndpoints.MapQuery(app, work, "synthetic-loopback", new SemaphoreSlim(1));
        VisualEvidenceEndpoints.MapReadOnly(app, work);
        app.MapGet("/api/evidence/{resultId}/{evidenceId}", (string resultId, string evidenceId, CancellationToken ct) => Results.Ok(work.Evidence(resultId, evidenceId, ct).View));
        PdfOriginalEndpoints.Map(app, work);
    }
    private sealed class ManualEmbeddings(DocumentVectorSpace space) : IDocumentEmbeddings
    {
        public DocumentVectorSpace Space => space;
        public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => Task.FromResult(texts.Select(_ => new double[] { 1, 0 }).ToList());
        public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => throw new InvalidOperationException("Lexical QA must not call inference");
        public void Dispose() { }
    }
}
