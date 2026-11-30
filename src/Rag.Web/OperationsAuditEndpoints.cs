using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Rag.Core;
using Rag.RemoteData.Admin;

namespace Rag.Web;

internal sealed record OperationAuditItem(string Id, string Source, string Action, string Outcome, DateTimeOffset AtUtc,
    string? ScopeId, long? Revision, string ActorKind, string? DeclaredResponsible = null, string? ReasonCode = null,
    string? Href = null, string? ProviderId = null, string? Operation = null, string? QueryId = null, string? CatalogId = null,
    int? CatalogRevision = null, string? ProfileId = null, long? ProfileRevision = null, DateTimeOffset? StartedUtc = null,
    DateTimeOffset? FinishedUtc = null, int? RowCount = null, int? BytesRead = null);

internal static partial class OperationsAuditEndpoints
{
    private const int MaxArchiveRequestBytes = 8 * 1024;
    private static readonly HashSet<string> Fields = new(["source", "outcome", "fromUtc", "toUtc", "offset", "limit", "snapshot", "archiveId"], StringComparer.Ordinal);
    private static readonly HashSet<string> ArchiveListFields = new(["offset", "limit", "snapshot"], StringComparer.Ordinal);
    private static readonly JsonSerializerOptions StrictBodyJson = new(JsonSerializerDefaults.Web)
    {
        MaxDepth = 8,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static void Map(WebApplication app, string stateDirectory, bool editorialLinks, IRemoteDatabaseExecutionService? execution)
    {
        app.MapGet("/api/operations-audit", (HttpRequest request) =>
        {
            if (!TryRead(request.Query, out var query))
                return Results.BadRequest(new { error = "Revisa los filtros, fechas UTC, paginación y referencia de la consulta." });
            var events = new List<OperationAuditItem>();
            string? source = null;
            try
            {
                if (query.Source is null or "remote-read")
                {
                    source = "remote-read";
                    var reads = query.ArchiveId is null
                        ? RemoteReadAuditJournal.Read(stateDirectory)
                        : RemoteReadAuditArchiveStore.Read(stateDirectory, query.ArchiveId);
                    events.AddRange(reads.Select(ProjectRead));
                }
                if (query.Source is null or "catalog")
                {
                    source = "catalog";
                    var providers = execution?.Status.Providers ?? Array.Empty<RemoteDatabaseProviderDescriptor>();
                    events.AddRange(RemoteCatalogPublicationHistory.Read(stateDirectory).Select(item => ProjectCatalog(item, providers)));
                }
                if (query.Source is null or "editorial")
                {
                    source = "editorial";
                    events.AddRange(EditorialPublicationEndpoints.ReadAudit(stateDirectory, editorialLinks));
                }
            }
            catch (RemoteReadAuditUnresolvedStageException)
            {
                return Results.Json(new
                {
                    error = "La auditoría local tiene una escritura sin resolver. Conserva los archivos para revisar el almacenamiento.",
                    source
                }, statusCode: 503);
            }
            catch (RemoteReadAuditArchiveConflictException) when (query.ArchiveId is not null)
            {
                return Results.Json(new { error = "El archivo cambió durante la consulta. Recarga la auditoría desde el inicio." }, statusCode: 409);
            }
            catch (RemoteReadAuditArchiveUnresolvedException)
            {
                return Results.Json(new { error = "La transacción de archivo local requiere revisión. Conserva los archivos; no se muestran registros como actuales." }, statusCode: 503);
            }
            catch (KeyNotFoundException) when (query.ArchiveId is not null)
            {
                return Results.NotFound(new { error = "No se encontró el archivo de auditoría solicitado." });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new
                {
                    error = "No se pudo consultar uno de los historiales locales de auditoría. Revisa el almacenamiento antes de reintentar.",
                    source
                }, statusCode: 503);
            }

            var selected = events.Where(item => (query.Outcome is null || item.Outcome == query.Outcome)
                && (query.FromUtc is null || item.AtUtc >= query.FromUtc) && (query.ToUtc is null || item.AtUtc < query.ToUtc))
                .OrderByDescending(item => item.AtUtc).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
            var snapshot = query.ArchiveId is null
                ? Wire.Hash(Wire.Encode(new { query.Source, query.Outcome, query.FromUtc, query.ToUtc, items = selected }))
                : Wire.Hash(Wire.Encode(new { query.Source, query.ArchiveId, query.Outcome, query.FromUtc, query.ToUtc, items = selected }));
            if (query.Snapshot is not null && query.Snapshot != snapshot)
                return Results.Conflict(new { error = "El historial cambió. Recarga la consulta desde la primera página." });
            var page = selected.Skip(query.Offset).Take(query.Limit).ToArray();
            return Results.Ok(new
            {
                items = page, total = selected.Length, query.Offset, query.Limit, snapshot,
                hasMore = query.Offset + page.Length < selected.Length
            });
        });

        MapArchiveEndpoints(app, stateDirectory);
    }

    private static void MapArchiveEndpoints(WebApplication app, string stateDirectory)
    {
        app.MapGet("/api/remote-database/audit/archive/preview", (HttpRequest request) =>
        {
            if (request.Query.Count != 0)
                return Results.BadRequest(new { error = "La vista previa no admite parámetros." });
            try { return Results.Ok(RemoteReadAuditArchiveStore.Preview(stateDirectory)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new { error = "No se pudo preparar la vista previa del diario local. Conserva los archivos y revisa el estado." }, statusCode: 503);
            }
        });

        app.MapPost("/api/remote-database/audit/archive/confirm", async Task<IResult> (HttpRequest request) =>
        {
            if (request.Query.Count != 0) return Results.BadRequest(new { error = "La confirmación no admite parámetros de consulta." });
            var body = await ReadJsonBodyAsync<RemoteReadAuditArchiveConfirmRequest>(request,
                "previewId", "activeSha256", "archiveIndexSha256");
            if (body is null || !IsDigest(body.PreviewId) || !IsDigest(body.ActiveSha256)
                || body.ArchiveIndexSha256 is not null && !IsDigest(body.ArchiveIndexSha256))
                return Results.BadRequest(new { error = "El cuerpo debe contener únicamente previewId, activeSha256 y archiveIndexSha256 válidos." });
            try
            {
                var receipt = RemoteReadAuditArchiveStore.Confirm(stateDirectory, body);
                return Results.Ok(new
                {
                    archiveId = receipt.ArchiveId, archiveSha256 = receipt.ArchiveSha256,
                    sourceJournalSha256 = receipt.SourceJournalSha256, recordCount = receipt.RecordCount,
                    archiveBytes = receipt.ArchiveBytes, archivedUtc = receipt.ArchivedUtc,
                    activeSha256 = receipt.ActiveSha256, pendingRemaining = receipt.PendingRemaining
                });
            }
            catch (RemoteReadAuditArchiveConflictException)
            {
                return Results.Json(new { error = "El diario, el índice o la vista previa cambió. Actualiza la vista previa antes de confirmar." }, statusCode: 409);
            }
            catch (RemoteReadAuditUnresolvedStageException)
            {
                return Results.Json(new { error = "El diario tiene una escritura pendiente sin resolver. Se conservaron los archivos." }, statusCode: 503);
            }
            catch (RemoteReadAuditArchiveUnresolvedException)
            {
                return Results.Json(new { error = "Una transacción de archivo requiere revisión. Se conservaron los archivos." }, statusCode: 503);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new { error = "No se pudo confirmar el archivo local. Conserva el diario y el archivo para revisar el estado." }, statusCode: 503);
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "Los identificadores o hashes del cuerpo no cumplen el contrato." });
            }
        });

        app.MapGet("/api/remote-database/audit/archives", (HttpRequest request) =>
        {
            if (!TryReadArchiveListQuery(request.Query, out var offset, out var limit, out var snapshot))
                return Results.BadRequest(new { error = "Revisa offset, limit y snapshot del listado de archivos." });
            try
            {
                var result = RemoteReadAuditArchiveStore.List(stateDirectory, offset, limit, snapshot);
                var items = result.Items.Select(item => new
                {
                    archiveId = item.ArchiveId, sha256 = item.Sha256, sourceJournalSha256 = item.SourceJournalSha256,
                    archivedUtc = item.ArchivedUtc, recordCount = item.RecordCount, bytes = item.Bytes
                }).ToArray();
                return Results.Ok(new { items, total = result.Total, offset = result.Offset, limit = result.Limit,
                    snapshot = result.Snapshot, hasMore = result.HasMore });
            }
            catch (RemoteReadAuditArchiveConflictException)
            {
                return Results.Json(new { error = "El índice de archivos cambió. Recarga la lista desde la primera página." }, statusCode: 409);
            }
            catch (RemoteReadAuditArchiveUnresolvedException)
            {
                return Results.Json(new { error = "Una transacción de archivo requiere revisión. No se muestran archivos como actuales." }, statusCode: 503);
            }
            catch (ArgumentOutOfRangeException)
            {
                return Results.BadRequest(new { error = "El rango de página excede el límite del listado de archivos." });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new { error = "No se pudo consultar el índice o verificar los archivos sellados." }, statusCode: 503);
            }
        });

        app.MapGet("/api/remote-database/audit/archive/recovery", (HttpRequest request) =>
        {
            if (request.Query.Count != 0)
                return Results.BadRequest(new { error = "La consulta de recuperación no admite parámetros." });
            try { return Results.Ok(RemoteReadAuditArchiveStore.RecoveryStatus(stateDirectory)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new { error = "No se pudo verificar el estado de la transacción. No se ofrece recuperación." }, statusCode: 503);
            }
        });

        app.MapPost("/api/remote-database/audit/archive/recovery/confirm", async Task<IResult> (HttpRequest request) =>
        {
            if (request.Query.Count != 0) return Results.BadRequest(new { error = "La confirmación de recuperación no admite parámetros de consulta." });
            var body = await ReadJsonBodyAsync<RemoteReadAuditArchiveRecoveryRequest>(request,
                "transactionId", "sourceJournalSha256", "archiveSha256", "expectedActiveSha256");
            if (body is null || !IsDigest(body.TransactionId) || !IsDigest(body.SourceJournalSha256)
                || !IsDigest(body.ArchiveSha256) || !IsDigest(body.ExpectedActiveSha256))
                return Results.BadRequest(new { error = "El cuerpo debe contener únicamente transactionId y los tres hashes válidos." });
            try
            {
                var receipt = RemoteReadAuditArchiveStore.Recover(stateDirectory, body);
                if (!receipt.Recovered)
                    return Results.Json(new { error = "La transacción no devolvió un recibo durable de recuperación." }, statusCode: 503);
                return Results.Ok(new
                {
                    recovered = receipt.Recovered, archiveId = receipt.ArchiveId, archiveSha256 = receipt.ArchiveSha256,
                    sourceJournalSha256 = receipt.SourceJournalSha256, recordCount = receipt.RecordCount,
                    archiveBytes = receipt.ArchiveBytes, archivedUtc = receipt.ArchivedUtc,
                    activeSha256 = receipt.ActiveSha256, pendingRemaining = receipt.PendingRemaining
                });
            }
            catch (RemoteReadAuditArchiveConflictException)
            {
                return Results.Json(new { error = "La transacción o sus hashes no coinciden con el estado durable. Actualiza la vista previa." }, statusCode: 409);
            }
            catch (RemoteReadAuditArchiveUnresolvedException)
            {
                return Results.Json(new { error = "El almacenamiento sigue teniendo una transacción sin resolver. Se conservaron los archivos." }, statusCode: 503);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new { error = "No se pudo completar la recuperación. Se conservaron el diario y el archivo para revisar el estado." }, statusCode: 503);
            }
            catch (ArgumentException)
            {
                return Results.BadRequest(new { error = "Los identificadores o hashes del cuerpo no cumplen el contrato." });
            }
        });
    }

    private static async Task<T?> ReadJsonBodyAsync<T>(HttpRequest request, params string[] requiredProperties) where T : class
    {
        if (!request.HasJsonContentType() || request.ContentLength is > MaxArchiveRequestBytes) return null;
        using var stream = new MemoryStream();
        var buffer = new byte[1024];
        while (true)
        {
            var read = await request.Body.ReadAsync(buffer.AsMemory(), request.HttpContext.RequestAborted);
            if (read == 0) break;
            if (stream.Length + read > MaxArchiveRequestBytes) return null;
            stream.Write(buffer, 0, read);
        }
        if (stream.Length == 0) return null;
        try
        {
            using var document = JsonDocument.Parse(stream.ToArray(), new JsonDocumentOptions { MaxDepth = StrictBodyJson.MaxDepth });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var expected = requiredProperties.ToHashSet(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
                if (!expected.Contains(property.Name) || !seen.Add(property.Name)) return null;
            if (!seen.SetEquals(expected)) return null;
            return document.RootElement.Deserialize<T>(StrictBodyJson);
        }
        catch (JsonException) { return null; }
    }

    private static bool TryReadArchiveListQuery(IQueryCollection fields, out int offset, out int limit, out string? snapshot)
    {
        offset = 0;
        limit = 25;
        snapshot = null;
        if (fields.Any(field => !ArchiveListFields.Contains(field.Key) || field.Value.Count != 1 || string.IsNullOrEmpty(field.Value[0])))
            return false;
        string? Get(string field) => fields.TryGetValue(field, out var values) ? values[0] : null;
        snapshot = Get("snapshot");
        if (!TryNumber(Get("offset"), 0, 0, RemoteReadAuditArchiveStore.MaxArchiveCount, out offset)
            || !TryNumber(Get("limit"), 25, 1, RemoteReadAuditArchiveStore.MaxListPageSize, out limit)
            || offset > 0 && snapshot is null || snapshot is not null && !IsDigest(snapshot))
            return false;
        return true;
    }

    private static OperationAuditItem ProjectRead(RemoteReadAuditRecord row)
    {
        var outcome = row.Status switch
        {
            "pending" or "reviewed" or "succeeded" => row.Status,
            "denied" or "stale" => "rejected",
            _ => "failed"
        };
        var href = row.ProfileId is not null && row.ProfileRevision is not null
            ? MaintenanceLink("perfil", row.ProfileId, "revisionPerfil", row.ProfileRevision.Value.ToString(CultureInfo.InvariantCulture)) : null;
        return new("read:" + row.AttemptId, "remote-read", row.Action, outcome, row.FinishedUtc ?? row.StartedUtc, row.ProfileId,
            row.ProfileRevision, "local", ReasonCode: row.Reason, Href: href, ProviderId: row.ProviderId,
            Operation: row.Operation, QueryId: row.QueryId, CatalogId: row.CatalogId, CatalogRevision: row.CatalogRevision,
            ProfileId: row.ProfileId, ProfileRevision: row.ProfileRevision, StartedUtc: row.StartedUtc, FinishedUtc: row.FinishedUtc,
            RowCount: row.RowCount, BytesRead: row.BytesRead);
    }

    private static OperationAuditItem ProjectCatalog(RemoteCatalogAuditEvent row, IReadOnlyList<RemoteDatabaseProviderDescriptor> providers)
    {
        var operation = row.Operation.ToString();
        var revision = row.Revision.ToString(CultureInfo.InvariantCulture);
        var linked = providers.Any(provider => provider.ProviderId == row.ProviderId && provider.GrantedOperations.Contains(row.Operation));
        var href = linked ? MaintenanceLink("proveedor", row.ProviderId, "operacion", operation, "catalogo", row.CatalogId, "revisionCatalogo", revision) : null;
        var id = "catalog:" + Wire.Id(row.ProviderId, operation, row.CatalogId, revision);
        return new(id, "catalog", row.Published ? "publish" : "retire", row.Published ? "published" : "retired", row.AtUtc,
            row.CatalogId, row.Revision, "local", Href: href, ProviderId: row.ProviderId, Operation: operation,
            CatalogId: row.CatalogId, CatalogRevision: row.Revision);
    }

    private static string MaintenanceLink(params string[] pairs)
    {
        var values = new List<string> { "tipo=bases-remotas" };
        for (var index = 0; index < pairs.Length; index += 2)
            values.Add(pairs[index] + "=" + Uri.EscapeDataString(pairs[index + 1]));
        return "/#mantenimientos?" + string.Join('&', values);
    }

    internal static string? DisplayDeclaredName(string? value) =>
        value is { Length: >= 2 and <= 80 } && DeclaredName().IsMatch(value) ? value : null;

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M}.' -]*\p{L}$", RegexOptions.CultureInvariant)]
    private static partial Regex DeclaredName();

    private sealed record AuditQuery(string? Source, string? Outcome, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc,
        int Offset, int Limit, string? Snapshot, string? ArchiveId);

    private static bool TryRead(IQueryCollection fields, out AuditQuery query)
    {
        query = null!;
        if (fields.Any(field => !Fields.Contains(field.Key) || field.Value.Count != 1 || string.IsNullOrEmpty(field.Value[0])))
            return false;
        string? Get(string field) => fields.TryGetValue(field, out var values) ? values[0] : null;
        var source = Get("source");
        var outcome = Get("outcome");
        var snapshot = Get("snapshot");
        var archiveId = Get("archiveId");
        if (source is not (null or "remote-read" or "catalog" or "editorial")
            || outcome is not (null or "succeeded" or "rejected" or "failed" or "pending" or "published" or "retired" or "draft" or "reviewed"
                or "Current" or "Affected" or "Indeterminate" or "held")
            || !TryUtc(Get("fromUtc"), out var from) || !TryUtc(Get("toUtc"), out var to) || from >= to
            || !TryNumber(Get("offset"), 0, 0, 100_000, out var offset) || !TryNumber(Get("limit"), 25, 1, 50, out var limit)
            || offset > 0 && snapshot is null || snapshot is not null && !IsDigest(snapshot)
            || archiveId is not null && (source != "remote-read" || !IsDigest(archiveId)))
            return false;
        query = new(source, outcome, from, to, offset, limit, snapshot, archiveId);
        return true;
    }

    private static bool TryUtc(string? value, out DateTimeOffset? utc)
    {
        utc = null;
        if (value is null) return true;
        if (value.Length is < 20 or > 35 || !(value.EndsWith('Z') || value.EndsWith("+00:00", StringComparison.Ordinal))
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) || parsed.Offset != TimeSpan.Zero)
            return false;
        utc = parsed;
        return true;
    }

    private static bool TryNumber(string? value, int defaultValue, int min, int max, out int result)
    {
        result = defaultValue;
        return value is null || int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= min && result <= max;
    }

    private static bool IsDigest(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
