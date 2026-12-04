using System.Text.Json;
using Rag.Core;

static class RealCapture
{
    // Reuses an operator-owned capture directory; no download, no corpus checked into this repository.
    internal static async Task Run(string root, string capture, bool figures = false)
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
            var article = new WikipediaCaptureArticle(name, hash, revision, receipt.GetProperty("startedUtc").GetDateTimeOffset(),
                "Colaboradores de Wikipedia en español; historial de la revisión enlazada", "CC-BY-SA-4.0", figures && n == 1 ? ["", anchors[0]] : [anchors[n - 1]]);
            if (figures && n == 1)
            {
                using var figure = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(capture, "figure.json"))); var f = figure.RootElement;
                var commons = File.ReadAllBytes(Path.Combine(capture, "commons-metadata.json")); var commonsHash = FigureFixture.Sha(commons);
                var recorded = requests.RootElement.EnumerateArray().Single(r => r.GetProperty("file").GetString() == "commons-metadata.json");
                if (commonsHash != recorded.GetProperty("sha256").GetString()) throw new Exception("Commons capture differs from receipt");
                File.WriteAllBytes(Path.Combine(root, "commons.json"), commons);
                var png = File.ReadAllBytes(Path.Combine(capture, "usgs-es-960.png"));
                if (FigureFixture.Sha(png) != f.GetProperty("downloadSha256").GetString()) throw new Exception("PNG differs from capture receipt");
                File.WriteAllBytes(Path.Combine(root, "figure.png"), png);
                article = article with { Figures = [new("", "figure.png", FigureFixture.Sha(png), f.GetProperty("sourceFile").GetString()!,
                    f.GetProperty("author").GetString()!, f.GetProperty("license").GetString()!, "thumbnail",
                    f.GetProperty("commonsDescriptionRevision").GetInt64(), f.GetProperty("originalSha1FromCommons").GetString(),
                    f.GetProperty("originalTimestamp").GetDateTimeOffset(), "commons.json", commonsHash)] };
            }
            articles.Add(article);
        }
        File.WriteAllText(Path.Combine(root, "package.json"), Wire.Encode(new WikipediaCapturePackage(figures ? WikipediaOffline.FiguresSchema : WikipediaOffline.Schema, "es-ES", articles)));
        var prepared = WikipediaOffline.Prepare(Path.Combine(root, "package.json"), Path.Combine(root, "prepared"));
        var core = new Workspace(Path.Combine(root, "state"));
        await core.SyncDocumentLibraryAsync("wiki", Path.Combine(root, "prepared", "documents"), new Fixture.Constant());
        var seal = core.SealWikipediaEvidence("wiki", Path.Combine(root, "prepared", "wikipedia.json"));
        var work = Fixture.Work(root, "wiki"); var rows = new List<object>();
        foreach (var section in prepared.Sections)
        {
            var query = figures ? section.Anchor.Length == 0 ? "Diagrama del ciclo hidrológico" : section.Title + " " + section.Anchor.Replace('_', ' ') : section.Title;
            var answer = await work.ProductSearchAsync(query, default);
            File.WriteAllText(Path.Combine(root, "retrieval-" + prepared.Sections.IndexOf(section) + ".json"), Wire.Encode(new {
                query, expectedPath = section.Path, status = answer.Status,
                candidates = answer.Citations.Select(c => new { c.UnitPath, c.Id, c.QueryWordMatch }).ToList() }));
            var candidate = answer.Citations.First(c => c.UnitPath == section.Path);
            var view = work.Evidence(candidate.ResultId, candidate.Id, default).View;
            var pass = view.Wikipedia?.OldId == section.OldId && view.Wikipedia.Section == section.Anchor
                && view.Wikipedia.CaptureSha256 == section.CaptureSha256 && view.Wikipedia.License == "CC-BY-SA-4.0"
                && view.Page is null && view.Link?.StartsWith("/api/") == true && answer.Answer is null && answer.SourcePage is null
                && (section.Figure is null ? view.Wikipedia.Figure is null : view.Wikipedia.Figure?.Id == section.Figure.Metadata.Id
                    && FigureFixture.Sha(work.WikipediaFigureBytes(candidate.ResultId, candidate.Id, section.Figure.Metadata.Id, default)) == section.Figure.Metadata.Sha256);
            rows.Add(new { title = section.Title, revision = section.OldId, section = section.Anchor, pass, origin = view.Wikipedia, publication = candidate.ResultId, evidenceId = candidate.Id });
            if (!pass) throw new Exception("Real native citation failed");
        }
        File.WriteAllText(Path.Combine(root, "real-result.json"), Wire.Encode(new { passed = rows.Count, total = rows.Count, rows, seal,
            corpus = "Previously captured Wikipedia es-ES, attribution retained", noNetwork = true, model = "Constant in-memory fixture; no generation or semantic-quality claim", nativeFigures = figures }));
        Console.WriteLine($"PASS {rows.Count}/{rows.Count} real attributed offline sections ({articles.Count} articles); no PDF, no network or model");
    }
}
