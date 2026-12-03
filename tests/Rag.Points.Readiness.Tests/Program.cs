using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
using Rag.Web;

var evidence = Path.GetFullPath(args[0]); Directory.CreateDirectory(evidence);
if (args.Length > 1 && args[1] == "init") { new Rag.Core.WorkspaceStore(evidence).Update(_ => true); return; }
var checks = new List<object>();
void Check(string name, bool pass) {
    checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(evidence, "core-checks.json"), JsonSerializer.Serialize(checks));
    if (!pass) throw new InvalidOperationException(name); Console.WriteLine("PASS " + name);
}
await using var source = new PointsDemoHttpSource(Path.Combine(evidence, "synthetic-http"));
using var probe = PointsSourceReadiness.SyntheticHttp(source);
var observations = new List<PointsReadinessView>();
Check("configuration-does-not-query", probe.Describe() is { Loaded: true, Enabled: true, State: "Loaded", CheckedUtc: null } && source.Requests.Count == 0);
foreach (var (scenario, expected) in new[] { ("ready", "Ready"), ("partial", "Partial"), ("denied", "AccessDenied"), ("down", "Unavailable"), ("changed", "Changed"), ("empty", "Partial"), ("timeout", "Unavailable"), ("recovered", "Ready") }) {
    Scenario(scenario); var value = await probe.VerifyAsync(default); observations.Add(value);
    Check(scenario, value.State == expected && value.CheckedUtc is not null && (value.State == "Ready" ? value.Cut == "DeclaredSameCut" : value.Cut == "Unverified"));
}
Scenario("ready"); source.State.HangQuery = "example.points";
using (var cancel = new CancellationTokenSource()) {
    var waiting = probe.VerifyAsync(cancel.Token); await source.State.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check("concurrent-probe-does-not-queue", (await probe.VerifyAsync(default)).State == "Busy");
    cancel.Cancel(); bool cancelled = false; try { await waiting; } catch(OperationCanceledException) { cancelled = true; }
    Check("caller-cancellation-not-success", cancelled);
}
Scenario("ready"); Check("gate-released-after-cancellation", (await probe.VerifyAsync(default)).State == "Ready");
using (var disabled = PointsSourceReadiness.Disabled()) {
    var n = source.Requests.Count; Check("disabled-no-read", (await disabled.VerifyAsync(default)) is { State: "Disabled", CanVerify: false } && source.Requests.Count == n);
}
using (var unverified = PointsSourceReadiness.Unverified()) {
    var n = source.Requests.Count; Check("generic-reader-no-safe-probe-no-read", (await unverified.VerifyAsync(default)) is { State: "Loaded", CanVerify: false, CheckedUtc: null } && source.Requests.Count == n);
}
await using (var sqlite = new SqliteFixtureRemoteConnector(includePointsExample: true))
using (var closed = PointsSourceReadiness.ClosedSqlite(new PointsExampleReader(sqlite))) {
    Check("closed-sqlite-not-external-cut", (await closed.VerifyAsync(default)) is { State: "Ready", Cut: "ClosedFixture" });
}
var wire = JsonSerializer.Serialize(observations);
Check("no-person-facts-or-provider-details", !new[] { "E001", "Juan", "P102", "1300", "movement_id", "points.synthetic", "http-points-synthetic", "r1", "r2" }.Any(x => wire.Contains(x, StringComparison.Ordinal)));
Check("no-identity-lookup-or-inference", !JsonSerializer.Serialize(source.Requests).Contains("example.customer-name", StringComparison.Ordinal));
Check("administrator-route-classification", AccessRouteClassifier.Classify("/api/admin/points-source", "GET") == AccessRole.Administrator && AccessRouteClassifier.Classify("/api/admin/points-source/verify", "POST") == AccessRole.Administrator);
Scenario("ready");
if (args.Length < 2 || args[1] != "serve") return;
source.Requests.Clear();
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath(args[2]) });
var port = int.Parse(args[3]); if (port is < 5185 or > 5193) throw new ArgumentException("Private QA port required");
var authority = "127.0.0.1:" + port;
builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://" + authority);
await using var app = builder.Build();
var admin = true; var service = false; var mode = args.Length > 4 ? args[4] : "synthetic";
using var unknown = PointsSourceReadiness.Unverified(); using var absent = PointsSourceReadiness.Disabled();
// These selectors exist only in this synthetic QA host, never in the product.
app.Use(async (http, next) => {
    if (http.Connection.RemoteIpAddress is not { } ip || !IPAddress.IsLoopback(ip) || http.Request.Host.Host != "127.0.0.1") { http.Response.StatusCode = 403; return; }
    if (http.Request.Headers["Sec-Fetch-Site"].ToString() is "cross-site" or "same-site") { http.Response.StatusCode = 403; return; }
    http.Response.Headers.CacheControl = "no-store";
    if (service) http.Items[RequestIdentity.PrincipalKey] = new IdentityPrincipal("synthetic-service", "synthetic-service", [], "Bearer") { ServiceGrants = [] };
    await next();
});
app.UseDefaultFiles(); app.UseStaticFiles();
app.MapGet("/release-info.json", () => new { qaOnly = true, synthetic = true });
app.MapGet("/api/identity", () => new { enabled = false });
app.MapPost("/qa/{scenario}", (string scenario) => { Scenario(scenario); admin = scenario != "no-admin"; service = scenario == "service"; return Results.Ok(); });
app.MapGet("/qa/count", () => new { count = source.Requests.Count });
PointsSourceReadinessEndpoints.Map(app, mode == "unknown" ? unknown : mode == "disabled" ? absent : probe, authority, _ => admin);
await app.StartAsync();
File.WriteAllText(Path.Combine(evidence, "server.json"), JsonSerializer.Serialize(new { origin = "http://" + authority, pid = Environment.ProcessId, mode }));
await app.WaitForShutdownAsync();

void Scenario(string scenario) {
    source.State.Reset();
    switch (scenario) {
        case "down": source.State.Mode = "Down"; break;
        case "denied": source.State.Mode = "Forbidden"; break;
        case "partial": source.State.PartialQuery = "example.points"; break;
        case "changed": source.State.FlipAfterQuery = "example.customer"; break;
        case "empty": source.State.EmptyQuery = "example.customer"; break;
        case "timeout": source.State.HangQuery = "example.points"; break;
    }
}
