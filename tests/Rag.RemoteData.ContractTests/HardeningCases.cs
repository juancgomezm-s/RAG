using System.Text.Json;
using Rag.RemoteData.Contracts;

internal static class RemoteDataHardeningCases
{
    public static async Task<int> RunAsync()
    {
        var checks = 0;
        var failures = new List<string>();
        void Check(string name, bool condition) { checks++; if (!condition) failures.Add(name); }
        async Task<bool> Reject(Func<Task> action, RemoteErrorCode code)
        {
            try { await action(); return false; }
            catch (RemoteDataException ex) { return ex.Code == code; }
        }

        var destination = new AuthorizedDestination("db.example.invalid", 5432, "knowledge");
        var profile = new RemoteDataProfile("fake-local", destination, new("secret-ref:abc"), new(true, true, "db.example.invalid"), new HashSet<RemoteOperation> { RemoteOperation.DataRead });
        var grants = new HashSet<RemoteOperation> { RemoteOperation.DataRead };
        var query = new AuthorizedQuery("q.one", RemoteOperation.DataRead, [new("x", ParameterKind.Integer, Minimum: 1, Maximum: 100)], 2, 1024, TimeSpan.FromSeconds(2), 1);
        var resolver = new MutationResolver();
        var connector = new ProbeConnector();
        var dispatcher = new RemoteDataDispatcher([connector], [destination], [query], resolver);

        var optionsJson = JsonSerializer.Serialize(new RemoteSessionOptions(destination, new CanaryHandle(), profile.Tls, TimeSpan.FromSeconds(1)));
        Check("credential handle omitted by JSON serialization", !optionsJson.Contains("CANARY_SECRET", StringComparison.Ordinal));
        var mutable = new Dictionary<string, object?> { ["x"] = 7L };
        resolver.OnResolve = () => mutable["x"] = 999L;
        var mutableResultValues = new Dictionary<string, object?> { ["x"] = 7L };
        connector.Result = new([new(mutableResultValues)], 0);
        var returned = await dispatcher.ExecuteAsync(profile, grants, new(query.Id, mutable));
        Check("validated parameters copied before first await", connector.ObservedParameters?.GetValueOrDefault("x") is 7L);
        mutableResultValues["x"] = 555L;
        Check("returned rows are frozen snapshots", returned.Rows[0].Values["x"] is 7L);

        var byteQuery = query with { Id = "q.bytes", MaxBytes = 8 };
        var byteConnector = new ProbeConnector { Result = new([new(new Dictionary<string, object?> { ["x"] = "\"\r\n" })], 0) };
        var byteDispatcher = new RemoteDataDispatcher([byteConnector], [destination], [byteQuery], new MutationResolver());
        Check("JSON escaped bytes and delimiters are counted", await Reject(async () => await byteDispatcher.ExecuteAsync(profile, grants, new(byteQuery.Id, new Dictionary<string, object?> { ["x"] = 1L })), RemoteErrorCode.LimitExceeded));
        var emptyQuery = query with { Id = "q.empty", MaxBytes = 3 };
        var emptyConnector = new ProbeConnector { Result = new([new(new Dictionary<string, object?>())], 0) };
        var emptyDispatcher = new RemoteDataDispatcher([emptyConnector], [destination], [emptyQuery], new MutationResolver());
        Check("empty row JSON framing counts toward bytes", await Reject(async () => await emptyDispatcher.ExecuteAsync(profile, grants, new(emptyQuery.Id, new Dictionary<string, object?> { ["x"] = 1L })), RemoteErrorCode.LimitExceeded));

        Check("invalid parameter enum rejected at construction", RejectConstructor(() => new RemoteDataDispatcher([connector], [destination], [query with { Parameters = [new("x", (ParameterKind)88)] }], resolver)));
        Check("text parameter without bound rejected at construction", RejectConstructor(() => new RemoteDataDispatcher([connector], [destination], [query with { Parameters = [new("x", ParameterKind.Text)] }], resolver)));
        Check("invalid operation enum rejected at construction", RejectConstructor(() => new RemoteDataDispatcher([connector], [destination], [query with { Operation = (RemoteOperation)88 }], resolver)));
        Check("null profile sanitized", await Reject(async () => await dispatcher.ExecuteAsync(null!, grants, new(query.Id, new Dictionary<string, object?> { ["x"] = 1L })), RemoteErrorCode.InvalidProfile));

        for (var i = 0; i < 300; i++)
        {
            connector.Result = new([new(new Dictionary<string, object?> { ["x"] = 1L })], 0);
            await dispatcher.ExecuteAsync(profile, grants, new(query.Id, new Dictionary<string, object?> { ["x"] = 1L }));
        }
        Check("audit is bounded ring", dispatcher.Audit.Count == 256);

        var report = new { suite = "remote-data-hardening", scenarios = 7, checks, failures, runtime = Environment.Version.ToString(), status = failures.Count == 0 ? "passed" : "failed" };
        var dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "remote-data-preparation"));
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "hardening-tests.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"{report.status}: {checks} focused checks; {failures.Count} failures; report artifacts/remote-data-preparation/hardening-tests.json");
        foreach (var failure in failures) Console.Error.WriteLine(failure);
        return failures.Count == 0 ? 0 : 1;
    }

    private static bool RejectConstructor(Action action)
    {
        try { action(); return false; }
        catch (RemoteDataException ex) { return ex.Code == RemoteErrorCode.InvalidProfile; }
    }

    private sealed class CanaryHandle { public override string ToString() => "CANARY_SECRET"; }
    private sealed class MutationResolver : IRemoteSecretResolver
    {
        public Action? OnResolve { get; set; }
        public ValueTask<object> ResolveAsync(SecretReference reference, CancellationToken cancellationToken) { OnResolve?.Invoke(); return ValueTask.FromResult<object>(new object()); }
    }
    private sealed class ProbeConnector : IRemoteDataConnector
    {
        public string ProviderId => "fake-local";
        public RemoteQueryResult Result { get; set; } = new([new(new Dictionary<string, object?> { ["x"] = 1L })], 0);
        public IReadOnlyDictionary<string, object?>? ObservedParameters { get; private set; }
        public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken) => ValueTask.FromResult<IRemoteDataSession>(new ProbeSession(this));
        private sealed class ProbeSession(ProbeConnector owner) : IRemoteDataSession
        {
            public ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters, int maxRows, int maxBytes, CancellationToken cancellationToken)
            { owner.ObservedParameters = parameters; return ValueTask.FromResult(owner.Result); }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
