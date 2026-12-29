using Microsoft.AspNetCore.Http.Features;
using Rag.Core;

namespace Rag.Web;

/// <summary>
/// Bloque 3: rutas de las cargas reanudables. Recibir bytes no ocupa el turno único de las consultas: cada archivo tiene su
/// propio bloqueo y guardar en la carpeta usa los de la publicación.
/// </summary>
internal static class DocumentUploadEndpoints
{
    internal const string PiecePattern = "/api/documents/uploads/{id}/files/{number:int}";
    private const int DeclarationBytes = 4 * 1024 * 1024;

    internal static void Map(WebApplication app, ProductContext ctx)
    {
        var workbench = ctx.Workbench;
        const string OnlyContributors = "Solo quien aporta documentos puede subir archivos.";
        static string Owner(HttpContext http) => RequestIdentity.Author(http);
        static IResult Error(string message, int status, string? code = null) => Results.Json(new { error = message, code }, statusCode: status);
        static void Allow(HttpContext http, long bytes)
        {
            if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = bytes;
        }

        async Task<IResult> Answer(HttpContext http, bool write, Func<Task<IResult>> action)
        {
            if (write && http.Request.Headers.Origin.ToString() != "http://" + ctx.Authority) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ctx.CanContribute(http)) return Error(OnlyContributors, StatusCodes.Status403Forbidden);
            try { return await action(); }
            catch (KeyNotFoundException ex) { return Error(ex.Message, StatusCodes.Status404NotFound); }
            catch (Exception ex) when (ex is LibraryUploadBusyException or DocumentPublishBusyException) { return Error(ex.Message, StatusCodes.Status409Conflict, "busy"); }
            catch (BadHttpRequestException ex) { return Error("La petición llegó incompleta.", ex.StatusCode); }
            catch (System.Text.Json.JsonException) { return Error("La solicitud tiene campos desconocidos o inválidos.", StatusCodes.Status400BadRequest); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return Error(ex.Message, StatusCodes.Status409Conflict); }
            catch (IOException ex) when (!http.RequestAborted.IsCancellationRequested) { return Error("No se pudo escribir en la carpeta documental: " + ex.Message, StatusCodes.Status503ServiceUnavailable); }
        }

        async Task<T> Body<T>(HttpContext http) where T : class =>
            http.Request.HasJsonContentType() && await http.Request.ReadFromJsonAsync<T>(Wire.Json, http.RequestAborted) is { } input ? input
                : throw new InvalidOperationException("Falta la solicitud.");

        app.MapGet("/api/documents/uploads", (Delegate)((HttpContext http) => Answer(http, write: false, () =>
            Task.FromResult(Results.Ok(workbench.ProductUploads(Owner(http), ctx.IsAdmin(http)))))));

        app.MapPost("/api/documents/uploads", (Delegate)((HttpContext http) => Answer(http, write: true, async () =>
        {
            // The first upload registers the document folder, so this one waits for its turn.
            if (!await ctx.Gate.WaitAsync(TimeSpan.FromSeconds(10), http.RequestAborted))
                return Error("Hay otra operación en curso. Intenta de nuevo en unos segundos.", StatusCodes.Status429TooManyRequests, "busy");
            try { return Results.Ok(workbench.StartProductUpload(Owner(http), http.RequestAborted)); }
            finally { ctx.Gate.Release(); }
        })));

        app.MapGet("/api/documents/uploads/{id}", (string id, HttpContext http, string? states, int? offset, int? limit) => Answer(http, write: false, () =>
            Task.FromResult(Results.Ok(workbench.ProductUpload(id, Owner(http), ctx.IsAdmin(http), states?.Split(',', StringSplitOptions.RemoveEmptyEntries), offset ?? 0, limit ?? 200)))));

        app.MapPost("/api/documents/uploads/{id}/files", (string id, HttpContext http) =>
        {
            Allow(http, DeclarationBytes);
            return Answer(http, write: true, async () =>
                Results.Ok(workbench.DeclareProductUpload(id, Owner(http), (await Body<ProductUploadFilesInput>(http)).Files ?? [], http.RequestAborted)));
        });

        app.MapPut(PiecePattern, (string id, int number, long? offset, HttpContext http) =>
        {
            Allow(http, Workspace.UploadChunkBytes);
            return Answer(http, write: true, async () =>
            {
                if (http.Request.ContentLength is not { } length) return Error("Falta el tamaño del fragmento.", StatusCodes.Status411LengthRequired);
                if (length > Workspace.UploadChunkBytes) return Error("El fragmento es demasiado grande.", StatusCodes.Status413PayloadTooLarge);
                var sha256 = http.Request.Headers["X-Chunk-Sha256"].ToString() is { Length: > 0 } value ? value.ToLowerInvariant() : null;
                return Results.Ok(await workbench.ReceiveProductUpload(id, Owner(http), number, offset ?? 0, length, http.Request.Body, sha256, http.RequestAborted));
            });
        });

        app.MapPost("/api/documents/uploads/{id}/commit", (string id, HttpContext http) =>
        {
            Allow(http, 64 * 1024);
            return Answer(http, write: true, async () =>
            {
                var input = await Body<ProductUploadCommitInput>(http);
                return Results.Ok(await Task.Run(() => workbench.CommitProductUpload(id, Owner(http), input, http.RequestAborted), http.RequestAborted));
            });
        });

        app.MapPost("/api/documents/uploads/{id}/discard", (string id, HttpContext http) => Answer(http, write: true, () =>
        {
            workbench.DiscardProductUpload(id, Owner(http), ctx.IsAdmin(http));
            return Task.FromResult(Results.Ok(new { discarded = id }));
        }));
    }
}
