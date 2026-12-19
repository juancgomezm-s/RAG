using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rag.Core;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;
using Rag.Web;

var mode = args[0]; var root = Path.GetFullPath(args[1]);
if (mode == "prepare")
{
    if (!OperatingSystem.IsWindows() || Directory.Exists(root)) throw new Exception("Fresh Windows fixture required");
    Directory.CreateDirectory(root); Directory.CreateDirectory(Path.Combine(root, "state")); Directory.CreateDirectory(Path.Combine(root, "documents"));
    var sid = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
    Fixture.Save(root, "sid.json", sid); Fixture.Scope(root, sid);
    Fixture.Save(root, "policy.json", new { version = "access-policy/1", grants = new[] { new { principal = sid, role = "reader", space = "library:qa" }, new { principal = "S-1-5-21-100-200-300-500", role = "administrator", space = "*" } } });
    return;
}
if (mode == "seal")
{
    using var service = HttpApiReadService.Open(Path.Combine(root, "host.json"), Path.Combine(root, "state"));
    var config = Fixture.Approve(service, root); Fixture.Save(root, "loyalty.json", config); return;
}
if (mode == "revoke")
{
    using var service = HttpApiReadService.Open(Path.Combine(root, "host.json"), Path.Combine(root, "state"));
    service.Revoke("fixture-loyalty", service.Sources().Single().Revision); return;
}
if (mode == "change-contract")
{
    using var service = HttpApiReadService.Open(Path.Combine(root, "host.json"), Path.Combine(root, "state"));
    _ = Fixture.Approve(service, root, true); return;
}
if (mode == "edge")
{
    var store = new ServiceCredentialStore(Path.Combine(root, "state")); var (v, token) = store.Issue(new("loyalty-no-person", [new("library:qa", "reader")], 1), "synthetic", DateTimeOffset.UtcNow);
    using var process = new System.Diagnostics.Process { StartInfo = new("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true } };
    process.StartInfo.ArgumentList.Add("tests/Rag.LoyaltyHttp.Tests/edge.cjs"); process.StartInfo.ArgumentList.Add(root);
    try { process.Start(); await process.StandardInput.WriteAsync(JsonSerializer.Serialize(new { token })); process.StandardInput.Close(); await process.WaitForExitAsync(); Environment.ExitCode = process.ExitCode; }
    finally { store.Revoke(v.Id, DateTimeOffset.UtcNow); }
    return;
}
if (mode != "suite" || Directory.Exists(root)) throw new Exception("suite/prepare need new directories; seal/edge prepared directory");
Directory.CreateDirectory(root); var t = new Transport();
using var http = new HttpApiReadService(Path.Combine(root, "state"), new([new("fixture-loyalty", "Fictional periods", "https://synthetic.invalid/api/", ["/period"])]), () => new Handler(t));
var sidFixture = "S-1-5-21-123-456-789-1001"; Fixture.Scope(root, sidFixture); var configFixture = Fixture.Approve(http, root); var query = new LoyaltyPeriodQuery(http, configFixture);
var checks = new List<object>(); void Check(string name, bool pass) { checks.Add(new { name, pass }); Fixture.Save(root, "checks.json", checks); Console.WriteLine((pass ? "PASS " : "FAIL ") + name); if (!pass) throw new Exception(name); }
async Task Reject(string name, Func<Task> operation) { var failed = false; try { await operation(); } catch (Exception e) when (e is LoyaltyPeriodDeniedException or HttpApiConflictException or ArgumentException or RemoteDataException or JsonException or IOException) { failed = true; } Check(name, failed); }
LoyaltyPeriodInput Input(string grant = "alpha") { var o = JsonSerializer.SerializeToElement(query.Options(() => sidFixture)); return new(grant, o.GetProperty("scopeSha256").GetString()!, query.MappingSha256, "2026-01-01", "2026-01-31"); }
var input = Input(); var options = JsonSerializer.SerializeToElement(query.Options(() => sidFixture));
Check("options-only-authorized-networks-subjects-no-provider", options.GetProperty("grants").GetArrayLength() == 3 && t.Calls == 0);
await Reject("no-authenticated-person", () => query.ExecuteAsync(input, () => null, default));
await Reject("other-subject-not-a-client-network", () => query.ExecuteAsync(input with { GrantId = "not-granted" }, () => sidFixture, default));
await Reject("other-principal", () => query.ExecuteAsync(input, () => "S-1-5-21-123-456-789-1002", default));
Check("no-provider-calls-without-scope", t.Calls == 0);
Fixture.Scope(root, sidFixture, true, 1, true); await Reject("expired-grant-no-default-permission", () => query.ExecuteAsync(input, () => sidFixture, default)); Check("expired-no-provider", t.Calls == 0); Fixture.Scope(root, sidFixture); input = Input();
await Reject("period-bound", () => query.ExecuteAsync(input with { End = "2027-01-02" }, () => sidFixture, default));
Check("invalid-period-no-provider", t.Calls == 0);
var answer = await query.ExecuteAsync(input, () => sidFixture, default);
Check("complete-period-typed-points-order-and-cut", answer.Points.Points == 25 && answer.LastEligibleOrder.Date == "2026-01-20" && answer.Source.DataCut == "demo-cut-1" && answer.Synthetic);
var beforeCorrection=answer;t.Mode="corrected";var corrected=await query.ExecuteAsync(input,()=>sidFixture,default);t.Mode="";
Check("late-correction-has-own-cut-and-result",corrected.Points.Points==30&&corrected.LastEligibleOrder.Date=="2026-01-12"&&corrected.Source.DataCut=="demo-cut-2");
Check("data-cut-is-not-contract-revision",corrected.Source.Revision==beforeCorrection.Source.Revision&&corrected.Source.ContractSha256==beforeCorrection.Source.ContractSha256&&corrected.Source.ResponseSha256!=beforeCorrection.Source.ResponseSha256);
Check("previous-result-not-mutated-by-correction",beforeCorrection.Points.Points==25&&beforeCorrection.LastEligibleOrder.Date=="2026-01-20"&&beforeCorrection.Source.DataCut=="demo-cut-1");
Check("server-bound-network-subject", t.Last!.Query.Contains("net=red-alpha", StringComparison.Ordinal) && t.Last.Query.Contains("who=person-a", StringComparison.Ordinal));
answer = await query.ExecuteAsync(Input("beta"), () => sidFixture, default);
Check("second-network-confirmed-zero-and-no-eligible-order", answer.Points.State == "Known" && answer.Points.Points == 0 && answer.LastEligibleOrder.State == "None");
answer = await query.ExecuteAsync(Input("unknown"), () => sidFixture, default);
Check("unknown-does-not-become-zero", answer.Points.State == "Unknown" && answer.Points.Points is null && answer.LastEligibleOrder.State == "Unknown");
t.Mode = "partial"; answer = await query.ExecuteAsync(input, () => sidFixture, default); Check("partial-source-no-amounts", answer.State == "Partial" && answer.Points.Points is null && answer.LastEligibleOrder.Date is null);
foreach (var bad in new[] { "cross-network", "cross-period", "bad-points", "bad-date", "no-cut", "extra" }) { t.Mode = bad; await Reject("invalid-response-" + bad, () => query.ExecuteAsync(input, () => sidFixture, default)); }
t.Mode = "down"; await Reject("source-down-no-zero", () => query.ExecuteAsync(input, () => sidFixture, default)); t.Mode = "";
await Reject("stale-mapping", () => query.ExecuteAsync(input with { MappingSha256 = "old" }, () => sidFixture, default));
var originalCalls = t.Calls; Fixture.Scope(root, sidFixture, false); await Reject("revoked-before-transport", () => query.ExecuteAsync(input, () => sidFixture, default)); Check("revoked-no-provider", t.Calls == originalCalls); Fixture.Scope(root, sidFixture); input = Input();
async Task Held(string name, Action change, Func<string?> person)
{
    t.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); t.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var job = query.ExecuteAsync(input, person, default); await t.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); change(); t.Release.SetResult(); await Reject(name, () => job); t.Entered = t.Release = null;
}
await Held("grant-revocation-inflight-not-returned", () => Fixture.Scope(root, sidFixture, false), () => sidFixture); Fixture.Scope(root, sidFixture); input = Input();
var livePerson = true; await Held("identity-role-revocation-inflight-not-returned", () => livePerson = false, () => livePerson ? sidFixture : null); livePerson = true;
await Held("scope-revision-inflight-not-returned", () => Fixture.Scope(root, sidFixture, true, 2), () => sidFixture); Fixture.Scope(root, sidFixture); input = Input();
await Held("catalog-revocation-inflight-not-returned", () => http.Revoke("fixture-loyalty", configFixture.Mapping.SourceRevision), () => sidFixture);
await Reject("revoked-catalog-stays-closed", () => query.ExecuteAsync(input, () => sidFixture, default));
var reapproved = Fixture.Approve(http, root); query = new(http, reapproved); input = Input();
Check("explicit-reapproval-new-mapping-works", (await query.ExecuteAsync(input, () => sidFixture, default)).Points.Points == 25);
await Held("contract-content-change-inflight-not-returned", () => Fixture.Approve(http, root, true), () => sidFixture);
await Reject("old-mapping-does-not-follow-new-contract", () => query.ExecuteAsync(input, () => sidFixture, default));
reapproved = Fixture.Approve(http, root); query = new(http, reapproved); input = Input();
var req = new HttpApiReadInput(reapproved.Mapping.SourceRevision, reapproved.Mapping.CatalogVersion, reapproved.Mapping.OperationId, new() { ["net"] = JsonSerializer.SerializeToElement("red-alpha"), ["who"] = JsonSerializer.SerializeToElement("person-a"), ["from"] = JsonSerializer.SerializeToElement(input.Start), ["to"] = JsonSerializer.SerializeToElement(input.End) });
var review = JsonSerializer.SerializeToElement(http.Review("fixture-loyalty", req)); req = req with { ReviewToken = review.GetProperty("reviewToken").GetString() };
originalCalls = t.Calls; await Reject("dispatcher-does-not-grant-fixed-DataRead", () => http.ReadAuthorizedAsync("fixture-loyalty", req, new HashSet<RemoteOperation>(), default)); Check("empty-dispatch-capability-no-provider", t.Calls == originalCalls);
Fixture.Scope(root, sidFixture, true, 2); await Reject("stale-scope-before-network", () => query.ExecuteAsync(input, () => sidFixture, default));
File.WriteAllText(Path.Combine(root, "scope.json"), "{truncated"); await Reject("corrupt-scope-fails-closed", () => query.ExecuteAsync(input, () => sidFixture, default));
Check("reader-route-and-admin-isolation", AccessRouteClassifier.Classify("/api/loyalty-period/read", "POST") == AccessRole.Reader && AccessRouteClassifier.Classify("/api/http-api/sources/{id}/approve", "POST") == AccessRole.Administrator);
Fixture.Save(root, "result.json", new { passed = checks.Count, providerCalls = t.Calls, modelCalls = 0, synthetic = true, realApi = false, deterministicBarriers = true });

static class Fixture
{
    internal static void Save<T>(string root, string name, T value) => File.WriteAllText(Path.Combine(root, name), JsonSerializer.Serialize(value, LoyaltyPeriodQuery.Json));
    internal static void Scope(string root, string sid, bool enabled = true, long revision = 1, bool expiredAlpha = false) => Save(root, "scope.json", new LoyaltyPeriodScopes("loyalty-http-scope/1", revision, [
        new("alpha",sid,"red-alpha","person-a","Red Alfa · sujeto A (ficticio)",LoyaltyPeriodQuery.Permission,enabled,DateTimeOffset.UtcNow.AddHours(expiredAlpha ? -1 : 1)),
        new("beta",sid,"red-beta","person-b","Red Beta · sujeto B (ficticio)",LoyaltyPeriodQuery.Permission,true,DateTimeOffset.UtcNow.AddHours(1)),
        new("unknown",sid,"red-alpha","person-u","Red Alfa · sujeto desconocido (ficticio)",LoyaltyPeriodQuery.Permission,true,DateTimeOffset.UtcNow.AddHours(1)),
        new("other","S-1-5-21-100-200-300-9999","red-private","person-other","No autorizado",LoyaltyPeriodQuery.Permission,true,DateTimeOffset.UtcNow.AddHours(1))]));
    internal static LoyaltyPeriodConfiguration Approve(HttpApiReadService service, string root, bool variant = false)
    {
        var properties = new JsonObject(); foreach (var name in new[] { "network", "subject", "start", "end", "cut", "lastDate" }) properties[name] = new JsonObject { ["type"] = "string" };
        properties["lastDate"]!["nullable"] = true;
        foreach (var name in new[] { "complete", "pointsKnown", "orderKnown" }) properties[name] = new JsonObject { ["type"] = "boolean" };
        properties["points"] = new JsonObject { ["type"] = "integer", ["nullable"] = true };
        var ps = new JsonArray(); foreach (var name in new[] { "net", "who", "from", "to" }) ps.Add(new JsonObject { ["name"] = name, ["in"] = "query", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string", ["maxLength"] = 64 } });
        var schema = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray(properties.Select(x => JsonValue.Create(x.Key)).ToArray<JsonNode?>()), ["properties"] = properties };
        var op = new JsonObject { ["operationId"] = "periodSummary", ["parameters"] = ps, ["responses"] = new JsonObject { ["200"] = new JsonObject { ["content"] = new JsonObject { ["application/json"] = new JsonObject { ["schema"] = schema } } } } };
        var document = new JsonObject { ["openapi"] = "3.0.3", ["info"] = new JsonObject { ["title"] = "Own synthetic period contract", ["version"] = variant ? "2" : "1" }, ["paths"] = new JsonObject { ["/period"] = new JsonObject { ["get"] = op } } }.ToJsonString();
        var revision = service.Sources().Single().Revision; var preview = service.Preview("fixture-loyalty", new(document, revision)); var approved = service.Approve("fixture-loyalty", new(document, revision, preview.PlanToken, [preview.Reads.Single().Id], true));
        return new("loyalty-http-demo/1", true, Path.Combine(root, "scope.json"), new("fixture-loyalty", approved.Revision, approved.CatalogVersion, approved.Operations.Single().Id, new("net", "who", "from", "to"), new("network", "subject", "start", "end", "cut", "complete", "pointsKnown", "points", "orderKnown", "lastDate")));
    }
}
sealed class Transport { public int Calls; public string Mode = ""; public Uri? Last; public TaskCompletionSource? Entered, Release; }
sealed class Handler(Transport t) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        t.Calls++; t.Last = request.RequestUri!;
        var p = t.Last.Query.TrimStart('?').Split('&').Select(x => x.Split('=', 2)).ToDictionary(x => Uri.UnescapeDataString(x[0]), x => Uri.UnescapeDataString(x[1]));
        var unknown = p["who"] == "person-u"; var beta = p["net"] == "red-beta";
        var body = new Dictionary<string, object?> { ["network"] = p["net"], ["subject"] = p["who"], ["start"] = p["from"], ["end"] = p["to"], ["cut"] = "demo-cut-1", ["complete"] = t.Mode != "partial", ["pointsKnown"] = !unknown, ["points"] = unknown ? null : beta ? 0 : 25, ["orderKnown"] = !unknown, ["lastDate"] = unknown || beta ? null : "2026-01-20" };
        if (t.Mode == "cross-network") body["network"] = "red-private";
        if (t.Mode == "cross-period") body["start"] = "2025-01-01";
        if (t.Mode == "bad-points") body["points"] = "not-a-number";
        if (t.Mode == "bad-date") body["lastDate"] = "2026-02-01";
        if (t.Mode == "no-cut") body["cut"] = "";
        if (t.Mode == "corrected") { body["points"]=30;body["lastDate"]="2026-01-12";body["cut"]="demo-cut-2"; }
        if (t.Mode == "extra") body["extra"] = "never exposed";
        var status = t.Mode == "down" ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
        if (t.Entered is not null) { t.Entered.SetResult(); await t.Release!.Task.WaitAsync(ct); }
        return new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }
}
