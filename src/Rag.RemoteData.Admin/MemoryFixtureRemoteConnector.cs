using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

/// <summary>Controlled in-memory adapter for verifying host registration and provider isolation.</summary>
public sealed class MemoryFixtureRemoteConnector : IRemoteDataConnector, IRemoteCatalogFingerprint
{
    public const string Id = "memory-fixture";
    public const string Host = "memory-db.local";
    public const int Port = 15433;
    public const string Database = "memory_demo";
    public const string DataCatalogId = "memory-data-v1";
    public const string SchemaCatalogId = "memory-schema-v1";
    public static AuthorizedDestination Destination { get; } = new(Host, Port, Database);
    public static AuthorizedQuery Query { get; } = new("memory.records", RemoteOperation.DataRead,
        Array.AsReadOnly(new[] { new QueryParameterDefinition("limit", ParameterKind.Integer, Minimum: 1, Maximum: 10) }),
        10, 4096, TimeSpan.FromSeconds(3), 1);

    private static readonly IReadOnlyList<RemoteRow> Rows = Array.AsReadOnly(new[] {
        new RemoteRow(new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?> {
            ["id"] = 1, ["name"] = "memory fixture"
        }))
    });

    public string ProviderId => Id;

    public string GetQueryFingerprint(string queryId)
    {
        if (queryId != Query.Id) throw new KeyNotFoundException("Unknown approved in-memory query.");
        var definition = JsonSerializer.SerializeToUtf8Bytes(new { query = Query, resultFields = new[] { "id", "name" } });
        return Convert.ToHexStringLower(SHA256.HashData(definition));
    }

    public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.Destination != Destination || !options.Tls.IsAcceptable || options.Tls.ExpectedServerName != Host)
            throw new RemoteDataException(RemoteErrorCode.DestinationNotAllowed, "The in-memory fixture only accepts its registered destination.");
        return ValueTask.FromResult<IRemoteDataSession>(new Session());
    }

    private sealed class Session : IRemoteDataSession
    {
        public ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters,
            int maxRows, int maxBytes, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (queryId != Query.Id)
                throw new RemoteDataException(RemoteErrorCode.QueryNotAllowed, "Unknown approved in-memory query.");
            RemoteDataDispatcher.ValidateParameters(Query, parameters);
            var rows = Rows.Take((int)(long)parameters["limit"]!).ToArray();
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows).Length;
            if (rows.Length > maxRows || bytes > maxBytes)
                throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "The in-memory result exceeds its effective limits.");
            return ValueTask.FromResult(new RemoteQueryResult(Array.AsReadOnly(rows), bytes));
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
