using Microsoft.AspNetCore.Http.Features;
using Rag.Core;

namespace Rag.Web;

/// <summary>Verify an uploaded local backup; never restore it or mutate workspace state.</summary>
internal static class WorkspaceBackupEndpoints
{
    /// <summary>The screen checks small packages; a larger one is verified with the command, on the computer that has it.</summary>
    internal const long UploadLimit = 64L * 1024 * 1024, ContentLimit = 512L * 1024 * 1024;
    private static readonly SemaphoreSlim Gate = new(1);

    internal static void Map(WebApplication app)
    {
        app.MapPost("/api/workspace-backup/{operation}", async (HttpContext context, string operation) =>
        {
            if (operation is not ("verify" or "drill")) return Results.NotFound();
            var request = context.Request;
            if (request.Headers.Origin.ToString() != "http://" + request.Host.Value)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (request.Query.Count != 0 || request.ContentType?.Split(';')[0].Trim() != "application/octet-stream")
                return Results.BadRequest(new { error = "Envíe un paquete binario, sin rutas ni parámetros." });
            if (request.ContentLength is > UploadLimit)
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var size = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (size is { IsReadOnly: false }) size.MaxRequestBodySize = UploadLimit;
            if (!await Gate.WaitAsync(0, context.RequestAborted))
                return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            string? temporary = null;
            try
            {
                temporary = Path.Combine(Path.GetTempPath(), "rag-backup-verify-" + Guid.NewGuid().ToString("N") + ".zip");
                long bytes = 0;
                await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var buffer = new byte[65536];
                    int count;
                    while ((count = await request.Body.ReadAsync(buffer, context.RequestAborted)) != 0)
                    {
                        bytes += count;
                        if (bytes > UploadLimit) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                        await target.WriteAsync(buffer.AsMemory(0, count), context.RequestAborted);
                    }
                }
                if (bytes == 0) return Results.BadRequest(new { error = "El paquete está vacío." });
                var result = await Task.Run(() => LocalWorkspaceBackup.Verify(temporary, ContentLimit, context.RequestAborted), context.RequestAborted);
                var drill = operation == "drill"
                    ? await Task.Run(() => WorkspaceBackupDrill.Run(temporary, result, context.RequestAborted), context.RequestAborted) : null;
                return Results.Ok(new { drill, format = "rag-backup-verification/1", uploadedBytes = bytes,
                    restored = false, workspaceChanged = false, result });
            }
            catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }
            finally
            {
                try { if (temporary is not null && File.Exists(temporary)) File.Delete(temporary); }
                finally { Gate.Release(); }
            }
        });
    }
}
