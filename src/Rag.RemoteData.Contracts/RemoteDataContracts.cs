using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace Rag.RemoteData.Contracts;

public enum RemoteOperation { SchemaRead, DataRead }
public enum ParameterKind { Text, Integer, Boolean }
public enum RemoteErrorCode { InvalidProfile, DestinationNotAllowed, PermissionDenied, QueryNotAllowed, InvalidParameters, LimitExceeded, TimedOut, Cancelled, ProviderFailure }

public sealed record SecretReference(string Id)
{
    public override string ToString() => "[secret-reference]";
}
public sealed record AuthorizedDestination(string Host, int Port, string Database)
{
    internal string Key => $"{Host.ToLowerInvariant()}:{Port}/{Database}";
}
public sealed record TlsPolicy(bool Required, bool ValidateCertificate, string? ExpectedServerName)
{
    public bool IsAcceptable => Required && ValidateCertificate && !string.IsNullOrWhiteSpace(ExpectedServerName);
}
public sealed record RemoteDataProfile(string ProviderId, AuthorizedDestination Destination, SecretReference Credential, TlsPolicy Tls, IReadOnlySet<RemoteOperation> EnabledOperations);
public sealed record QueryParameterDefinition(string Name, ParameterKind Kind, int? MaxLength = null, long? Minimum = null, long? Maximum = null);
public sealed record AuthorizedQuery(string Id, RemoteOperation Operation, IReadOnlyList<QueryParameterDefinition> Parameters, int MaxRows, int MaxBytes, TimeSpan Timeout, int MaxConcurrency);
public sealed record QueryRequest(string QueryId, IReadOnlyDictionary<string, object?> Parameters);
public sealed record RemoteRow(IReadOnlyDictionary<string, object?> Values);
public sealed record RemoteResultProvenance(string SourceId,string SourceVersion,string ResponseSha256,bool Complete);
public sealed record RemoteQueryResult(IReadOnlyList<RemoteRow> Rows, int BytesRead)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public RemoteResultProvenance? Provenance {get;init;}
}
public sealed record AuditEvent(DateTimeOffset At, string ProviderId, string DestinationKey, string QueryId, RemoteOperation Operation, string Outcome, int RowCount, int BytesRead, string? ErrorCode);

public sealed class RemoteDataException(RemoteErrorCode code, string message) : Exception(message) { public RemoteErrorCode Code { get; } = code; }
public interface IRemoteSecretResolver { ValueTask<object> ResolveAsync(SecretReference reference, CancellationToken cancellationToken); }
public interface IRemoteDataConnector
{
    string ProviderId { get; }
    ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken);
}
/// <summary>Provides an opaque version of an approved command definition without exposing its SQL.</summary>
public interface IRemoteCatalogFingerprint
{
    string GetQueryFingerprint(string queryId);
}
public interface IRemoteDataSession : IAsyncDisposable
{
    ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters, int maxRows, int maxBytes, CancellationToken cancellationToken);
}
[method: JsonConstructor]
public sealed record RemoteSessionOptions(AuthorizedDestination Destination, [property: JsonIgnore] object CredentialHandle, TlsPolicy Tls, TimeSpan Timeout)
{
    public override string ToString() => $"RemoteSessionOptions {{ Destination = {Destination.Host}:{Destination.Port}/{Destination.Database}, CredentialHandle = [opaque], TLS = required }}";
}

public sealed class RemoteDataDispatcher
{
    private static readonly Regex SafeId = new("^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SafeHost = new("^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private readonly IReadOnlyDictionary<string, IRemoteDataConnector> _connectors;
    private readonly HashSet<string> _allowedDestinationKeys;
    private readonly IReadOnlyDictionary<string, AuthorizedQuery> _queries;
    private readonly IRemoteSecretResolver _secrets;
    private readonly List<AuditEvent> _audit = [];
    private readonly Dictionary<string, SemaphoreSlim> _concurrency = new(StringComparer.Ordinal);
    private readonly object _auditLock = new();
    private const int AuditCapacity = 256;

    public RemoteDataDispatcher(IEnumerable<IRemoteDataConnector> connectors, IEnumerable<AuthorizedDestination> allowedDestinations, IEnumerable<AuthorizedQuery> queries, IRemoteSecretResolver secrets)
    {
        var connectorItems = connectors.ToArray();
        if (connectorItems.Any(x => x is null || !SafeId.IsMatch(x.ProviderId ?? ""))) throw Error(RemoteErrorCode.InvalidProfile);
        var connectorMap = connectorItems.ToDictionary(x => x.ProviderId, StringComparer.Ordinal);
        _connectors = new ReadOnlyDictionary<string, IRemoteDataConnector>(connectorMap);
        _allowedDestinationKeys = allowedDestinations.Select(x => { ValidateDestination(x); return x.Key; }).ToHashSet(StringComparer.Ordinal);
        var queryItems = queries.Select(CopyAndValidateQuery).ToArray();
        var queryMap = queryItems.ToDictionary(x => x.Id, StringComparer.Ordinal);
        _queries = new ReadOnlyDictionary<string, AuthorizedQuery>(queryMap);
        _secrets = secrets;
        foreach (var query in queryMap.Values) _concurrency[query.Id] = new SemaphoreSlim(query.MaxConcurrency, query.MaxConcurrency);
    }

    public IReadOnlyList<AuditEvent> Audit { get { lock (_auditLock) return _audit.ToArray(); } }

    public async ValueTask<RemoteQueryResult> ExecuteAsync(RemoteDataProfile profile, IReadOnlySet<RemoteOperation> callerGrants, QueryRequest request, CancellationToken cancellationToken = default)
    {
        AuthorizedQuery? query = null;
        var started = Stopwatch.StartNew();
        var providerId = string.Empty;
        var safeProvider = "[invalid]";
        try
        {
            ValidateProfile(profile);
            providerId = profile.ProviderId;
            safeProvider = providerId;
            if (!_connectors.TryGetValue(providerId, out var connector)) throw Error(RemoteErrorCode.InvalidProfile);
            if (!_allowedDestinationKeys.Contains(profile.Destination.Key)) throw Error(RemoteErrorCode.DestinationNotAllowed);
            if (!_queries.TryGetValue(request.QueryId, out query)) throw Error(RemoteErrorCode.QueryNotAllowed);
            if (!profile.EnabledOperations.Contains(query.Operation) || !callerGrants.Contains(query.Operation)) throw Error(RemoteErrorCode.PermissionDenied);
            var parameters = CopyParameters(request.Parameters);
            ValidateParameters(query, parameters);
            cancellationToken.ThrowIfCancellationRequested();
            var gate = _concurrency[query.Id];
            using var timeout = new CancellationTokenSource(query.Timeout);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
            await gate.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var credential = await _secrets.ResolveAsync(profile.Credential, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                await using var session = await connector.OpenSessionAsync(new(profile.Destination, credential, profile.Tls, query.Timeout), linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                var result = await session.ExecuteAsync(query.Id, parameters, query.MaxRows, query.MaxBytes, linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                var actualBytes = CountSafeResultBytes(result, query.MaxRows, query.MaxBytes);
                if(result.Provenance is {} proof&&(!SafeId.IsMatch(proof.SourceId??"")||proof.SourceVersion is not {Length:>0 and <=128}||proof.SourceVersion.Any(char.IsControl)||proof.ResponseSha256 is not {Length:64}||!proof.ResponseSha256.All(char.IsAsciiHexDigit)))throw Error(RemoteErrorCode.ProviderFailure);
                started.Stop();
                AddAudit(safeProvider, profile.Destination.Key, query, "success", result.Rows.Count, actualBytes, null);
                var frozenRows = result.Rows.Select(row => new RemoteRow(new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>(row.Values, StringComparer.Ordinal)))).ToArray();
                return new RemoteQueryResult(Array.AsReadOnly(frozenRows), actualBytes){Provenance=result.Provenance};
            }
            finally { gate.Release(); }
        }
        catch (OperationCanceledException)
        {
            started.Stop(); var timedOut = !cancellationToken.IsCancellationRequested;
            AddAudit(safeProvider, SafeDestinationForAudit(profile?.Destination), query, timedOut ? "timed-out" : "cancelled", 0, 0, timedOut ? RemoteErrorCode.TimedOut : RemoteErrorCode.Cancelled);
            throw Error(timedOut ? RemoteErrorCode.TimedOut : RemoteErrorCode.Cancelled);
        }
        catch (RemoteDataException ex)
        {
            started.Stop(); AddAudit(safeProvider, SafeDestinationForAudit(profile?.Destination), query, "denied", 0, 0, ex.Code); throw Error(ex.Code);
        }
        catch (Exception)
        {
            started.Stop(); AddAudit(safeProvider, SafeDestinationForAudit(profile?.Destination), query, "failed", 0, 0, RemoteErrorCode.ProviderFailure);
            throw Error(RemoteErrorCode.ProviderFailure);
        }
    }

    private static AuthorizedQuery CopyAndValidateQuery(AuthorizedQuery q)
    {
        if (q is null || !SafeId.IsMatch(q.Id ?? "") || !Enum.IsDefined(q.Operation) || q.MaxRows is < 1 or > 100000 || q.MaxBytes is < 1 or > 100_000_000 || q.Timeout <= TimeSpan.Zero || q.Timeout > TimeSpan.FromMinutes(10) || q.MaxConcurrency is < 1 or > 64 || q.Parameters is null || q.Parameters.Count > 64)
            throw Error(RemoteErrorCode.InvalidProfile);
        var parameters = q.Parameters.ToArray();
        if (parameters.Any(p => p is null || !SafeId.IsMatch(p.Name ?? "") || !Enum.IsDefined(p.Kind) || p.Kind == ParameterKind.Text && (p.MaxLength is null or < 1 or > 65536) || p.Kind == ParameterKind.Integer && p.Minimum > p.Maximum)) throw Error(RemoteErrorCode.InvalidProfile);
        if (parameters.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != parameters.Length) throw Error(RemoteErrorCode.InvalidProfile);
        return q with { Parameters = Array.AsReadOnly(parameters) };
    }
    private static void ValidateDestination(AuthorizedDestination d)
    {
        if (d is null || !SafeHost.IsMatch(d.Host ?? "") || d.Port is < 1 or > 65535 || !SafeId.IsMatch(d.Database ?? "")) throw Error(RemoteErrorCode.InvalidProfile);
    }
    private static void ValidateProfile(RemoteDataProfile profile)
    {
        if (profile is null || !SafeId.IsMatch(profile.ProviderId ?? "") || profile.Destination is null || profile.Credential is null ||
            !Regex.IsMatch(profile.Credential.Id ?? "", "^secret-ref:[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant) ||
            profile.EnabledOperations is null || profile.EnabledOperations.Any(x => !Enum.IsDefined(x)) || profile.Tls is null || !profile.Tls.IsAcceptable || profile.Tls.ExpectedServerName is null || !SafeHost.IsMatch(profile.Tls.ExpectedServerName)) throw Error(RemoteErrorCode.InvalidProfile);
        ValidateDestination(profile.Destination);
    }
    public static void ValidateParameters(AuthorizedQuery query, IReadOnlyDictionary<string, object?> supplied)
    {
        if (supplied is null || supplied.Count != query.Parameters.Count || query.Parameters.Any(p => !supplied.ContainsKey(p.Name))) throw Error(RemoteErrorCode.InvalidParameters);
        foreach (var def in query.Parameters)
        {
            var value = supplied[def.Name];
            var valid = def.Kind switch
            {
                ParameterKind.Text => value is string s && s.Length <= def.MaxLength,
                ParameterKind.Integer => value is long n && n >= (def.Minimum ?? long.MinValue) && n <= (def.Maximum ?? long.MaxValue),
                ParameterKind.Boolean => value is bool,
                _ => false
            };
            if (!valid) throw Error(RemoteErrorCode.InvalidParameters);
        }
    }
    private static IReadOnlyDictionary<string, object?> CopyParameters(IReadOnlyDictionary<string, object?> supplied)
    {
        if (supplied is null || supplied.Count > 64) throw Error(RemoteErrorCode.InvalidParameters);
        var copy = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in supplied) copy.Add(key, value);
        return new ReadOnlyDictionary<string, object?>(copy);
    }
    private static int CountSafeResultBytes(RemoteQueryResult result, int maxRows, int maxBytes)
    {
        if (result is null || result.Rows is null || result.Rows.Count > maxRows || result.BytesRead < 0) throw Error(RemoteErrorCode.LimitExceeded);
        using var stream = new MemoryStream();
        using var writer = new Utf8JsonWriter(stream);
        writer.WriteStartArray();
        foreach (var row in result.Rows)
        {
            if (row?.Values is null || row.Values.Count > 256) throw Error(RemoteErrorCode.LimitExceeded);
            writer.WriteStartObject();
            foreach (var (key, value) in row.Values)
            {
                if (key.Length > 256 || value is not (null or string or bool or int or long or decimal or double)) throw Error(RemoteErrorCode.ProviderFailure);
                writer.WritePropertyName(key);
                JsonSerializer.Serialize(writer, value);
                if (stream.Length > maxBytes) throw Error(RemoteErrorCode.LimitExceeded);
            }
            writer.WriteEndObject();
            if (stream.Length > maxBytes) throw Error(RemoteErrorCode.LimitExceeded);
        }
        writer.WriteEndArray(); writer.Flush();
        if (stream.Length > maxBytes) throw Error(RemoteErrorCode.LimitExceeded);
        return checked((int)stream.Length);
    }
    private string SafeDestinationForAudit(AuthorizedDestination? d) => d is not null && SafeHost.IsMatch(d.Host ?? "") && SafeId.IsMatch(d.Database ?? "") && d.Port is >= 1 and <= 65535 ? d.Key : "[invalid]";
    private void AddAudit(string provider, string destination, AuthorizedQuery? query, string outcome, int rows, int bytes, RemoteErrorCode? error)
    {
        lock (_auditLock)
        {
            _audit.Add(new(DateTimeOffset.UtcNow, provider, destination, query?.Id ?? "[unresolved]", query?.Operation ?? RemoteOperation.DataRead, outcome, rows, bytes, error?.ToString()));
            if (_audit.Count > AuditCapacity) _audit.RemoveRange(0, _audit.Count - AuditCapacity);
        }
    }
    private static RemoteDataException Error(RemoteErrorCode code) => new(code, code switch
    {
        RemoteErrorCode.InvalidProfile => "Remote data profile is invalid.", RemoteErrorCode.DestinationNotAllowed => "Remote destination is not authorized.",
        RemoteErrorCode.PermissionDenied => "Remote operation is not enabled or granted.", RemoteErrorCode.QueryNotAllowed => "Query ID is not authorized.",
        RemoteErrorCode.InvalidParameters => "Query parameters do not match the authorized definition.", RemoteErrorCode.LimitExceeded => "Remote result exceeded an authorized limit.",
        RemoteErrorCode.TimedOut => "Remote operation timed out.", RemoteErrorCode.Cancelled => "Remote operation was cancelled.", _ => "Remote provider operation failed."
    });
}
