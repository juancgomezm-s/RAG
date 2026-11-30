using Microsoft.AspNetCore.Http.Features;
using Rag.Core;

namespace Rag.Web;

internal sealed record ResourceAccessBatchInput(string? Action, List<string>? ResourceIds);
internal sealed record ResourceThumbnailRemoveInput(long? ExpectedRevision);

// F5 UX-H4: miniaturas (UX-012), sugerencias (UX-021) y ocultar/restaurar por lote con resultado por recurso (FUN-004).
internal sealed partial class LocalWorkbench
{
    public object ResourceThumbnailView(string resourceId) => new
    {
        revision = _workspace.ResourceThumbnailRevision(CatalogLibrary(), resourceId),
        thumbnail = _workspace.ResourceThumbnailInfo(CatalogLibrary(), resourceId),
        notice = "La miniatura solo identifica el recurso en las listas; no es el documento ni su evidencia."
    };

    public (ResourceThumbnail Info, byte[] Bytes) ReadResourceThumbnail(string resourceId) => _workspace.ReadResourceThumbnail(CatalogLibrary(), resourceId);

    public object SetResourceThumbnail(string resourceId, long expectedRevision, byte[]? bytes, string author)
    {
        Wire.Require(ManagesLibrary, "La gestión de la biblioteca está deshabilitada.");
        _workspace.SetResourceThumbnail(CatalogLibrary(), resourceId, expectedRevision, bytes, author);
        return ResourceThumbnailView(resourceId);
    }

    public ResourceSuggestions SuggestResources(string? prefix, int? limit) => _workspace.SuggestResources(CatalogLibrary(), prefix ?? "", limit ?? 8);

    /// <summary>Ocultar revoca la lectura del recurso en la publicación (reversible); restaurar la devuelve. Cada recurso por separado.</summary>
    public ResourceBatchResult BatchAccess(ResourceAccessBatchInput input)
    {
        Wire.Require(ManagesLibrary && _library is not null && _snapshotFixtures is null, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.Action is "hide" or "restore", "Indica la acción: hide (ocultar) o restore (restaurar).");
        Wire.Require(input.ResourceIds is { Count: >= 1 and <= Workspace.ResourceBatchLimit } ids && ids.Distinct(StringComparer.Ordinal).Count() == ids.Count
            && ids.All(Workspace.ValidResourceId), $"Selecciona entre 1 y {Workspace.ResourceBatchLimit} recursos distintos y válidos.");
        var administration = _workspace.GetDocumentLibraryAdministration(_library) ?? throw new InvalidOperationException("Biblioteca sin publicar.");
        var publication = administration.Library.PublishedId ?? throw new InvalidOperationException("Biblioteca sin publicar.");
        var documents = administration.Documents.ToDictionary(d => d.Document.ResourceId, StringComparer.Ordinal);
        var allowed = input.Action == "restore";
        var items = new List<ResourceBatchItem>();
        foreach (var id in input.ResourceIds!)
        {
            if (!documents.TryGetValue(id, out var document)) { items.Add(new(id, null, "Failed", "El recurso no pertenece a la publicación vigente.")); continue; }
            // «Revoked» es justo lo que se oculta o restaura; las demás exclusiones vienen de la fuente y no se tocan por lote.
            if (document.Exclusion is not (null or "Revoked")) { items.Add(new(id, document.Document.Path, "Failed", "El recurso está retirado de la fuente; su acceso no se cambia por lote.")); continue; }
            if (document.Allowed == allowed) { items.Add(new(id, document.Document.Path, "Unchanged", null)); continue; }
            try
            {
                ChangeAccess(new LibraryAccessInput(publication, id, document.Allowed, allowed));
                items.Add(new(id, document.Document.Path, "Applied", null));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                items.Add(new(id, document.Document.Path, "Failed", error.Message));
            }
        }
        return new(input.Action, items.Count, items.Count(i => i.Outcome == "Applied"), items.Count(i => i.Outcome == "Unchanged"), items.Count(i => i.Outcome == "Failed"), items,
            allowed ? "Restaurar devuelve la lectura a cada recurso; los fallidos no deshacen los restaurados."
                : "Ocultar revoca la lectura en consultas, citas y vistas, sin borrar el original ni su catálogo; se deshace restaurando.");
    }
}

internal static class ResourceExtrasEndpoints
{
    public const int BatchBodyLimit = 64 * 1024;

    /// <summary>Los lotes de hasta 500 identificadores no caben en el límite general de 8 KiB.</summary>
    public static void RaiseBodyLimit(HttpContext http, long bytes)
    {
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature) feature.MaxRequestBodySize = bytes;
    }

    public static void MapRead(WebApplication app, LocalWorkbench workbench)
    {
        app.MapGet("/api/library/suggest", (string? prefix, int? limit) => Results.Ok(workbench.SuggestResources(prefix, limit)));
        app.MapGet("/api/library/resources/{resourceId}/thumbnail/info", (string resourceId) => Results.Ok(workbench.ResourceThumbnailView(resourceId)));
        app.MapGet("/api/library/resources/{resourceId}/thumbnail", (string resourceId, HttpContext http) =>
        {
            try
            {
                var (info, bytes) = workbench.ReadResourceThumbnail(resourceId);
                http.Response.Headers.CacheControl = "no-store"; http.Response.Headers.XContentTypeOptions = "nosniff";
                return Results.File(bytes, info.MediaType);
            }
            catch (KeyNotFoundException) { return Results.NotFound(new { error = "El recurso no tiene miniatura." }); }
        });
    }

    public static void MapWrite(WebApplication app, LocalWorkbench workbench, string authority)
    {
        app.MapPost("/api/library/resources/{resourceId}/thumbnail", async (string resourceId, long? expectedRevision, HttpContext http) =>
        {
            if (http.Request.Headers.Origin.ToString() != "http://" + authority) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (http.Request.ContentType is not ("image/png" or "image/jpeg")) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            if (expectedRevision is not >= 0) return Results.BadRequest(new { error = "Indica expectedRevision en la URL." });
            if (http.Request.ContentLength > Workspace.ThumbnailMaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            RaiseBodyLimit(http, Workspace.ThumbnailMaxBytes);
            using var body = new MemoryStream();
            var buffer = new byte[16384]; int read;
            while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
            {
                if (body.Length + read > Workspace.ThumbnailMaxBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
                body.Write(buffer, 0, read);
            }
            return Results.Ok(workbench.SetResourceThumbnail(resourceId, expectedRevision.Value, body.ToArray(), RequestIdentity.Author(http)));
        });
    }
}
