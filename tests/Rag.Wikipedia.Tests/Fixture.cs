using System.Reflection;
using Rag.Core;
using Rag.Web;

static class Fixture
{
    internal static readonly DocumentVectorSpace Space = new("synthetic-wikipedia", "fixture-1", 2);
    internal static WikipediaPrepared Prepare(string root, long revision = 101, string word = "evaporación")
    {
        Directory.CreateDirectory(root);
        var raw = Wire.Encode(new { parse = new { title = "Agua sintética", revid = revision,
            text = "<p>Introducción sintética sin figura.</p><script><h2 id='Falsa'>Falsa</h2></script><h2><span id='Proceso_del_agua'>Proceso del agua</span></h2><p>La " + word + " transforma agua líquida en vapor en este ejemplo ficticio.</p><h2 id='Otra_sección'>Otra sección</h2><p>Sin imagen disponible.</p>",
            sections = new[] { new { anchor = "Proceso_del_agua" }, new { anchor = "Otra_sección" }, new { anchor = "Falsa" } } } });
        File.WriteAllText(Path.Combine(root, "capture.json"), raw);
        var package = new WikipediaCapturePackage(WikipediaOffline.Schema, "es-ES", [new("capture.json", Wire.Hash(raw), revision,
            DateTimeOffset.Parse("2026-12-04T00:00:00Z"), "Autores ficticios del ensayo", "CC-BY-SA-4.0", ["Proceso_del_agua", "Otra_sección"])]);
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(package));
        return WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "prepared"));
    }
    internal static LocalWorkbench Work(string root, string library)
    {
        var profile = Path.Combine(root, "embedding.json");
        if (!File.Exists(profile)) File.WriteAllText(profile, Wire.Encode(new OpenAiCompatibleEmbeddingProfile("openai-compatible", "http://127.0.0.1:1", Space.Model, Space.Revision, 2, VerifyModel: false)));
        var work = new LocalWorkbench(Path.Combine(root, "state"), null, profile, null, library, false, null, null, null);
        typeof(LocalWorkbench).GetField("_embeddings", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(work,
            new DocumentEmbeddingConfiguration(Space, 1, () => new Constant(), () => new("synthetic", Space.Model, new string('a', 64), "Synthetic")));
        return work;
    }
    internal sealed class Constant : IDocumentEmbeddings
    {
        public DocumentVectorSpace Space => Fixture.Space;
        public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> text, CancellationToken ct) => Task.FromResult(text.Select(_ => new double[] { 1, 0 }).ToList());
        public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> text, CancellationToken ct) => EmbedDocumentsAsync(text, ct);
        public void Dispose() { }
    }
}
