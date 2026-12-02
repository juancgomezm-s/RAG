using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

/// <summary>Explicit host configuration, outside the profile editor; contains references, never passwords.</summary>
public sealed record OpenEdgeOdbcHostConfiguration(string Contract, string ProviderId, string Label,
    OpenEdgeOdbcOptions Bridge, string UserEnvironment, string PasswordEnvironment,
    IReadOnlyList<OpenEdgeOdbcReadDefinition> Queries);
public sealed record OpenEdgeOdbcReadDefinition(AuthorizedQuery Query, string Sql);

public static class OpenEdgeOdbcHosting
{
    public static RegisteredRemoteDatabaseExecutionService Open(string configurationFile, string stateDirectory)
    {
        var file = new FileInfo(Path.GetFullPath(configurationFile));
        if (!file.Exists || file.Length > 65536 || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new ArgumentException("Invalid ODBC host configuration file.");
        var json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        json.Converters.Add(new JsonStringEnumConverter());
        var config = JsonSerializer.Deserialize<OpenEdgeOdbcHostConfiguration>(File.ReadAllText(file.FullName), json)
            ?? throw new ArgumentException("Missing ODBC host configuration.");
        if (config.Contract != "openedge-odbc-host/1" || config.Queries is not { Count: > 0 and <= 32 }
            || config.Queries.Any(x => x.Query.Timeout > TimeSpan.FromSeconds(60))
            || !SafeEnvironment(config.UserEnvironment) || !SafeEnvironment(config.PasswordEnvironment)
            || string.Equals(config.UserEnvironment, config.PasswordEnvironment, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid ODBC host contract.");
        var connector = new OpenEdgeOdbcProcessConnector(config.ProviderId, config.Bridge,
            config.Queries.Select(x => new AdoNetCommandDefinition(x.Query.Id, x.Sql, x.Query.Parameters)),
            [config.UserEnvironment, config.PasswordEnvironment]);
        var catalogs = config.Queries.GroupBy(x => x.Query.Operation).Select(group =>
            new RemoteProviderCatalog(new(config.ProviderId, config.ProviderId + "." + group.Key, group.Key,
                "Consultas SELECT aprobadas por el host", group.Select(x => x.Query), connector))).ToArray();
        var reference = new SecretReference("secret-ref:openedge-host");
        var registration = new RemoteProviderRegistration(config.Label, connector,
            new EnvironmentCredentials(reference, config.UserEnvironment, config.PasswordEnvironment),
            [new(config.Bridge.Destination, new(true, true, config.Bridge.ExpectedServerName), reference)],
            catalogs.Select(x => x.Operation), catalogs);
        return new([registration], stateDirectory);
    }

    private static bool SafeEnvironment(string value) => value is { Length: > 0 and <= 128 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private sealed class EnvironmentCredentials(SecretReference expected, string userVariable, string passwordVariable) : IRemoteSecretResolver
    {
        public ValueTask<object> ResolveAsync(SecretReference reference, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var user = Environment.GetEnvironmentVariable(userVariable);
            var password = Environment.GetEnvironmentVariable(passwordVariable);
            if (reference != expected || string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password))
                throw new RemoteDataException(RemoteErrorCode.InvalidProfile, "The host credential binding is unavailable.");
            return ValueTask.FromResult<object>(new OpenEdgeOdbcCredential(user, password));
        }
    }
}
