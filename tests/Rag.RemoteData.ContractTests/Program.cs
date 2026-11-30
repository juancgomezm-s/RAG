using Rag.RemoteData.Contracts;

if (args.Contains("--hardening", StringComparer.Ordinal)) return await RemoteDataHardeningCases.RunAsync();

var checks = 0;
var failures = new List<string>();
void Check(string name, bool condition) { checks++; if (!condition) failures.Add(name); }
async Task<RemoteDataException?> Reject(string name, Func<Task> action, RemoteErrorCode expected)
{
    try { await action(); failures.Add(name + ": accepted"); }
    catch (RemoteDataException ex) { Check(name, ex.Code == expected); return ex; }
    catch (Exception ex) { failures.Add(name + ": unsanitized " + ex.GetType().Name); }
    return null;
}

var destination = new AuthorizedDestination("db.example.invalid", 5432, "knowledge");
var destination2 = new AuthorizedDestination("elsewhere.invalid", 5432, "knowledge");
var tls = new TlsPolicy(true, true, "db.example.invalid");
var schemaQuery = new AuthorizedQuery("catalog.tables.v1", RemoteOperation.SchemaRead, [], 50, 4096, TimeSpan.FromSeconds(2), 1);
var dataQuery = new AuthorizedQuery("business.customer.lookup.v1", RemoteOperation.DataRead,
    [new("customerId", ParameterKind.Integer, Minimum: 1, Maximum: 100000)], 10, 1024, TimeSpan.FromSeconds(2), 1);
var slowQuery = dataQuery with { Id = "business.customer.slow.v1", Timeout = TimeSpan.FromMilliseconds(80) };
var cancelQuery = dataQuery with { Id = "business.customer.cancel.v1", Timeout = TimeSpan.FromSeconds(10) };
var oversizeQuery = dataQuery with { Id = "business.customer.large.v1", MaxRows = 1, MaxBytes = 20 };
var queries = new[] { schemaQuery, dataQuery, slowQuery, cancelQuery, oversizeQuery };
var connector = new FakeConnector();
var dispatcher = new RemoteDataDispatcher([connector], [destination], queries, new FakeSecrets());
var dataOnly = new RemoteDataProfile("fake-local", destination, new("secret-ref:vault-ref-7"), tls, new HashSet<RemoteOperation> { RemoteOperation.DataRead });
var schemaOnly = dataOnly with { EnabledOperations = new HashSet<RemoteOperation> { RemoteOperation.SchemaRead } };
var both = dataOnly with { EnabledOperations = new HashSet<RemoteOperation> { RemoteOperation.SchemaRead, RemoteOperation.DataRead } };
var empty = new Dictionary<string, object?>();
var dataGrant = new HashSet<RemoteOperation> { RemoteOperation.DataRead };
var schemaGrant = new HashSet<RemoteOperation> { RemoteOperation.SchemaRead };
var bothGrant = new HashSet<RemoteOperation> { RemoteOperation.SchemaRead, RemoteOperation.DataRead };

await Reject("schema/data profile activation isolation", async () => await dispatcher.ExecuteAsync(dataOnly, bothGrant, new(schemaQuery.Id, empty)), RemoteErrorCode.PermissionDenied);
Check("schema denial did not enter connector", connector.OpenCount == 0);
await Reject("data/schema profile activation isolation", async () => await dispatcher.ExecuteAsync(schemaOnly, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.PermissionDenied);
Check("data denial did not enter connector", connector.OpenCount == 0);
await Reject("caller grant independent from activation", async () => await dispatcher.ExecuteAsync(both, schemaGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.PermissionDenied);

await Reject("destination allowlist", async () => await dispatcher.ExecuteAsync(both with { Destination = destination2 }, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.DestinationNotAllowed);
var noTls = tls with { ValidateCertificate = false };
await Reject("TLS validation mandatory", async () => await dispatcher.ExecuteAsync(both with { Tls = noTls }, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.InvalidProfile);
var tlsNoName = tls with { ExpectedServerName = null };
await Reject("TLS server name mandatory", async () => await dispatcher.ExecuteAsync(both with { Tls = tlsNoName }, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.InvalidProfile);
await Reject("secret string rejected", async () => await dispatcher.ExecuteAsync(both with { Credential = new("password=cleartext") }, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.InvalidProfile);
await Reject("free SQL/query ID denied", async () => await dispatcher.ExecuteAsync(both, bothGrant, new("SELECT * FROM customers", empty)), RemoteErrorCode.QueryNotAllowed);
await Reject("parameter bound enforced", async () => await dispatcher.ExecuteAsync(both, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 100001L })), RemoteErrorCode.InvalidParameters);
await Reject("parameter type enforced", async () => await dispatcher.ExecuteAsync(both, bothGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = "secret-looking" })), RemoteErrorCode.InvalidParameters);

var success = await dispatcher.ExecuteAsync(both, dataGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L }));
Check("authorized query returns fake fixture", success.Rows.Count == 1 && connector.LastQueryId == dataQuery.Id);
Check("actual UTF-8 JSON byte count replaces provider claim", success.BytesRead == 25);
Check("secret passed by opaque reference", connector.LastCredential?.ToString() == "[secret-reference]" && connector.LastCredential is not string);
Check("no write interface exposed", !typeof(IRemoteDataSession).GetMethods().Any(m => m.Name.Contains("Write", StringComparison.OrdinalIgnoreCase) || m.Name.Contains("ExecuteSql", StringComparison.OrdinalIgnoreCase)));

connector.Mode = "slow";
await Reject("timeout enforced", async () => await dispatcher.ExecuteAsync(both, dataGrant, new(slowQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.TimedOut);
connector.Mode = "late-success";
await Reject("late result after timeout denied", async () => await dispatcher.ExecuteAsync(both, dataGrant, new(slowQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.TimedOut);
connector.Mode = "cancel";
using (var cts = new CancellationTokenSource(30))
    await Reject("cancellation propagated", async () => await dispatcher.ExecuteAsync(both, dataGrant, new(cancelQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L }), cts.Token), RemoteErrorCode.Cancelled);
connector.Mode = "oversize";
await Reject("row/byte limit enforced", async () => await dispatcher.ExecuteAsync(both, dataGrant, new(oversizeQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.LimitExceeded);
connector.Mode = "throw-secret";
var sanitized = await Reject("provider exception sanitized", async () => await dispatcher.ExecuteAsync(both, dataGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.ProviderFailure);
Check("provider secret absent from public error", sanitized?.Message.Contains("top-secret", StringComparison.Ordinal) == false);
connector.Mode = "throw-remote-secret";
var sanitizedRemote = await Reject("typed provider exception sanitized", async () => await dispatcher.ExecuteAsync(both, dataGrant, new(dataQuery.Id, new Dictionary<string, object?> { ["customerId"] = 12L })), RemoteErrorCode.ProviderFailure);
Check("typed provider secret absent from public error", sanitizedRemote?.Message.Contains("top-secret", StringComparison.Ordinal) == false);
var auditJson = System.Text.Json.JsonSerializer.Serialize(dispatcher.Audit);
Check("audit contains no parameters or secret material", typeof(AuditEvent).GetProperties().All(p => p.Name is not "Parameters" and not "Credential" and not "CredentialHandle") && !auditJson.Contains("customerId", StringComparison.Ordinal) && !auditJson.Contains("top-secret", StringComparison.Ordinal) && !auditJson.Contains("vault/ref-7", StringComparison.Ordinal));
Check("audit has sanitized outcomes", dispatcher.Audit.Any(a => a.Outcome == "success") && dispatcher.Audit.Any(a => a.ErrorCode == nameof(RemoteErrorCode.TimedOut)));

var reportDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "remote-data-preparation");
Directory.CreateDirectory(reportDir);
var report = new { suite = "remote-data-contracts", runtime = Environment.Version.ToString(), scenarios = 12, checks, failures, status = failures.Count == 0 ? "passed" : "failed" };
await File.WriteAllTextAsync(Path.GetFullPath(Path.Combine(reportDir, "contract-tests.json")), System.Text.Json.JsonSerializer.Serialize(report, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{report.status}: {checks} checks; {failures.Count} failures; report artifacts/remote-data-preparation/contract-tests.json");
foreach (var failure in failures) Console.Error.WriteLine(failure);
return failures.Count == 0 ? 0 : 1;

sealed class FakeSecrets : IRemoteSecretResolver
{
    public ValueTask<object> ResolveAsync(SecretReference reference, CancellationToken cancellationToken) => ValueTask.FromResult<object>(new OpaqueCredentialHandle());
}
sealed class OpaqueCredentialHandle { public override string ToString() => "[secret-reference]"; }
sealed class FakeConnector : IRemoteDataConnector
{
    public string ProviderId => "fake-local";
    public int OpenCount { get; private set; }
    public string? LastQueryId { get; private set; }
    public object? LastCredential { get; private set; }
    public string Mode { get; set; } = "normal";
    public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
    {
        OpenCount++; LastCredential = options.CredentialHandle;
        return ValueTask.FromResult<IRemoteDataSession>(new FakeSession(this));
    }
    private sealed class FakeSession(FakeConnector owner) : IRemoteDataSession
    {
        public async ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters, int maxRows, int maxBytes, CancellationToken cancellationToken)
        {
            owner.LastQueryId = queryId;
            if (owner.Mode == "slow" || owner.Mode == "cancel") await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            if (owner.Mode == "late-success") await Task.Delay(TimeSpan.FromMilliseconds(120));
            if (owner.Mode == "throw-secret") throw new InvalidOperationException("top-secret=never-log");
            if (owner.Mode == "throw-remote-secret") throw new RemoteDataException(RemoteErrorCode.ProviderFailure, "top-secret=never-log");
            if (owner.Mode == "oversize") return new([new(new Dictionary<string, object?>()), new(new Dictionary<string, object?>())], 30);
            return new([new(new Dictionary<string, object?> { ["fixture"] = "synthetic" })], 0);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
