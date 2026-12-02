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
var connector = new OpenEdgeOdbcProcessConnector("openedge-test", options, [command]);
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
    try { _ = new OpenEdgeOdbcProcessConnector("test", options, [command with { CommandText = sql }]); }
    catch (ArgumentException) { passed++; continue; }
    throw new Exception("Unsafe command accepted");
}
try { _ = new OpenEdgeOdbcProcessConnector("test", options with { HelperSha256 = new string('0', 64) }, [command]); }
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
