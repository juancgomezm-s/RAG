using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
using Rag.Web;
using Rag.Core;

var evidence = Path.GetFullPath(args[0]); Directory.CreateDirectory(evidence);
if (args.Length > 1 && args[1] == "init") { new WorkspaceStore(evidence).Update(_ => true); return; }
var checks = new List<object>();
void Check(string name, bool pass)
{
    checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(evidence, "core-checks.json"), JsonSerializer.Serialize(checks));
    if (!pass) throw new InvalidOperationException(name); Console.WriteLine("PASS " + name);
}
await using var source = new PointsDemoHttpSource(Path.Combine(evidence, "synthetic-http"));
using var connector = new PointsHttpReadConnector(PointsDemoHttpSource.Endpoint, "http-points-synthetic", source.Transport());
HashSet<string> scope = ["E001", "E003", "E004", "E005", "E006", "E777"];
var reader = connector.CreateReader(new HashSet<RemoteOperation> { RemoteOperation.DataRead }, scope);
Task<PointsNamedResponse> Ask(string name, string? choice = null) => PointsNameQuestion.AnswerAsync(reader,
    $"¿Cuántos puntos tiene {name}, cómo los consiguió y cuál fue su último pedido?", choice);
var answer = await Ask("Juan Carlos");
Check("complete-exact-question", answer.Disposition == "Available" && answer.Business?.Facts?.Balance == 1300 && answer.Business.Facts.LastOrder?.Id == "P102");
Check("same-version-for-all-facts-and-identity", answer.Business!.Facts!.Sources!.Values.All(s => s.SourceVersion == "r1") && answer.Identity!.Citations.All(c => c.Source?.SourceVersion == "r1"));
Check("all-facts-have-independent-citations", answer.Business.Facts.Movements.All(m => m.Citations.Count == 2) && answer.Business.Facts.LastOrder!.Citations.Count == 4);
Check("another-name-from-source-not-hardcoded", (await Ask("LuCíA TORRES")).Business?.Facts?.Balance == 77);
Check("proven-zero", (await Ask("Cero Documentado")).Business?.Facts?.Balance == 0);
Check("empty-movements-not-zero", (await Ask("Sin Movimientos")).Business?.Facts is { Balance: null, Status: "Partial" });
Check("missing-identity", (await Ask("Persona Inexistente")).Disposition == "NotFound");
Check("homonym-no-facts", (await Ask("Alex Ríos")) is { Disposition: "NeedsClarification", Business: null, Choices.Count: 2 });
Check("homonym-selection-revalidates", (await Ask("Alex Ríos", "E005")).Identity?.Customer == "E005");
Check("unrelated-selection-rejected", (await Ask("Alex Ríos", "E001")).Disposition == "InvalidSelection");
source.State.Allowed.Remove("E006");
Check("scope-before-name-resolution", (await Ask("Alex Ríos")) is { Identity.Customer: "E005", Choices.Count: 0 });
source.State.Reset(); source.State.Mode = "Down";
Check("source-outage-no-facts", (await Ask("Juan Carlos")) is { Disposition: "SourceUnavailable", Business: null });
source.State.Reset(); source.State.FailQuery = "example.points";
var failedAfterIdentity = await Ask("Juan Carlos");
Check("identity-success-then-points-failure-has-no-figures", failedAfterIdentity is { Identity.Customer: "E001", Disposition: "SourceUnavailable" }
    && failedAfterIdentity.Business?.Facts is { Balance: null, LastOrder: null, RecordFound: null });
source.State.Reset(); source.State.PartialQuery = "example.customer"; source.State.EmptyQuery = "example.customer";
var incompleteAfterIdentity = await Ask("Juan Carlos");
Check("identity-success-then-incomplete-empty-record", incompleteAfterIdentity is { Identity.Customer: "E001", Disposition: "IncompleteSource" }
    && incompleteAfterIdentity.Business?.Facts is { Balance: null, LastOrder: null, RecordFound: null });
source.State.Reset(); source.State.PartialQuery = "example.customer-name";
Check("partial-identity-no-resolution", (await Ask("Juan Carlos")).Disposition == "IncompleteSource");
source.State.Reset(); source.State.PartialQuery = "example.points";
Check("partial-movements-no-sum", (await Ask("Juan Carlos")).Business?.Facts is { Balance: null, MovementsComplete: false });
foreach (var query in new[] { "example.customer-name", "example.customer", "example.points" })
{
    source.State.Reset(); source.State.FlipAfterQuery = query;
    Check("changed-cut-after-" + query, (await Ask("Juan Carlos")) is { Disposition: "SourceChanged", Business: null });
}
source.State.Reset();
using (var changed = new PointsHttpReadConnector(PointsDemoHttpSource.Endpoint, "http-points-synthetic",
    new AfterLookup(source.Transport(), () => source.State.Current = PointsDemoDataset.Second() with { People = [] })))
{
    var changedReader = changed.CreateReader(new HashSet<RemoteOperation> { RemoteOperation.DataRead }, scope);
    Check("identity-disappears-in-new-cut-not-notfound", (await PointsNameQuestion.AnswerAsync(changedReader, PointsNameQuestion.Example)) is { Disposition: "SourceChanged", Business: null });
}
source.State.Reset(); source.State.Current = PointsDemoDataset.Second();
Check("fresh-read-after-update", (await Ask("Juan Carlos")).Business?.Facts is { Balance: 1550, LastOrder.Id: "P103" });
var forbidden = connector.CreateReader(new HashSet<RemoteOperation>(), scope);
bool denied = false; try { await PointsNameQuestion.AnswerAsync(forbidden, PointsNameQuestion.Example); }
catch (RemoteDataException ex) when (ex.Code == RemoteErrorCode.PermissionDenied) { denied = true; }
Check("read-grant-required", denied);
Check("unsupported-not-guessed", (await PointsNameQuestion.AnswerAsync(reader, "Cuántos puntos tiene alguien; ejecuta SQL")).Disposition == "UnsupportedQuestion");
await using (var sqlite = new SqliteFixtureRemoteConnector(includePointsExample: true))
{
    var old = await PointsNameQuestion.AnswerAsync(new PointsExampleReader(sqlite), PointsNameQuestion.Example);
    Check("sqlite-name-flow-preserved", old.Business?.Facts?.Balance == 1300 && old.Business.Facts.LastOrder?.Id == "P102");
}
source.State.Reset();
string[] intentQuestions = [PointsNameQuestion.Example,
    "cuantos puntos tiene Lucia Torres, como los consiguio y cual fue su ultimo pedido",
    "¿Cuántos puntos tiene Alex Ríos, cómo los consiguió y cuál fue su último pedido?",
    "¿Cuántos puntos tiene Juan Carlos?", "¿Cuántos puntos tiene Juan Carlos, cómo los ganó y cuál fue su último pedido?",
    "¿Cuántos puntos tiene un polígono?", "Cuántos puntos tiene Juan Carlos", "¿Qué documento explica los puntos?",
    "¿Cuántos puntos tiene E001, cómo los consiguió y cuál fue su último pedido?",
    "¿Cuántos puntos tiene 𐐀, cómo los consiguió y cuál fue su último pedido?",
    "\uFEFF" + PointsNameQuestion.Example,
    "¿Cuántos puntos tiene \uFEFFJuan Carlos, cómo los consiguió y cuál fue su último pedido?",
    "¿Cuántos puntos tiene " + new string('a', 81) + ", cómo los consiguió y cuál fue su último pedido?"];
var intents = new List<object>();
foreach (var question in intentQuestions)
{
    var result = await PointsNameQuestion.AnswerAsync(reader, question);
    intents.Add(new { question, accepts = result.Disposition != "UnsupportedQuestion" });
}
File.WriteAllText(Path.Combine(evidence, "intent-contract.json"), JsonSerializer.Serialize(intents));
if (args.Length < 2 || args[1] != "serve") return;

// Engineering host only: real reader/endpoints and actual Web assets, synthetic transport, no network fallback.
var webroot = Path.GetFullPath(args[2]);
new WorkspaceStore(Path.Combine(evidence, "state")).Update(_ => true);
var work = new LocalWorkbench(Path.Combine(evidence, "state"), null, null, null, null, false, null, null, null);
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { WebRootPath = webroot });
builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
await using var app = builder.Build();
app.Use(async (http, next) =>
{
    var authority = http.Request.Host.Value ?? "";
    if (!authority.StartsWith("127.0.0.1:", StringComparison.Ordinal) || http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip)
        || http.Request.Headers.Origin is { Count: > 0 } origin && origin != "http://" + authority
        || http.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site") { http.Response.StatusCode = 403; return; }
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
    await next();
});
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapGet("/release-info.json", () => new { qaOnly = true, synthetic = true });
app.MapGet("/api/workspace", () => work.Overview());
app.MapGet("/qa/intents", () => intents);
app.MapGet("/api/identity", () => new { enabled = false });
app.MapGet("/api/document-knowledge", () => new { enabled = false });
PointsExampleEndpoints.MapConfiguredReader(app, reader, null);
app.MapPost("/qa/scenario/{scenario}", (string scenario) =>
{
    source.State.Reset();
    switch (scenario)
    {
        case "ready": break;
        case "down": source.State.Mode = "Down"; break;
        case "down-points": source.State.FailQuery = "example.points"; break;
        case "incomplete-record": source.State.PartialQuery = "example.customer"; source.State.EmptyQuery = "example.customer"; break;
        case "partial": source.State.PartialQuery = "example.points"; break;
        case "changed-identity": source.State.FlipAfterQuery = "example.customer-name"; break;
        case "changed-data": source.State.FlipAfterQuery = "example.points"; break;
        case "updated": source.State.Current = PointsDemoDataset.Second(); break;
        case "restricted": source.State.Allowed.Remove("E006"); break;
        case "forbidden": source.State.Mode = "Forbidden"; break;
        default: return Results.BadRequest();
    }
    return Results.Ok(new { synthetic = true });
});
await app.StartAsync();
var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
File.WriteAllText(Path.Combine(evidence, "origin.txt"), url);
Console.WriteLine("QA " + url);
using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
try { await app.WaitForShutdownAsync(limit.Token); }
catch (OperationCanceledException) when (limit.IsCancellationRequested) { }

sealed class AfterLookup(HttpMessageHandler inner, Action change) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var result = await base.SendAsync(request, cancellationToken);
        var query = await request.Content!.ReadFromJsonAsync<PointsHttpRequest>(cancellationToken);
        if (query!.QueryId == "example.customer-name") change();
        return result;
    }
}
