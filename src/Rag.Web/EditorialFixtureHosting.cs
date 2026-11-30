using Rag.Core;

namespace Rag.Web;

internal static class EditorialFixtureHosting
{
    private const string MarkerName = "editorial-fixture.txt";
    private const string MarkerValue = "rag-editorial-fictional-v1";

    internal static void VerifyState(string state)
    {
        var root = Paths.Full(state);
        Paths.NoLinks(root);
        var marker = new FileInfo(Path.Combine(root, MarkerName));
        Wire.Require(marker.Exists && marker.Length <= 64 && !marker.Attributes.HasFlag(FileAttributes.ReparsePoint)
            && File.ReadAllText(marker.FullName).Trim() == MarkerValue,
            "El ensayo editorial requiere un estado ficticio marcado localmente por el host.");
    }

    internal static void MapReaderPage(WebApplication app)
    {
        app.MapGet("/", () => Results.Redirect("/editorial.html"));
        MapFile("/editorial.html", "text/html; charset=utf-8");
        MapFile("/editorial.js", "text/javascript; charset=utf-8");
        MapFile("/editorial.css", "text/css; charset=utf-8");
        MapFile("/app.css", "text/css; charset=utf-8");

        void MapFile(string route, string contentType)
        {
            var file = Path.Combine(app.Environment.WebRootPath, route[1..]);
            app.MapGet(route, () => Results.File(file, contentType));
        }
    }
}
