using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.Core;
using Rag.RemoteData.Admin;

namespace Rag.Web;

internal sealed record OperationExecuteInput(Dictionary<string, string?>? Parameters);
internal sealed record OperationRouteInput(string? Question);

/// <summary>Política business-scope/1: asocia el principal (SID de usuario o grupo de Windows, o «local» sin identidad) con su ámbito.</summary>
internal sealed class BusinessScopePolicy
{
    public const string Version = "business-scope/1";
    private sealed record EntryInput(string Principal, string? CustomerId, string? CompanyId, bool NetworkLeader = false, bool Administrator = false, List<string>? Audiences = null);
    private sealed record PolicyInput(string Version, List<EntryInput> Entries);
    private sealed record Entry(string Key, string? CustomerId, string? CompanyId, bool NetworkLeader, bool Administrator, List<string> Audiences);
    private readonly List<Entry> _entries;
    public string Sha256 { get; }

    private BusinessScopePolicy(List<Entry> entries, string sha) { _entries = entries; Sha256 = sha; }

    public static BusinessScopePolicy Load(string path, Func<string, string> resolveSid)
    {
        var file = new FileInfo(Path.GetFullPath(path));
        Wire.Require(file.Exists && file.Length is > 0 and <= 65536 && (file.Attributes & FileAttributes.ReparsePoint) == 0, "La política de ámbito no existe, es un enlace o supera 64 KiB.");
        var bytes = File.ReadAllBytes(file.FullName);
        var input = JsonSerializer.Deserialize<PolicyInput>(bytes, new JsonSerializerOptions(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow })
            ?? throw new ArgumentException("Política de ámbito vacía.");
        Wire.Require(input.Version == Version && input.Entries is { Count: >= 1 and <= 256 }, $"La política de ámbito requiere version {Version} y 1-256 entradas.");
        var entries = input.Entries.Select(e =>
        {
            Wire.Require(e.Principal is { Length: >= 1 and <= 256 } && (e.CustomerId is null || e.CustomerId.Length is >= 1 and <= 16)
                && (e.Audiences ?? []).All(DocumentReaderScope.ValidAudience), "Entrada de ámbito inválida.");
            // «servicio:NOMBRE» asocia una credencial de servicio (F5-H1) por su nombre; nunca es administradora de negocio.
            var key = e.Principal == "local" ? "local" : e.Principal.StartsWith("servicio:", StringComparison.Ordinal) ? e.Principal : resolveSid(e.Principal);
            Wire.Require(!key.StartsWith("servicio:", StringComparison.Ordinal) || !e.Administrator && !e.NetworkLeader,
                "Una credencial de servicio no recibe papel de administración ni de dirección de red.");
            return new Entry(key, e.CustomerId, e.CompanyId, e.NetworkLeader, e.Administrator, e.Audiences ?? []);
        }).ToList();
        Wire.Require(entries.Select(e => e.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() == entries.Count, "La política de ámbito repite un principal.");
        return new(entries, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>Primera coincidencia por SID de usuario; si no, por grupo. Sin coincidencia: ámbito vacío (sin cuenta ni red).</summary>
    public BusinessPrincipalScope For(string principalName, string? userSid, IReadOnlyList<string> groupSids, bool administratorRole)
    {
        var entry = principalName.StartsWith("servicio:", StringComparison.Ordinal) ? _entries.SingleOrDefault(e => e.Key == principalName)
            : userSid is null ? _entries.SingleOrDefault(e => e.Key == "local")
            : _entries.FirstOrDefault(e => string.Equals(e.Key, userSid, StringComparison.OrdinalIgnoreCase))
              ?? _entries.FirstOrDefault(e => groupSids.Contains(e.Key, StringComparer.OrdinalIgnoreCase));
        return new(principalName, entry?.CustomerId, entry?.CompanyId, entry?.NetworkLeader == true, administratorRole || entry?.Administrator == true,
            (entry?.Audiences ?? []).ToHashSet(StringComparer.Ordinal));
    }
}

internal static class BusinessOperationsEndpoints
{
    public static void Map(WebApplication app, BusinessOperationsRunner runner, BusinessScopePolicy scopes, Func<HttpContext, bool> isAdministrator)
    {
        BusinessPrincipalScope Scope(HttpContext http)
        {
            var principal = RequestIdentity.Principal(http);
            return scopes.For(principal?.Name ?? "local-sin-identidad", principal?.Sid, principal?.GroupSids ?? [], isAdministrator(http));
        }
        app.MapGet("/api/operations/catalog", () => Results.Ok(BusinessOperationsCatalog.Catalog()));
        app.MapPost("/api/operations/route", async (HttpContext http) =>
        {
            var input = await http.Request.ReadFromJsonAsync<OperationRouteInput>(http.RequestAborted);
            if (input?.Question is null) return Results.BadRequest(new { error = "Indica la pregunta." });
            try { return Results.Ok(BusinessOperationsRunner.Route(input.Question, Scope(http))); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });
        app.MapPost("/api/operations/{id}/execute", async (string id, HttpContext http) =>
        {
            var input = await http.Request.ReadFromJsonAsync<OperationExecuteInput>(http.RequestAborted);
            try
            {
                var result = await runner.ExecuteAsync(id, input?.Parameters ?? new(), Scope(http), http.RequestAborted);
                return result.State switch
                {
                    OperationResultState.Unauthorized => Results.Json(result, statusCode: StatusCodes.Status403Forbidden),
                    OperationResultState.InvalidRequest => Results.Json(result, statusCode: StatusCodes.Status400BadRequest),
                    _ => Results.Ok(result)
                };
            }
            catch (ArgumentException ex) { return Results.NotFound(new { error = ex.Message }); }
        });
    }
}
