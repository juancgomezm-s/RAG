using Rag.RemoteData.Contracts;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Rag.RemoteData.Admin;

/// <summary>Host composition for local, network-free providers. Legacy SQLite state is explicitly bound here.</summary>
public static class RemoteDatabaseFixture
{
    public const string ProviderId = "sqlite-fixture";
    public const string Host = "fixture-db.local";
    public const int Port = 15432;
    public const string Database = "business_demo";
    public const string SchemaCatalog = "fixture-schema-v1";
    public const string DataCatalog = "fixture-data-v1";
    public const string CancellationProviderId = "cancellation-fixture";
    public const string CancellationHost = "cancel-fixture.invalid";
    public const int CancellationPort = 15433;
    public const string CancellationDatabase = "cancel_fixture";
    public const string CancellationSchemaCatalog = "cancel-schema-fixture-v1";
    public const string CancellationDataCatalog = "cancel-data-fixture-v1";

    public static RegisteredRemoteDatabaseExecutionService Create(IReadOnlySet<RemoteOperation>? hostGrants = null,
        string? stateDirectory = null) =>
        new([Sqlite(hostGrants ?? new HashSet<RemoteOperation>())], stateDirectory, ProviderId);

    public static RegisteredRemoteDatabaseExecutionService CreateProviders(string? stateDirectory = null) =>
        new([Sqlite(new HashSet<RemoteOperation> { RemoteOperation.SchemaRead, RemoteOperation.DataRead }), Memory()],
            stateDirectory, ProviderId);

    /// <summary>A network-free fixture with a cooperative blocker and a deliberate late-result race.</summary>
    public static RemoteDatabaseCancellationFixture CreateCancellationFixture(string? stateDirectory = null)
    {
        var probe = new RemoteDatabaseCancellationProbe();
        var connector = new CancellationConnector(probe);
        var destination = new AuthorizedDestination(CancellationHost, CancellationPort, CancellationDatabase);
        var schemaQueries = new[]
        {
            CancellationQuery("cancel.schema.blocking", RemoteOperation.SchemaRead),
            CancellationQuery("cancel.schema.late-result", RemoteOperation.SchemaRead)
        };
        var dataQueries = new[]
        {
            CancellationQuery("cancel.data.blocking", RemoteOperation.DataRead),
            CancellationQuery("cancel.data.late-result", RemoteOperation.DataRead)
        };
        var schema = new RemoteProviderCatalogVersion(CancellationProviderId, CancellationSchemaCatalog,
            RemoteOperation.SchemaRead, "Fixture de cancelación", schemaQueries, connector);
        var data = new RemoteProviderCatalogVersion(CancellationProviderId, CancellationDataCatalog,
            RemoteOperation.DataRead, "Fixture de cancelación", dataQueries, connector);
        var registration = new RemoteProviderRegistration("Fixture bloqueante en memoria", connector,
            new FixtureSecretResolver(), [Binding(destination)],
            [RemoteOperation.SchemaRead, RemoteOperation.DataRead], [new(schema), new(data)],
            new(CancellationProviderId, CancellationHost, CancellationPort, CancellationDatabase,
                CancellationHost, CancellationSchemaCatalog, CancellationDataCatalog));
        return new(new([registration], stateDirectory), probe);
    }

    private static AuthorizedQuery CancellationQuery(string id, RemoteOperation operation) =>
        new(id, operation, Array.Empty<QueryParameterDefinition>(), 10, 4096, TimeSpan.FromSeconds(45), 1);

    private static readonly HashSet<string> CancellationQueryIds = new(StringComparer.Ordinal)
    {
        "cancel.schema.blocking", "cancel.schema.late-result", "cancel.data.blocking", "cancel.data.late-result"
    };

    public sealed record RemoteDatabaseCancellationFixture(RegisteredRemoteDatabaseExecutionService Execution,
        RemoteDatabaseCancellationProbe Probe);

    public sealed record RemoteDatabaseCancellationProbeEntry(string QueryId, int EnteredCount,
        int CancellationObservedCount, int LateResultAfterCancellationCount);

    public sealed class RemoteDatabaseCancellationProbe
    {
        private readonly ConcurrentDictionary<string, RemoteDatabaseCancellationProbeEntry> _entries = new(StringComparer.Ordinal);

        public IReadOnlyList<RemoteDatabaseCancellationProbeEntry> Read() =>
            Array.AsReadOnly(_entries.Values.OrderBy(item => item.QueryId, StringComparer.Ordinal).ToArray());

        internal void Entered(string queryId) => Update(queryId, item => item with { EnteredCount = checked(item.EnteredCount + 1) });
        internal void CancellationObserved(string queryId) => Update(queryId,
            item => item with { CancellationObservedCount = checked(item.CancellationObservedCount + 1) });
        internal void LateResultReturned(string queryId, bool cancellationRequested)
        {
            if (cancellationRequested)
                Update(queryId, item => item with { LateResultAfterCancellationCount = checked(item.LateResultAfterCancellationCount + 1) });
        }

        private void Update(string queryId, Func<RemoteDatabaseCancellationProbeEntry, RemoteDatabaseCancellationProbeEntry> change) =>
            _entries.AddOrUpdate(queryId,
                _ => change(new(queryId, 0, 0, 0)),
                (_, current) => change(current));
    }

    private sealed class CancellationConnector(RemoteDatabaseCancellationProbe probe)
        : IRemoteDataConnector, IRemoteCatalogFingerprint
    {
        public string ProviderId => CancellationProviderId;

        public string GetQueryFingerprint(string queryId)
        {
            if (!CancellationQueryIds.Contains(queryId)) throw new KeyNotFoundException("Unknown cancellation fixture query.");
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("fixture:" + queryId))).ToLowerInvariant();
        }

        public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult<IRemoteDataSession>(new CancellationSession(probe));
        }
    }

    private sealed class CancellationSession(RemoteDatabaseCancellationProbe probe) : IRemoteDataSession
    {
        public async ValueTask<RemoteQueryResult> ExecuteAsync(string queryId,
            IReadOnlyDictionary<string, object?> parameters, int maxRows, int maxBytes, CancellationToken cancellationToken)
        {
            probe.Entered(queryId);
            if (queryId.EndsWith(".blocking", StringComparison.Ordinal))
            {
                using var registration = cancellationToken.Register(() => probe.CancellationObserved(queryId));
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("The cancellation fixture should remain blocked until canceled.");
            }

            if (queryId.EndsWith(".late-result", StringComparison.Ordinal))
            {
                // Observe cancellation, then deliberately ignore it and return a late row to test wrapper disposal.
                var cancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = cancellationToken.Register(() =>
                {
                    probe.CancellationObserved(queryId);
                    cancellationObserved.TrySetResult(true);
                });
                await cancellationObserved.Task.ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                probe.LateResultReturned(queryId, cancellationToken.IsCancellationRequested);
                var values = new Dictionary<string, object?>(StringComparer.Ordinal) { ["fixture"] = "late-result" };
                IReadOnlyList<RemoteRow> rows =
                    [new RemoteRow(new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(values))];
                return new RemoteQueryResult(rows, 0);
            }

            throw new InvalidOperationException("Unknown cancellation fixture query.");
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static RemoteProviderRegistration Sqlite(IReadOnlySet<RemoteOperation> grants)
    {
        var connector = new SqliteFixtureRemoteConnector();
        var schema = SqliteFixtureReadCatalog.For(RemoteOperation.SchemaRead);
        var data = SqliteFixtureReadCatalog.For(RemoteOperation.DataRead);
        var schemaVersion = new RemoteProviderCatalogVersion(ProviderId, schema.Id, RemoteOperation.SchemaRead,
            "Versión inicial", [schema.Query], connector);
        var dataVersion = new RemoteProviderCatalogVersion(ProviderId, data.Id, RemoteOperation.DataRead,
            "Versión inicial", [data.Query], connector);
        var boundedVersion = new RemoteProviderCatalogVersion(ProviderId, data.Id, RemoteOperation.DataRead,
            "Versión aprobada con tope de 10 filas", [data.Query with { MaxRows = 10, MaxConcurrency = 1 }], connector);
        return new("SQLite ficticio", connector, new FixtureSecretResolver(),
            [Binding(new(Host, Port, Database))], grants, [new(schemaVersion), new(dataVersion, boundedVersion)],
            new(ProviderId, Host, Port, Database, Host, SchemaCatalog, DataCatalog));
    }

    private static RemoteProviderRegistration Memory()
    {
        var connector = new MemoryFixtureRemoteConnector();
        var destination = MemoryFixtureRemoteConnector.Destination;
        var version = new RemoteProviderCatalogVersion(connector.ProviderId, MemoryFixtureRemoteConnector.DataCatalogId,
            RemoteOperation.DataRead, "Versión inicial", [MemoryFixtureRemoteConnector.Query], connector);
        return new("Memoria controlada", connector, new FixtureSecretResolver(),
            [Binding(destination)], [RemoteOperation.DataRead], [new(version)],
            new(connector.ProviderId, destination.Host, destination.Port, destination.Database, destination.Host,
                MemoryFixtureRemoteConnector.SchemaCatalogId, version.CatalogId));
    }

    private static RemoteProviderDestination Binding(AuthorizedDestination destination) =>
        new(destination, new(true, true, destination.Host), new("secret-ref:fixture-only"));

    private sealed class FixtureSecretResolver : IRemoteSecretResolver
    {
        public ValueTask<object> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference.Id != "secret-ref:fixture-only") throw new InvalidOperationException("Referencia ficticia inválida.");
            return ValueTask.FromResult<object>(new object());
        }
    }
}
