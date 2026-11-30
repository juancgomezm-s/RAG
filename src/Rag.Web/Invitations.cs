using System.Runtime.Versioning;
using System.Security.Principal;
using Rag.Core;

namespace Rag.Web;

// F5 UX-H8: invitaciones (UX-007). Las cuentas son de Windows y ya existen: la invitación asigna un rol en un espacio a una cuenta
// de persona y solo concede acceso cuando esa misma cuenta la acepta antes de caducar. Altas individuales o en lote, con resultado
// por entrada, duplicados, estado, caducidad y cancelación. Una invitación caducada o cancelada nunca concede acceso.
internal sealed record InvitationRecord(string Id, string Principal, string Sid, string DisplayName, string Role, string Space, DateTimeOffset? AccessExpiresUtc,
    DateTimeOffset ExpiresUtc, string State, string CreatedBy, DateTimeOffset CreatedUtc, DateTimeOffset? ClosedUtc, string? ClosedBy);
internal sealed class InvitationState
{
    public int Format { get; set; } = 1;
    public List<InvitationRecord> Items { get; set; } = [];
}
internal sealed record InvitationEntryInput(string? Principal, string? Role, string? Space, string? AccessExpiresUtc = null);
internal sealed record InvitationBatchInput(List<InvitationEntryInput>? Entries, int? ValidDays);
internal sealed record InvitationEntryResult(int Index, string? Principal, string? Sid, string? DisplayName, string? Role, string? Space, string? InvitationId, string? Error);

[SupportedOSPlatform("windows")]
internal sealed class InvitationStore(string directory)
{
    public const int MaxEntries = 100, MaxPending = 500;
    private readonly JsonStateFile<InvitationState> _file = new(directory, "invitations.json");

    public static string Effective(InvitationRecord i, DateTimeOffset now) => i.State == "Pending" && now >= i.ExpiresUtc ? "Expired" : i.State;

    private static object View(InvitationRecord i, DateTimeOffset now) => new
    {
        i.Id, i.Principal, i.Sid, i.DisplayName, i.Role, i.Space, i.AccessExpiresUtc, i.ExpiresUtc, state = Effective(i, now), i.CreatedBy, i.CreatedUtc, i.ClosedUtc, i.ClosedBy
    };

    private static List<InvitationEntryResult> Evaluate(AccessPolicy policy, InvitationBatchInput input, InvitationState state, DateTimeOffset now)
    {
        if (input.Entries is not { Count: >= 1 and <= MaxEntries }) throw new StudioException(400, $"Indica de 1 a {MaxEntries} invitaciones.");
        if (input.ValidDays is not (>= 1 and <= 30)) throw new StudioException(400, "La invitación caduca entre 1 y 30 días después de emitirse.");
        var results = new List<InvitationEntryResult>();
        var seen = new Dictionary<(string, string), int>();
        for (var index = 0; index < input.Entries.Count; index++)
        {
            var e = input.Entries[index];
            string? sid = null, error = null, display = null;
            if (e.Principal is not { Length: >= 1 and <= 256 }) error = "Cuenta vacía o demasiado larga.";
            else
            {
                try { sid = AccessPolicy.ResolvePrincipalSid(e.Principal.Trim()); display = AdminConsoleEndpoints.DisplayName(sid); }
                catch (ArgumentException ex) { error = ex.Message; }
            }
            if (error is null && !new SecurityIdentifier(sid!).IsAccountSid())
                error = "Solo se invita a cuentas de persona: un grupo o una cuenta del sistema no puede aceptar. Para grupos, edita la política.";
            if (error is null && e.Role is not ("reader" or "contributor"))
                error = e.Role == "administrator" ? "Las invitaciones no conceden administración; asígnala editando la política." : "Rol inválido: reader o contributor.";
            if (error is null && (e.Space is null || !AccessPolicy.ValidSpaceText(e.Space))) error = "Espacio inválido: *, library:ID o code:ID.";
            DateTimeOffset? access = null;
            if (error is null && e.AccessExpiresUtc is not null)
            {
                if (!DateTimeOffset.TryParse(e.AccessExpiresUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var parsed)
                    || parsed <= now.AddDays(input.ValidDays.Value))
                    error = "La caducidad del acceso debe ser una fecha UTC posterior a la caducidad de la invitación.";
                else access = parsed;
            }
            if (error is null && seen.TryGetValue((sid!.ToUpperInvariant(), e.Space!), out var first)) error = $"Duplicado de la entrada {first + 1} en este lote.";
            if (error is null && state.Items.Any(i => Effective(i, now) == "Pending" && i.Sid.Equals(sid, StringComparison.OrdinalIgnoreCase) && i.Space == e.Space))
                error = "Ya hay una invitación pendiente para esa cuenta en ese espacio.";
            var requested = e.Role == "contributor" ? AccessRole.Contributor : AccessRole.Reader;
            if (error is null && policy.Grants.Any(g => g.Active && g.Sid.Equals(sid, StringComparison.OrdinalIgnoreCase) && (g.Space == "*" || g.Space == e.Space) && g.Role >= requested))
                error = "Esa cuenta ya tiene ese acceso o uno mayor en ese espacio.";
            if (error is null) seen[(sid!.ToUpperInvariant(), e.Space!)] = index;
            results.Add(new(index, e.Principal, sid, display, e.Role, e.Space, null, error));
        }
        return results;
    }

    public object Preview(AccessPolicy policy, InvitationBatchInput input) => _file.Read(s =>
    {
        var results = Evaluate(policy, input, s, DateTimeOffset.UtcNow);
        return new { valid = results.Count(r => r.Error is null), invalid = results.Count(r => r.Error is not null), entries = results };
    });

    /// <summary>Lote mixto: se emiten las entradas válidas y cada una informa su resultado; las inválidas no se emiten.</summary>
    public (int Issued, List<InvitationEntryResult> Entries) Issue(AccessPolicy policy, InvitationBatchInput input, string actor) => _file.Use(s =>
    {
        var now = DateTimeOffset.UtcNow;
        var results = Evaluate(policy, input, s, now);
        Wire.Require(s.Items.Count(i => Effective(i, now) == "Pending") + results.Count(r => r.Error is null) <= MaxPending, $"Hay demasiadas invitaciones pendientes (máximo {MaxPending}).");
        for (var k = 0; k < results.Count; k++)
        {
            var r = results[k];
            if (r.Error is not null) continue;
            var access = input.Entries![k].AccessExpiresUtc is { } a ? DateTimeOffset.Parse(a, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal) : (DateTimeOffset?)null;
            var record = new InvitationRecord(StudioHttp.NewId(), r.Principal!.Trim(), r.Sid!, r.DisplayName!, r.Role!, r.Space!, access, now.AddDays(input.ValidDays!.Value), "Pending", actor, now, null, null);
            s.Items.Add(record);
            results[k] = r with { InvitationId = record.Id };
        }
        var issued = results.Count(r => r.InvitationId is not null);
        return ((issued, results), issued > 0);
    });

    public object List(string? state) => _file.Read(s =>
    {
        var now = DateTimeOffset.UtcNow;
        return new { items = s.Items.Where(i => state is null || Effective(i, now) == state).OrderByDescending(i => i.CreatedUtc).Select(i => View(i, now)).ToList() };
    });

    public object Cancel(string id, string actor) => _file.Use(s =>
    {
        var now = DateTimeOffset.UtcNow;
        var index = s.Items.FindIndex(i => i.Id == id);
        if (index < 0) throw new KeyNotFoundException("Invitación inexistente.");
        var current = s.Items[index];
        var state = Effective(current, now);
        if (state != "Pending") throw new StudioException(409, $"La invitación ya está {state switch { "Accepted" => "aceptada", "Cancelled" => "cancelada", _ => "caducada" }}; no se cancela.", code: state.ToLowerInvariant());
        s.Items[index] = current with { State = "Cancelled", ClosedUtc = now, ClosedBy = actor };
        return (View(s.Items[index], now), true);
    });

    /// <summary>F6-H2 (OPE-003): invitaciones pendientes de un espacio, para mostrar los efectos de retirarlo.</summary>
    public List<string> PendingForSpace(string space) => _file.Read(s =>
    {
        var now = DateTimeOffset.UtcNow;
        return s.Items.Where(i => i.Space == space && Effective(i, now) == "Pending").Select(i => i.Id).Order(StringComparer.Ordinal).ToList();
    });

    /// <summary>F6-H2 (OPE-003): al retirar un espacio se cancelan sus invitaciones pendientes; las cerradas no cambian.</summary>
    public int CancelForSpace(string space, string actor) => _file.Use(s =>
    {
        var now = DateTimeOffset.UtcNow; var count = 0;
        for (var k = 0; k < s.Items.Count; k++)
            if (s.Items[k].Space == space && Effective(s.Items[k], now) == "Pending") { s.Items[k] = s.Items[k] with { State = "Cancelled", ClosedUtc = now, ClosedBy = actor }; count++; }
        return (count, count > 0);
    });

    public object Mine(IdentityPrincipal principal) => _file.Read(s =>
    {
        var now = DateTimeOffset.UtcNow;
        return new
        {
            name = principal.Name,
            items = s.Items.Where(i => i.Sid.Equals(principal.Sid, StringComparison.OrdinalIgnoreCase)).OrderByDescending(i => i.CreatedUtc)
                .Select(i => new { i.Id, i.Role, i.Space, i.AccessExpiresUtc, i.ExpiresUtc, state = Effective(i, now), i.CreatedBy, createdByName = AdminConsoleEndpoints.DisplayName(i.CreatedBy), i.CreatedUtc }).ToList()
        };
    });

    /// <summary>Solo la cuenta invitada, con la invitación pendiente y vigente, la convierte en concesión de la política.</summary>
    public object Accept(string id, IdentityPrincipal principal, AccessPolicy policy) => _file.Use(s =>
    {
        if (principal.ServiceGrants is not null) throw new StudioException(403, "Una credencial de servicio no acepta invitaciones.");
        var now = DateTimeOffset.UtcNow;
        var index = s.Items.FindIndex(i => i.Id == id && i.Sid.Equals(principal.Sid, StringComparison.OrdinalIgnoreCase));
        if (index < 0) throw new KeyNotFoundException("Invitación inexistente o dirigida a otra cuenta.");
        var invitation = s.Items[index];
        switch (Effective(invitation, now))
        {
            case "Expired": throw new StudioException(410, "La invitación caducó y no concede acceso. Pide una nueva.", code: "expired");
            case "Cancelled": throw new StudioException(409, "La invitación fue cancelada y no concede acceso.", code: "cancelled");
            case "Accepted": throw new StudioException(409, "La invitación ya se aceptó.", code: "accepted");
        }
        var grants = policy.Grants.Select(g => new PolicyEntryInput(g.Principal, g.Role.ToString().ToLowerInvariant(), g.Space, g.ExpiresUtc?.ToString("O"))).ToList();
        var role = invitation.Role; var expires = invitation.AccessExpiresUtc?.ToString("O");
        var existing = policy.Grants.Select((g, k) => (g, k)).Where(x => x.g.Sid.Equals(invitation.Sid, StringComparison.OrdinalIgnoreCase) && x.g.Space == invitation.Space).ToList();
        var requested = role == "contributor" ? AccessRole.Contributor : AccessRole.Reader;
        string? previous = null;
        // Nunca rebaja: si la cuenta ya tiene ese rol o uno mayor en el espacio, la aceptación no cambia la política.
        if (existing is not [{ g: { Active: true } current }] || current.Role < requested)
        {
            if (existing.Count == 1) grants[existing[0].k] = new PolicyEntryInput(invitation.Sid, role, invitation.Space, expires);
            else grants.Add(new PolicyEntryInput(invitation.Sid, role, invitation.Space, expires));
            var audiences = policy.AudienceMembers.Select(a => new PolicyAudienceInput(a.Principal, a.Audience)).ToList();
            previous = AdminConsoleEndpoints.WritePolicy(policy, grants, audiences);
        }
        s.Items[index] = invitation with { State = "Accepted", ClosedUtc = now, ClosedBy = principal.Name };
        return (new { accepted = id, role, space = invitation.Space, accessExpiresUtc = invitation.AccessExpiresUtc, previousPolicySha256 = previous, policySha256 = policy.Sha256,
            notice = "Invitación aceptada: el acceso ya rige, sin reiniciar." }, true);
    });

    /// <summary>Invitaciones de un alta guiada de espacio: el mismo control por entrada.</summary>
    public (int Issued, List<InvitationEntryResult> Entries) IssueForSpace(AccessPolicy policy, string space, IEnumerable<(string Principal, string Role)> members, string actor) =>
        Issue(policy, new InvitationBatchInput(members.Select(m => new InvitationEntryInput(m.Principal, m.Role, space)).ToList(), 14), actor);

    public List<InvitationEntryResult> PreviewForSpace(AccessPolicy policy, string space, IEnumerable<(string Principal, string Role)> members) =>
        _file.Read(s => Evaluate(policy, new InvitationBatchInput(members.Select(m => new InvitationEntryInput(m.Principal, m.Role, space)).ToList(), 14), s, DateTimeOffset.UtcNow));
}

[SupportedOSPlatform("windows")]
internal static class InvitationEndpoints
{
    private static readonly Dictionary<string, string> Assets = new(StringComparer.Ordinal)
    { ["invitation.js"] = "text/javascript; charset=utf-8", ["invitation.css"] = "text/css; charset=utf-8", ["app.css"] = "text/css; charset=utf-8", ["ux-errors.js"] = "text/javascript; charset=utf-8" };

    public static void Map(WebApplication app, InvitationStore store, AccessPolicy policy, string authority)
    {
        var root = app.Environment.WebRootPath;
        app.MapGet("/invitation", () => Results.File(Path.Combine(root, "invitation.html"), "text/html; charset=utf-8"));
        app.MapGet("/invitation/assets/{name}", (string name) =>
            Assets.TryGetValue(name, out var type) ? Results.File(Path.Combine(root, name), type) : Results.NotFound());
        app.MapGet("/api/invitations/mine", (HttpContext http) => Results.Ok(store.Mine(WindowsIdentityAccess.Principal(http)!)));
        app.MapPost("/api/invitations/{id}/accept", (string id, HttpContext http) => StudioHttp.Post<FlowEmptyInput>(http, authority, _ =>
            Results.Ok(store.Accept(id, WindowsIdentityAccess.Principal(http)!, policy))));
        app.MapGet("/api/admin/invitations", (string? state) => Results.Ok(store.List(state)));
        app.MapPost("/api/admin/invitations/preview", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<InvitationBatchInput>(http, authority, input =>
            Results.Ok(store.Preview(policy, input)))));
        app.MapPost("/api/admin/invitations/create", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<InvitationBatchInput>(http, authority, input =>
        {
            var (issued, entries) = store.Issue(policy, input, RequestIdentity.Author(http));
            return Results.Ok(new { issued, failed = entries.Count - issued, entries,
                notice = "Cada invitación concede acceso solo cuando la cuenta invitada la acepta en /invitation antes de caducar." });
        })));
        app.MapPost("/api/admin/invitations/{id}/cancel", (string id, HttpContext http) => StudioHttp.Post<FlowEmptyInput>(http, authority, _ =>
            Results.Ok(store.Cancel(id, RequestIdentity.Author(http)))));
    }
}

/// <summary>Piezas del estudio que dependen de la identidad Windows: invitaciones y miembros del alta guiada.</summary>
[SupportedOSPlatform("windows")]
internal static class StudioIdentity
{
    public static void Map(WebApplication app, SpaceSetup setup, string directory, AccessPolicy policy, string authority)
    {
        var invitations = new InvitationStore(directory);
        InvitationEndpoints.Map(app, invitations, policy, authority);
        setup.PreviewMembers = (space, members) => invitations.PreviewForSpace(policy, space, members);
        setup.MembersValid = (space, members) => invitations.PreviewForSpace(policy, space, members).All(e => e.Error is null);
        // F6-H2 (OPE-003): retirar un espacio quita sus concesiones de la política (con copia de la anterior) y cancela sus invitaciones.
        setup.RetirementEffects = space => (policy.Grants.Where(g => g.Space == space)
            .Select(g => $"{AdminConsoleEndpoints.DisplayName(g.Sid)} · {g.Role.ToString().ToLowerInvariant()}").Order(StringComparer.Ordinal).ToList(),
            invitations.PendingForSpace(space));
        setup.ApplyRetirement = (space, actor) =>
        {
            var removed = policy.Grants.Count(g => g.Space == space);
            if (removed > 0)
            {
                var grants = policy.Grants.Where(g => g.Space != space)
                    .Select(g => new PolicyEntryInput(g.Principal, g.Role.ToString().ToLowerInvariant(), g.Space, g.ExpiresUtc?.ToString("O"))).ToList();
                AdminConsoleEndpoints.WritePolicy(policy, grants, policy.AudienceMembers.Select(a => new PolicyAudienceInput(a.Principal, a.Audience)).ToList());
            }
            return (removed, invitations.CancelForSpace(space, actor));
        };
        setup.InviteMembers = (space, members, actor) =>
        {
            var (issued, entries) = invitations.IssueForSpace(policy, space, members, actor);
            return (issued, entries.Where(e => e.InvitationId is not null).Select(e => e.InvitationId!).ToList(), entries.All(e => e.Error is null));
        };
    }
}
