using System.Data;
using System.Data.Common;
using System.Text.Json;

namespace Rag.RemoteData.Contracts;

/// <summary>A trusted, server-owned SQL entry. SQL text must never come from a request.</summary>
public sealed record AdoNetCommandDefinition(string QueryId, string CommandText, IReadOnlyList<QueryParameterDefinition> Parameters,
    string ParameterPrefix = "");

/// <summary>
/// Executes only commands from an immutable server-owned catalog. The supplied connection factory
/// owns provider-specific authentication, TLS validation, ACLs, and endpoint configuration.
/// </summary>
public sealed class AdoNetRemoteDataConnector : IRemoteDataConnector, IRemoteCatalogFingerprint
{
    private readonly Func<RemoteSessionOptions, CancellationToken, ValueTask<DbConnection>> _connectionFactory;
    private readonly IReadOnlyDictionary<string, AdoNetCommandDefinition> _catalog;
    public string ProviderId { get; }

    public string GetQueryFingerprint(string queryId)
    {
        if (!_catalog.TryGetValue(queryId, out var definition)) throw new KeyNotFoundException("Unknown approved query ID.");
        var canonical = JsonSerializer.Serialize(new { definition.QueryId, definition.CommandText, definition.Parameters, definition.ParameterPrefix });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    public AdoNetRemoteDataConnector(string providerId,
        Func<RemoteSessionOptions, CancellationToken, ValueTask<DbConnection>> connectionFactory,
        IEnumerable<AdoNetCommandDefinition> commandCatalog)
    {
        if (string.IsNullOrWhiteSpace(providerId) || connectionFactory is null || commandCatalog is null)
            throw new ArgumentException("A provider, connection factory, and trusted command catalog are required.");
        ProviderId = providerId;
        _connectionFactory = connectionFactory;
        var entries = commandCatalog.ToArray();
        if (entries.Any(x => x is null || string.IsNullOrWhiteSpace(x.QueryId) || string.IsNullOrWhiteSpace(x.CommandText) || x.Parameters is null))
            throw new ArgumentException("Invalid command catalog.", nameof(commandCatalog));
        if (entries.Select(x => x.QueryId).Distinct(StringComparer.Ordinal).Count() != entries.Length)
            throw new ArgumentException("Command IDs must be unique.", nameof(commandCatalog));
        _catalog = entries.ToDictionary(x => x.QueryId, x => x with { Parameters = Array.AsReadOnly(x.Parameters.ToArray()) }, StringComparer.Ordinal);
    }

    public async ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
    {
        var connection = await _connectionFactory(options, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Connection factory returned no connection.");
        try
        {
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return new Session(connection, _catalog, options.Timeout);
        }
        catch { await connection.DisposeAsync().ConfigureAwait(false); throw; }
    }

    private sealed class Session(DbConnection connection, IReadOnlyDictionary<string, AdoNetCommandDefinition> catalog, TimeSpan timeout) : IRemoteDataSession
    {
        private DbConnection? _connection = connection;

        public async ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters,
            int maxRows, int maxBytes, CancellationToken cancellationToken)
        {
            if (_connection is null) throw new ObjectDisposedException(nameof(Session));
            if (maxRows < 1 || maxBytes < 2)
                throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "El presupuesto no admite un resultado de consulta.");
            if (!catalog.TryGetValue(queryId, out var entry)) throw new RemoteDataException(RemoteErrorCode.QueryNotAllowed, "Unknown server query ID.");
            if (parameters is null || parameters.Count != entry.Parameters.Count || entry.Parameters.Any(p => !parameters.ContainsKey(p.Name)))
                throw new RemoteDataException(RemoteErrorCode.InvalidParameters, "Parameters do not match the server query.");

            await using var command = _connection.CreateCommand();
            command.CommandText = entry.CommandText;
            command.CommandType = CommandType.Text;
            command.CommandTimeout = (int)Math.Ceiling(Math.Clamp(timeout.TotalSeconds, 1, 600));
            foreach (var definition in entry.Parameters)
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = entry.ParameterPrefix + definition.Name;
                parameter.DbType = definition.Kind switch
                {
                    ParameterKind.Text => DbType.String,
                    ParameterKind.Integer => DbType.Int64,
                    ParameterKind.Boolean => DbType.Boolean,
                    _ => throw new RemoteDataException(RemoteErrorCode.InvalidParameters, "Unsupported parameter type.")
                };
                parameter.Value = parameters[definition.Name] ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }

            using var registration = cancellationToken.Register(static state =>
            { try { ((DbCommand)state!).Cancel(); } catch { } }, command);
            await using var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false);
            var rows = new List<RemoteRow>();
            var bytes = 2; // JSON array brackets
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count >= maxRows) throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "La consulta excedió el límite de filas.");
                var values = new Dictionary<string, object?>(StringComparer.Ordinal);
                var remainingCharacters = maxBytes - bytes;
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var name = reader.GetName(i);
                    object? value = null;
                    if (!await reader.IsDBNullAsync(i, cancellationToken).ConfigureAwait(false))
                    {
                        var fieldType = reader.GetFieldType(i);
                        if (fieldType == typeof(byte[]) || fieldType == typeof(Stream))
                            throw new RemoteDataException(RemoteErrorCode.ProviderFailure, "La consulta devolvió una columna binaria no admitida.");
                        if (fieldType == typeof(string))
                        {
                            // GetChars con búfer nulo y GetTextReader en modo secuencial abren un blob incremental en
                            // Microsoft.Data.Sqlite y provocan una violación de acceso nativa sobre columnas calculadas
                            // (MIN, CASE, vistas agregadas), derribando el proceso. GetString lee el valor sin abrir blob.
                            var text = reader.GetString(i);
                            if (text.Length > remainingCharacters)
                                throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "La consulta excedió el límite de bytes.");
                            remainingCharacters -= text.Length;
                            value = Normalize(text);
                        }
                        else value = Normalize(await reader.GetFieldValueAsync<object>(i, cancellationToken).ConfigureAwait(false));
                    }
                    values.Add(name, value);
                }
                // Serialize each bounded row to account for JSON escaping and structural bytes exactly.
                bytes = checked(bytes + (rows.Count == 0 ? 0 : 1) + JsonSerializer.SerializeToUtf8Bytes(values).Length);
                if (bytes > maxBytes) throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "La consulta excedió el límite de bytes.");
                rows.Add(new RemoteRow(values));
            }
            return new RemoteQueryResult(rows, bytes);
        }

        public async ValueTask DisposeAsync()
        {
            var owned = Interlocked.Exchange(ref _connection, null);
            if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
        }

        private static object? Normalize(object? value) => value switch
        {
            null or DBNull => null,
            string or bool or int or long or decimal => value,
            double n when double.IsFinite(n) => n,
            short n => (int)n,
            byte n => (int)n,
            float n when float.IsFinite(n) => (double)n,
            DateTime date => date.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            DateTimeOffset date => date.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            Guid id => id.ToString("D"),
            _ => throw new RemoteDataException(RemoteErrorCode.ProviderFailure, "La consulta devolvió un tipo de columna no admitido.")
        };
    }
}
