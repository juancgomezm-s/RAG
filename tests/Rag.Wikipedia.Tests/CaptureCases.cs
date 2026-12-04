using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Rag.Core;

static class CaptureCases
{
    sealed class Transport(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        internal readonly List<Uri> Calls = [];
        internal bool Anonymous = true;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); Calls.Add(request.RequestUri!);
            Anonymous &= request.Method == HttpMethod.Get && !request.Headers.Contains("Authorization") && !request.Headers.Contains("Cookie")
                && request.Headers.UserAgent.ToString().Contains("github.com/juancgomezm-s/RAG", StringComparison.Ordinal);
            var response = respond(request, Calls.Count); response.RequestMessage = request; return Task.FromResult(response);
        }
    }
    static HttpResponseMessage Response(byte[] bytes, string mime = "application/json", HttpStatusCode status = HttpStatusCode.OK)
    { var r = new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) }; r.Content.Headers.ContentType = new MediaTypeHeaderValue(mime); return r; }

    internal static async Task Run(string root)
    {
        if (Directory.Exists(root)) throw new Exception("New output required"); Directory.CreateDirectory(root);
        var rows = new List<object>();
        void Check(string name, bool pass) { rows.Add(new { name, pass }); File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(rows)); if (!pass) throw new Exception(name); Console.WriteLine("PASS " + name); }
        FigureFixture.Prepare(Path.Combine(root, "fixture"));
        var parsed = JsonNode.Parse(File.ReadAllBytes(Path.Combine(root, "fixture", "capture.json")))!; parsed["parse"]!["pageid"] = 77;
        var article = WikipediaOffline.Utf8.GetBytes(parsed.ToJsonString());
        var revision = WikipediaOffline.Utf8.GetBytes("{\"query\":{\"pages\":[{\"pageid\":77,\"ns\":0,\"title\":\"Agua sintética\",\"revisions\":[{\"revid\":101}]}]}}");
        var metadataNode = JsonNode.Parse(File.ReadAllBytes(Path.Combine(root, "fixture", "commons.json")))!;
        var metadataImage = metadataNode["query"]!["pages"]![0]!["imageinfo"]![0]!;
        metadataImage["thumburl"] = metadataImage["thumburl"]!.GetValue<string>() + "?utm_source=commons.wikimedia.org&utm_campaign=imageinfo&utm_content=thumbnail";
        var metadata = WikipediaOffline.Utf8.GetBytes(metadataNode.ToJsonString());
        var png = File.ReadAllBytes(Path.Combine(root, "fixture", "image.png"));
        var plain = new WikipediaCaptureRequest(WikipediaCapture.Schema, [new(101, ["Proceso_del_agua", "Otra_sección"])]);
        var media = plain with { Articles = [plain.Articles[0] with { Thumbnail = new("Proceso_del_agua", "Fixture.png", 128) }] };
        HttpResponseMessage Good(HttpRequestMessage req, int _) => Response(req.RequestUri!.Host switch {
            "es.wikipedia.org" => req.RequestUri.Query.Contains("action=query", StringComparison.Ordinal) ? revision : article,
            "commons.wikimedia.org" => metadata, _ => png }, req.RequestUri.Host == "thumb.wikimedia.org" ? "image/png" : "application/json");
        async Task<(WikipediaCaptureResult Result, Transport Transport)> Capture(string name, WikipediaCaptureRequest request, Func<HttpRequestMessage, int, HttpResponseMessage> send)
        { var handler = new Transport(send); using var client = new HttpClient(handler); var result = await WikipediaCapture.CaptureAsync(request, Path.Combine(root, name), client, (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, default); return (result, handler); }
        async Task Reject(string name, WikipediaCaptureRequest request, Func<HttpRequestMessage, int, HttpResponseMessage> send, int expectedCalls)
        {
            var handler = new Transport(send); using var client = new HttpClient(handler); var dest = Path.Combine(root, name); var rejected = false;
            try { await WikipediaCapture.CaptureAsync(request, dest, client, (_, _) => Task.CompletedTask, default); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException) { rejected = true; }
            Check(name, rejected && !Directory.Exists(dest) && handler.Calls.Count == expectedCalls && !Directory.GetDirectories(root, ".wikipedia-capture-*").Any());
        }
        var text = await Capture("no-media", plain, Good);
        Check("default-only-article-and-revision-requests-no-media", text.Transport.Calls.Count == 2 && text.Result.Figures == 0 && Directory.GetFiles(text.Result.Directory).Length == 2);
        Check("revision-proof-bytes-in-receipt-not-package", text.Result.RevisionChecks.Single().Json == WikipediaOffline.Utf8.GetString(revision)
            && text.Result.RevisionChecks.Single().Sha256 == FigureFixture.Sha(revision));
        Check("source-bytes-and-hash-unchanged", File.ReadAllBytes(Path.Combine(text.Result.Directory, "article-1.json")).SequenceEqual(article)
            && text.Result.Files.Single(f => f.File == "article-1.json").Sha256 == FigureFixture.Sha(article));
        Check("same-input-format-accepted-by-shared-prepare", WikipediaOffline.Prepare(Path.Combine(text.Result.Directory, "package.json"), Path.Combine(root, "prepared-text")).Sections.Count == 2);
        var image = await Capture("with-media", media, Good);
        var prepared = WikipediaOffline.Prepare(Path.Combine(image.Result.Directory, "package.json"), Path.Combine(root, "prepared-media"));
        Check("explicit-thumbnail-section-credit-and-bytes", image.Transport.Calls.Count == 4 && image.Result.Figures == 1 && prepared.Sections[0].Figure?.Metadata is { Variant: "thumbnail", License: "CC0-1.0", Width: 128 }
            && File.ReadAllBytes(Path.Combine(image.Result.Directory, "figure-1.png")).SequenceEqual(png));
        Check("anonymous-fixed-hosts-only", image.Transport.Anonymous && image.Transport.Calls.All(u => u.Scheme == "https" && u.IsDefaultPort
            && u.Host is "es.wikipedia.org" or "commons.wikimedia.org" or "thumb.wikimedia.org"));
        Check("Commons-query-preserved-not-forwarded-to-media", image.Transport.Calls.Single(u => u.Host == "thumb.wikimedia.org").Query.Length == 0
            && File.ReadAllBytes(Path.Combine(image.Result.Directory, "commons-1.json")).SequenceEqual(metadata));
        Check("exact-package-files-no-receipt-or-prepared-extras", Directory.GetFiles(image.Result.Directory).Select(Path.GetFileName).Order().SequenceEqual(new[] { "article-1.json", "commons-1.json", "figure-1.png", "package.json" }));
        var (work, core) = await ImportFixture.Seed(Path.Combine(root, "web-import"));
        var plan = ImportFixture.Json(work.PreviewWikipediaImport(ImportFixture.Files(image.Result.Directory), default));
        await work.ConfirmWikipediaImport(new(plan.GetProperty("id").GetString(), true), default); var job = await ImportFixture.Wait(core);
        var citation = (await work.ProductSearchAsync("evaporación", default)).Citations.First(c => c.UnitPath.Contains("section-"));
        Check("captured-package-preview-publish-SQLite-native-citation", job.State == "Done" && work.Evidence(citation.ResultId, citation.Id, default).View.Wikipedia?.Figure?.Sha256 == FigureFixture.Sha(png));
        var retry = await Capture("retry-429", plain, (r, n) => n == 1 ? Response([], status: HttpStatusCode.TooManyRequests) : Good(r, n));
        Check("bounded-retry-429-then-valid", retry.Transport.Calls.Count == 3);
        var lag = await Capture("retry-maxlag", plain, (r, n) => n == 1 ? Response("{\"error\":{\"code\":\"maxlag\"}}"u8.ToArray()) : Good(r, n));
        Check("bounded-retry-API-maxlag", lag.Transport.Calls.Count == 3);
        await Reject("retry-limit-no-partial-package", plain, (_, _) => Response([], status: HttpStatusCode.ServiceUnavailable), 3);
        await Reject("long-Retry-After-stops-without-early-retry", plain, (_, _) => { var r = Response([], status: HttpStatusCode.TooManyRequests); r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(120)); return r; }, 1);
        await Reject("late-article-failure-rejects-entire-package", plain with { Articles = [plain.Articles[0], new(102, ["Proceso_del_agua"])] },
            (r, n) => r.RequestUri!.Query.Contains("oldid=102", StringComparison.Ordinal) ? Response([], status: HttpStatusCode.ServiceUnavailable) : Good(r, n), 5);
        await Reject("redirect-never-followed", plain, (_, _) => { var r = Response([], status: HttpStatusCode.Redirect); r.Headers.Location = new("https://elsewhere.invalid/"); return r; }, 1);
        await Reject("wrong-revision-no-package", plain with { Articles = [new(102, ["Proceso_del_agua"])] }, Good, 1);
        await Reject("article-namespace-only", plain, (r, n) => r.RequestUri!.Query.Contains("action=query", StringComparison.Ordinal) ? Response(WikipediaOffline.Utf8.GetBytes(WikipediaOffline.Utf8.GetString(revision).Replace("\"ns\":0", "\"ns\":2", StringComparison.Ordinal))) : Good(r, n), 2);
        await Reject("independent-revision-proof-cannot-cross-captures", plain, (r, n) => r.RequestUri!.Query.Contains("action=query", StringComparison.Ordinal) ? Response(WikipediaOffline.Utf8.GetBytes(WikipediaOffline.Utf8.GetString(revision).Replace("\"revid\":101", "\"revid\":102", StringComparison.Ordinal))) : Good(r, n), 2);
        await Reject("unknown-section-no-package", plain with { Articles = [new(101, ["No_existe"])] }, Good, 2);
        await Reject("duplicate-revision-before-network", plain with { Articles = [plain.Articles[0], plain.Articles[0]] }, Good, 0);
        await Reject("over-eight-sections-before-network", plain with { Articles = [new(101, Enumerable.Range(1, 9).Select(i => "Seccion" + i).ToList())] }, Good, 0);
        await Reject("arbitrary-URL-is-not-a-Commons-file", media with { Articles = [plain.Articles[0] with { Thumbnail = new("Proceso_del_agua", "https://private.invalid/file.png", 128) }] }, Good, 0);
        await Reject("wrong-section-figure-before-media-request", media with { Articles = [plain.Articles[0] with { Thumbnail = new("Otra_sección", "Fixture.png", 128) }] }, Good, 2);
        await Reject("unlicensed-no-media-download", media, (r, n) => r.RequestUri!.Host == "commons.wikimedia.org" ? Response(WikipediaOffline.Utf8.GetBytes(WikipediaOffline.Utf8.GetString(metadata).Replace("CC0-1.0", "All rights reserved", StringComparison.Ordinal))) : Good(r, n), 3);
        await Reject("foreign-media-host-before-download", media, (r, n) => r.RequestUri!.Host == "commons.wikimedia.org" ? Response(WikipediaOffline.Utf8.GetBytes(WikipediaOffline.Utf8.GetString(metadata).Replace("thumb.wikimedia.org", "elsewhere.invalid", StringComparison.Ordinal))) : Good(r, n), 3);
        await Reject("malformed-PNG-no-partial-package", media, (r, n) => r.RequestUri!.Host == "thumb.wikimedia.org" ? Response("<svg/>"u8.ToArray(), "image/png") : Good(r, n), 4);
        await Reject("oversized-JSON-rejected-before-read", plain, (_, _) => { var r = Response(article); r.Content.Headers.ContentLength = 9 * 1024 * 1024; return r; }, 1);
        using (var cancelled = new CancellationTokenSource())
        using (var handler = new Transport(Good))
        using (var client = new HttpClient(handler))
        {
            cancelled.Cancel(); var dest = Path.Combine(root, "cancelled"); var rejected = false;
            try { await WikipediaCapture.CaptureAsync(media, dest, client, (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, cancelled.Token); }
            catch (OperationCanceledException) { rejected = true; }
            Check("cancellation-no-valid-or-temporary-package", rejected && handler.Calls.Count == 0 && !Directory.Exists(dest) && !Directory.GetDirectories(root, ".wikipedia-capture-*").Any());
        }
        using (var handler = new Transport(Good))
        using (var client = new HttpClient(handler))
        {
            var rejected = false; try { await WikipediaCapture.CaptureAsync(plain, text.Result.Directory, client, (_, _) => Task.CompletedTask, default); } catch (InvalidOperationException) { rejected = true; }
            Check("existing-destination-preserved-no-network", rejected && handler.Calls.Count == 0 && File.Exists(Path.Combine(text.Result.Directory, "package.json")));
        }
        File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = rows.Count, synthetic = true, controlledResponses = true, network = false }));
    }
}
