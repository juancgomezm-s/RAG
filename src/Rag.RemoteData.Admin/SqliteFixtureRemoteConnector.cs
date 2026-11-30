using System.Data.Common;
using Microsoft.Data.Sqlite;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

/// <summary>Fictional, in-memory fixture that exercises the production ADO.NET read path.</summary>
public sealed class SqliteFixtureRemoteConnector : IRemoteDataConnector, IRemoteCatalogFingerprint, IAsyncDisposable
{
    private readonly string _connectionString;
    private readonly SqliteConnection _anchor;
    private readonly AdoNetRemoteDataConnector _adoNet;
    public string ProviderId => RemoteDatabaseFixture.ProviderId;

    public SqliteFixtureRemoteConnector(bool includePointsExample = false)
    {
        var name = "rag-fixture-" + Guid.NewGuid().ToString("N");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = name,
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();
        _anchor = new SqliteConnection(_connectionString);
        try
        {
            _anchor.Open();
            using var command = _anchor.CreateCommand();
            command.CommandText = "CREATE TABLE sales (region TEXT NOT NULL, order_count INTEGER NOT NULL, gross_cents INTEGER NOT NULL);" +
                "INSERT INTO sales VALUES ('north',12,1800),('south',8,950),('west',5,630);" +
                "CREATE TABLE customers (id INTEGER PRIMARY KEY, region TEXT NOT NULL);";
            command.ExecuteNonQuery();
            if (includePointsExample)
            {
                command.CommandText = PointsExampleCatalog.SeedSql;
                command.ExecuteNonQuery();
            }
        }
        catch { _anchor.Dispose(); throw; }
        _adoNet = new AdoNetRemoteDataConnector(ProviderId, OpenReadOnlyFixtureConnectionAsync,
            includePointsExample ? SqliteFixtureReadCatalog.Commands.Concat(PointsExampleCatalog.Commands) : SqliteFixtureReadCatalog.Commands);
    }

    public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
        => _adoNet.OpenSessionAsync(options, cancellationToken);

    public string GetQueryFingerprint(string queryId) => _adoNet.GetQueryFingerprint(queryId);

    private async ValueTask<DbConnection> OpenReadOnlyFixtureConnectionAsync(RemoteSessionOptions _, CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA query_only = ON";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync() => await _anchor.DisposeAsync().ConfigureAwait(false);
}
