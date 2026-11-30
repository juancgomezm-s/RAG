using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public sealed record RemoteProviderDestination(AuthorizedDestination Destination, TlsPolicy Tls, SecretReference Credential)
{
    internal string Key => KeyFor(Destination.Host, Destination.Port, Destination.Database);
    internal static string KeyFor(string? host, int? port, string? database) => $"{host?.ToLowerInvariant()}:{port}/{database}";

    internal bool Matches(RemoteDatabaseProfileDraft profile) =>
        string.Equals(Destination.Host, profile.Host, StringComparison.OrdinalIgnoreCase)
        && Destination.Port == profile.Port && Destination.Database == profile.Database
        && string.Equals(Tls.ExpectedServerName, profile.TlsServerName, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Fixed by the host. A saved profile can select a binding but cannot create one.</summary>
public sealed class RemoteProviderRegistration
{
    public string ProviderId => Connector.ProviderId;
    public string Label { get; }
    public IRemoteDataConnector Connector { get; }
    public IRemoteSecretResolver SecretResolver { get; }
    public IReadOnlyList<RemoteProviderDestination> Destinations { get; }
    public IReadOnlySet<RemoteOperation> GrantedOperations { get; }
    public IReadOnlyDictionary<RemoteOperation, RemoteProviderCatalog> Catalogs { get; }
    public RemoteDatabaseFixtureDescriptor? Fixture { get; }

    public RemoteProviderRegistration(string label, IRemoteDataConnector connector, IRemoteSecretResolver secretResolver,
        IEnumerable<RemoteProviderDestination> destinations, IEnumerable<RemoteOperation> grantedOperations,
        IEnumerable<RemoteProviderCatalog> catalogs, RemoteDatabaseFixtureDescriptor? fixture = null)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(secretResolver);
        var bindings = destinations.ToArray();
        var grants = grantedOperations.ToFrozenSet();
        var definitions = catalogs.ToFrozenDictionary(x => x.Operation);
        if (string.IsNullOrWhiteSpace(connector.ProviderId) || string.IsNullOrWhiteSpace(label) || bindings.Length == 0
            || bindings.Any(x => !x.Tls.IsAcceptable || string.IsNullOrWhiteSpace(x.Credential.Id)
                || string.IsNullOrWhiteSpace(x.Destination.Host) || string.IsNullOrWhiteSpace(x.Destination.Database)
                || x.Destination.Port is < 1 or > 65535)
            || bindings.Select(x => (x.Key, x.Tls.ExpectedServerName!.ToLowerInvariant())).Distinct().Count() != bindings.Length
            || grants.Any(x => !definitions.ContainsKey(x))
            || definitions.Values.Any(x => x.ProviderId != connector.ProviderId)
            || fixture is not null && fixture.ProviderId != connector.ProviderId)
            throw new ArgumentException("Invalid host registration for remote reads.");
        Connector = connector;
        SecretResolver = secretResolver;
        Label = label;
        Destinations = Array.AsReadOnly(bindings);
        GrantedOperations = grants;
        Catalogs = definitions;
        Fixture = fixture;
    }

    internal bool HasCredentialBinding(RemoteDatabaseProfileDraft profile, RemoteProviderDestination binding) =>
        Fixture is not null || profile.BoundCredentialReference == binding.Credential;

    internal RemoteProviderDestination? Match(RemoteDatabaseProfileDraft profile) =>
        profile.ProviderId == ProviderId ? Destinations.FirstOrDefault(x => x.Matches(profile)) : null;
}

public sealed class RemoteProviderCatalogVersion
{
    public string Label { get; }
    public string Version { get; }
    public IReadOnlyDictionary<string, AuthorizedQuery> Queries { get; }
    internal string ProviderId { get; }
    internal string CatalogId { get; }
    internal RemoteOperation Operation { get; }

    public RemoteProviderCatalogVersion(string providerId, string catalogId, RemoteOperation operation,
        string label, IEnumerable<AuthorizedQuery> queries, IRemoteCatalogFingerprint fingerprints)
    {
        var items = queries.OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => x with { Parameters = Array.AsReadOnly(x.Parameters.ToArray()) }).ToArray();
        if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(catalogId)
            || !Enum.IsDefined(operation) || items.Length == 0 || items.Any(x => x.Operation != operation))
            throw new ArgumentException("Invalid host catalog version.");
        var definitions = items.Select(x => new { query = x, definitionFingerprint = fingerprints.GetQueryFingerprint(x.Id) }).ToArray();
        if (definitions.Any(x => string.IsNullOrWhiteSpace(x.definitionFingerprint)))
            throw new ArgumentException("Each approved query must have a command fingerprint.");
        // Keep the original canonical bytes for single-query catalogs, including persisted SQLite versions.
        var canonical = items.Length == 1
            ? JsonSerializer.SerializeToUtf8Bytes(new { provider = providerId, catalogId, operation,
                definitions[0].query, definitions[0].definitionFingerprint })
            : JsonSerializer.SerializeToUtf8Bytes(new { provider = providerId, catalogId, operation, definitions });
        Label = label;
        Version = Convert.ToHexStringLower(SHA256.HashData(canonical));
        Queries = items.ToFrozenDictionary(x => x.Id, StringComparer.Ordinal);
        ProviderId = providerId;
        CatalogId = catalogId;
        Operation = operation;
    }
}

public sealed class RemoteProviderCatalog
{
    public string ProviderId { get; }
    public string Id { get; }
    public RemoteOperation Operation { get; }
    public string InitialVersion { get; }
    public IReadOnlyList<RemoteProviderCatalogVersion> Versions { get; }
    private readonly IReadOnlyDictionary<string, RemoteProviderCatalogVersion> _byVersion;

    public RemoteProviderCatalog(RemoteProviderCatalogVersion initial, params RemoteProviderCatalogVersion[] alternatives)
    {
        var versions = new[] { initial }.Concat(alternatives).ToArray();
        if (versions.Any(x => x.ProviderId != initial.ProviderId || x.CatalogId != initial.CatalogId || x.Operation != initial.Operation))
            throw new ArgumentException("A version must belong to its registered catalog.");
        ProviderId = initial.ProviderId;
        Id = initial.CatalogId;
        Operation = initial.Operation;
        InitialVersion = initial.Version;
        Versions = Array.AsReadOnly(versions);
        _byVersion = versions.ToFrozenDictionary(x => x.Version, StringComparer.Ordinal);
    }

    internal RemoteProviderCatalogVersion? Find(string? version) =>
        version is not null ? _byVersion.GetValueOrDefault(version) : null;
}
