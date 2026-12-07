using System.Text.Json;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;

namespace Rag.Web;

internal static class LoyaltyPeriodEndpoints
{
    internal static void Map(WebApplication app, LoyaltyPeriodQuery? query, Func<HttpContext, string?> authenticatedSid)
    {
        app.MapGet("/api/loyalty-period/options", (HttpContext http) =>
        {
            try { return Results.Ok(query?.Options(() => authenticatedSid(http)) ?? new { enabled = false }); }
            catch (Exception e) when (Handled(e)) { return Error(e); }
        });
        app.MapPost("/api/loyalty-period/read", async (HttpContext http) =>
        {
            try
            {
                if (http.Request.Headers.Origin.ToString() != http.Request.Scheme + "://" + http.Request.Host) throw new LoyaltyPeriodDeniedException();
                if (!http.Request.HasJsonContentType() || http.Request.ContentLength > 4096) throw new ArgumentException();
                var bytes = new byte[4097]; var read = 0; int count;
                while (read < bytes.Length && (count = await http.Request.Body.ReadAsync(bytes.AsMemory(read), http.RequestAborted)) > 0) read += count;
                if (read > 4096) throw new ArgumentException();
                var input = JsonSerializer.Deserialize<LoyaltyPeriodInput>(bytes.AsSpan(0, read), LoyaltyPeriodQuery.Json) ?? throw new ArgumentException();
                if (query is null) return Results.Json(new { state = "Disabled", message = "La consulta de demostración no está habilitada." }, statusCode: 404);
                return Results.Ok(await query.ExecuteAsync(input, () => authenticatedSid(http), http.RequestAborted));
            }
            catch (Exception e) when (Handled(e)) { return Error(e); }
        });
    }
    private static bool Handled(Exception e) => e is LoyaltyPeriodDeniedException or HttpApiConflictException or RemoteDataException or ArgumentException or JsonException or IOException or InvalidOperationException or KeyNotFoundException;
    private static IResult Error(Exception e) => Results.Json(new
    {
        state = e is LoyaltyPeriodDeniedException ? "Forbidden" : e is HttpApiConflictException ? "SourceChanged" : e is RemoteDataException or IOException ? "SourceUnavailable" : "Unconfirmed",
        message = e is LoyaltyPeriodDeniedException ? "Sin concesión vigente para esta consulta. No se muestran datos."
            : e is HttpApiConflictException ? "Cambió la autorización o el contrato. Actualiza los ámbitos; si persiste, pide al administrador revisar la configuración."
            : "No hay datos confirmados para esta consulta. No se sustituyen por cero ni por documentos."
    }, statusCode: e is LoyaltyPeriodDeniedException ? 403 : e is HttpApiConflictException ? 409 : e is RemoteDataException or IOException ? 503 : 400);
}
