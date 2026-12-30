using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Connections.Features;
using Rag.Core;

namespace Rag.Web;

// SEG-001/SEG-003: identidad Windows (Negotiate: Kerberos o NTLM) validada en servidor y roles por espacio.
// La pertenencia la aporta Windows (usuario y grupos por SID); los roles los concede una política versionada.
internal enum AccessRole { Reader = 1, Contributor = 2, Administrator = 3 }

internal sealed record IdentityPrincipal(string Name, string Sid, IReadOnlyList<string> GroupSids, string Package)
{
    /// <summary>Solo en credenciales de servicio: sus concesiones propias sustituyen a la política de personas.</summary>
    public IReadOnlyList<ServiceGrant>? ServiceGrants { get; init; }
}

internal sealed record AccessGrant(string Sid, string Principal, AccessRole Role, string Space)
{
    /// <summary>UX-007: una concesión puede caducar; vencida, deja de conceder sin necesidad de editar la política.</summary>
    public DateTimeOffset? ExpiresUtc { get; init; }
    public bool Active => ExpiresUtc is null || DateTimeOffset.UtcNow < ExpiresUtc;
}

[SupportedOSPlatform("windows")]
internal sealed class AccessPolicy
{
    public const string Version = "access-policy/1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record GrantInput(string Principal, string Role, string Space, string? ExpiresUtc = null);
    private sealed record AudienceInput(string Principal, string Audience);
    private sealed record PolicyInput(string Version, List<GrantInput> Grants, List<AudienceInput>? Audiences = null);

    // Instantánea inmutable que se sustituye de forma atómica al recargar (consola de administración): quien ya tiene la política la ve cambiar.
    private sealed record Snapshot(string Sha256, IReadOnlyList<AccessGrant> Grants, IReadOnlyList<(string Sid, string Principal, string Audience)> AudienceMembers);
    private volatile Snapshot _snapshot = new("", [], []);
    public string Sha256 => _snapshot.Sha256;
    public IReadOnlyList<AccessGrant> Grants => _snapshot.Grants;
    /// <summary>Pertenencia a audiencias de lectura (SEG-010), por SID de usuario o grupo de Windows.</summary>
    public IReadOnlyList<(string Sid, string Principal, string Audience)> AudienceMembers => _snapshot.AudienceMembers;
    public string? SourcePath { get; private set; }
    public void Replace(AccessPolicy other) => _snapshot = other._snapshot;
    internal static bool ValidSpaceText(string space) => space.Length is >= 1 and <= 80 && ValidSpace(space);

    public static AccessPolicy Load(string path)
    {
        var file = new FileInfo(Path.GetFullPath(path));
        Wire.Require(file.Exists && file.Length is > 0 and <= 65536 && (file.Attributes & FileAttributes.ReparsePoint) == 0,
            "La política de acceso no existe, es un enlace o supera 64 KiB.");
        var bytes = File.ReadAllBytes(file.FullName);
        var input = JsonSerializer.Deserialize<PolicyInput>(bytes, Json) ?? throw new ArgumentException("Política de acceso vacía.");
        Wire.Require(input.Version == Version && input.Grants is { Count: >= 1 and <= 256 }, $"La política requiere version {Version} y 1-256 concesiones.");
        var grants = input.Grants.Select(g =>
        {
            Wire.Require(g.Principal is { Length: >= 1 and <= 256 } && g.Space is { Length: >= 1 and <= 80 } && ValidSpace(g.Space),
                "Concesión con principal o espacio inválido (use *, library:ID o code:ID).");
            var role = g.Role switch
            {
                "reader" => AccessRole.Reader, "contributor" => AccessRole.Contributor, "administrator" => AccessRole.Administrator,
                _ => throw new ArgumentException("Rol inválido: use reader, contributor o administrator.")
            };
            DateTimeOffset? expires = null;
            if (g.ExpiresUtc is not null)
            {
                Wire.Require(DateTimeOffset.TryParse(g.ExpiresUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed),
                    "Caducidad inválida: usa una fecha UTC ISO 8601.");
                expires = parsed;
            }
            return new AccessGrant(ResolveSid(g.Principal), g.Principal, role, g.Space) { ExpiresUtc = expires };
        }).ToList();
        Wire.Require(grants.Select(g => (g.Sid, g.Space)).Distinct().Count() == grants.Count, "La política repite un principal en el mismo espacio.");
        // SEG-004: siempre debe quedar un responsable administrativo recuperable sobre todos los espacios.
        Wire.Require(grants.Any(g => g.Role == AccessRole.Administrator && g.Space == "*" && g.ExpiresUtc is null),
            "La política necesita al menos un administrador sobre «*» para que ningún espacio quede sin responsable recuperable.");
        var audiences = (input.Audiences ?? []).Select(a =>
        {
            Wire.Require(a.Principal is { Length: >= 1 and <= 256 } && a.Audience is not null && DocumentReaderScope.ValidAudience(a.Audience),
                "Audiencia inválida: minúsculas, dígitos, guion o guion bajo (1-40).");
            return (ResolveSid(a.Principal), a.Principal, a.Audience);
        }).ToList();
        Wire.Require(audiences.Count <= 256 && audiences.Select(a => (a.Item1, a.Audience)).Distinct().Count() == audiences.Count,
            "La política repite una pertenencia a audiencia o supera 256.");
        return new AccessPolicy { _snapshot = new(Convert.ToHexString(SHA256.HashData(bytes)), grants, audiences), SourcePath = file.FullName };
    }

    internal static string ResolvePrincipalSid(string principal) => ResolveSid(principal);

    private static string ResolveSid(string principal)
    {
        if (principal.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase))
        {
            try { return new SecurityIdentifier(principal).Value; }
            catch (ArgumentException) { throw new ArgumentException("SID inválido en la política: " + principal); }
        }
        try { return ((SecurityIdentifier)new NTAccount(principal).Translate(typeof(SecurityIdentifier))).Value; }
        catch (IdentityNotMappedException) { throw new ArgumentException("Cuenta o grupo de Windows no encontrado: " + principal); }
    }

    private static bool ValidSpace(string space)
    {
        if (space == "*") return true;
        var parts = space.Split(':');
        return parts.Length == 2 && parts[0] is "library" or "code" && parts[1].Length is >= 1 and <= 64
            && parts[1].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    public AccessRole? RoleFor(IdentityPrincipal principal, string space)
    {
        if (principal.ServiceGrants is { } service)
        {
            var granted = service.Where(g => g.Space == "*" || g.Space == space).Select(g => g.Role).ToList();
            return granted.Count == 0 ? null : granted.Max();
        }
        var sids = principal.GroupSids.Append(principal.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roles = Grants.Where(g => g.Active && sids.Contains(g.Sid) && (g.Space == "*" || g.Space == space)).Select(g => g.Role).ToList();
        return roles.Count == 0 ? null : roles.Max();
    }

    public IReadOnlySet<string> AudiencesFor(IdentityPrincipal principal)
    {
        var sids = principal.GroupSids.Append(principal.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return AudienceMembers.Where(a => sids.Contains(a.Sid)).Select(a => a.Audience).ToHashSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<string> DeclaredAudiences => AudienceMembers.Select(a => a.Audience).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    public IEnumerable<object> Describe(IdentityPrincipal principal)
    {
        var sids = principal.GroupSids.Append(principal.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Grants.Where(g => g.Active && sids.Contains(g.Sid)).GroupBy(g => g.Space, StringComparer.Ordinal)
            .Select(g => new { space = g.Key, role = g.Max(x => x.Role).ToString(), via = g.Select(x => x.Principal).ToArray() });
    }
}

// Principal de la petición, sin dependencia de plataforma: lo fija la autenticación Windows; sin identidad es local.
internal static class RequestIdentity
{
    internal const string PrincipalKey = "rag.identity.principal";
    public static IdentityPrincipal? Principal(HttpContext http) => http.Items.TryGetValue(PrincipalKey, out var p) ? p as IdentityPrincipal : null;
    public static string Author(HttpContext http) => Principal(http)?.Name ?? "local-sin-identidad";
}

// Rol mínimo por patrón de ruta. Lógica pura, independiente de la plataforma; la prueba la recorre ruta por ruta.
internal static class AccessRouteClassifier
{
    // Lecturas por GET que exponen trabajo no publicado (FUN-003): solo contribuidores.
    private static readonly string[] ContributorGetPatterns = ["/api/editorial/candidates", "/api/editorial/publications",
        "/api/documents/uploads", "/api/documents/uploads/{id}", "/api/team-memory/proposals"];
    // Lecturas que viajan por POST porque llevan un cuerpo de consulta.
    private static readonly string[] ReaderPostSuffixes =
    [
        "/api/search", "/api/library/query", "/api/connectors/{id}/search", "/revisions/{id}/schemas/triggers",
        "/revisions/{id}/menu-business", "/revisions/{id}/parameter-files/inspect", "/api/library/eligibility/preview", "/api/operations/route", "/api/operations/{id}/execute",
        "/api/remote-database/profiles/{id}/execute", "/api/remote-database/profiles/{id}/preflight",
        // Conversaciones propias: preguntar y ordenar las propias es lectura; el servidor aísla por propietario.
        "/api/sessions", "/api/sessions/{id}/ask", "/api/sessions/{id}/rename", "/api/sessions/{id}/retire", "/api/sessions/{id}/restore", "/api/sessions/{id}/purge",
        // F5 UX-H5/H6: preguntar a un agente o experiencia publicados es lectura; el servidor aplica permisos y audiencias de la biblioteca.
        "/api/agents/{id}/ask", "/api/experiences/{id}/ask",
        // F7-H1/H4: la consulta de producto y el MCP por HTTP son lectura; el servidor aplica rol y audiencias.
        "/api/ask", "/mcp", "/api/loyalty-period/read",
        // Lo que el equipo sabe de una respuesta: lleva la pregunta en el cuerpo y no cambia nada.
        "/api/team-memory/relevant"
    ];
    // Cambios de permisos, fuentes, configuración, respaldo, auditoría o catálogos publicados.
    private static readonly string[] AdministratorPatterns =
    [
        // F7: visibilidad de documentos, configuración en pantalla y conexión de clientes MCP.
        "/api/documents/{resourceId}/visibility", "/api/settings", "/api/settings/preview", "/api/settings/apply", "/api/connect",
        // Bloque 5: borrar una entrada de la memoria del equipo con su historial. Leer es de lector y escribir, de contribuidor.
        "/api/team-memory/entries/{id}/erase",
        // Bloque 6: uso de espacio y memoria, comprobación y mantenimiento de la biblioteca.
        "/api/upkeep", "/api/upkeep/start", "/api/upkeep/cancel",
        // Banco de preguntas y revisión de los documentos: enseñan preguntas y nombres de toda la biblioteca.
        "/api/quality", "/api/quality/status", "/api/quality/start", "/api/quality/cancel", "/api/quality/questions/save", "/api/quality/questions/delete",
        "/api/quality/findings/accept", "/api/quality/schedule",
        // F8-W: mantenimiento de la búsqueda web (estado y prueba real del proveedor).
        "/api/web-search", "/api/web-search/test",
        "/api/library/access", "/api/library/read-audiences", "/api/library/tag-sets/define", "/api/library/schema/preview", "/api/library/schema/apply", "/api/connectors", "/api/connectors/{id}", "/api/connectors/{id}/state", "/api/connectors/{id}/documents/access",
        "/api/inference", "/api/inference/apply", "/api/inference/reset", "/api/workspace-backup/{operation}", "/api/managed-code/change",
        "/api/repository-code/registration/preview", "/api/repository-code/registration/confirm", "/api/operations-audit",
        "/api/remote-database/audit/archive/preview", "/api/remote-database/audit/archive/recovery", "/api/remote-database/audit/archives",
        "/api/remote-database/audit/archive/confirm", "/api/remote-database/audit/archive/recovery/confirm", "/api/remote-database/execution/audit",
        "/api/remote-database/profiles", "/api/remote-database/profiles/{id}", "/api/remote-database/profiles/{id}/review",
        "/api/remote-database/catalogs/publication", "/api/identity/routes",
        "/api/editorial/publications/{id}/review", "/api/editorial/publications/{id}/publish", "/api/editorial/publications/{id}/withdraw",
        "/api/editorial/publications/{id}/assess", "/api/editorial/publications/{id}/hold",
        "/api/admin/service-credentials", "/api/admin/service-credentials/{id}/revoke", "/api/admin/activity", "/api/admin/usage",
        "/api/admin/access-policy", "/api/admin/access-policy/preview", "/api/admin/access-policy/apply",
        // Ocultar o restaurar la lectura por lote equivale a /api/library/access.
        "/api/library/resources/batch-access",
        // F5 UX-H5..H8: configuración de agentes, experiencias y flujos, invitaciones y alta de espacios.
        "/api/agents/audit", "/api/agents/validate", "/api/agents/create", "/api/agents/{id}/update", "/api/agents/{id}/publish", "/api/agents/{id}/delete/preview", "/api/agents/{id}/delete",
        "/api/experiences/create", "/api/experiences/{id}/update", "/api/experiences/{id}/rename", "/api/experiences/{id}/duplicate", "/api/experiences/{id}/publish",
        "/api/experiences/{id}/retire", "/api/experiences/{id}/restore", "/api/flows/create", "/api/flows/{id}/update", "/api/flows/{id}/publish",
        "/api/admin/invitations", "/api/admin/invitations/preview", "/api/admin/invitations/create", "/api/admin/invitations/{id}/cancel",
        "/api/space-setup/options", "/api/space-setup/declared", "/api/space-setup/preview", "/api/space-setup/confirm",
        // F6: retirada de espacio, piloto, retención y exportación de registros.
        "/api/space-setup/{id}/retire/preview", "/api/space-setup/{id}/retire", "/api/admin/pilot/status", "/api/admin/pilot/measurements",
        "/api/admin/pilot/gate", "/api/admin/pilot/objectives", "/api/admin/pilot/incidents", "/api/admin/pilot/incidents/{id}/close",
        "/api/admin/pilot/walkthroughs", "/api/admin/retention", "/api/admin/activity/export",
        "/api/admin/points-source", "/api/admin/points-source/verify",
        "/api/http-api/sources", "/api/http-api/sources/{id}/preview", "/api/http-api/sources/{id}/approve",
        "/api/http-api/sources/{id}/revoke", "/api/http-api/sources/{id}/review", "/api/http-api/sources/{id}/read"
    ];
    // F5 UX-007: la cuenta invitada aún no tiene concesiones; solo estas rutas le dejan ver y aceptar sus propias invitaciones.
    private static readonly string[] AuthenticatedOnlyRoutes = ["GET /invitation", "GET /invitation/assets/{name}", "GET /api/invitations/mine", "POST /api/invitations/{id}/accept"];
    internal static bool AuthenticatedOnly(string? pattern, string method) =>
        pattern is not null && AuthenticatedOnlyRoutes.Contains(method.ToUpperInvariant() + " " + pattern, StringComparer.Ordinal);
    internal static AccessRole Classify(string? pattern, string method)
    {
        if (pattern is not null && AdministratorPatterns.Contains(pattern, StringComparer.Ordinal)) return AccessRole.Administrator;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
            return pattern is not null && ContributorGetPatterns.Contains(pattern, StringComparer.Ordinal) ? AccessRole.Contributor : AccessRole.Reader;
        if (pattern is not null && ReaderPostSuffixes.Any(s => pattern.EndsWith(s, StringComparison.Ordinal))) return AccessRole.Reader;
        return AccessRole.Contributor;
    }
}

[SupportedOSPlatform("windows")]
internal static class WindowsIdentityAccess
{
    private const string StateKey = "rag.identity.negotiate", PrincipalKey = RequestIdentity.PrincipalKey;

    private static readonly string[] CodeRoutePrefixes = ["/api/managed-code/{source}", "/api/repository-code/{source}", "/api/code-uploads/{source}"];

    public static IdentityPrincipal? Principal(HttpContext http) => http.Items.TryGetValue(PrincipalKey, out var p) ? p as IdentityPrincipal : null;

    /// <summary>Autentica cada conexión con Negotiate. NTLM necesita varias idas y vueltas sobre la misma conexión.</summary>
    internal static ServiceCredentialStore? ServiceCredentials { get; set; }

    public static async Task Authenticate(HttpContext http, Func<Task> next)
    {
        // SEG-005: credencial de servicio (Bearer rag_…). Un token inválido, caducado o revocado nunca cae a otra autenticación.
        var bearer = http.Request.Headers.Authorization.ToString();
        if (bearer.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            var credential = ServiceCredentials?.Resolve(bearer[7..].Trim(), DateTimeOffset.UtcNow);
            if (credential is null) { await Challenge(http, null, "Credencial de servicio inválida, caducada o revocada."); return; }
            http.Items[PrincipalKey] = new IdentityPrincipal("servicio:" + credential.Name, "service:" + credential.Id, [], "Bearer") { ServiceGrants = credential.Grants };
            await next();
            return;
        }
        var items = http.Features.Get<IConnectionItemsFeature>()?.Items
            ?? throw new InvalidOperationException("El servidor no expone estado de conexión para Negotiate.");
        var header = http.Request.Headers.Authorization.ToString();
        var package = header.StartsWith("Negotiate ", StringComparison.Ordinal) ? "Negotiate"
            : header.StartsWith("NTLM ", StringComparison.Ordinal) ? "NTLM" : null;
        if (package is not null)
        {
            byte[] incoming;
            try { incoming = Convert.FromBase64String(header[(package.Length + 1)..].Trim()); }
            catch (FormatException) { await Challenge(http, null, "Token de autenticación inválido."); return; }
            if (!items.TryGetValue(StateKey, out var state) || state is not NegotiateAuthentication auth)
            {
                items.Remove(PrincipalKey);
                auth = new NegotiateAuthentication(new NegotiateAuthenticationServerOptions { Package = package });
                items[StateKey] = auth;
            }
            var outgoing = auth.GetOutgoingBlob(incoming, out var status);
            if (status == NegotiateAuthenticationStatusCode.ContinueNeeded)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                http.Response.Headers.WWWAuthenticate = package + " " + Convert.ToBase64String(outgoing ?? []);
                return;
            }
            items.Remove(StateKey);
            if (status != NegotiateAuthenticationStatusCode.Completed || auth.RemoteIdentity is not WindowsIdentity { User: { } user } identity)
            {
                auth.Dispose();
                await Challenge(http, null, "La autenticación de Windows no se completó.");
                return;
            }
            var principal = new IdentityPrincipal(identity.Name, user.Value,
                identity.Groups?.Select(g => g.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [], auth.Package);
            auth.Dispose();
            items[PrincipalKey] = principal;
            if (outgoing is { Length: > 0 }) http.Response.Headers.WWWAuthenticate = package + " " + Convert.ToBase64String(outgoing);
        }
        if (!items.TryGetValue(PrincipalKey, out var cached) || cached is not IdentityPrincipal current)
        {
            await Challenge(http, "Negotiate", "Se requiere autenticación de Windows.");
            return;
        }
        http.Items[PrincipalKey] = current;
        await next();
    }

    private static async Task Challenge(HttpContext http, string? scheme, string error)
    {
        http.Response.StatusCode = StatusCodes.Status401Unauthorized;
        http.Response.Headers.WWWAuthenticate = "Negotiate";
        if (http.Request.Path.StartsWithSegments("/api")) await http.Response.WriteAsJsonAsync(new { error }, http.RequestAborted);
    }

    /// <summary>Exige el rol mínimo de la ruta en su espacio. Se evalúa siempre en servidor, después del enrutado.</summary>
    public static async Task Authorize(HttpContext http, Func<Task> next, AccessPolicy policy, string? librarySpace)
    {
        var principal = Principal(http) ?? throw new InvalidOperationException("Autorización sin principal autenticado.");
        if (AccessRouteClassifier.AuthenticatedOnly((http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText, http.Request.Method)) { await next(); return; }
        var (role, space) = Requirement(http, librarySpace);
        var granted = policy.RoleFor(principal, space);
        if (granted is null || granted < role)
        {
            http.Response.StatusCode = StatusCodes.Status403Forbidden;
            if (http.Request.Path.StartsWithSegments("/api"))
                await http.Response.WriteAsJsonAsync(new { error = "Sin permiso para esta operación.", required = role.ToString(), space }, http.RequestAborted);
            return;
        }
        // El lector de esta petición limita qué documentos se ven, en búsqueda, cita, visor y descarga.
        using var reader = DocumentReaderScope.Enter(new DocumentReaderScope(policy.AudiencesFor(principal)));
        await next();
    }

    internal static (AccessRole Role, string Space) Requirement(HttpContext http, string? librarySpace)
    {
        var pattern = (http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText;
        var space = librarySpace ?? "*";
        if (pattern is not null && CodeRoutePrefixes.Any(p => pattern.StartsWith(p, StringComparison.Ordinal))
            && http.Request.RouteValues.TryGetValue("source", out var source) && source is string id)
            space = "code:" + id;
        return (AccessRouteClassifier.Classify(pattern, http.Request.Method), space);
    }

    /// <summary>Autenticación antes del enrutado; autorización después, cuando ya se conoce la ruta y su espacio.</summary>
    public static void UseWindowsIdentity(WebApplication app, AccessPolicy policy, string? librarySpace, ActivityJournal? journal = null)
    {
        app.Use(Authenticate);
        app.UseRouting();
        // F5-H2: el diario observa después de autenticar y enrutar, y antes de autorizar, para registrar también los rechazos.
        if (journal is not null) app.Use((context, next) => journal.Observe(context, next, librarySpace));
        app.Use((context, next) => Authorize(context, next, policy, librarySpace));
    }

    /// <summary>Publicación editorial por audiencia en la instancia con identidad (FUN-017).</summary>
    public static void MapEditorial(WebApplication app, Workspace workspace, string stateDirectory, LocalWorkbench workbench,
        AccessPolicy policy, string? librarySpace)
    {
        IReadOnlySet<string> Audiences(HttpContext http) => Principal(http) is { } p ? policy.AudiencesFor(p) : new HashSet<string>();
        string Mode(HttpContext http) => Principal(http) is { } p && policy.RoleFor(p, librarySpace ?? "*") >= AccessRole.Contributor ? "editor" : "reader";
        EditorialPublicationEndpoints.Map(app, workspace, stateDirectory, workbench,
            new EditorialHosting(true, true, policy.DeclaredAudiences, Audiences, Mode, id => id));
    }

    public static bool IsAdministrator(HttpContext http, AccessPolicy policy, string? librarySpace) =>
        Principal(http) is { } p && policy.RoleFor(p, librarySpace ?? "*") == AccessRole.Administrator;

    public static void MapServiceCredentials(WebApplication app, ServiceCredentialStore store)
    {
        ServiceCredentials = store;
        app.MapGet("/api/admin/service-credentials", () => Results.Ok(store.List(DateTimeOffset.UtcNow)));
        app.MapPost("/api/admin/service-credentials", async (HttpContext http) =>
        {
            var principal = Principal(http)!;
            if (principal.ServiceGrants is not null) return Results.Json(new { error = "Una credencial de servicio no emite credenciales." }, statusCode: 403);
            var input = await http.Request.ReadFromJsonAsync<ServiceCredentialInput>(http.RequestAborted) ?? new(null, null, null);
            var (view, token) = store.Issue(input, principal.Name, DateTimeOffset.UtcNow);
            return Results.Ok(new { credential = view, token, notice = "El token se muestra una sola vez; guárdalo en un gestor de secretos." });
        });
        app.MapPost("/api/admin/service-credentials/{id}/revoke", (string id) => Results.Ok(store.Revoke(id, DateTimeOffset.UtcNow)));
    }

    public static void MapIdentity(WebApplication app, AccessPolicy policy, string? librarySpace)
    {
        app.MapGet("/api/identity", (HttpContext http) =>
        {
            var p = Principal(http)!;
            return Results.Ok(new { enabled = true, name = p.Name, sid = p.Sid, package = p.Package, groups = p.GroupSids.Count,
                policyVersion = AccessPolicy.Version, policySha256 = policy.Sha256, librarySpace, grants = policy.Describe(p),
                audiences = policy.AudiencesFor(p).Order(StringComparer.Ordinal).ToArray(), declaredAudiences = policy.DeclaredAudiences });
        });
        app.MapGet("/api/identity/routes", (EndpointDataSource sources) => Results.Ok(sources.Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"]).Select(m => new
            { method = m, pattern = e.RoutePattern.RawText, role = AccessRouteClassifier.AuthenticatedOnly(e.RoutePattern.RawText, m) ? "Authenticated" : AccessRouteClassifier.Classify(e.RoutePattern.RawText, m).ToString() }))
            .OrderBy(r => r.pattern, StringComparer.Ordinal).ThenBy(r => r.method, StringComparer.Ordinal)));
    }
}
