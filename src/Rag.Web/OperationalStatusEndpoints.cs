using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Rag.Core;
using Rag.RemoteData.Admin;

namespace Rag.Web;

internal sealed record OperationalStatusMetric(string Name, long? Value, string Unit);
internal sealed record OperationalStatusCheck(string Id, string Label, string Status, string Code,
    string Summary, IReadOnlyList<OperationalStatusMetric> Metrics, string? ActionHref = null);
internal sealed record OperationalStatusResponse(DateTimeOffset ObservedUtc, string Scope, string Status,
    long? WorkspaceRevision, IReadOnlyList<OperationalStatusCheck> Checks, IReadOnlyList<string> Limitations);

/// <summary>Read-only local operational summary. It intentionally does not probe configured external dependencies.</summary>
internal static class OperationalStatusEndpoints
{
    private const int QueueDetailLimit = 20_000;
    private const string CountUnit = "count";
    private const string DocumentsHref = "#mantenimientos?tipo=documentos";
    private const string AuditHref = "#mantenimientos?tipo=auditoria";
    private static readonly string[] Limitations =
    [
        "Los estados de cola son registros persistidos; En curso no acredita que haya un proceso activo.",
        "La publicación y accesibilidad mostradas son metadatos locales; no se abrieron fuentes ni se probaron índices o modelos.",
        "Las lecturas entre almacenes son independientes y no forman una instantánea transaccional.",
        "local_ok solo indica que no se observaron incidencias locales; no acredita un RAG listo ni aceptación empresarial.",
        "Las dependencias externas no se comprobaron: no hubo sondeos, conexiones ni inferencia."
    ];

    private sealed record QueueCounts(long Total, long Pending, long InProgress, long Blocked,
        long Resolved, long Partial, long Failed, long CancelledOrObsolete)
    {
        public bool HasAttention => Blocked > 0 || Failed > 0;
    }

    private sealed record WorkspaceObservation(long Revision, long SnapshotCount, long SourceCount,
        long EvidenceCount, QueueCounts? Queue, int TaskCount,
        IReadOnlyDictionary<string, LibraryObservation> Libraries);

    private sealed record LibraryObservation(bool Published, long PublishedDocuments, long AccessibleDocuments,
        long PendingRemaining, bool Blocked, bool HasStoredIndex);

    internal static void Map(WebApplication app, string stateDirectory, string? selectedLibraryId)
    {
        app.MapGet("/api/operations-status", (HttpContext context) =>
        {
            var request = context.Request;
            if (!HttpMethods.IsGet(request.Method)) return Results.StatusCode(StatusCodes.Status405MethodNotAllowed);
            if (request.Query.Count != 0 || request.ContentLength is > 0
                || request.Headers.ContainsKey("Transfer-Encoding")
                || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
                return Results.BadRequest(new { error = "La consulta de estado no admite parámetros ni cuerpo." });

            var cancellationToken = context.RequestAborted;
            var response = Observe(stateDirectory, selectedLibraryId, cancellationToken);
            return Results.Ok(response);
        });
    }

    private static OperationalStatusResponse Observe(string stateDirectory, string? selectedLibraryId,
        CancellationToken cancellationToken)
    {
        WorkspaceObservation? workspace = null;
        OperationalStatusCheck workspaceCheck;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var store = WorkspaceStore.OpenReadOnly(stateDirectory);
            workspace = store.Read(state =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tasks = state.Tasks ?? throw new InvalidDataException("Workspace tasks missing.");
                var libraries = new Dictionary<string, LibraryObservation>(StringComparer.Ordinal);
                if (state.DocumentLibraries is not null)
                    foreach (var (id, item) in state.DocumentLibraries)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (item is not null) libraries[id] = SummarizeLibrary(item);
                    }
                var queue = tasks.Count <= QueueDetailLimit ? CountQueue(tasks.Values, cancellationToken) : null;
                cancellationToken.ThrowIfCancellationRequested();
                return new WorkspaceObservation(state.Revision, state.Snapshots.Count, state.Latest.Count,
                    state.Evidence.Count, queue, tasks.Count, libraries);
            });
            cancellationToken.ThrowIfCancellationRequested();
            workspaceCheck = new("workspace", "Espacio local", "ok", "workspace_readable",
                "El estado local existente se leyó y validó sin inicializarlo.",
                [Metric("Revisión", workspace.Revision), Metric("Fuentes", workspace.SourceCount),
                 Metric("Instantáneas", workspace.SnapshotCount), Metric("Evidencias", workspace.EvidenceCount),
                 Metric("Bibliotecas registradas", workspace.Libraries.Count)]);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (IsLocalReadFailure(ex))
        {
            workspaceCheck = new("workspace", "Espacio local", "unavailable", "workspace_unavailable",
                "No se pudo leer o validar el estado local existente.", []);
        }

        var queueCheck = workspace is null
            ? new OperationalStatusCheck("queue", "Cola", "not_checked", "queue_workspace_unavailable",
                "El detalle de la cola requiere un espacio local legible.", [])
            : SummarizeQueue(workspace);
        var publicationCheck = workspace is null
            ? new OperationalStatusCheck("publication", "Publicación", "not_checked", "publication_workspace_unavailable",
                "La publicación requiere un espacio local legible.", [])
            : SummarizePublication(workspace.Libraries, selectedLibraryId);

        cancellationToken.ThrowIfCancellationRequested();
        var auditCheck = ReadAudit(stateDirectory, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var externalCheck = new OperationalStatusCheck("external", "Dependencias externas", "not_checked",
            "external_not_checked", "No se sondearon bases de datos, red, modelos, GPU ni servicios.", []);

        var checks = new[] { workspaceCheck, queueCheck, publicationCheck, auditCheck, externalCheck };
        var status = workspaceCheck.Status == "unavailable" ? "unavailable"
            : checks.Any(check => check.Id != "external" && (check.Status is "attention" or "unavailable"))
                ? "attention" : "local_ok";
        return new(DateTimeOffset.UtcNow, "personal-local", status, workspace?.Revision,
            checks, Limitations);
    }

    private static QueueCounts CountQueue(IEnumerable<WorkItem> tasks, CancellationToken cancellationToken)
    {
        long total = 0, pending = 0, inProgress = 0, blocked = 0, resolved = 0, partial = 0, failed = 0, cancelledOrObsolete = 0;
        foreach (var task in tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            total++;
            switch (task.State)
            {
                case WorkState.Pendiente: pending++; break;
                case WorkState.EnCurso: inProgress++; break;
                case WorkState.Bloqueada: blocked++; break;
                case WorkState.Resuelta: resolved++; break;
                case WorkState.Parcial: partial++; break;
                case WorkState.Fallida: failed++; break;
                case WorkState.Cancelada:
                case WorkState.Obsoleta: cancelledOrObsolete++; break;
            }
        }
        return new(total, pending, inProgress, blocked, resolved, partial, failed, cancelledOrObsolete);
    }

    private static OperationalStatusCheck SummarizeQueue(WorkspaceObservation workspace)
    {
        if (workspace.TaskCount > QueueDetailLimit)
            return new("queue", "Cola", "not_checked", "queue_detail_limit",
                "Se omitió el desglose porque hay más de 20 000 tareas; no se presenta un subtotal como total.",
                [Metric("Tareas persistidas", workspace.TaskCount)]);

        var counts = workspace.Queue ?? new QueueCounts(0, 0, 0, 0, 0, 0, 0, 0);
        var status = counts.HasAttention ? "attention" : "ok";
        return new("queue", "Cola", status, counts.HasAttention ? "queue_attention" : "queue_persisted_counts",
            counts.HasAttention
                ? "Hay tareas bloqueadas o fallidas en el estado persistido; esto no demuestra actividad de ejecución."
                : "Conteos de estados persistidos; En curso no demuestra que haya un proceso activo.",
            [Metric("Tareas persistidas", counts.Total), Metric("Pendientes", counts.Pending),
             Metric("En curso", counts.InProgress), Metric("Bloqueadas", counts.Blocked),
             Metric("Resueltas", counts.Resolved), Metric("Parciales", counts.Partial),
             Metric("Fallidas", counts.Failed), Metric("Canceladas u obsoletas", counts.CancelledOrObsolete)]);
    }

    private static LibraryObservation SummarizeLibrary(DocumentLibraryState library)
    {
        var published = library.Published;
        var publishedDocuments = published?.Manifest.Documents.Count ?? 0;
        var accessible = published?.Manifest.Completed.Count(item => IsAccessible(library, item.Document)) ?? 0;
        var pendingRemaining = library.Pending is { } pending
            ? Math.Max(0, pending.Documents.Count - pending.Completed.Count) : 0;
        return new(published is not null, publishedDocuments, accessible, pendingRemaining,
            library.Blocked is not null, published?.Index is not null || published?.IndexFile is not null);
    }

    private static bool IsAccessible(DocumentLibraryState library, LibraryDocument document)
    {
        if (library.Revoked.Contains(document.ResourceId, StringComparer.Ordinal)) return false;
        if (library.Maintenance is not { } maintenance) return true;
        return maintenance.Active && maintenance.Documents.TryGetValue(document.ResourceId, out var route)
            && route.Path == document.Path && !route.Retired;
    }

    private static OperationalStatusCheck SummarizePublication(
        IReadOnlyDictionary<string, LibraryObservation> libraries, string? selectedLibraryId)
    {
        if (selectedLibraryId is null)
            return new("publication", "Publicación", "not_checked", "publication_not_configured",
                "El host no tiene una biblioteca documental seleccionada para esta sesión.", []);
        if (!libraries.TryGetValue(selectedLibraryId, out var selected))
            return new("publication", "Publicación", "attention", "publication_not_registered",
                "La biblioteca seleccionada por el host no aparece registrada en el estado local.",
                [Metric("Bibliotecas registradas", libraries.Count)]);

        var published = selected.Published ? 1 : 0;
        var documents = selected.PublishedDocuments;
        var accessible = selected.AccessibleDocuments;
        var pending = selected.PendingRemaining;
        var blocked = selected.Blocked ? 1 : 0;
        var indexes = selected.HasStoredIndex ? 1 : 0;
        var attention = blocked > 0 || pending > 0 || published == 0;
        return new("publication", "Publicación", attention ? "attention" : "ok",
            attention ? "publication_attention" : "publication_metadata_read",
            "Se leyeron metadatos de publicación y acceso; no se abrieron carpetas fuente ni se probó un índice o modelo.",
            [Metric("Biblioteca seleccionada", 1), Metric("Con publicación persistida", published),
             Metric("Documentos publicados", documents), Metric("Accesibles por metadatos", accessible),
             Metric("Pendientes de publicación", pending), Metric("Bloqueadas", blocked),
             Metric("Con índice persistido", indexes)], attention ? DocumentsHref : null);
    }

    private static OperationalStatusCheck ReadAudit(string stateDirectory, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var recovery = RemoteReadAuditArchiveStore.RecoveryStatus(stateDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            if (recovery.Required)
                return new("audit", "Auditoría", "attention", "audit_recovery_required",
                    "Hay una transacción física de archivo de auditoría pendiente de revisión; no se modificó.", [], AuditHref);
            if (recovery.LegacyPending)
                return new("audit", "Auditoría", "attention", "audit_legacy_pending",
                    "Hay un marcador físico pendiente en la auditoría; no se completó ni eliminó.", [], AuditHref);

            var records = RemoteReadAuditJournal.Read(stateDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            long pending = 0;
            foreach (var item in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.Status == "pending") pending++;
            }
            var attention = pending > 0;
            return new("audit", "Auditoría", attention ? "attention" : "ok",
                attention ? "audit_logical_pending" : "audit_readable",
                attention
                    ? "Se encontraron intentos lógicos pendientes; su estado no demuestra que haya una lectura activa."
                    : "El diario local se leyó; no se archivó ni recuperó información.",
                [Metric("Intentos persistidos", records.Count), Metric("Pendientes lógicos", pending),
                 Metric("Terminados", records.Count - pending)], attention ? AuditHref : null);
        }
        catch (OperationCanceledException) { throw; }
        catch (RemoteReadAuditUnresolvedStageException)
        {
            return new("audit", "Auditoría", "attention", "audit_legacy_pending",
                "Hay un marcador físico pendiente en la auditoría; no se completó ni eliminó.", [], AuditHref);
        }
        catch (RemoteReadAuditArchiveUnresolvedException)
        {
            return new("audit", "Auditoría", "attention", "audit_recovery_required",
                "Hay una transacción física de archivo de auditoría pendiente de revisión; no se modificó.", [], AuditHref);
        }
        catch (Exception ex) when (IsLocalReadFailure(ex))
        {
            return new("audit", "Auditoría", "unavailable", "audit_unavailable",
                "El diario local no se pudo consultar o validar; se conservaron sus archivos.", [], AuditHref);
        }
    }

    private static bool IsLocalReadFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or JsonException or InvalidOperationException or ArgumentException or NullReferenceException
        or FormatException or OverflowException or NotSupportedException;

    private static OperationalStatusMetric Metric(string name, long value) => new(name, value, CountUnit);
}
