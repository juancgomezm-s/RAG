using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rag.Core;

namespace Rag.Web;

// F5 UX (UX-001, UX-004, UX-005, UX-007, UX-009, UX-024, UX-035): consola de administración. Edición en lote de la política de
// acceso con validación por entrada, duplicados, caducidad, vista previa obligatoria con diferencias, protección contra perder la
// administración y recarga en caliente; espacios visibles con su rol y su inicio; ejemplos de solicitud sin secretos.
internal sealed record PolicyEntryInput(string? Principal, string? Role, string? Space, string? ExpiresUtc);
internal sealed record PolicyAudienceInput(string? Principal, string? Audience);
internal sealed record PolicyEditInput(string? PreviewId, List<PolicyEntryInput>? Grants, List<PolicyAudienceInput>? Audiences);
internal sealed record PolicyEntryResult(int Index, string? Principal, string? Sid, string? DisplayName, string? Role, string? Space, string? ExpiresUtc, string? Error);
internal sealed record PolicyChange(string Kind, string Principal, string Space, string? Before, string? After);
internal sealed record PolicyPreview(string PreviewId, bool Valid, List<PolicyEntryResult> Entries, List<string> Errors, List<PolicyChange> Changes,
    string? CallerRoleAfter, string CurrentSha256);

[SupportedOSPlatform("windows")]
internal static class AdminConsoleEndpoints
{
    internal static readonly object WriteGate = new();

    internal static string DisplayName(string sid)
    {
        try { return ((NTAccount)new SecurityIdentifier(sid).Translate(typeof(NTAccount))).Value; }
        catch (Exception ex) when (ex is IdentityNotMappedException or SystemException) { return sid; }
    }

    internal static string Json(List<PolicyEntryInput> grants, List<PolicyAudienceInput> audiences) =>
        new JsonObject
        {
            ["version"] = AccessPolicy.Version,
            ["grants"] = new JsonArray(grants.Select(g => (JsonNode)new JsonObject
            {
                ["principal"] = g.Principal, ["role"] = g.Role, ["space"] = g.Space,
                ["expiresUtc"] = g.ExpiresUtc is null ? null : JsonValue.Create(g.ExpiresUtc)
            }.RemoveNulls()).ToArray()),
            ["audiences"] = new JsonArray(audiences.Select(a => (JsonNode)new JsonObject { ["principal"] = a.Principal, ["audience"] = a.Audience }).ToArray())
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    private static JsonObject RemoveNulls(this JsonObject o)
    {
        foreach (var key in o.Where(p => p.Value is null).Select(p => p.Key).ToList()) o.Remove(key);
        return o;
    }

    internal static PolicyPreview Preview(AccessPolicy current, PolicyEditInput input, IdentityPrincipal caller)
    {
        var grants = input.Grants ?? []; var audiences = input.Audiences ?? [];
        var errors = new List<string>();
        if (grants.Count is < 1 or > 256) errors.Add("La política necesita de 1 a 256 concesiones.");
        var entries = grants.Select((g, i) =>
        {
            string? sid = null, error = null;
            if (g.Principal is not { Length: >= 1 and <= 256 }) error = "Principal vacío o demasiado largo.";
            else
            {
                try { sid = AccessPolicy.ResolvePrincipalSid(g.Principal); }
                catch (ArgumentException ex) { error = ex.Message; }
            }
            if (error is null && g.Role is not ("reader" or "contributor" or "administrator")) error = "Rol inválido: reader, contributor o administrator.";
            if (error is null && (g.Space is null || !AccessPolicy.ValidSpaceText(g.Space))) error = "Espacio inválido: *, library:ID o code:ID.";
            if (error is null && g.ExpiresUtc is not null && (!DateTimeOffset.TryParse(g.ExpiresUtc, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var expires) || expires <= DateTimeOffset.UtcNow))
                error = "La caducidad debe ser una fecha UTC futura (ISO 8601).";
            return new PolicyEntryResult(i, g.Principal, sid, sid is null ? null : DisplayName(sid), g.Role, g.Space, g.ExpiresUtc, error);
        }).ToList();
        var valid = entries.Where(e => e.Error is null).ToList();
        foreach (var dup in valid.GroupBy(e => (e.Sid!.ToUpperInvariant(), e.Space)).Where(g => g.Count() > 1))
            foreach (var e in dup.Skip(1)) entries[e.Index] = e with { Error = $"Duplicado: el mismo principal ya tiene una concesión en {e.Space} (entrada {dup.First().Index + 1})." };
        if (!entries.Any(e => e.Error is null && e.Role == "administrator" && e.Space == "*" && e.ExpiresUtc is null))
            errors.Add("Debe quedar al menos un administrador sin caducidad sobre «*» (SEG-004).");
        foreach (var a in audiences)
            if (a.Audience is null || !DocumentReaderScope.ValidAudience(a.Audience) || a.Principal is not { Length: >= 1 and <= 256 })
                errors.Add($"Audiencia inválida para «{a.Principal}».");
        // Efecto sobre quien edita: no puede quitarse a sí mismo la administración (no quedaría responsable recuperable desde aquí).
        var callerSids = caller.GroupSids.Append(caller.Sid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var afterRoles = entries.Where(e => e.Error is null && e.Space == "*" && callerSids.Contains(e.Sid!)).Select(e => e.Role!).ToList();
        var callerAfter = afterRoles.Contains("administrator") ? "administrator" : afterRoles.Contains("contributor") ? "contributor" : afterRoles.Contains("reader") ? "reader" : null;
        if (callerAfter != "administrator") errors.Add("Con este cambio perderías la administración sobre «*». Pide a otro administrador que lo aplique.");
        var before = current.Grants.ToDictionary(g => (g.Sid.ToUpperInvariant(), g.Space), g => g.Role.ToString().ToLowerInvariant());
        var after = entries.Where(e => e.Error is null).GroupBy(e => (e.Sid!.ToUpperInvariant(), e.Space!)).ToDictionary(g => g.Key, g => g.First().Role!);
        var changes = new List<PolicyChange>();
        foreach (var (key, role) in after)
            if (!before.TryGetValue(key, out var old)) changes.Add(new("Added", DisplayName(key.Item1), key.Item2, null, role));
            else if (old != role) changes.Add(new("Changed", DisplayName(key.Item1), key.Item2, old, role));
        foreach (var (key, role) in before.Where(b => !after.ContainsKey(b.Key))) changes.Add(new("Removed", DisplayName(key.Item1), key.Item2, role, null));
        var ok = errors.Count == 0 && entries.All(e => e.Error is null);
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(current.Sha256 + "\n" + Json(grants, audiences))));
        return new(id, ok, entries, errors, changes.OrderBy(c => c.Principal, StringComparer.Ordinal).ToList(), callerAfter, current.Sha256);
    }

    /// <summary>Escritura atómica con copia de la versión anterior y recarga en caliente (F5 UX-007: invitaciones aceptadas).</summary>
    internal static string WritePolicy(AccessPolicy policy, List<PolicyEntryInput> grants, List<PolicyAudienceInput> audiences)
    {
        lock (WriteGate)
        {
            var path = policy.SourcePath ?? throw new StudioException(409, "La política no se cargó desde un archivo editable.");
            var previous = policy.Sha256;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, Json(grants, audiences), new UTF8Encoding(false));
            try { AccessPolicy.Load(temp); }
            catch { File.Delete(temp); throw; }
            File.Copy(path, path + ".anterior-" + previous[..12].ToLowerInvariant() + ".json", overwrite: true);
            File.Move(temp, path, overwrite: true);
            policy.Replace(AccessPolicy.Load(path));
            return previous;
        }
    }

    public static void Map(WebApplication app, AccessPolicy policy, string? librarySpace, ManagedCodeSources managedCode, LocalWorkbench workbench)
    {
        app.MapGet("/api/admin/access-policy", () => Results.Ok(new
        {
            sha256 = policy.Sha256, version = AccessPolicy.Version, editable = policy.SourcePath is not null,
            grants = policy.Grants.Select(g => new { principal = g.Principal, sid = g.Sid, displayName = DisplayName(g.Sid), role = g.Role.ToString().ToLowerInvariant(),
                space = g.Space, expiresUtc = g.ExpiresUtc, expired = g.ExpiresUtc is { } e && e <= DateTimeOffset.UtcNow }),
            audiences = policy.AudienceMembers.Select(a => new { principal = a.Principal, sid = a.Sid, displayName = DisplayName(a.Sid), audience = a.Audience })
        }));
        app.MapPost("/api/admin/access-policy/preview", async (HttpContext http) =>
        {
            var input = await http.Request.ReadFromJsonAsync<PolicyEditInput>(http.RequestAborted) ?? new(null, null, null);
            return Results.Ok(Preview(policy, input, WindowsIdentityAccess.Principal(http)!));
        });
        app.MapPost("/api/admin/access-policy/apply", async (HttpContext http) =>
        {
            var input = await http.Request.ReadFromJsonAsync<PolicyEditInput>(http.RequestAborted) ?? new(null, null, null);
            lock (WriteGate)
            {
                var preview = Preview(policy, input, WindowsIdentityAccess.Principal(http)!);
                if (preview.PreviewId != input.PreviewId) return Results.Json(new { error = "La política o la propuesta cambiaron desde la vista previa. Revísala de nuevo." }, statusCode: 409);
                if (!preview.Valid) return Results.Json(new { error = "La propuesta tiene errores; corrígelos en la vista previa.", preview }, statusCode: 400);
                if (policy.SourcePath is not { } path) return Results.Json(new { error = "La política no se cargó desde un archivo editable." }, statusCode: 409);
                var json = Json(input.Grants!, input.Audiences ?? []);
                File.Copy(path, path + ".anterior-" + policy.Sha256[..12].ToLowerInvariant() + ".json", overwrite: true);
                var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, json, new UTF8Encoding(false));
                var reloaded = AccessPolicy.Load(temp);
                File.Move(temp, path, overwrite: true);
                policy.Replace(AccessPolicy.Load(path));
                return Results.Ok(new { sha256 = policy.Sha256, previousSha256 = preview.CurrentSha256, changes = preview.Changes,
                    notice = "Política aplicada y recargada sin reiniciar. La versión anterior queda junto al archivo." });
            }
        });
        // UX-005 y UX-009: espacios visibles para quien consulta, con su rol y un inicio por espacio.
        app.MapGet("/api/spaces", (HttpContext http) =>
        {
            var principal = WindowsIdentityAccess.Principal(http)!;
            var spaces = new List<(string Space, string Title)>();
            if (librarySpace is not null) spaces.Add((librarySpace, "Biblioteca " + librarySpace["library:".Length..]));
            spaces.AddRange(managedCode.SpaceList().Select(s => ("code:" + s.Id, s.Title + (s.Active ? "" : " (inactiva)"))));
            return Results.Ok(spaces.Select(s => new { space = s.Space, title = s.Title, role = policy.RoleFor(principal, s.Space)?.ToString() })
                .Where(s => s.role is not null).OrderBy(s => s.space, StringComparer.Ordinal));
        });
        app.MapGet("/api/spaces/summary", (HttpContext http, string space) =>
        {
            var principal = WindowsIdentityAccess.Principal(http)!;
            if (policy.RoleFor(principal, space) is null) return Results.Json(new { error = "Espacio no visible para este principal." }, statusCode: 403);
            if (space == librarySpace && workbench.HasLibrary)
            {
                var coherence = workbench.LibraryCoherence();
                return Results.Ok(new { space, kind = "library", publicationId = coherence.PublicationId, status = coherence.Status, pendingSync = coherence.PendingSync,
                    received = coherence.Resources.Count(r => r.Received), processed = coherence.Resources.Count(r => r.Processed),
                    queryable = coherence.Resources.Count(r => r.Queryable), staleCatalogFields = coherence.StaleCatalogFields, staleAnnotations = coherence.StaleAnnotations });
            }
            var source = managedCode.SpaceList().FirstOrDefault(s => "code:" + s.Id == space);
            if (space.StartsWith("code:", StringComparison.Ordinal) && source.Id is not null)
                return Results.Ok(new { space, kind = "code", title = source.Title, active = source.Active, revision = source.Revision, updatedUtc = source.UpdatedUtc });
            return Results.NotFound(new { error = "Espacio desconocido." });
        });
        // UX-024: ejemplos de solicitud con un marcador en lugar de la credencial; nunca incluyen un token real.
        app.MapGet("/api/operations/{id}/request-examples", (string id, HttpContext http) =>
        {
            var origin = "http://" + http.Request.Host.Value;
            var body = JsonSerializer.Serialize(new { parameters = new Dictionary<string, string> { ["customer"] = "<CLIENTE>" } });
            return Results.Ok(new
            {
                curl = $"curl -X POST \"{origin}/api/operations/{id}/execute\" -H \"Authorization: Bearer <TOKEN-DE-SERVICIO>\" -H \"Origin: {origin}\" -H \"Content-Type: application/json\" -d '{body}'",
                powershell = $"Invoke-RestMethod -Method Post -Uri \"{origin}/api/operations/{id}/execute\" -Headers @{{ Authorization = \"Bearer $env:RAG_TOKEN\"; Origin = \"{origin}\" }} -ContentType 'application/json' -Body '{body}'",
                notice = "Sustituye los marcadores; guarda la credencial en un gestor de secretos o variable de entorno, nunca en el código."
            });
        });
    }
}
