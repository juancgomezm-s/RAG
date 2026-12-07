using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using Rag.Core;
using Rag.Web;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;

var mode = args[0]; var root = Path.GetFullPath(args[1]);
if (mode == "prepare")
{
    if (!OperatingSystem.IsWindows()) throw new Exception("Browser preparation uses a Windows-only test policy");
    if (Directory.Exists(root)) throw new Exception("Fresh output required"); Directory.CreateDirectory(root);
    Directory.CreateDirectory(Path.Combine(root, "documents")); Directory.CreateDirectory(Path.Combine(root, "state"));
    File.WriteAllText(Path.Combine(root, "api-a.json"), Examples.A); File.WriteAllText(Path.Combine(root, "api-b.json"), Examples.B);
    File.WriteAllText(Path.Combine(root, "embeddings.json"), Wire.Encode(new { provider = "openai-compatible", endpoint = "http://127.0.0.1:1", model = "synthetic-unused", modelRevision = "fixture", dimensions = 2, verifyModel = false }));
    File.WriteAllText(Path.Combine(root, "policy.json"), Wire.Encode(new { version = "access-policy/1", grants = new[] { new { principal = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value, role = "administrator", space = "*" } } }));
    return;
}
if (mode == "edge")
{
    var credentials = new ServiceCredentialStore(Path.Combine(root, "state"));
    var (issued, reader) = credentials.Issue(new("http-api-denied-reader", [new("library:qa", "reader")], 1), "own-synthetic", DateTimeOffset.UtcNow);
    using var p = new System.Diagnostics.Process { StartInfo = new("node") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true } };
    p.StartInfo.ArgumentList.Add(Path.Combine(Directory.GetCurrentDirectory(), "tests/Rag.HttpApi.Tests/edge.cjs")); p.StartInfo.ArgumentList.Add(root);
    try { p.Start(); await p.StandardInput.WriteAsync(JsonSerializer.Serialize(new { reader })); p.StandardInput.Close(); await p.WaitForExitAsync(); Environment.ExitCode = p.ExitCode; }
    finally { credentials.Revoke(issued.Id, DateTimeOffset.UtcNow); }
    return;
}
if (mode != "suite" || Directory.Exists(root)) throw new Exception("suite fresh-directory, prepare fresh-directory or edge prepared-directory");
Directory.CreateDirectory(root);
var checks = new List<object>(); void Check(string n, bool pass) { checks.Add(new { name = n, pass }); File.WriteAllText(Path.Combine(root, "checks.json"), Wire.Encode(checks)); Console.WriteLine((pass ? "PASS " : "FAIL ") + n); if (!pass) throw new Exception(n); }
void Reject(string n, Action f) { var fail = false; try { f(); } catch (Exception e) when (e is ArgumentException or JsonException or HttpApiConflictException or RemoteDataException or IOException or KeyNotFoundException) { fail = true; } Check(n, fail); }
async Task RejectAsync(string n, Func<Task> f) { var fail = false; try { await f(); } catch (Exception e) when (e is ArgumentException or JsonException or HttpApiConflictException or RemoteDataException or IOException) { fail = true; } Check(n, fail); }
var transport = new Transport();
var a = new HttpApiSourceBinding("api-a", "API A sintética", "https://configured-a.invalid/api/", ["/people"]);
var b = new HttpApiSourceBinding("api-b", "API B sintética", "https://configured-b.invalid/service/", ["/stock"]);
var config = new HttpApiHostConfiguration([a, b]);
Reject("normal-host-refuses-non-TLS-origin", () => new HttpApiReadService(root, new([a with { Origin = "http://configured-a.invalid/api/" }])));
Reject("origin-cannot-contain-inline-credentials", () => new HttpApiReadService(root, new([a with { Origin = "https://name:synthetic-value@configured-a.invalid/api/" }])));
using var service = new HttpApiReadService(root, config, () => new FakeHandler(transport));
Check("no-approved-catalog-at-start", service.Sources().All(s => !s.Enabled && s.Revision == 0));
var pa = service.Preview(a.Id, new(Examples.A, 0)); var pb = service.Preview(b.Id, new(Examples.B, 0));
Check("3.0-and-3.1-different-contracts-discovered-offline", pa.OpenApiVersion == "3.0.3" && pb.OpenApiVersion == "3.1.0" && pa.Reads.Count == 1 && pb.Reads.Count == 1 && transport.Requests.Count == 0);
Check("write-and-outside-host-prefix-excluded", pa.Excluded.Any(x => x.Method == "POST") && pa.Excluded.Any(x => x.Path == "/private"));
Check("preview-does-not-persist-catalog", Directory.GetFiles(Path.Combine(root, "http-api-catalogs"), "*.json").Length == 0);
Reject("approval-requires-explicit-read-attestation", () => service.Approve(a.Id, new(Examples.A, 0, pa.PlanToken, [pa.Reads[0].Id], false)));
Reject("approval-cannot-select-excluded-operation", () => service.Approve(a.Id, new(Examples.A, 0, pa.PlanToken, ["not-approved"], true)));
var ca = service.Approve(a.Id, new(Examples.A, 0, pa.PlanToken, [pa.Reads[0].Id], true)); var cb = service.Approve(b.Id, new(Examples.B, 0, pb.PlanToken, [pb.Reads[0].Id], true));
Check("catalog-uses-existing-remote-versioning", ca.CatalogVersion.Length == 64 && cb.CatalogVersion.Length == 64 && ca.CatalogVersion != cb.CatalogVersion);
Check("approval-replay-does-not-rewrite-revision", service.Approve(a.Id, new(Examples.A, 0, pa.PlanToken, [pa.Reads[0].Id], true)).Revision == 1);
HttpApiReadInput Request(HttpApiCatalogState c, string name, object value) => new(c.Revision, c.CatalogVersion, c.Operations[0].Id, new() { [name] = JsonSerializer.SerializeToElement(value) });
HttpApiReadInput Reviewed(HttpApiReadService s, string id, HttpApiReadInput r) => r with { ReviewToken = JsonSerializer.SerializeToElement(s.Review(id, r)).GetProperty("reviewToken").GetString() };
var qa = Request(ca, "id", "C7");
await RejectAsync("read-cannot-bypass-parameter-review", () => service.ReadAsync(a.Id, qa, default));
Reject("unknown-query-is-not-a-free-tool", () => service.Review(a.Id, qa with { OperationId = "unapproved" }));
qa = Reviewed(service, a.Id, qa); var ra = await service.ReadAsync(a.Id, qa, default);
Check("first-api-object-is-read-with-provenance", ra.Rows.Count == 1 && Equals(ra.Rows[0].Values["points"], 17L) && ra.ContractSha256 == pa.DocumentSha256 && ra.ResponseSha256.Length == 64 && ra.Audit.QueryId == qa.OperationId);
var qb = Reviewed(service, b.Id, Request(cb, "sku", "SKU & ?")); var rb = await service.ReadAsync(b.Id, qb, default);
Check("second-api-array-query-parameter-encoded", rb.Rows.Count == 1 && Equals(rb.Rows[0].Values["units"], 9L) && transport.Requests.Last().Contains("sku=SKU%20%26%20%3F", StringComparison.Ordinal));
Check("servers-never-select-destination", transport.Requests.All(x => x.StartsWith("https://configured-", StringComparison.Ordinal)));
Reject("path-parameter-cannot-escape-template", () => service.Review(a.Id, Request(ca, "id", "../other")));
await RejectAsync("review-does-not-authorize-changed-parameters", () => service.ReadAsync(a.Id, qa with { Parameters = new() { ["id"] = JsonSerializer.SerializeToElement("C8") } }, default));
var doc = JsonNode.Parse(Examples.A)!; doc["paths"]!["/people/{id}"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"] = new JsonObject { ["$ref"] = "https://unapproved.invalid/schema" };
Reject("remote-reference-is-rejected-without-fetch", () => service.Preview(a.Id, new(doc.ToJsonString(), ca.Revision)));
Reject("duplicate-json-is-rejected", () => service.Preview(a.Id, new(Examples.A.Replace("\"openapi\":", "\"openapi\":\"3.0.3\",\"openapi\":", StringComparison.Ordinal), ca.Revision)));
doc = JsonNode.Parse(Examples.A)!; doc["components"]!["schemas"]!["Person"]!["properties"]!["points"]!["minimum"] = 1;
Check("unsupported-response-restriction-is-not-silently-ignored", service.Preview(a.Id, new(doc.ToJsonString(), ca.Revision)).Reads.Count == 0);
doc = JsonNode.Parse(Examples.A)!; doc["paths"]!["/people/{id}"]!["get"]!["security"] = new JsonArray(new JsonObject { ["apiKey"] = new JsonArray() });
Check("authentication-not-configured-does-not-become-approved", service.Preview(a.Id, new(doc.ToJsonString(), ca.Revision)).Reads.Count == 0);
transport.Status = 302; var before = transport.Requests.Count; await RejectAsync("redirect-rejected-no-second-origin-request", () => service.ReadAsync(a.Id, qa, default)); Check("redirect-not-followed", transport.Requests.Count == before + 1); transport.Status = 200;
transport.Invalid = "extra"; await RejectAsync("unknown-response-field-is-not-exposed", () => service.ReadAsync(a.Id, qa, default)); transport.Invalid = "type"; await RejectAsync("wrong-response-type-is-not-invented", () => service.ReadAsync(a.Id, qa, default)); transport.Invalid = "large"; await RejectAsync("response-body-budget", () => service.ReadAsync(a.Id, qa, default)); transport.Invalid = "";
var changed = Examples.A.Replace("listPerson", "getPersonV2", StringComparison.Ordinal); var nextPlan = service.Preview(a.Id, new(changed, ca.Revision)); var next = service.Approve(a.Id, new(changed, ca.Revision, nextPlan.PlanToken, [nextPlan.Reads[0].Id], true));
await RejectAsync("contract-change-rejects-old-review", () => service.ReadAsync(a.Id, qa, default));
Reject("stale-import-plan-rejected", () => service.Approve(a.Id, new(Examples.A, 0, pa.PlanToken, [pa.Reads[0].Id], true)));
qa = Reviewed(service, a.Id, Request(next, "id", "C7"));
transport.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); transport.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
var pending = service.ReadAsync(a.Id, qa, default); await transport.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5)); service.Revoke(a.Id, next.Revision); transport.Release.SetResult();
await RejectAsync("inflight-revoked-response-not-returned", () => pending); transport.Entered = transport.Release = null;
Reject("old-approval-replay-cannot-resurrect-revoked-source", () => service.Approve(a.Id, new(changed, ca.Revision, nextPlan.PlanToken, [nextPlan.Reads[0].Id], true)));
using var restarted = new HttpApiReadService(root, config, () => new FakeHandler(transport)); Check("restart-keeps-revocation-and-other-source", restarted.Sources().Single(x => x.Id == a.Id).Enabled == false && restarted.Sources().Single(x => x.Id == b.Id).Enabled);
before = transport.Requests.Count; await RejectAsync("revoked-source-does-not-call-transport", () => restarted.ReadAsync(a.Id, qa, default)); Check("no-request-after-revocation", before == transport.Requests.Count);
Check("other-library-source-unaffected", (await restarted.ReadAsync(b.Id, qb, default)).Rows.Count == 1);
using var moved = new HttpApiReadService(root, new([a, b with { Origin = "https://configured-new.invalid/service/" }]), () => new FakeHandler(transport));
Check("host-binding-change-not-current", !moved.Sources().Single(x => x.Id == b.Id).BindingCurrent); await RejectAsync("changed-origin-needs-new-approval", () => moved.ReadAsync(b.Id, qb, default));
foreach (var pattern in new[] { "/api/http-api/sources", "/api/http-api/sources/{id}/preview", "/api/http-api/sources/{id}/approve", "/api/http-api/sources/{id}/revoke", "/api/http-api/sources/{id}/review", "/api/http-api/sources/{id}/read" }) Check("admin-only-" + pattern, AccessRouteClassifier.Classify(pattern, pattern.EndsWith("sources") ? "GET" : "POST") == AccessRole.Administrator);
var catalogFile = Directory.GetFiles(Path.Combine(root, "http-api-catalogs"), "*.json").First(); File.WriteAllText(catalogFile, "{\"truncated\":true}");
Reject("corrupt-catalog-fails-closed-after-restart", () => restarted.Sources());
File.WriteAllText(Path.Combine(root, "result.json"), Wire.Encode(new { passed = checks.Count, synthetic = true, memgraphConnected = false, noInference = true, transportRequests = transport.Requests.Count }));

sealed class Transport { public List<string> Requests { get; } = []; public int Status = 200; public string Invalid = ""; public TaskCompletionSource? Entered, Release; }
sealed class FakeHandler(Transport t) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        t.Requests.Add(request.RequestUri!.AbsoluteUri); if (t.Entered is not null) { t.Entered.TrySetResult(); await t.Release!.Task.WaitAsync(cancellationToken); }
        var body = request.RequestUri.Host == "configured-a.invalid" ? "{\"id\":\"C7\",\"displayName\":\"Persona ficticia\",\"points\":17}" : "[{\"sku\":\"SKU & ?\",\"units\":9}]";
        if (t.Invalid == "extra") body = "{\"id\":\"C7\",\"displayName\":\"Ficticio\",\"points\":17,\"unexpected\":\"never render\"}";
        if (t.Invalid == "type") body = "{\"id\":\"C7\",\"displayName\":\"Ficticio\",\"points\":\"unknown\"}";
        if (t.Invalid == "large") body = new string('x', 70000);
        var response = new HttpResponseMessage((HttpStatusCode)t.Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") }; response.Headers.Location = new("https://unapproved.invalid/"); return response;
    }
}
static class Examples
{
    public const string A = """
{"openapi":"3.0.3","info":{"title":"Synthetic A","version":"1"},"servers":[{"url":"https://unapproved.invalid/"}],"paths":{"/people/{id}":{"get":{"operationId":"listPerson","parameters":[{"name":"id","in":"path","required":true,"schema":{"type":"string","maxLength":40}}],"responses":{"200":{"description":"Own fixture","content":{"application/json":{"schema":{"$ref":"#/components/schemas/Person"}}}}}}},"/private":{"get":{"responses":{"200":{"description":"Own","content":{"application/json":{"schema":{"type":"object","properties":{"id":{"type":"string"}}}}}}}}},"/write":{"post":{"responses":{"200":{"description":"Never execute"}}}}},"components":{"schemas":{"Person":{"type":"object","additionalProperties":false,"required":["id","displayName","points"],"properties":{"id":{"type":"string"},"displayName":{"type":"string"},"points":{"type":"integer"}}}}}}
""";
    public const string B = """
{"openapi":"3.1.0","info":{"title":"Synthetic B","version":"2"},"paths":{"/stock":{"get":{"operationId":"stockBySku","parameters":[{"name":"sku","in":"query","required":true,"schema":{"type":"string","maxLength":50}}],"responses":{"200":{"description":"Own fixture","content":{"application/json":{"schema":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["sku","units"],"properties":{"sku":{"type":"string"},"units":{"type":"integer"}}}}}}}}}}}}
""";
}
