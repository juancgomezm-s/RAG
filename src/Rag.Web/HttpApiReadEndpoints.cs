using System.Text;
using System.Text.Json;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;

namespace Rag.Web;

internal static class HttpApiReadEndpoints
{
    internal static void Map(WebApplication app, HttpApiReadService? service)
    {
        app.MapGet("/api/http-api/sources", () => Guard(() => new { enabled = service is not null, sources = service?.Sources() ?? [] }));
        app.MapPost("/api/http-api/sources/{id}/preview", (string id, HttpContext h) => Input<HttpApiPreviewInput>(h, x => Need(service).Preview(id, x)));
        app.MapPost("/api/http-api/sources/{id}/approve", (string id, HttpContext h) => Input<HttpApiApprovalInput>(h, x => Need(service).Approve(id, x)));
        app.MapPost("/api/http-api/sources/{id}/revoke", (string id, HttpContext h) => Input<HttpApiRevisionInput>(h, x => Need(service).Revoke(id, x.ExpectedRevision)));
        app.MapPost("/api/http-api/sources/{id}/review", (string id, HttpContext h) => Input<HttpApiReadInput>(h, x => Need(service).Review(id, x)));
        app.MapPost("/api/http-api/sources/{id}/read", async (string id, HttpContext h) =>
        {
            try { var input = await Read<HttpApiReadInput>(h); return Results.Ok(await Need(service).ReadAsync(id, input, h.RequestAborted)); }
            catch (Exception e) when (Handled(e)) { return Error(e); }
        });
    }
    private sealed record HttpApiRevisionInput(long ExpectedRevision);
    private static HttpApiReadService Need(HttpApiReadService? service) => service ?? throw new KeyNotFoundException();
    private static IResult Guard<T>(Func<T> action) { try { return Results.Ok(action()); } catch (Exception e) when (Handled(e)) { return Error(e); } }
    private static async Task<IResult> Input<T>(HttpContext h, Func<T, object> action) { try { return Results.Ok(action(await Read<T>(h))); } catch (Exception e) when (Handled(e)) { return Error(e); } }
    private static async Task<T> Read<T>(HttpContext h)
    {
        var r = h.Request;
        if (r.Headers.Origin.ToString() != r.Scheme + "://" + r.Host) throw new UnauthorizedAccessException();
        if (!r.HasJsonContentType()) throw new ArgumentException();
        if (r.ContentLength > 2 * OpenApiReadContract.MaxDocumentBytes) throw new ArgumentException();
        using var output = new MemoryStream(); var buffer = new byte[4096]; int n;
        while ((n = await r.Body.ReadAsync(buffer, h.RequestAborted)) > 0) { if (output.Length + n > 2 * OpenApiReadContract.MaxDocumentBytes) throw new ArgumentException(); output.Write(buffer, 0, n); }
        return JsonSerializer.Deserialize<T>(output.ToArray(), HttpApiJson.Options) ?? throw new JsonException();
    }
    private static bool Handled(Exception e) => e is ArgumentException or JsonException or InvalidOperationException or KeyNotFoundException or IOException or UnauthorizedAccessException or HttpApiConflictException or RemoteDataException;
    private static IResult Error(Exception e) => Results.Json(new { error = e switch
    {
        HttpApiConflictException => "La revisión o autorización cambió. Vuelva a cargar y revisar.",
        UnauthorizedAccessException => "Origen de solicitud no autorizado.",
        RemoteDataException => "La fuente no respondió dentro del contrato o presupuesto autorizado. No hay datos confirmados para esta lectura.",
        _ => "No se completó la operación HTTP. Revise el contrato y la configuración del host; no se ejecutó una operación alternativa."
    } }, statusCode: e is HttpApiConflictException ? 409 : e is UnauthorizedAccessException ? 403 : e is KeyNotFoundException ? 404 : e is IOException ? 503 : e is RemoteDataException remote && remote.Code == RemoteErrorCode.TimedOut ? 504 : 400);
    private static class HttpApiJson { internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { MaxDepth = 24, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow }; }
}
