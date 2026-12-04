using System.Net;
using Microsoft.Extensions.FileProviders;
using Rag.Core;
using Rag.Web;

static class TestHost
{
    internal static async Task Run(string root, int port, string? capture = null, bool figures = false)
    {
        if (port is 5078 or 5079 or 5197 || Directory.Exists(root)) throw new Exception("New synthetic state and own loopback port required");
        WikipediaPrepared prepared;
        var library = capture is null ? "water" : "wiki";
        if (capture is null) prepared = figures ? FigureFixture.Prepare(Path.Combine(root, "v1")) : Fixture.Prepare(Path.Combine(root, "v1"));
        else { await RealCapture.Run(root, capture, figures); prepared = Wire.Decode<WikipediaPrepared>(File.ReadAllText(Path.Combine(root, "prepared", "wikipedia.json"))); }
        var manifest = capture is null ? Path.Combine(root, "v1", "prepared", "wikipedia.json") : Path.Combine(root, "prepared", "wikipedia.json");
        var source = Path.Combine(Path.GetDirectoryName(manifest)!, "documents");
        var core = new Workspace(Path.Combine(root, "state"));
        if (capture is null) { await core.SyncDocumentLibraryAsync(library, source, new Fixture.Constant()); core.SealWikipediaEvidence(library, manifest); }
        var work = Fixture.Work(root, library);
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();
        app.Use(async (http, next) =>
        {
            using var reader = DocumentReaderScope.Enter(new(new HashSet<string> { "reader" }));
            try { await next(); }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            { http.Response.StatusCode = 409; await http.Response.WriteAsJsonAsync(new { error = "Fuente no disponible para esta versión o acceso." }); }
        });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "wwwroot")) });
        var settings = new ProductSettings { StateDirectory = Path.Combine(root, "state") }; settings.Overlay(new() { ["--state"] = settings.StateDirectory });
        var context = new ProductContext { Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = new(1), IsAdmin = _ => false,
            CanContribute = _ => false, IdentityEnabled = false, Ui = "product", McpEnabled = false, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false };
        ProductEndpoints.Map(app, context);
        QuerySessionEndpoints.Map(app, work, new QuerySessionStore(settings.StateDirectory), context.Authority, context.Gate, _ => false);
        VisualEvidenceEndpoints.MapReadOnly(app, work);
        app.MapGet("/api/identity", () => new { enabled = false });
        app.MapGet("/api/evidence/{result}/{evidence}", (string result, string evidence) => work.Evidence(result, evidence, default).View);
        app.MapGet("/api/evidence/{result}/{evidence}/text", (string result, string evidence) => Results.Bytes(work.Evidence(result, evidence, default, true).Original!, "text/plain; charset=utf-8"));
        // Test controls only in this synthetic executable, never Rag.Web.
        app.MapPost("/test/revoke", () => { core.SetDocumentLibraryAccess(library, prepared.Sections[0].Path, false); return Results.Ok(); });
        app.MapPost("/test/restore", () => { core.SetDocumentLibraryAccess(library, prepared.Sections[0].Path, true); return Results.Ok(); });
        if (figures)
        {
            var referenceFile = capture is null ? Path.Combine(root, "v1", "image.png") : Path.Combine(root, "figure.png");
            // Independent input bytes, solely an oracle in this test executable (never a product route).
            app.MapGet("/test/reference", () => Results.Bytes(File.ReadAllBytes(referenceFile), "image/png"));
            app.MapGet("/test/info", () => new { path = prepared.Sections[0].Path, noFigurePath = prepared.Sections[1].Path, figure = prepared.Sections[0].Figure!.Metadata });
            if (capture is null) app.MapPost("/test/version", async () =>
            {
                var next = FigureFixture.Prepare(Path.Combine(root, "v2"), 102, 20, 200);
                foreach (var document in prepared.Sections) File.Delete(Path.Combine(source, document.Path)); // this harness's known files only
                foreach (var file in Directory.GetFiles(Path.Combine(root, "v2", "prepared", "documents"))) File.Copy(file, Path.Combine(source, Path.GetFileName(file)));
                await core.SyncDocumentLibraryAsync(library, source, new Fixture.Constant());
                core.SealWikipediaEvidence(library, Path.Combine(root, "v2", "prepared", "wikipedia.json")); prepared = next;
                referenceFile = Path.Combine(root, "v2", "image.png");
                return Results.Ok();
            });
        }
        await app.RunAsync();
    }
}
