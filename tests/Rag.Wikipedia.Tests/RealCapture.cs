using System.Text.Json;
using Rag.Core;

static class RealCapture
{
    // Reuses an operator-owned capture directory; no download, no corpus checked into this repository.
    internal static async Task Run(string root, string capture)
    {
        if (Directory.Exists(root)) throw new Exception("New output required");
        Directory.CreateDirectory(root);
        using var requests = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(capture, "requests.json")));
        var anchors = new[] { "Fases_del_ciclo_hidrológico", "Estados", "Componentes_del_sistema_climático" };
        var articles = new List<WikipediaCaptureArticle>();
        for (var n = 1; n <= 3; n++)
        {
            var name = $"article-{n}.json"; var bytes = File.ReadAllBytes(Path.Combine(capture, name));
            var receipt = requests.RootElement.EnumerateArray().Single(r => r.GetProperty("file").GetString() == name);
            var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
            if (hash != receipt.GetProperty("sha256").GetString()) throw new Exception("Captured article differs from receipt");
            using var doc = JsonDocument.Parse(bytes); var revision = doc.RootElement.GetProperty("parse").GetProperty("revid").GetInt64();
            File.WriteAllBytes(Path.Combine(root, name), bytes);
            articles.Add(new(name, hash, revision, receipt.GetProperty("startedUtc").GetDateTimeOffset(),
                "Colaboradores de Wikipedia en español; historial de la revisión enlazada", "CC-BY-SA-4.0", [anchors[n - 1]]));
        }
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(new WikipediaCapturePackage(WikipediaOffline.Schema, "es-ES", articles)));
        var prepared = WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "prepared"));
        var core = new Workspace(Path.Combine(root, "state"));
        await core.SyncDocumentLibraryAsync("wiki", Path.Combine(root, "prepared", "documents"), new Fixture.Constant());
        var seal = core.SealWikipediaEvidence("wiki", Path.Combine(root, "prepared", "wikipedia.json"));
        var work = Fixture.Work(root, "wiki"); var rows = new List<object>();
        foreach (var section in prepared.Sections)
        {
            var answer = await work.ProductSearchAsync(section.Title, default);
            var candidate = answer.Citations.First(c => c.UnitPath == section.Path);
            var view = work.Evidence(candidate.ResultId, candidate.Id, default).View;
            var pass = view.Wikipedia?.OldId == section.OldId && view.Wikipedia.Section == section.Anchor
                && view.Wikipedia.CaptureSha256 == section.CaptureSha256 && view.Wikipedia.License == "CC-BY-SA-4.0"
                && view.Page is null && view.Link?.StartsWith("/api/") == true && answer.Answer is null && answer.SourcePage is null;
            rows.Add(new { title = section.Title, revision = section.OldId, section = section.Anchor, pass, origin = view.Wikipedia, publication = candidate.ResultId, evidenceId = candidate.Id });
            if (!pass) throw new Exception("Real native citation failed");
        }
        File.WriteAllText(Path.Combine(root, "real-result.json"), Wire.Encode(new { passed = rows.Count, total = rows.Count, rows, seal,
            corpus = "Previously captured Wikipedia es-ES, attribution retained", noNetwork = true, model = "Constant in-memory fixture; no generation or semantic-quality claim", figures = "Not implemented in this citation-only cut" }));
        Console.WriteLine($"PASS {rows.Count}/{rows.Count} real attributed offline articles; no PDF, no network or model");
    }
}
