using System.Net;
using Microsoft.Extensions.FileProviders;
using Rag.Core;
using Rag.Web;

static class ImportHost
{
    internal static async Task Run(string root, int port, string? packageSource)
    {
        if (port is 5078 or 5079 or 5197) throw new Exception("Reserved port");
        var (work, core) = await ImportFixture.Seed(root);
        if (packageSource is null) { FigureFixture.Prepare(Path.Combine(root, "donor")); packageSource = Path.Combine(root, "donor"); }
        var packet = Path.Combine(root, "packet"); Directory.CreateDirectory(packet);
        foreach (var file in ImportFixture.Files(Path.GetFullPath(packageSource))) { var target = WikipediaOffline.Child(packet, file.Path); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.WriteAllBytes(target, file.Bytes); }
        var admin = true;
        var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        await using var app = builder.Build();
        app.Use(async (http, next) => { using var reader = DocumentReaderScope.Enter(new(new HashSet<string> { "reader" }));
            try { await next(); } catch (Exception ex) when (ex is InvalidOperationException or IOException) { http.Response.StatusCode = 409; await http.Response.WriteAsJsonAsync(new { error = ex.Message }); } });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.Combine(AppContext.BaseDirectory, "wwwroot")) });
        var state = Path.Combine(root, "state"); var settings = new ProductSettings { StateDirectory = state }; settings.Overlay(new() { ["--state"] = state });
        var context = new ProductContext { Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = new(1), IsAdmin = _ => admin, CanContribute = _ => admin,
            IdentityEnabled = false, Ui = "product", McpEnabled = false, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false };
        ProductEndpoints.Map(app, context); QuerySessionEndpoints.Map(app, work, new QuerySessionStore(state), context.Authority, context.Gate, _ => admin); VisualEvidenceEndpoints.MapReadOnly(app, work);
        app.MapGet("/api/identity", () => new { enabled = false });
        app.MapGet("/api/evidence/{result}/{evidence}", (string result, string evidence) => work.Evidence(result, evidence, default).View);
        // Test executable only, never product routes or authentication by a request header.
        app.MapPost("/test/reader", () => { admin = false; return Results.Ok(); });
        app.MapPost("/test/admin", () => { admin = true; return Results.Ok(); });
        app.MapPost("/test/fail", () => { core.ProductPublishCheckpoint = p => { if (p == "BeforeSeal") { core.ProductPublishCheckpoint = null; throw new IOException("Synthetic before-seal failure"); } }; return Results.Ok(); });
        app.MapGet("/test/state", () => new { publication = core.GetDocumentLibraryStatus("wiki")!.PublishedId, documents = core.DocumentLibraryDocuments("wiki").Count });
        await app.RunAsync();
    }
}
