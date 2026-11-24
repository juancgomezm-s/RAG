using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public static class RemoteDatabaseAdministration
{
    public static IEndpointRouteBuilder MapRemoteDatabaseAdministration(this IEndpointRouteBuilder endpoints, string stateDirectory, IRemoteDatabaseExecutionService? execution = null)
    {
        var store = new RemoteDatabaseProfileStore(stateDirectory);
        var routes = endpoints.MapGroup("/api/remote-database");
        Func<HttpContext, Task<IResult>> listProfiles = async http =>
        {
            try { return Results.Ok(new { profiles = await store.ListAsync(http.RequestAborted).ConfigureAwait(false) }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return Results.Json(new { error = "No se pudo leer el catálogo local de perfiles remotos." }, statusCode: 503); }
        };
        routes.MapGet("/profiles", listProfiles);

        async Task<IResult> SaveProfile(string? id, HttpContext http)
        {
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            RemoteProfileDraftInput? input;
            try { input = await ReadInputAsync(http.Request, http.RequestAborted).ConfigureAwait(false); }
            catch (PayloadTooLargeException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            catch (JsonException) { return Results.BadRequest(new { error = "Solicitud inválida. No pegues contraseñas, secretos ni cadenas de conexión en esta pantalla." }); }
            if (input is null) return Results.BadRequest(new { error = "Falta el borrador del perfil." });
            try
            {
                var saved = id is null
                    ? await store.CreateAsync(input, http.RequestAborted).ConfigureAwait(false)
                    : await store.UpdateAsync(id, input, http.RequestAborted).ConfigureAwait(false);
                return Results.Ok(saved);
            }
            catch (RemoteProfileConflictException ex) { return Results.Conflict(new { error = ex.Message }); }
            catch (KeyNotFoundException) { return Results.NotFound(new { error = "No se encontró ese borrador local." }); }
            catch (ArgumentException) { return Results.BadRequest(new { error = "Revisa los campos y límites. No se guardó ningún dato." }); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return Results.Json(new { error = "No se pudo guardar el perfil local." }, statusCode: 503); }
        }
        Func<HttpContext, Task<IResult>> createProfile = http => SaveProfile(null, http);
        Func<string, HttpContext, Task<IResult>> updateProfile = (id, http) => SaveProfile(id, http);
        routes.MapPost("/profiles", createProfile);
        routes.MapPut("/profiles/{id}", updateProfile);

        Func<string, long?, HttpContext, Task<IResult>> preflight = async (id, expectedRevision, http) =>
        {
            if (expectedRevision is <= 0) return Results.BadRequest(new { error = "La revisión esperada debe ser positiva." });
            try
            {
                var profile = await store.FindAsync(id, http.RequestAborted).ConfigureAwait(false);
                if (profile is null) return Results.NotFound(new { error = "No se encontró ese borrador local." });
                if (expectedRevision is long expected && profile.Revision != expected)
                    return Results.Conflict(new { error = RemoteProfileConflictException.StaleRevision });
                return Results.Ok(RemoteDatabasePreflight.Evaluate(profile, RemoteDatabasePreflightContext.Unconfigured));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return Results.Json(new { error = "No se pudo revisar el borrador local." }, statusCode: 503); }
        };
        routes.MapPost("/profiles/{id}/preflight", preflight);
        routes.MapGet("/profiles/{id}/readiness", async (string id, long? expectedRevision, HttpContext http) =>
        {
            if (expectedRevision is not > 0) return Results.BadRequest(new { error = "La revisión esperada debe ser positiva." });
            try
            {
                var profile = await store.FindAsync(id, http.RequestAborted).ConfigureAwait(false);
                if (profile is null) return Results.NotFound(new { error = "No se encontró ese borrador local." });
                if (profile.Revision != expectedRevision) return Results.Conflict(new { error = RemoteProfileConflictException.StaleRevision });

                var status = execution?.Status ?? RemoteDatabaseExecutionStatus.Disabled;
                var provider = (execution as RegisteredRemoteDatabaseExecutionService)?.FindRegistration(profile.ProviderId);
                var binding = provider?.Match(profile);
                var fixtureMatches = provider?.Fixture is not null && binding is not null;
                var credentialMatches = binding is not null && provider!.HasCredentialBinding(profile, binding);
                var providerIds = new HashSet<string>(StringComparer.Ordinal);
                var destinationKeys = new HashSet<string>(StringComparer.Ordinal);
                var catalogKeys = new HashSet<string>(StringComparer.Ordinal);
                if (provider is not null)
                {
                    providerIds.Add(provider.ProviderId);
                    destinationKeys.UnionWith(provider.Destinations.Select(x => x.Key));
                    catalogKeys.UnionWith(provider.Catalogs.Values.Select(x =>
                        RemoteDatabasePreflight.CatalogKey(provider.ProviderId, x.Operation, x.Id)));
                }
                var context = new RemoteDatabasePreflightContext(providerIds, destinationKeys, credentialMatches, catalogKeys);
                var configured = RemoteDatabasePreflight.Evaluate(profile, context);
                var operations = configured.Operations.Select(operation =>
                {
                    var grant = provider?.GrantedOperations.Contains(operation.Operation) == true;
                    var catalog = execution?.ListCatalog(profile, operation.Operation);
                    var queries = catalog?.Queries ?? Array.Empty<RemoteDatabaseQueryDescriptor>();
                    var localChecks = operation.Checks.Select(check => check.Code switch
                    {
                        "tls" when provider is not null && binding is null => new RemoteProfileCheck(check.Code, false,
                            "El nombre TLS debe estar autorizado para este destino y proveedor."),
                        "credential-binding" when fixtureMatches => new RemoteProfileCheck(check.Code, true,
                            "Este fixture usa una referencia ficticia interna."),
                        "provider" when !check.Passed && profile.ProviderId is not null => new RemoteProfileCheck(check.Code, false,
                            "El proveedor indicado no está habilitado en esta instancia."),
                        _ => check
                    });
                    var checks = localChecks.Concat(new[]
                    {
                        new RemoteProfileCheck("host-grant", grant, grant
                            ? "El host concedió esta operación de forma independiente."
                            : "El host no concedió esta operación; esquema y datos se autorizan por separado."),
                        new RemoteProfileCheck("allowlisted-queries", queries.Count > 0, queries.Count > 0
                            ? $"Consultas autorizadas para esta operación: {queries.Count}."
                            : "El perfil y los permisos del host no habilitan consultas para esta operación.")
                    }).ToArray();
                    var readinessStatus = operation.Status == "disabled" ? "disabled" : checks.All(check => check.Passed)
                        ? fixtureMatches ? "fixture-ready" : "provider-ready" : "blocked";
                    return new { operation = operation.Operation, status = readinessStatus,
                        checks, catalog = queries, catalogId = catalog?.CatalogId, catalogVersion = catalog?.CatalogVersion,
                        catalogRevision = catalog?.CatalogRevision ?? 0 };
                }).ToArray();
                var remaining = new List<string>();
                if (!status.Enabled) remaining.Add("El host debe integrar un proveedor de base remota y su ciclo de vida seguro.");
                if (provider?.Fixture is not null) remaining.Add("El adaptador seleccionado usa datos ficticios locales.");
                remaining.Add("Falta comprobar contra el servidor real: disponibilidad del host/puerto, negociación TLS, identidad, grants efectivos y consultas sobre el esquema/datos reales.");
                if (!credentialMatches) remaining.Add("Para operar se necesita una vinculación de credencial aprobada para el destino.");
                return Results.Ok(new { profileId = profile.Id, profileRevision = profile.Revision, remoteConnectionAttempted = false,
                    notice = "Diagnóstico local de preparación. No se abrió una conexión, no se inspeccionaron drivers y no se leyeron secretos.",
                    operations, remainingRequirements = remaining });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return LocalReadStateUnavailable(); }
        });
        routes.MapGet("/execution/status", () => Results.Ok(execution?.Status ?? RemoteDatabaseExecutionStatus.Disabled));
        routes.MapGet("/catalogs", () =>
        {
            try { return Results.Ok(execution?.ListPublications() ?? new RemoteDatabaseCatalogPublicationList(false, Array.Empty<RemoteDatabaseCatalogPublication>())); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return LocalReadStateUnavailable(); }
        });
        routes.MapPost("/catalogs/publication", async (HttpContext http) =>
        {
            if (execution is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            RemoteDatabaseCatalogPublicationRequest? request;
            try { request = await ReadJsonAsync<RemoteDatabaseCatalogPublicationRequest>(http.Request, http.RequestAborted, 8192).ConfigureAwait(false); }
            catch (PayloadTooLargeException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            catch (JsonException) { return Results.BadRequest(new { error = "Solicitud de publicación inválida." }); }
            if (request is null) return Results.BadRequest(new { error = "Falta la solicitud de publicación." });
            try { return Results.Ok(await execution.PublishAsync(request, http.RequestAborted).ConfigureAwait(false)); }
            catch (RemoteExecutionDeniedException ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return Results.Json(new { error = "No se pudo guardar la publicación local." }, statusCode: 503); }
        });
        routes.MapGet("/execution/audit", () =>
        {
            try { return Results.Ok(execution?.Audit ?? RegisteredRemoteDatabaseExecutionService.ReadAuditCompatibility(stateDirectory)); }
            catch (RemoteReadAuditUnresolvedStageException)
            {
                return Results.Json(new { error = "La auditoría local tiene una escritura sin resolver." }, statusCode: 503);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return LocalAuditUnavailable(); }
        });
        routes.MapGet("/profiles/{id}/queries", async (string id, string? operation, long? expectedRevision, HttpContext http) =>
        {
            if (execution is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!Enum.TryParse<RemoteOperation>(operation, true, out var parsed) || !Enum.IsDefined(parsed)) return Results.BadRequest(new { error = "Operación inválida." });
            if (expectedRevision is not > 0) return Results.BadRequest(new { error = "La revisión esperada debe ser positiva." });
            try
            {
                var profile = await store.FindAsync(id, http.RequestAborted).ConfigureAwait(false);
                if (profile is null) return Results.NotFound(new { error = "No se encontró ese borrador local." });
                if (profile.Revision != expectedRevision) return Results.Conflict(new { error = RemoteProfileConflictException.StaleRevision });
                var catalog = execution.ListCatalog(profile, parsed);
                return Results.Ok(new { profileId = profile.Id, profileRevision = profile.Revision, operation = parsed,
                    providerId = catalog.ProviderId, catalogId = catalog.CatalogId, catalogVersion = catalog.CatalogVersion,
                    catalogRevision = catalog.CatalogRevision, queries = catalog.Queries });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return LocalReadStateUnavailable(); }
        });
        routes.MapPost("/profiles/{id}/review", async (string id, HttpContext http) =>
        {
            if (execution is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            RemoteDatabaseReviewRequest? request;
            try { request = await ReadJsonAsync<RemoteDatabaseReviewRequest>(http.Request, http.RequestAborted, 16384).ConfigureAwait(false); }
            catch (PayloadTooLargeException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            catch (JsonException) { return Results.BadRequest(new { error = "Solicitud de revisión inválida." }); }
            if (request is null) return Results.BadRequest(new { error = "Falta la consulta que se va a revisar." });
            try
            {
                var profile = await store.FindAsync(id, http.RequestAborted).ConfigureAwait(false);
                if (profile is null || profile.Revision != request.ExpectedRevision)
                {
                    (execution as RegisteredRemoteDatabaseExecutionService)?.AuditRequestRejection(profile, request.Operation, "review",
                        profile is null ? "ProfileUnavailable" : "StaleProfile");
                    return profile is null ? Results.NotFound(new { error = "No se encontró ese borrador local." })
                        : Results.Conflict(new { error = RemoteProfileConflictException.StaleRevision });
                }
                return Results.Ok(await execution.ReviewAsync(profile, request, token => store.FindAsync(id, token), http.RequestAborted).ConfigureAwait(false));
            }
            catch (RemoteReadAuditUnavailableException) { return LocalAuditUnavailable(); }
            catch (RemoteExecutionDeniedException ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return LocalReadStateUnavailable(); }
        });
        routes.MapPost("/profiles/{id}/execute", async (string id, HttpContext http) =>
        {
            if (execution is null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            RemoteDatabaseExecuteRequest? request;
            try { request = await ReadExecutionRequestAsync(http.Request, http.RequestAborted).ConfigureAwait(false); }
            catch (PayloadTooLargeException) { return Results.StatusCode(StatusCodes.Status413PayloadTooLarge); }
            catch (JsonException) { return Results.BadRequest(new { error = "Solicitud de lectura inválida." }); }
            if (request is null) return Results.BadRequest(new { error = "Falta la solicitud de lectura." });
            try
            {
                var profile = await store.FindAsync(id, http.RequestAborted).ConfigureAwait(false);
                if (profile is null || profile.Revision != request.ExpectedRevision)
                {
                    (execution as RegisteredRemoteDatabaseExecutionService)?.AuditRequestRejection(profile, request.Operation, "execute",
                        profile is null ? "ProfileUnavailable" : "StaleProfile");
                    return profile is null ? Results.NotFound(new { error = "No se encontró ese borrador local." })
                        : Results.Conflict(new { error = RemoteProfileConflictException.StaleRevision });
                }
                return Results.Ok(await execution.ExecuteAsync(profile, request, token => store.FindAsync(id, token),
                    http.RequestAborted).ConfigureAwait(false));
            }
            catch (RemoteReadAuditUnavailableException) { return LocalAuditUnavailable(); }
            catch (RemoteExecutionDeniedException ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            { return LocalReadStateUnavailable(); }
        });
        return endpoints;
    }

    private static IResult LocalAuditUnavailable() => Results.Json(
        new { error = "No se pudo consultar o registrar la auditoría local de lecturas." },
        statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult LocalReadStateUnavailable() => Results.Json(
        new { error = "No se pudo leer el estado local de perfiles y publicaciones." },
        statusCode: StatusCodes.Status503ServiceUnavailable);

    private const int MaxRequestBytes = 8192;
    private static readonly JsonSerializerOptions ProfileJson = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    private static async Task<RemoteProfileDraftInput?> ReadInputAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        if (request.ContentLength is > MaxRequestBytes) throw new PayloadTooLargeException();
        using var bounded = new MemoryStream();
        var buffer = new byte[2048];
        int read;
        while ((read = await request.Body.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            if (bounded.Length + read > MaxRequestBytes) throw new PayloadTooLargeException();
            await bounded.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }
        bounded.Position = 0;
        return await JsonSerializer.DeserializeAsync<RemoteProfileDraftInput>(bounded, ProfileJson, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<RemoteDatabaseExecuteRequest?> ReadExecutionRequestAsync(HttpRequest request, CancellationToken cancellationToken)
        => await ReadJsonAsync<RemoteDatabaseExecuteRequest>(request, cancellationToken, 16384).ConfigureAwait(false);

    private static async Task<T?> ReadJsonAsync<T>(HttpRequest request, CancellationToken cancellationToken, int maxBytes)
    {
        if (request.ContentLength is long contentLength && contentLength > maxBytes) throw new PayloadTooLargeException();
        using var bounded = new MemoryStream(); var buffer = new byte[2048]; int read;
        while ((read = await request.Body.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        { if (bounded.Length + read > maxBytes) throw new PayloadTooLargeException(); await bounded.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false); }
        bounded.Position = 0;
        return await JsonSerializer.DeserializeAsync<T>(bounded, ExecutionJson, cancellationToken).ConfigureAwait(false);
    }

    private static readonly JsonSerializerOptions ExecutionJson = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };

    private sealed class PayloadTooLargeException : Exception { }
}

public sealed record RemoteOperationLimits(int? MaxRows, int? MaxBytes, int? TimeoutSeconds, int? MaxConcurrency);
public sealed record RemoteOperationDraftInput(bool Enabled, int? MaxRows, int? MaxBytes, int? TimeoutSeconds, int? MaxConcurrency);
public enum CredentialReferenceMode { Keep, Replace, Clear }
public sealed record RemoteProfileDraftInput(
    string Id,
    string Name,
    string? ProviderId,
    string? Host,
    int? Port,
    string? Database,
    string? TlsServerName,
    RemoteOperationDraftInput? SchemaRead,
    RemoteOperationDraftInput? DataRead,
    string? SchemaCatalogId = null,
    string? DataCatalogId = null,
    CredentialReferenceMode CredentialReferenceMode = CredentialReferenceMode.Keep,
    SecretReference? CredentialReference = null,
    long? ExpectedRevision = null);

public sealed record RemoteDatabaseProfileDraft(
    string Id,
    string Name,
    string? ProviderId,
    string? Host,
    int? Port,
    string? Database,
    string? TlsServerName,
    string? SchemaCatalogId,
    string? DataCatalogId,
    bool SchemaReadEnabled,
    bool DataReadEnabled,
    RemoteOperationLimits? SchemaReadLimits,
    RemoteOperationLimits? DataReadLimits,
    bool HasCredentialReference,
    DateTimeOffset UpdatedUtc,
    long Revision)
{
    internal SecretReference? BoundCredentialReference { get; init; }
}

public sealed record RemoteProfileCheck(string Code, bool Passed, string Message);
public sealed record RemoteOperationPreflight(RemoteOperation Operation, string Status, IReadOnlyList<RemoteProfileCheck> Checks);
public sealed record RemoteProfilePreflight(string ProfileId, long ProfileRevision, bool RemoteConnectionAttempted, string Notice,
    IReadOnlyList<RemoteOperationPreflight> Operations);

public sealed class RemoteProfileConflictException(string message) : InvalidOperationException(message)
{
    internal const string StaleRevision = "El perfil cambió desde que se abrió. Recarga el borrador antes de continuar.";
}

public sealed record RemoteDatabasePreflightContext(
    IReadOnlySet<string> AvailableProviderIds,
    IReadOnlySet<string> AuthorizedDestinationKeys,
    bool SecureCredentialBindingAvailable,
    IReadOnlySet<string> ApprovedCatalogKeys)
{
    public static RemoteDatabasePreflightContext Unconfigured { get; } = new(
        new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal), false,
        new HashSet<string>(StringComparer.Ordinal));
}

public static class RemoteDatabasePreflight
{
    public static RemoteProfilePreflight Evaluate(RemoteDatabaseProfileDraft profile, RemoteDatabasePreflightContext context)
    {
        var operations = new[]
        {
            EvaluateOperation(profile, context, RemoteOperation.SchemaRead, profile.SchemaReadEnabled, profile.SchemaReadLimits),
            EvaluateOperation(profile, context, RemoteOperation.DataRead, profile.DataReadEnabled, profile.DataReadLimits)
        };
        return new(profile.Id, profile.Revision, false,
            "Preflight local únicamente. No se abrió una conexión ni se probaron el proveedor, TLS, permisos o datos remotos.",
            Array.AsReadOnly(operations));
    }

    private static RemoteOperationPreflight EvaluateOperation(RemoteDatabaseProfileDraft profile,
        RemoteDatabasePreflightContext context, RemoteOperation operation, bool enabled, RemoteOperationLimits? limits)
    {
        if (!enabled) return new(operation, "disabled", Array.Empty<RemoteProfileCheck>());
        var checks = new List<RemoteProfileCheck>();
        var providerReady = !string.IsNullOrWhiteSpace(profile.ProviderId)
            && context.AvailableProviderIds.Contains(profile.ProviderId);
        checks.Add(new("provider", providerReady,
            string.IsNullOrWhiteSpace(profile.ProviderId) ? "Proveedor/driver sin seleccionar." : providerReady
                ? "Proveedor disponible para integración local." : "No hay un adaptador instalado para el proveedor indicado."));

        var destinationComplete = !string.IsNullOrWhiteSpace(profile.Host) && profile.Port is >= 1 and <= 65535
            && !string.IsNullOrWhiteSpace(profile.Database);
        var destinationKey = destinationComplete
            ? $"{profile.Host!.ToLowerInvariant()}:{profile.Port!.Value}/{profile.Database}" : "";
        var destinationAuthorized = destinationComplete && context.AuthorizedDestinationKeys.Contains(destinationKey);
        checks.Add(new("destination", destinationAuthorized, !destinationComplete
            ? "Falta completar host, puerto o base." : destinationAuthorized
                ? "Destino incluido en una política local aprobada." : "El destino no aparece en una política local autorizada."));

        var tlsReady = !string.IsNullOrWhiteSpace(profile.TlsServerName);
        checks.Add(new("tls", tlsReady, tlsReady
            ? "TLS obligatorio y validación de certificado declarados; aún no comprobados contra servidor." : "Falta el nombre esperado del servidor TLS."));

        var credentialReady = profile.HasCredentialReference && context.SecureCredentialBindingAvailable;
        checks.Add(new("credential-binding", credentialReady, !profile.HasCredentialReference
            ? "Falta una referencia opaca de credencial; esta pantalla no solicita contraseñas."
            : credentialReady ? "Almacén seguro disponible; no se leyó ningún secreto."
                : "Referencia opaca presente, pero el almacén seguro no está integrado."));

        var catalogId = operation == RemoteOperation.SchemaRead ? profile.SchemaCatalogId : profile.DataCatalogId;
        var catalogKey = CatalogKey(profile.ProviderId, operation, catalogId);
        var catalogReady = providerReady && !string.IsNullOrWhiteSpace(catalogId) && context.ApprovedCatalogKeys.Contains(catalogKey);
        checks.Add(new("query-catalog", catalogReady, string.IsNullOrWhiteSpace(catalogId)
            ? "Falta el ID del catálogo de lecturas aprobado para esta operación."
            : catalogReady ? "Catálogo aprobado disponible para esta operación." : "El catálogo indicado no está registrado para este proveedor."));

        var limitsReady = limits is not null && limits.MaxRows is >= 1 and <= 100_000
            && limits.MaxBytes is >= 1 and <= 100_000_000 && limits.TimeoutSeconds is >= 1 and <= 600
            && limits.MaxConcurrency is >= 1 and <= 64;
        checks.Add(new("limits", limitsReady, limitsReady
            ? "Límites locales presentes; la aplicación efectiva dependerá del adaptador." : "Faltan límites válidos de filas, bytes, tiempo o concurrencia."));

        return new(operation, checks.All(check => check.Passed) ? "ready-for-provider-validation" : "blocked", Array.AsReadOnly(checks.ToArray()));
    }

    public static string CatalogKey(string? providerId, RemoteOperation operation, string? catalogId) => $"{providerId ?? ""}|{operation}|{catalogId ?? ""}";
}

public sealed class RemoteDatabaseProfileStore
{
    private const int MaxProfiles = 100;
    private const int MaxFileBytes = 256 * 1024;
    private static readonly Regex ProfileIdPattern = new("^[a-z0-9][a-z0-9_-]{0,47}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex SafeIdPattern = new("^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex HostPattern = new("^[A-Za-z0-9][A-Za-z0-9.-]{0,252}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CredentialReferencePattern = new("^secret-ref:[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ObviousSecretPattern = new(
        @"(?i)(?:password|passwd|pwd|user\s*id|uid|accountkey|access[_ -]?token|bearer|secret)\s*[=:]|://|^[^/\s:]+:[^/\s]+@|(?:gh[pousr]_[A-Za-z0-9_]{20,}|sk-(?:proj-)?[A-Za-z0-9_-]{20,}|AKIA[0-9A-Z]{16}|eyJ[A-Za-z0-9_-]{8,}\.eyJ)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LongOpaqueTokenPattern = new("[A-Za-z0-9_+/=-]{32,}", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex GuidReferenceIdPattern = new("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[1-8][0-9a-fA-F]{3}-[89abAB][0-9a-fA-F]{3}-[0-9a-fA-F]{12}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly JsonSerializerOptions StoreJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public RemoteDatabaseProfileStore(string stateDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDirectory);
        _path = Path.Combine(Path.GetFullPath(stateDirectory), "remote-database-profiles.json");
    }

    public async Task<IReadOnlyList<RemoteDatabaseProfileDraft>> ListAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return Array.AsReadOnly((await ReadAsync(cancellationToken).ConfigureAwait(false)).Profiles.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Select(ToView).ToArray()); }
        finally { _gate.Release(); }
    }

    public async Task<RemoteDatabaseProfileDraft?> FindAsync(string id, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var profile = (await ReadAsync(cancellationToken).ConfigureAwait(false)).Profiles.SingleOrDefault(x => x.Id == id);
            return profile is null ? null : ToView(profile) with { BoundCredentialReference = profile.CredentialReference };
        }
        finally { _gate.Release(); }
    }

    public Task<RemoteDatabaseProfileDraft> CreateAsync(RemoteProfileDraftInput input, CancellationToken cancellationToken) =>
        SaveAsync(null, input, cancellationToken);

    public Task<RemoteDatabaseProfileDraft> UpdateAsync(string id, RemoteProfileDraftInput input, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return SaveAsync(id, input, cancellationToken);
    }

    private async Task<RemoteDatabaseProfileDraft> SaveAsync(string? id, RemoteProfileDraftInput input, CancellationToken cancellationToken)
    {
        var profile = Validate(input);
        if (id is null ? input.ExpectedRevision is not (null or 0)
            : id != profile.Id || input.ExpectedRevision is not > 0)
            throw new ArgumentException("Profile identity or expected revision is invalid.");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var writeLock = AcquireWriteLock();
            var state = await ReadAsync(cancellationToken).ConfigureAwait(false);
            var existing = state.Profiles.SingleOrDefault(item => item.Id == profile.Id);
            if (id is null && existing is not null)
                throw new RemoteProfileConflictException("Ya existe un perfil con ese ID. Ábrelo para editarlo.");
            if (id is not null && existing is null) throw new KeyNotFoundException("Profile does not exist.");
            if (existing is not null && (input.ExpectedRevision != existing.Revision || existing.Revision == long.MaxValue))
                throw new RemoteProfileConflictException(RemoteProfileConflictException.StaleRevision);

            profile = profile with
            {
                Revision = (existing?.Revision ?? 0) + 1,
                UpdatedUtc = DateTimeOffset.UtcNow,
                SchemaReadLimits = profile.SchemaReadLimits ?? existing?.SchemaReadLimits,
                DataReadLimits = profile.DataReadLimits ?? existing?.DataReadLimits
            };
            var credentialReference = input.CredentialReferenceMode switch
            {
                CredentialReferenceMode.Keep => existing?.CredentialReference,
                CredentialReferenceMode.Replace => input.CredentialReference,
                CredentialReferenceMode.Clear => null,
                _ => throw new ArgumentException("Credential reference action is invalid.")
            };
            var storedProfile = ToStored(profile, credentialReference);
            var items = state.Profiles.Where(item => item.Id != profile.Id).Append(storedProfile)
                .OrderBy(item => item.Id, StringComparer.Ordinal).ToArray();
            if (items.Length > MaxProfiles) throw new ArgumentException("Profile count exceeds limit.");
            await WriteAsync(new(1, Array.AsReadOnly(items)), cancellationToken).ConfigureAwait(false);
            return ToView(storedProfile);
        }
        finally { _gate.Release(); }
    }

    private static RemoteDatabaseProfileDraft Validate(RemoteProfileDraftInput input)
    {
        if (input is null) throw new ArgumentException("Profile is required.");
        var id = input.Id?.Trim() ?? "";
        var name = input.Name?.Trim() ?? "";
        var provider = EmptyToNull(input.ProviderId);
        var host = EmptyToNull(input.Host);
        var database = EmptyToNull(input.Database);
        var tlsName = EmptyToNull(input.TlsServerName);
        var schemaCatalog = EmptyToNull(input.SchemaCatalogId);
        var dataCatalog = EmptyToNull(input.DataCatalogId);
        var strings = new[] { id, name, provider, host, database, tlsName, schemaCatalog, dataCatalog };
        if (strings.Any(value => value is not null && (value.Length > 512 || LooksLikeSecret(value))))
            throw new ArgumentException("Sensitive input rejected.");
        if (input.CredentialReference?.Id is { } referenceId
            && (!CredentialReferencePattern.IsMatch(referenceId) || LooksLikeCredentialReferenceSecret(referenceId)))
            throw new ArgumentException("Credential reference is invalid.");
        if (strings.Any(value => value?.StartsWith("secret-ref:", StringComparison.OrdinalIgnoreCase) == true))
            throw new ArgumentException("Credential references belong in the dedicated field.");
        if (!Enum.IsDefined(input.CredentialReferenceMode)
            || input.CredentialReferenceMode == CredentialReferenceMode.Replace
                && (input.CredentialReference is null || !CredentialReferencePattern.IsMatch(input.CredentialReference.Id ?? ""))
            || input.CredentialReferenceMode != CredentialReferenceMode.Replace && input.CredentialReference is not null)
            throw new ArgumentException("Credential reference is invalid.");
        if (!ProfileIdPattern.IsMatch(id) || name.Length is < 1 or > 100 || provider is not null && !SafeIdPattern.IsMatch(provider)
            || host is not null && !HostPattern.IsMatch(host) || input.Port is not null and (< 1 or > 65535)
            || database is not null && !SafeIdPattern.IsMatch(database) || tlsName is not null && !HostPattern.IsMatch(tlsName)
            || schemaCatalog is not null && !SafeIdPattern.IsMatch(schemaCatalog) || dataCatalog is not null && !SafeIdPattern.IsMatch(dataCatalog))
            throw new ArgumentException("Profile fields are invalid.");
        var schema = ValidateOperation(input.SchemaRead);
        var data = ValidateOperation(input.DataRead);
        return new(id, name, provider, host, input.Port, database, tlsName, schemaCatalog, dataCatalog,
            input.SchemaRead?.Enabled == true, input.DataRead?.Enabled == true, schema, data, false, default, 0);
    }

    private static RemoteOperationLimits? ValidateOperation(RemoteOperationDraftInput? input)
    {
        if (input is null || !input.Enabled)
        {
            if (input is { Enabled: false } && (input.MaxRows is not null || input.MaxBytes is not null || input.TimeoutSeconds is not null || input.MaxConcurrency is not null))
                return ValidateLimits(input);
            return null;
        }
        return ValidateLimits(input) ?? throw new ArgumentException("Enabled operation requires bounded limits.");
    }

    private static RemoteOperationLimits? ValidateLimits(RemoteOperationDraftInput input)
    {
        var any = input.MaxRows is not null || input.MaxBytes is not null || input.TimeoutSeconds is not null || input.MaxConcurrency is not null;
        if (!any) return null;
        if (input.MaxRows is not (>= 1 and <= 100_000) || input.MaxBytes is not (>= 1 and <= 100_000_000)
            || input.TimeoutSeconds is not (>= 1 and <= 600) || input.MaxConcurrency is not (>= 1 and <= 64))
            throw new ArgumentException("Operation limits are invalid.");
        return new(input.MaxRows, input.MaxBytes, input.TimeoutSeconds, input.MaxConcurrency);
    }

    private async Task<RemoteProfileFile> ReadAsync(CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_path)!;
        NoLinkedDirectory(directory);
        if (!File.Exists(_path)) return new(1, Array.Empty<StoredRemoteDatabaseProfile>());
        var info = new FileInfo(_path);
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > MaxFileBytes)
            throw new IOException("Profile store is not a regular bounded file.");
        await using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var file = await JsonSerializer.DeserializeAsync<RemoteProfileFile>(stream, StoreJson, cancellationToken).ConfigureAwait(false);
        if (file is null || file.FormatVersion != 1 || file.Profiles is null || file.Profiles.Count > MaxProfiles
            || file.Profiles.Any(item => item is null)
            || file.Profiles.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != file.Profiles.Count)
            throw new JsonException("Profile store is invalid.");
        foreach (var item in file.Profiles)
        {
            if (item is null || item.Revision <= 0) throw new JsonException("Profile store is invalid.");
            if (item.CredentialReference is { } reference && (reference.Id is not { } referenceId
                || !CredentialReferencePattern.IsMatch(referenceId) || LooksLikeCredentialReferenceSecret(referenceId)))
                throw new JsonException("Profile store is invalid.");
            try { _ = Validate(ToInput(ToView(item))); }
            catch (ArgumentException) { throw new JsonException("Profile store is invalid."); }
        }
        return file;
    }

    private FileStream AcquireWriteLock()
    {
        var directory = Path.GetDirectoryName(_path)!;
        NoLinkedDirectory(directory);
        Directory.CreateDirectory(directory);
        NoLinkedDirectory(directory);
        var lockPath = _path + ".lock";
        if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Profile write lock cannot be a link.");
        return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private async Task WriteAsync(RemoteProfileFile file, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(_path)!;
        NoLinkedDirectory(directory);
        Directory.CreateDirectory(directory);
        NoLinkedDirectory(directory);
        if (File.Exists(_path) && (File.GetAttributes(_path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Profile store cannot be a link.");
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, file, StoreJson, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            if (new FileInfo(temporary).Length > MaxFileBytes) throw new IOException("Profile store exceeds limit.");
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static bool LooksLikeSecret(string value) => ObviousSecretPattern.IsMatch(value) || LongOpaqueTokenPattern.IsMatch(value);
    private static bool LooksLikeCredentialReferenceSecret(string reference)
    {
        if (ObviousSecretPattern.IsMatch(reference)) return true;
        var id = reference["secret-ref:".Length..];
        return LongOpaqueTokenPattern.IsMatch(id) && !GuidReferenceIdPattern.IsMatch(id);
    }

    private static string? EmptyToNull(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static void NoLinkedDirectory(string path)
    {
        DirectoryInfo? cursor = new DirectoryInfo(Path.GetFullPath(path));
        while (cursor is not null)
        {
            if (cursor.Exists && (cursor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked directories are not allowed for the profile store.");
            cursor = cursor.Parent;
        }
    }
    private static RemoteProfileDraftInput ToInput(RemoteDatabaseProfileDraft profile) => new(
        profile.Id, profile.Name, profile.ProviderId, profile.Host, profile.Port, profile.Database, profile.TlsServerName,
        new(profile.SchemaReadEnabled, profile.SchemaReadLimits?.MaxRows, profile.SchemaReadLimits?.MaxBytes,
            profile.SchemaReadLimits?.TimeoutSeconds, profile.SchemaReadLimits?.MaxConcurrency),
        new(profile.DataReadEnabled, profile.DataReadLimits?.MaxRows, profile.DataReadLimits?.MaxBytes,
            profile.DataReadLimits?.TimeoutSeconds, profile.DataReadLimits?.MaxConcurrency),
        profile.SchemaCatalogId, profile.DataCatalogId);
    private static RemoteDatabaseProfileDraft ToView(StoredRemoteDatabaseProfile profile) => new(
        profile.Id, profile.Name, profile.ProviderId, profile.Host, profile.Port, profile.Database, profile.TlsServerName,
        profile.SchemaCatalogId, profile.DataCatalogId, profile.SchemaReadEnabled, profile.DataReadEnabled,
        profile.SchemaReadLimits, profile.DataReadLimits, profile.CredentialReference is not null, profile.UpdatedUtc, profile.Revision);
    private static StoredRemoteDatabaseProfile ToStored(RemoteDatabaseProfileDraft profile, SecretReference? credentialReference) => new(
        profile.Id, profile.Name, profile.ProviderId, profile.Host, profile.Port, profile.Database, profile.TlsServerName,
        profile.SchemaCatalogId, profile.DataCatalogId, profile.SchemaReadEnabled, profile.DataReadEnabled,
        profile.SchemaReadLimits, profile.DataReadLimits, credentialReference, profile.UpdatedUtc, profile.Revision);
    private sealed record StoredRemoteDatabaseProfile(string Id, string Name, string? ProviderId, string? Host, int? Port,
        string? Database, string? TlsServerName, string? SchemaCatalogId, string? DataCatalogId,
        bool SchemaReadEnabled, bool DataReadEnabled,
        RemoteOperationLimits? SchemaReadLimits, RemoteOperationLimits? DataReadLimits,
        SecretReference? CredentialReference, DateTimeOffset UpdatedUtc, long Revision = 1);
    private sealed record RemoteProfileFile(int FormatVersion, IReadOnlyList<StoredRemoteDatabaseProfile> Profiles);
}
