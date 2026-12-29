using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

static class MassUploadSuite
{
    internal static async Task Run(string output, bool migrateCatalog = false)
    {
        if (Directory.Exists(output)) throw new InvalidOperationException("Use a fresh synthetic test directory.");
        Directory.CreateDirectory(output);
        var source = Path.Combine(output, "input-one");
        Directory.CreateDirectory(source);
        var checks = new List<string>();
        void Check(string name, bool pass)
        {
            if (!pass) throw new InvalidOperationException(name);
            checks.Add(name);
            File.WriteAllText(Path.Combine(output, "checks.json"), Wire.Encode(checks));
            Console.WriteLine("PASS " + name);
        }

        var work = MigrationFixture.Work(output, "one");
        var core = MigrationFixture.Core(work);
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var origin = $"http://127.0.0.1:{port}";
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();
        ProductEndpoints.Map(app, MigrationHost.Context(work, output, port, _ => true, _ => true));
        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri(origin) };
            client.DefaultRequestHeaders.Add("Origin", origin);
            async Task<JsonElement> Read(string route)
            {
                using var response = await client.GetAsync(route);
                return await Parse(response);
            }
            async Task<JsonElement> Post(string route, object body)
            {
                using var response = await client.PostAsJsonAsync(route, body);
                return await Parse(response);
            }
            static async Task<JsonElement> Parse(HttpResponseMessage response)
            {
                var text = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {response.StatusCode}: {text}");
                return JsonDocument.Parse(text).RootElement.Clone();
            }
            async Task<HttpResponseMessage> Upload(Guid id, IEnumerable<int> numbers, string suffix = "")
            {
                using var form = new MultipartFormDataContent();
                form.Add(new StringContent(id.ToString("D")), "batchId");
                form.Add(new StringContent("es"), "language");
                foreach (var n in numbers)
                    form.Add(new ByteArrayContent(Encoding.UTF8.GetBytes($"FICTICIO MASIVO{n:00} conocimiento comprobable {suffix}")), "files", $"doc-{n:00}.txt");
                return await client.PostAsync("/api/documents/upload", form);
            }

            var initial = await Read("/api/documents");
            Check("new-library-advertises-indexed-capacity-without-writing", initial.GetProperty("limits").GetProperty("maxDocuments").GetInt32() == Workspace.IndexedLibraryDocumentLimit
                && core.GetDocumentLibraryAdministration("one") is null);
            for (var i = 1; i <= 10; i++) File.WriteAllText(Path.Combine(source, $"local-{i}.txt"), $"FICTICIO LOCAL{i}");
            var plan = await Post("/api/documents/plan", new { });
            Check("preview-new-folder-above-eight-is-read-only", plan.GetProperty("add").GetArrayLength() == 10 && core.GetDocumentLibraryAdministration("one") is null);

            var first = Guid.NewGuid();
            using var firstResponse = await Upload(first, Enumerable.Range(1, 8));
            var firstReceipt = await Parse(firstResponse);
            Check("first-upload-registers-sqlite", core.IsIndexedDocumentLibrary("one") && firstReceipt.GetProperty("uploaded").GetArrayLength() == 8);
            if (migrateCatalog) Check("catalog-migration-after-first-batch",CatalogSuite.Migrate(core,rollback:true).State=="RolledBack"&&CatalogSuite.Migrate(core).State=="Converted");
            using var replay = await Upload(first, Enumerable.Range(1, 8));
            Check("lost-response-retry-replays-identical-paths", (await Parse(replay)).GetRawText() == firstReceipt.GetRawText());
            using var conflict = await Upload(first, Enumerable.Range(1, 8), "alterado");
            Check("changed-batch-rejected", conflict.StatusCode == HttpStatusCode.Conflict);
            using var second = await Upload(Guid.NewGuid(), Enumerable.Range(9, 5));
            Check("second-batch-completes-transfer", (await Parse(second)).GetProperty("uploaded").GetArrayLength() == 5);
            Check("no-duplicates-and-no-auto-publication", core.PreviewDocumentSource("one", source).Count == 23 && core.GetDocumentLibraryStatus("one").PublishedId is null);
            plan = await Post("/api/documents/plan", new { });
            Check("all-files-in-publication-preview", plan.GetProperty("add").GetArrayLength() == 23);
            var started = await Post("/api/documents/publish", new { planId = plan.GetProperty("planId").GetString(), visible = true });
            Check("durable-publication-started", started.GetProperty("background").GetBoolean());
            JsonElement job = default;
            for (var i = 0; i < 200; i++)
            {
                job = (await Read("/api/documents/publish/status")).GetProperty("publishing");
                if (job.GetProperty("state").GetString() != "Running") break;
                await Task.Delay(100);
            }
            Check("durable-publication-completed", job.GetProperty("state").GetString() == "Done" && job.GetProperty("completed").GetInt32() == 23);
            if (migrateCatalog)
            {
                var paged=await Read("/api/documents?offset=3&limit=5&filter=doc-");
                Check("catalog-http-page",paged.GetProperty("page").GetProperty("total").GetInt32()==13 && paged.GetProperty("published").GetArrayLength()==5);
            }
            var fresh = new Workspace(Path.Combine(output, "state"));
            Check("reopen-preserves-complete-library", fresh.IsIndexedDocumentLibrary("one") && fresh.GetDocumentLibraryStatus("one").AccessibleDocuments == 23);
            var hit = fresh.SearchDocumentLibraryLexical("one", new("MASIVO13", DocumentHybridMode.Lexical)).Search!.Hits.Single();
            var citation = fresh.ResolveDocumentLibraryCitation("one", hit.Citation.Id);
            Check("last-document-citation-exact", citation.Segment.Text.Contains("MASIVO13", StringComparison.Ordinal) && citation.Document.Path.EndsWith("/doc-13.txt", StringComparison.Ordinal));
        }
        finally { await app.StopAsync(); }
        File.WriteAllText(Path.Combine(output, "result.json"), Wire.Encode(new { passed = checks.Count, synthetic = true, documents = 23 }));
    }
}
