using Rag.RemoteData.Contracts;
using System.Security.Cryptography;

var repo = Path.GetFullPath(args.Single());
var helper = Path.Combine(repo, "workers", "openedge_odbc", "read.ps1");
var destination = new AuthorizedDestination("127.0.0.1", 51237, "sports2000");
// No database is contacted by these boundary checks. The real engine test is separate.
var options = new OpenEdgeOdbcOptions(helper, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(helper))),
    helper, destination, "localhost");
var parameters = new[] { new QueryParameterDefinition("id", ParameterKind.Integer, Minimum: 1, Maximum: 100) };
var command = new AdoNetCommandDefinition("read", "SELECT CustNum FROM PUB.Customer WHERE CustNum = ?", parameters);
var excluded = new[] { "RAG_ODBC_CANARY_USER", "RAG_ODBC_CANARY_PASSWORD" };
var connector = new OpenEdgeOdbcProcessConnector("openedge-test", options, [command], excluded);
var passed = 0;
void Check(bool ok) { if (!ok) throw new Exception("Boundary assertion failed"); passed++; }
async Task Reject(RemoteErrorCode code, Func<Task> action)
{
    try { await action(); } catch (RemoteDataException ex) when (ex.Code == code) { passed++; return; }
    throw new Exception("Expected boundary rejection: " + code);
}
var credential = new OpenEdgeOdbcCredential("test", "not-used");
var sessionOptions = new RemoteSessionOptions(destination, credential, new(true, true, "localhost"), TimeSpan.FromSeconds(2));
Check(!credential.ToString().Contains("not-used", StringComparison.Ordinal));
Check(connector.GetQueryFingerprint("read").Length == 64);
foreach (var sql in new[] { "UPDATE PUB.Customer SET Name=Name", "SELECT * INTO x FROM PUB.Customer", "SELECT * FROM PUB.Customer;DELETE FROM PUB.Customer", "SELECT * FROM PUB.Customer -- comment", "SELECT /* comment */ * FROM PUB.Customer" })
{
    try { _ = new OpenEdgeOdbcProcessConnector("test", options, [command with { CommandText = sql }], excluded); }
    catch (ArgumentException) { passed++; continue; }
    throw new Exception("Unsafe command accepted");
}
try { _ = new OpenEdgeOdbcProcessConnector("test", options with { HelperSha256 = new string('0', 64) }, [command], excluded); }
catch (InvalidOperationException) { passed++; }
await Reject(RemoteErrorCode.InvalidProfile, async () => { await connector.OpenSessionAsync(sessionOptions with { Tls = new(true, false, "localhost") }, default); });
await Reject(RemoteErrorCode.InvalidProfile, async () => { await connector.OpenSessionAsync(sessionOptions with { Tls = new(true, true, "wrong.invalid") }, default); });
await Reject(RemoteErrorCode.InvalidProfile, async () => { await connector.OpenSessionAsync(sessionOptions with { Destination = destination with { Database = "other" } }, default); });
await using var session = await connector.OpenSessionAsync(sessionOptions, default);
await Reject(RemoteErrorCode.QueryNotAllowed, async () => { await session.ExecuteAsync("not-registered", new Dictionary<string, object?>(), 10, 4096, default); });
await Reject(RemoteErrorCode.InvalidParameters, async () => { await session.ExecuteAsync("read", new Dictionary<string, object?> { ["id"] = "1 OR 1=1" }, 10, 4096, default); });
await Reject(RemoteErrorCode.LimitExceeded, async () => { await session.ExecuteAsync("read", new Dictionary<string, object?> { ["id"] = 1L }, 0, 4096, default); });
await session.DisposeAsync();
try { await session.ExecuteAsync("read", new Dictionary<string, object?> { ["id"] = 1L }, 10, 4096, default); }
catch (ObjectDisposedException) { passed++; }
if (passed != 15) throw new Exception("Unexpected assertion count: " + passed);
Console.WriteLine($"OpenEdge ODBC boundary checks: {passed}/15 passed; no database contacted.");

// Exercise the actual x86 launch, not only ProcessStartInfo's in-memory dictionary.
var probeScript = Path.Combine(repo, "tests", "Rag.OpenEdge.Odbc.Tests", "Environment-Probe.ps1");
var probeOptions = options with { HelperScript = probeScript,
    HelperSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(probeScript))) };
var names = excluded.Concat(["RAG_ODBC_CANARY_SAFE"]).ToArray();
var previous = names.ToDictionary(x => x, Environment.GetEnvironmentVariable);
var userCanary = Guid.NewGuid().ToString("N"); var passwordCanary = Guid.NewGuid().ToString("N");
try
{
    Environment.SetEnvironmentVariable(names[0], userCanary);
    Environment.SetEnvironmentVariable(names[1], passwordCanary);
    Environment.SetEnvironmentVariable(names[2], "ordinary-driver-environment");
    var probe = new OpenEdgeOdbcProcessConnector("openedge-env-test", probeOptions, [command],
        excluded.Select(x => x.ToLowerInvariant())); // Windows names must not depend on casing.
    await using var probeSession = await probe.OpenSessionAsync(sessionOptions with
    { CredentialHandle = new OpenEdgeOdbcCredential(userCanary, passwordCanary), Timeout = TimeSpan.FromSeconds(15) }, default);
    var result = await probeSession.ExecuteAsync("read", new Dictionary<string, object?> { ["id"] = 1L }, 1, 4096, default);
    var flags = result.Rows.Single().Values;
    foreach (var key in new[] { "referencesAbsent", "canaryValuesAbsent", "stdinReceived", "ordinaryEnvironmentPreserved" })
        if (flags[key] is not true) throw new Exception("x86 environment isolation failed: " + key);
    // Only flags are written; never the randomized canary values or inherited environment contents.
    Directory.CreateDirectory(Path.Combine(repo, "artifacts"));
    await File.WriteAllTextAsync(Path.Combine(repo, "artifacts", "odbc-environment-check.json"),
        System.Text.Json.JsonSerializer.Serialize(new { passed = 4, failed = 0, bits = 32, flags }));
    Console.WriteLine("Actual x86 environment checks: 4/4 passed; canary absent from environment and received through stdin.");
}
finally { foreach (var (name, value) in previous) Environment.SetEnvironmentVariable(name, value); }
