using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public sealed record RemoteDatabaseExecuteRequest(long ExpectedRevision, RemoteOperation Operation, string QueryId,
    IReadOnlyDictionary<string, JsonElement>? Parameters = null, string? CatalogVersion = null, string? ReviewToken = null, int? CatalogRevision = null);
public sealed record RemoteDatabaseReviewRequest(long ExpectedRevision, RemoteOperation Operation, string QueryId,
    IReadOnlyDictionary<string, JsonElement>? Parameters, string? CatalogVersion, int? CatalogRevision = null);
public sealed record RemoteDatabaseCatalogPublicationRequest(string ProviderId, RemoteOperation Operation, string CatalogId,
    int? ExpectedRevision, string Action, string? Version);
public sealed record RemoteDatabaseCatalogVersion(string Version, string Label, IReadOnlyList<RemoteDatabaseQueryDescriptor> Queries);
public sealed record RemoteDatabaseCatalogHistory(int Revision, [property: JsonRequired] string? Version, DateTimeOffset AtUtc);
public sealed record RemoteDatabaseCatalogPublication(string ProviderId, RemoteOperation Operation, string CatalogId, int Revision,
    string? ActiveVersion, IReadOnlyList<RemoteDatabaseCatalogVersion> ApprovedVersions, IReadOnlyList<RemoteDatabaseCatalogHistory> History);
public sealed record RemoteDatabaseCatalogPublicationList(bool Enabled, IReadOnlyList<RemoteDatabaseCatalogPublication> Catalogs);
public sealed record RemoteDatabaseFixtureDescriptor(string ProviderId, string Host, int Port, string Database, string TlsServerName,
    string SchemaCatalogId, string DataCatalogId);
public sealed record RemoteDatabaseProviderDescriptor(string ProviderId, string Label,
    IReadOnlyList<RemoteOperation> GrantedOperations, RemoteDatabaseFixtureDescriptor? Fixture);
public sealed record RemoteDatabaseExecutionStatus(bool Enabled, RemoteDatabaseFixtureDescriptor? Fixture,
    IReadOnlyList<RemoteOperation> GrantedOperations, string Notice)
{
    public IReadOnlyList<RemoteDatabaseProviderDescriptor> Providers { get; init; } = Array.Empty<RemoteDatabaseProviderDescriptor>();
    public static RemoteDatabaseExecutionStatus Disabled { get; } = new(false, null, Array.Empty<RemoteOperation>(),
        "La ejecución está deshabilitada: el host no configuró un adaptador de lectura.");
}
public sealed record RemoteDatabaseQueryDescriptor(string Id, RemoteOperation Operation, IReadOnlyList<QueryParameterDefinition> Parameters,
    int MaxRows, int MaxBytes, int TimeoutSeconds, int MaxConcurrency);
public sealed record RemoteDatabaseCatalogDescriptor(string? ProviderId, string? CatalogId, string? CatalogVersion,
    IReadOnlyList<RemoteDatabaseQueryDescriptor> Queries, int CatalogRevision = 0);
public sealed record RemoteDatabaseReviewResult(string ProfileId, long ProfileRevision, RemoteOperation Operation,
    string ProviderId, string CatalogId, string CatalogVersion, RemoteDatabaseQueryDescriptor Query, string ReviewToken, int CatalogRevision = 0);
public sealed record RemoteDatabaseExecutionResult(string ProfileId, long ProfileRevision, RemoteOperation Operation, string QueryId,
    string ProviderId, string CatalogId, string CatalogVersion, IReadOnlyList<RemoteRow> Rows, int RowCount, int BytesRead, AuditEvent Audit,
    string Notice, int CatalogRevision = 0);

public interface IRemoteDatabaseExecutionService
{
    RemoteDatabaseExecutionStatus Status { get; }
    RemoteDatabaseCatalogPublicationList ListPublications() => new(false, Array.Empty<RemoteDatabaseCatalogPublication>());
    ValueTask<RemoteDatabaseCatalogPublication> PublishAsync(RemoteDatabaseCatalogPublicationRequest request, CancellationToken cancellationToken) =>
        ValueTask.FromException<RemoteDatabaseCatalogPublication>(new RemoteExecutionDeniedException(503, "La publicación de catálogos no está disponible."));
    IReadOnlyList<AuditEvent> Audit { get; }
    IReadOnlyList<RemoteDatabaseQueryDescriptor> ListQueries(RemoteDatabaseProfileDraft profile, RemoteOperation operation);
    RemoteDatabaseCatalogDescriptor ListCatalog(RemoteDatabaseProfileDraft profile, RemoteOperation operation) =>
        new(null, null, null, ListQueries(profile, operation));
    ValueTask<RemoteDatabaseReviewResult> ReviewAsync(RemoteDatabaseProfileDraft profile, RemoteDatabaseReviewRequest request,
        Func<CancellationToken, Task<RemoteDatabaseProfileDraft?>> readCurrentProfile, CancellationToken cancellationToken) =>
        ValueTask.FromException<RemoteDatabaseReviewResult>(new RemoteExecutionDeniedException(503, "La revisión de consultas no está disponible."));
    ValueTask<RemoteDatabaseExecutionResult> ExecuteAsync(RemoteDatabaseProfileDraft profile, RemoteDatabaseExecuteRequest request,
        Func<CancellationToken, Task<RemoteDatabaseProfileDraft?>> readCurrentProfile, CancellationToken cancellationToken);
}

public sealed class RemoteExecutionDeniedException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    internal AuditEvent? Audit { get; init; }
}

/// <summary>Dispatches remote reads through the host's exact provider registrations.</summary>
public sealed class RegisteredRemoteDatabaseExecutionService : IRemoteDatabaseExecutionService, IAsyncDisposable
{
    private readonly IReadOnlyDictionary<string, ProviderExecution> _executors;
    private readonly IReadOnlyDictionary<string, RemoteProviderRegistration> _registrations;
    private readonly string? _stateDirectory;

    public RegisteredRemoteDatabaseExecutionService(IEnumerable<RemoteProviderRegistration> registrations,
        string? stateDirectory = null) : this(registrations, stateDirectory, null) { }

    internal RegisteredRemoteDatabaseExecutionService(IEnumerable<RemoteProviderRegistration> registrations,
        string? stateDirectory, string? legacyProviderId)
    {
        _stateDirectory = stateDirectory is null ? null : Path.GetFullPath(stateDirectory);
        _registrations = registrations.ToDictionary(x => x.ProviderId, StringComparer.Ordinal);
        if (legacyProviderId is not null && !_registrations.ContainsKey(legacyProviderId))
            throw new ArgumentException("The historical store must be bound to a registered provider.", nameof(legacyProviderId));

        _executors = _registrations.Values.ToDictionary(x => x.ProviderId,
            x => new ProviderExecution(x, stateDirectory, x.ProviderId == legacyProviderId), StringComparer.Ordinal);
        var providers = _registrations.Values.OrderBy(x => x.ProviderId, StringComparer.Ordinal)
            .Select(x => new RemoteDatabaseProviderDescriptor(x.ProviderId, x.Label,
                Array.AsReadOnly(x.GrantedOperations.Order().ToArray()), x.Fixture)).ToArray();
        var single = providers.Length == 1 ? providers[0] : null;
        Status = providers.Length == 0 ? RemoteDatabaseExecutionStatus.Disabled
            : new(true, single?.Fixture, single?.GrantedOperations ?? Array.Empty<RemoteOperation>(),
                providers.All(x => x.Fixture is not null) ? "Solo datos ficticios locales. No se intenta ninguna conexión de red."
                    : "Solo se habilitan proveedores, destinos y consultas registrados por el host.")
            { Providers = Array.AsReadOnly(providers) };
    }

    public RemoteDatabaseExecutionStatus Status { get; }
    public IReadOnlyList<AuditEvent> Audit => _stateDirectory is null
        ? Array.AsReadOnly(_executors.Values.SelectMany(x => x.Audit).OrderBy(x => x.At).TakeLast(256).ToArray())
        : ReadAuditCompatibility(_stateDirectory);

    internal static IReadOnlyList<AuditEvent> ReadAuditCompatibility(string stateDirectory) =>
        Array.AsReadOnly(RemoteReadAuditJournal.Read(stateDirectory).Where(row => row.Operation is not null)
            .OrderBy(row => row.FinishedUtc ?? row.StartedUtc).TakeLast(256).Select(row => new AuditEvent(
                row.FinishedUtc ?? row.StartedUtc, row.ProviderId ?? "[unregistered]", "[protected]", row.QueryId ?? "[unregistered]",
                Enum.Parse<RemoteOperation>(row.Operation!), row.Detail ?? row.Status, row.RowCount ?? 0, row.BytesRead ?? 0, row.Reason)).ToArray());

    public RemoteDatabaseCatalogPublicationList ListPublications() => new(Status.Enabled,
        Array.AsReadOnly(_executors.Values.SelectMany(x => x.ListPublications().Catalogs).ToArray()));

    public ValueTask<RemoteDatabaseCatalogPublication> PublishAsync(RemoteDatabaseCatalogPublicationRequest request, CancellationToken cancellationToken) =>
        RequireProvider(request.ProviderId).PublishAsync(request, cancellationToken);

    public IReadOnlyList<RemoteDatabaseQueryDescriptor> ListQueries(RemoteDatabaseProfileDraft profile, RemoteOperation operation) =>
        ListCatalog(profile, operation).Queries;

    public RemoteDatabaseCatalogDescriptor ListCatalog(RemoteDatabaseProfileDraft profile, RemoteOperation operation) =>
        profile.ProviderId is not null && _executors.TryGetValue(profile.ProviderId, out var executor)
            ? executor.ListCatalog(profile, operation)
            : new(null, null, null, Array.Empty<RemoteDatabaseQueryDescriptor>());

    public ValueTask<RemoteDatabaseReviewResult> ReviewAsync(RemoteDatabaseProfileDraft profile, RemoteDatabaseReviewRequest request,
        Func<CancellationToken, Task<RemoteDatabaseProfileDraft?>> readCurrentProfile, CancellationToken cancellationToken) =>
        TrackAsync(profile, request.Operation, request.QueryId, request.CatalogRevision, "review",
            () => RequireProvider(profile.ProviderId).ReviewAsync(profile, request, readCurrentProfile, cancellationToken), _ => null);

    public ValueTask<RemoteDatabaseExecutionResult> ExecuteAsync(RemoteDatabaseProfileDraft profile, RemoteDatabaseExecuteRequest request,
        Func<CancellationToken, Task<RemoteDatabaseProfileDraft?>> readCurrentProfile, CancellationToken cancellationToken) =>
        TrackAsync(profile, request.Operation, request.QueryId, request.CatalogRevision, "execute",
            () => RequireProvider(profile.ProviderId).ExecuteAsync(profile, request, readCurrentProfile, cancellationToken), value => value.Audit);

    internal void AuditRequestRejection(RemoteDatabaseProfileDraft? profile, RemoteOperation operation, string action, string reason)
    {
        if (_stateDirectory is null) return;
        var record = DescribeAttempt(profile, operation, null, null, action);
        RemoteReadAuditJournal.Append(_stateDirectory, record with
        {
            Status = reason == "StaleProfile" ? "stale" : "denied",
            Reason = reason,
            FinishedUtc = record.StartedUtc
        });
    }

    private async ValueTask<T> TrackAsync<T>(RemoteDatabaseProfileDraft profile, RemoteOperation operation,
        string? queryId, int? catalogRevision, string action, Func<ValueTask<T>> perform, Func<T, AuditEvent?> outcome)
    {
        if (_stateDirectory is null) return await perform().ConfigureAwait(false);
        var attempt = DescribeAttempt(profile, operation, queryId, catalogRevision, action);
        RemoteReadAuditJournal.Append(_stateDirectory, attempt);

        T result;
        try { result = await perform().ConfigureAwait(false); }
        catch (RemoteExecutionDeniedException ex)
        {
            var detail = ex.Audit?.Outcome;
            var status = ex.StatusCode switch
            {
                409 => "stale",
                499 => "cancelled",
                504 => "timed-out",
                >= 500 => "failed",
                _ => "denied"
            };
            var reason = ex.Audit?.ErrorCode ?? (attempt.ProviderId is null ? "UnregisteredProvider" : status switch
            {
                "cancelled" => "Cancelled", "timed-out" => "TimedOut", "failed" => "ProviderFailure", _ => "PermissionDenied"
            });
            RemoteReadAuditJournal.Complete(_stateDirectory, attempt.AttemptId, status, reason, detail);
            throw;
        }
        catch (OperationCanceledException)
        {
            RemoteReadAuditJournal.Complete(_stateDirectory, attempt.AttemptId, "cancelled", "Cancelled", "cancelled");
            throw;
        }
        catch (Exception ex)
        {
            var reason = ex is IOException or UnauthorizedAccessException or JsonException ? "StorageUnavailable" : "ProviderFailure";
            RemoteReadAuditJournal.Complete(_stateDirectory, attempt.AttemptId, "failed", reason, "failed");
            throw;
        }

        var audit = outcome(result);
        RemoteReadAuditJournal.Complete(_stateDirectory, attempt.AttemptId,
            action == "review" ? "reviewed" : "succeeded", null, audit?.Outcome ?? "reviewed", audit?.RowCount, audit?.BytesRead);
        return result;
    }

    private RemoteReadAuditRecord DescribeAttempt(RemoteDatabaseProfileDraft? profile, RemoteOperation operation,
        string? queryId, int? catalogRevision, string action)
    {
        var registration = FindRegistration(profile?.ProviderId);
        var providerId = RemoteReadAuditJournal.SafeId(registration?.ProviderId) ? registration!.ProviderId : null;
        var catalog = providerId is not null ? registration!.Catalogs.GetValueOrDefault(operation) : null;
        var catalogId = RemoteReadAuditJournal.SafeId(catalog?.Id) ? catalog!.Id : null;
        var knownQuery = catalogId is not null && RemoteReadAuditJournal.SafeId(queryId)
            && catalog!.Versions.Any(version => version.Queries.ContainsKey(queryId!));
        var profileId = profile is { Id.Length: <= 48, Revision: > 0 } && RemoteReadAuditJournal.SafeId(profile.Id)
            ? profile.Id : null;
        return new(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, null, profileId, profileId is null ? null : profile!.Revision,
            providerId, catalogId, catalogId is not null && catalogRevision is >= 0 ? catalogRevision : null,
            knownQuery ? queryId : null, action, Enum.IsDefined(operation) ? operation.ToString() : null, "pending", null, null, null, null);
    }

    internal RemoteProviderRegistration? FindRegistration(string? providerId) =>
        providerId is not null ? _registrations.GetValueOrDefault(providerId) : null;

    private ProviderExecution RequireProvider(string? providerId) =>
        providerId is not null && _executors.TryGetValue(providerId, out var executor) ? executor
            : throw new RemoteExecutionDeniedException(403, "El proveedor no está registrado en esta instancia.");

    public async ValueTask DisposeAsync()
    {
        foreach (var executor in _executors.Values) await executor.DisposeAsync().ConfigureAwait(false);
    }
}

internal sealed class ProviderExecution : IAsyncDisposable
{
    private readonly RemoteProviderRegistration _registration;
    private readonly bool _readsLegacyPublication;
    private string ProviderId => _registration.ProviderId;
    private IReadOnlySet<RemoteOperation> Grants => _registration.GrantedOperations;
    private readonly SemaphoreSlim _schemaGate = new(1, 1);
    private readonly SemaphoreSlim _dataGate = new(1, 1);
    private readonly object _auditLock = new();
    private readonly Queue<AuditEvent> _audit = new();
    private readonly byte[] _reviewKey = RandomNumberGenerator.GetBytes(32);
    private readonly object _publicationLock = new();
    private readonly Dictionary<RemoteOperation, PublicationState> _publications = new();
    private readonly string? _publicationPath;

    internal ProviderExecution(RemoteProviderRegistration registration, string? stateDirectory, bool readsLegacyPublication)
    {
        _registration = registration;
        _readsLegacyPublication = readsLegacyPublication;
        var file = readsLegacyPublication ? RemoteCatalogPublicationHistory.LegacyFileName
            : RemoteCatalogPublicationHistory.FileName(ProviderId);
        _publicationPath = stateDirectory is null ? null : Path.Combine(Path.GetFullPath(stateDirectory), file);
    }

    public IReadOnlyList<AuditEvent> Audit { get { lock (_auditLock) return Array.AsReadOnly(_audit.ToArray()); } }

    public RemoteDatabaseCatalogPublicationList ListPublications()
    {
        lock (_publicationLock) { LoadPublications(); return new(true, Array.AsReadOnly(Grants.Order().Select(PublicationView).ToArray())); }
    }

    public ValueTask<RemoteDatabaseCatalogPublication> PublishAsync(RemoteDatabaseCatalogPublicationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(request.Operation) || !Grants.Contains(request.Operation))
            throw new RemoteExecutionDeniedException(403, "El host no otorgó permiso para esta operación.");
        var catalog = _registration.Catalogs[request.Operation];
        if (request.ProviderId != ProviderId || request.CatalogId != catalog.Id)
            throw new RemoteExecutionDeniedException(400, "El proveedor, operación o catálogo no está aprobado.");
        lock (_publicationLock)
        {
            using var processLock = AcquirePublicationFileLock();
            LoadPublications();
            cancellationToken.ThrowIfCancellationRequested();
            var state = State(request.Operation);
            if (request.ExpectedRevision is null or < 0) throw new RemoteExecutionDeniedException(400, "Falta una revisión de publicación válida.");
            if (request.ExpectedRevision != state.Revision)
                throw new RemoteExecutionDeniedException(409, "La publicación cambió; recarga el catálogo.");
            if (state.Revision >= 10000) throw new RemoteExecutionDeniedException(422, "Se alcanzó el límite de historial de publicación.");
            var action = request.Action;
            string? version;
            if (action == "Publish")
            {
                version = ApprovedVersion(request.Operation, request.Version);
                if (version is null) throw new RemoteExecutionDeniedException(400, "La versión no está aprobada para este catálogo.");
                state.ActiveVersion = version;
            }
            else if (action == "Retire")
            {
                if (request.Version is not null) throw new RemoteExecutionDeniedException(400, "Retirar no admite una versión.");
                version = null; state.ActiveVersion = null;
            }
            else throw new RemoteExecutionDeniedException(400, "La acción debe ser Publish o Retire.");
            var oldRevision = state.Revision;
            state.Revision++;
            state.History.Add(new(state.Revision, version, DateTimeOffset.UtcNow));
            try { SavePublications(); }
            catch
            {
                state.History.RemoveAt(state.History.Count - 1); state.Revision = oldRevision;
                state.ActiveVersion = oldRevision == 0 ? BaseVersion(request.Operation) : state.History.LastOrDefault()?.Version;
                throw;
            }
            return ValueTask.FromResult(PublicationView(request.Operation));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_registration.Connector is IAsyncDisposable disposable) await disposable.DisposeAsync().ConfigureAwait(false);
        _schemaGate.Dispose();
        _dataGate.Dispose();
    }

    public RemoteDatabaseCatalogDescriptor ListCatalog(RemoteDatabaseProfileDraft profile, RemoteOperation operation)
    {
        if (!_registration.Catalogs.TryGetValue(operation, out var catalog))
            return new(ProviderId, null, null, Array.Empty<RemoteDatabaseQueryDescriptor>());
        if (!Grants.Contains(operation) || EligibleDestination(profile, operation) is null)
            return new(ProviderId, catalog.Id, null, Array.Empty<RemoteDatabaseQueryDescriptor>());

        var snapshot = PublicationSnapshot(operation);
        var active = catalog.Find(snapshot.ActiveVersion);
        if (active is null)
            return new(ProviderId, catalog.Id, null, Array.Empty<RemoteDatabaseQueryDescriptor>(), snapshot.Revision);
        var queries = active.Queries.Values.OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => Describe(EffectiveQuery(profile, x))).ToArray();
        return new(ProviderId, catalog.Id, active.Version, Array.AsReadOnly(queries), snapshot.Revision);
    }

    public async ValueTask<RemoteDatabaseReviewResult> ReviewAsync(RemoteDatabaseProfileDraft profile, RemoteDatabaseReviewRequest request,
        Func<CancellationToken, Task<RemoteDatabaseProfileDraft?>> readCurrentProfile, CancellationToken cancellationToken)
    {
        var attempted = new RemoteDatabaseExecuteRequest(request.ExpectedRevision, request.Operation, request.QueryId,
            request.Parameters, request.CatalogVersion, CatalogRevision: request.CatalogRevision);
        if (!Enum.IsDefined(request.Operation) || !Grants.Contains(request.Operation))
            throw Reject(profile, attempted, "denied", RemoteErrorCode.PermissionDenied, 403, "El host no otorgó permiso para esta operación.");
        if (EligibleDestination(profile, request.Operation) is null)
            throw Reject(profile, attempted, "denied", RemoteErrorCode.PermissionDenied, 403, "El perfil no habilita este catálogo y destino.");
        var catalogId = CatalogIdFor(request.Operation);
        var pub = PublicationSnapshot(request.Operation);
        if (request.CatalogRevision is null) throw Reject(profile, attempted, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 400, "Falta la revisión del catálogo.");
        if (request.CatalogRevision != pub.Revision) throw Reject(profile, attempted, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 409, "El catálogo cambió; vuelve a seleccionarlo.");
        if (pub.ActiveVersion is null) throw Reject(profile, attempted, "denied", RemoteErrorCode.PermissionDenied, 403, "El catálogo está retirado.");
        if (ApprovedVersion(request.Operation, pub.ActiveVersion) is null) throw Reject(profile, attempted, "denied", RemoteErrorCode.PermissionDenied, 403, "La versión activa ya no está aprobada por el host.");
        var catalogVersion = pub.ActiveVersion;
        var active = _registration.Catalogs[request.Operation].Find(catalogVersion)!;
        if (string.IsNullOrEmpty(request.QueryId) || !active.Queries.TryGetValue(request.QueryId, out var definition))
            throw Reject(profile, attempted, "denied", RemoteErrorCode.QueryNotAllowed, 400, "El ID de consulta no pertenece al catálogo aprobado.");
        var query = EffectiveQuery(profile, definition);
        if (!FixedEquals(catalogVersion, request.CatalogVersion))
            throw Reject(profile, attempted, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 409, "El catálogo cambió; vuelve a seleccionarlo.");
        var parameters = ReadParameters(profile, attempted, query);
        var current = await readCurrentProfile(cancellationToken).ConfigureAwait(false);
        if (current is null || current.Id != profile.Id || current.Revision != request.ExpectedRevision || EligibleDestination(current, request.Operation) is null)
            throw Reject(profile, attempted, "stale-review", RemoteErrorCode.PermissionDenied, 409, RemoteProfileConflictException.StaleRevision);
        if (!IsCurrentPublication(request.Operation, request.CatalogRevision.Value, catalogVersion))
            throw Reject(profile, attempted, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 409, "El catálogo cambió; vuelve a seleccionarlo.");
        var token = CreateReviewToken(profile, request.Operation, request.CatalogRevision!.Value, catalogVersion, query, parameters);
        AddAudit(NewAudit(profile, query, "reviewed", (RemoteErrorCode?)null));
        return new(profile.Id, profile.Revision, request.Operation, ProviderId, catalogId, catalogVersion, Describe(query), token, pub.Revision);
    }

    public async ValueTask<RemoteDatabaseExecutionResult> ExecuteAsync(RemoteDatabaseProfileDraft profile, RemoteDatabaseExecuteRequest request,
        Func<CancellationToken, Task<RemoteDatabaseProfileDraft?>> readCurrentProfile, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Operation) || !Grants.Contains(request.Operation)) throw Reject(profile, request, "denied", RemoteErrorCode.PermissionDenied, 403, "El host no otorgó permiso para esta operación.");
        var binding = EligibleDestination(profile, request.Operation);
        if (binding is null) throw Reject(profile, request, "denied", RemoteErrorCode.PermissionDenied, 403, "El perfil no coincide con el destino y el catálogo autorizados.");
        var pub = PublicationSnapshot(request.Operation);
        if (request.CatalogRevision is null) throw Reject(profile, request, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 400, "Falta la revisión del catálogo.");
        if (request.CatalogRevision != pub.Revision) throw Reject(profile, request, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 409, "El catálogo cambió; vuelve a revisar la consulta.");
        if (pub.ActiveVersion is null) throw Reject(profile, request, "denied", RemoteErrorCode.PermissionDenied, 403, "El catálogo está retirado.");
        if (ApprovedVersion(request.Operation, pub.ActiveVersion) is null) throw Reject(profile, request, "denied", RemoteErrorCode.PermissionDenied, 403, "La versión activa ya no está aprobada por el host.");
        var catalogVersion = pub.ActiveVersion;
        var active = _registration.Catalogs[request.Operation].Find(catalogVersion)!;
        if (string.IsNullOrEmpty(request.QueryId) || !active.Queries.TryGetValue(request.QueryId, out var definition)) throw Reject(profile, request, "denied", RemoteErrorCode.QueryNotAllowed, 400, "El ID de consulta no pertenece al catálogo aprobado.");
        var query = EffectiveQuery(profile, definition);
        var catalogId = CatalogIdFor(request.Operation);
        if (!FixedEquals(catalogVersion, request.CatalogVersion)) throw Reject(profile, request, "stale-catalog", RemoteErrorCode.QueryNotAllowed, 409, "El catálogo cambió; vuelve a revisar la consulta.");
        var parameters = ReadParameters(profile, request, query);
        if (!ValidReviewToken(request.ReviewToken, profile, request.Operation, pub.Revision, catalogVersion, query, parameters))
            throw Reject(profile, request, "review-mismatch", RemoteErrorCode.QueryNotAllowed, 409, "La consulta requiere una revisión vigente para estos parámetros.");
        var gate = request.Operation == RemoteOperation.SchemaRead ? _schemaGate : _dataGate;
        using var queueTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        queueTimeout.CancelAfter(query.Timeout);
        var enteredGate = false;
        RemoteDataDispatcher? dispatcher = null;
        try
        {
            await gate.WaitAsync(queueTimeout.Token).ConfigureAwait(false);
            enteredGate = true;
            await RequireCurrentProfileAsync("stale-before-open").ConfigureAwait(false);
            var enabled = new HashSet<RemoteOperation> { request.Operation };
            var remoteProfile = new RemoteDataProfile(ProviderId, binding.Destination, binding.Credential, binding.Tls, enabled);
            dispatcher = new RemoteDataDispatcher([_registration.Connector], [binding.Destination], [query], _registration.SecretResolver);
            var result = await dispatcher.ExecuteAsync(remoteProfile, Grants, new QueryRequest(query.Id, parameters), queueTimeout.Token).ConfigureAwait(false);
            await RequireCurrentProfileAsync("stale-result-discarded").ConfigureAwait(false);
            var audit = dispatcher.Audit[^1];
            AddAudit(audit);
            var rows = result.Rows.Select(row => new RemoteRow(new ReadOnlyDictionary<string, object?>(new Dictionary<string, object?>(row.Values, StringComparer.Ordinal)))).ToArray();
            return new(profile.Id, profile.Revision, request.Operation, query.Id, ProviderId, catalogId, catalogVersion, Array.AsReadOnly(rows), rows.Length, result.BytesRead, audit,
                _registration.Fixture is not null ? "Resultado del adaptador ficticio local."
                    : "Resultado del proveedor registrado para este destino.", pub.Revision);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            var timedOut = NewAudit(profile, query, "timed-out", RemoteErrorCode.TimedOut);
            AddAudit(timedOut);
            throw new RemoteExecutionDeniedException(504, "La lectura excedió el tiempo autorizado.") { Audit = timedOut };
        }
        catch (OperationCanceledException)
        { AddAudit(NewAudit(profile, query, "cancelled", RemoteErrorCode.Cancelled)); throw; }
        catch (RemoteDataException ex)
        {
            var eventItem = dispatcher?.Audit.LastOrDefault();
            if (eventItem is not null) AddAudit(eventItem);
            cancellationToken.ThrowIfCancellationRequested();
            var (status, message) = queueTimeout.IsCancellationRequested || ex.Code == RemoteErrorCode.TimedOut
                ? (504, "La lectura excedió el tiempo autorizado.")
                : ex.Code switch
                {
                    RemoteErrorCode.PermissionDenied => (403, "Lectura no autorizada."),
                    RemoteErrorCode.QueryNotAllowed or RemoteErrorCode.InvalidParameters => (400, "La consulta o sus parámetros no están permitidos."),
                    RemoteErrorCode.LimitExceeded => (422, "El resultado excedió los límites de filas o bytes."),
                    RemoteErrorCode.Cancelled => (499, "La lectura se canceló."),
                    _ => (502, "No se pudo completar la lectura del proveedor.")
                };
            throw new RemoteExecutionDeniedException(status, message) { Audit = eventItem };
        }
        finally { if (enteredGate) gate.Release(); }

        async Task RequireCurrentProfileAsync(string outcome)
        {
            var current = await readCurrentProfile(queueTimeout.Token).ConfigureAwait(false);
            queueTimeout.Token.ThrowIfCancellationRequested();
            if (current is null || current.Id != profile.Id || current.Revision != request.ExpectedRevision
                || !Grants.Contains(request.Operation) || EligibleDestination(current, request.Operation) is null
                || !IsCurrentPublication(request.Operation, request.CatalogRevision.Value, catalogVersion)
                || !ValidReviewToken(request.ReviewToken, current, request.Operation, request.CatalogRevision.Value, catalogVersion, EffectiveQuery(current, definition), parameters))
                throw Reject(profile, request, outcome, RemoteErrorCode.PermissionDenied, 409, RemoteProfileConflictException.StaleRevision);
        }
    }

    private void AddAudit(AuditEvent item)
    {
        if (_publicationPath is not null) return;
        lock (_auditLock) { _audit.Enqueue(item); while (_audit.Count > 256) _audit.Dequeue(); }
    }
    private AuditEvent NewAudit(RemoteDatabaseProfileDraft profile, AuthorizedQuery query, string outcome, RemoteErrorCode? code) =>
        new(DateTimeOffset.UtcNow, ProviderId, _registration.Match(profile)?.Key ?? "[unregistered]",
            query.Id, query.Operation, outcome, 0, 0, code?.ToString());

    private RemoteExecutionDeniedException Reject(RemoteDatabaseProfileDraft profile, RemoteDatabaseExecuteRequest request,
        string outcome, RemoteErrorCode code, int status, string message)
    {
        var knownQuery = request.QueryId is not null && _registration.Catalogs.TryGetValue(request.Operation, out var catalog)
            && catalog.Versions.Any(x => x.Queries.ContainsKey(request.QueryId));
        var audit = new AuditEvent(DateTimeOffset.UtcNow, ProviderId, _registration.Match(profile)?.Key ?? "[unregistered]",
            knownQuery ? request.QueryId! : "[unregistered]", request.Operation, outcome, 0, 0, code.ToString());
        AddAudit(audit);
        return new(status, message) { Audit = audit };
    }

    private RemoteProviderDestination? EligibleDestination(RemoteDatabaseProfileDraft profile, RemoteOperation operation)
    {
        if (!Grants.Contains(operation) || !_registration.Catalogs.TryGetValue(operation, out var catalog))
            return null;
        var (enabled, catalogId, limits) = operation == RemoteOperation.SchemaRead
            ? (profile.SchemaReadEnabled, profile.SchemaCatalogId, profile.SchemaReadLimits)
            : (profile.DataReadEnabled, profile.DataCatalogId, profile.DataReadLimits);
        if (!enabled || catalogId != catalog.Id || !ValidLimits(limits))
            return null;
        var binding = _registration.Match(profile);
        return binding is not null && _registration.HasCredentialBinding(profile, binding) ? binding : null;
    }

    private static bool ValidLimits(RemoteOperationLimits? limits) => limits is not null
        && limits.MaxRows is >= 1 and <= 100_000 && limits.MaxBytes is >= 1 and <= 100_000_000
        && limits.TimeoutSeconds is >= 1 and <= 600 && limits.MaxConcurrency is >= 1 and <= 64;

    private static AuthorizedQuery EffectiveQuery(RemoteDatabaseProfileDraft profile, AuthorizedQuery baseline)
    {
        var limits = baseline.Operation == RemoteOperation.SchemaRead ? profile.SchemaReadLimits! : profile.DataReadLimits!;
        return baseline with
        {
            MaxRows = Math.Min(baseline.MaxRows, limits.MaxRows!.Value),
            MaxBytes = Math.Min(baseline.MaxBytes, limits.MaxBytes!.Value),
            Timeout = TimeSpan.FromTicks(Math.Min(baseline.Timeout.Ticks, TimeSpan.FromSeconds(limits.TimeoutSeconds!.Value).Ticks)),
            MaxConcurrency = 1
        };
    }

    private string CatalogIdFor(RemoteOperation operation) => _registration.Catalogs[operation].Id;
    private string BaseVersion(RemoteOperation operation) => _registration.Catalogs[operation].InitialVersion;

    private bool IsCurrentPublication(RemoteOperation operation, int revision, string version)
    {
        lock (_publicationLock)
        {
            LoadPublications(); var state = State(operation);
            return Grants.Contains(operation) && state.Revision == revision && state.ActiveVersion is not null
                && ApprovedVersion(operation, state.ActiveVersion) is not null && string.Equals(state.ActiveVersion, version, StringComparison.Ordinal);
        }
    }
    private string? ApprovedVersion(RemoteOperation operation, string? version) =>
        _registration.Catalogs[operation].Find(version)?.Version;

    private PublicationState State(RemoteOperation operation)
    {
        if (!_publications.TryGetValue(operation, out var state))
        {
            state = new PublicationState { Revision = 0, ActiveVersion = BaseVersion(operation) };
            _publications.Add(operation, state);
        }
        return state;
    }

    private (int Revision, string? ActiveVersion) PublicationSnapshot(RemoteOperation operation)
    {
        lock (_publicationLock)
        {
            LoadPublications();
            var state = State(operation);
            return (state.Revision, state.ActiveVersion);
        }
    }

    private RemoteDatabaseCatalogPublication PublicationView(RemoteOperation operation)
    {
        var state = State(operation);
        var catalog = _registration.Catalogs[operation];
        var versions = catalog.Versions.Select(version => new RemoteDatabaseCatalogVersion(version.Version, version.Label,
            Array.AsReadOnly(version.Queries.Values.OrderBy(x => x.Id, StringComparer.Ordinal).Select(Describe).ToArray()))).ToArray();
        return new(ProviderId, operation, catalog.Id, state.Revision,
            state.ActiveVersion, Array.AsReadOnly(versions), Array.AsReadOnly(state.History.ToArray()));
    }

    private void LoadPublications()
    {
        if (_publicationPath is null) return;
        EnsureSafePublicationPath();
        _publications.Clear();
        var file = RemoteCatalogPublicationHistory.ReadFile(_publicationPath);
        if (file.FormatVersion == 1 && !_readsLegacyPublication)
            throw new IOException("El estado histórico requiere una vinculación explícita del host.");
        foreach (var item in file.Items)
        {
            if (!_registration.Catalogs.TryGetValue(item.Operation, out var catalog)
                || item.ProviderId != ProviderId || item.CatalogId != catalog.Id)
                throw new IOException("El estado de publicaciones pertenece a otro proveedor o catálogo.");
            if (file.FormatVersion == 1 && item.ActiveVersion is not null
                && ApprovedVersion(item.Operation, item.ActiveVersion) is null)
                throw new IOException("La versión histórica SQLite no coincide con la definición registrada.");
            _publications[item.Operation] = new PublicationState { Revision = item.Revision, ActiveVersion = item.ActiveVersion, History = item.History.ToList() };
        }
    }

    private void SavePublications()
    {
        if (_publicationPath is null) return;
        EnsureSafePublicationPath();
        var directory = Path.GetDirectoryName(_publicationPath)!; Directory.CreateDirectory(directory);
        var file = new RemoteCatalogPublicationHistory.PublicationFile(2, _publications.Where(x => x.Value.Revision > 0)
            .Select(x => new RemoteCatalogPublicationHistory.StoredPublication(ProviderId, CatalogIdFor(x.Key), x.Key, x.Value.Revision, x.Value.ActiveVersion, x.Value.History.ToArray())).ToArray());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(file);
        if (bytes.Length > RemoteCatalogPublicationHistory.MaxFileBytes) throw new IOException("El estado de publicaciones excede su límite.");
        var temporary = _publicationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        { stream.Write(bytes); stream.Flush(true); }
        try { File.Move(temporary, _publicationPath, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private void EnsureSafePublicationPath()
    {
        if (_publicationPath is null) return;
        DirectoryInfo? cursor = new(Path.GetDirectoryName(_publicationPath)!);
        while (cursor is not null) { if (cursor.Exists && (cursor.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked directories are not allowed for publication state."); cursor = cursor.Parent; }
        if (Directory.Exists(_publicationPath) ||
            File.Exists(_publicationPath) && (File.GetAttributes(_publicationPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Publication state must be a regular file.");
    }

    private FileStream? AcquirePublicationFileLock()
    {
        if (_publicationPath is null) return null;
        EnsureSafePublicationPath();
        Directory.CreateDirectory(Path.GetDirectoryName(_publicationPath)!);
        var path = _publicationPath + ".lock";
        if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Publication lock must be a regular file.");
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private sealed class PublicationState { public int Revision { get; set; } public string? ActiveVersion { get; set; } public List<RemoteDatabaseCatalogHistory> History { get; set; } = []; }
    private static RemoteDatabaseQueryDescriptor Describe(AuthorizedQuery query) => new(query.Id, query.Operation,
        Array.AsReadOnly(query.Parameters.ToArray()), query.MaxRows, query.MaxBytes, checked((int)query.Timeout.TotalSeconds), query.MaxConcurrency);
    private IReadOnlyDictionary<string, object?> ReadParameters(RemoteDatabaseProfileDraft profile, RemoteDatabaseExecuteRequest request, AuthorizedQuery query)
    {
        try
        {
            var supplied = ParseParameters(request.Parameters);
            RemoteDataDispatcher.ValidateParameters(query, supplied);
            return supplied;
        }
        catch (RemoteExecutionDeniedException ex)
        {
            throw Reject(profile, request, "denied", RemoteErrorCode.InvalidParameters, ex.StatusCode, ex.Message);
        }
        catch (RemoteDataException ex) when (ex.Code == RemoteErrorCode.InvalidParameters)
        {
            throw Reject(profile, request, "denied", ex.Code, 400, "Los parámetros no coinciden con los tipos o límites de la consulta.");
        }
    }
    private string CreateReviewToken(RemoteDatabaseProfileDraft profile, RemoteOperation operation, int catalogRevision, string catalogVersion,
        AuthorizedQuery query, IReadOnlyDictionary<string, object?> parameters)
    {
        var payload = ReviewPayload(profile, operation, catalogRevision, catalogVersion, query, parameters);
        return Convert.ToBase64String(HMACSHA256.HashData(_reviewKey, Encoding.UTF8.GetBytes(payload)));
    }
    private bool ValidReviewToken(string? token, RemoteDatabaseProfileDraft profile, RemoteOperation operation, int catalogRevision, string catalogVersion,
        AuthorizedQuery query, IReadOnlyDictionary<string, object?> parameters)
    {
        if (string.IsNullOrEmpty(token)) return false;
        byte[] provided;
        try { provided = Convert.FromBase64String(token); } catch (FormatException) { return false; }
        var expected = HMACSHA256.HashData(_reviewKey, Encoding.UTF8.GetBytes(ReviewPayload(profile, operation, catalogRevision, catalogVersion, query, parameters)));
        return CryptographicOperations.FixedTimeEquals(expected, provided);
    }
    private string ReviewPayload(RemoteDatabaseProfileDraft profile, RemoteOperation operation, int catalogRevision, string catalogVersion,
        AuthorizedQuery query, IReadOnlyDictionary<string, object?> parameters) => JsonSerializer.Serialize(new
        { providerId = ProviderId, catalogId = CatalogIdFor(operation), destination = _registration.Match(profile)?.Key,
          tlsServerName = _registration.Match(profile)?.Tls.ExpectedServerName,
          profileId = profile.Id, revision = profile.Revision, operation, catalogRevision, catalogVersion, query.Id, query.MaxRows, query.MaxBytes,
          timeout = query.Timeout.Ticks, query.MaxConcurrency, parameters = parameters.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new { name = x.Key, value = x.Value }).ToArray() });
    private static bool FixedEquals(string? a, string? b) => a is not null && b is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static IReadOnlyDictionary<string, object?> ParseParameters(IReadOnlyDictionary<string, JsonElement>? input)
    {
        var output = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (input is null) return new ReadOnlyDictionary<string, object?>(output);
        if (input.Count > 16) throw new RemoteExecutionDeniedException(400, "Hay demasiados parámetros.");
        foreach (var (key, value) in input)
        {
            object? parsed = value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(), JsonValueKind.True => true, JsonValueKind.False => false,
                JsonValueKind.Number when value.TryGetInt64(out var n) => n, JsonValueKind.Null => null,
                _ => throw new RemoteExecutionDeniedException(400, "Tipo de parámetro no admitido.")
            };
            output.Add(key, parsed);
        }
        return new ReadOnlyDictionary<string, object?>(output);
    }

}
