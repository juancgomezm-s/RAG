using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;

namespace Rag.Web;

internal sealed record UpkeepStartInput(string? Task);
internal sealed record UpkeepCancelInput(Guid Job);
internal sealed record UpkeepJobView(Guid Id, string Task, string State, DateTimeOffset StartedUtc, DateTimeOffset? FinishedUtc,
    LibraryUpkeepProgress? Progress, string? Message, IReadOnlyList<LibraryCheckFinding>? Findings);

/// <summary>
/// Un trabajo de mantenimiento a la vez, de fondo y cancelable. Su resultado vive en la memoria del proceso: ninguno deja nada a
/// medias que haya que reanudar, así que tras un reinicio basta con volver a pedirlo.
/// </summary>
internal sealed class UpkeepJobs(LocalWorkbench workbench)
{
    public const string Measure = "medir", Check = "comprobar", Rebuild = "reconstruir-vectores";
    private readonly Lock _gate = new();
    private readonly Dictionary<string, UpkeepJobView> _last = new(StringComparer.Ordinal);
    private UpkeepJobView? _running;
    private CancellationTokenSource? _stop;

    public StorageMeasure? Space { get; private set; }

    public (UpkeepJobView? Running, List<UpkeepJobView> Last) View() { lock (_gate) return (_running, [.. _last.Values.OrderByDescending(x => x.FinishedUtc)]); }

    public UpkeepJobView? Start(string task)
    {
        lock (_gate)
        {
            if (_running is not null) return null;
            var stop = _stop = new();
            var job = _running = new(Guid.NewGuid(), task, "Running", DateTimeOffset.UtcNow, null, null, null, null);
            _ = Task.Run(() => Run(job, stop));
            return job;
        }
    }

    public bool Cancel(Guid id)
    {
        lock (_gate)
        {
            if (_running?.Id != id) return false;
            _stop!.Cancel();
            _running = _running with { State = "Stopping" };
            return true;
        }
    }

    private void Run(UpkeepJobView job, CancellationTokenSource stop)
    {
        void Progress(LibraryUpkeepProgress progress) { lock (_gate) if (_running?.Id == job.Id) _running = _running with { Progress = progress }; }
        UpkeepJobView done;
        try
        {
            IReadOnlyList<LibraryCheckFinding>? findings = null; string message;
            switch (job.Task)
            {
                case Measure:
                    Space = workbench.MeasureStorage(Progress, stop.Token);
                    message = "Espacio medido.";
                    break;
                case Check:
                    findings = workbench.CheckLibrary(Progress, stop.Token);
                    var wrong = findings.Count(x => !x.Ok);
                    message = wrong == 0 ? "Todo lo comprobado está bien." : wrong == 1 ? "Una parte tiene un problema." : $"{wrong} partes tienen un problema.";
                    break;
                default:
                    Progress(new("vectores", 0, 0));
                    workbench.RebuildVectorCopy(stop.Token);
                    message = "Copia de vectores reconstruida.";
                    break;
            }
            done = job with { State = "Done", FinishedUtc = DateTimeOffset.UtcNow, Message = message, Findings = findings };
        }
        catch (OperationCanceledException) { done = job with { State = "Cancelled", FinishedUtc = DateTimeOffset.UtcNow, Message = "Detenido antes de terminar." }; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or InvalidDataException or SqliteException)
        { done = job with { State = "Failed", FinishedUtc = DateTimeOffset.UtcNow, Message = ex.Message }; }
        catch (Exception)
        { done = job with { State = "Failed", FinishedUtc = DateTimeOffset.UtcNow, Message = "Error inesperado durante el trabajo." }; }
        lock (_gate) { _last[job.Task] = done; _running = null; _stop = null; }
        stop.Dispose();
    }
}

// Bloque 6: panel de uso y mantenimiento. Solo administración; ninguna de estas rutas cambia documentos, permisos ni publicaciones.
internal static class UpkeepEndpoints
{
    public static void Map(WebApplication app, ProductContext ctx)
    {
        var workbench = ctx.Workbench;
        var jobs = new UpkeepJobs(workbench);
        bool SameOrigin(HttpContext http) => http.Request.Headers.Origin.ToString() == "http://" + ctx.Authority;
        static IResult Refuse(int status, string error) => Results.Json(new { error }, statusCode: status);

        app.MapGet("/api/upkeep", (HttpContext http) =>
        {
            if (!ctx.IsAdmin(http)) return Refuse(StatusCodes.Status403Forbidden, "Solo un administrador ve el uso y el mantenimiento.");
            var (running, last) = jobs.View();
            using var process = Process.GetCurrentProcess();
            var space = jobs.Space;
            var state = ctx.Settings.StateDirectory;
            // La copia de vectores se deduce del índice y el respaldo no la lleva.
            var backed = space?.State.Where(x => x.Part != "vectores").ToList();
            return Results.Ok(new
            {
                library = workbench.ProductLibrary(),
                space,
                disks = new { state = workbench.StateDisk(), documents = workbench.DocumentsDisk() },
                folders = new { state, documents = workbench.DocumentsFolder },
                memory = new
                {
                    processBytes = process.PrivateMemorySize64, vectorBytes = LibraryVectorMemory.UsedBytes, vectorLimitMiB = LibraryVectorMemory.LimitMebibytes,
                    vectorOrigin = ctx.Settings.Origins.GetValueOrDefault("resources", "defecto"), vectorCopy = workbench.HasVectorCopy
                },
                publishing = workbench.PublishJobView(),
                uploads = JsonSerializer.SerializeToElement(workbench.ProductUploads(RequestIdentity.Author(http), everyone: true), Wire.Json).GetProperty("uploads"),
                backup = new
                {
                    bytes = backed?.Sum(x => x.Bytes), files = backed?.Sum(x => x.Files), maximumFiles = LocalWorkspaceBackup.MaxFiles,
                    screenLimitBytes = WorkspaceBackupEndpoints.ContentLimit, commands = Commands(state)
                },
                running, last
            });
        });

        app.MapPost("/api/upkeep/start", async (HttpContext http) =>
        {
            var (input, problem) = await Read<UpkeepStartInput>(http);
            if (problem is not null) return problem;
            if (input!.Task is not (UpkeepJobs.Measure or UpkeepJobs.Check or UpkeepJobs.Rebuild))
                return Refuse(StatusCodes.Status400BadRequest, "Trabajo desconocido.");
            if (!workbench.HasLibrary) return Refuse(StatusCodes.Status409Conflict, "Esta instalación no tiene una biblioteca.");
            if (input.Task == UpkeepJobs.Rebuild && !workbench.HasVectorCopy)
                return Refuse(StatusCodes.Status409Conflict, "Esta biblioteca usa el almacenamiento anterior y no tiene copia de vectores.");
            return jobs.Start(input.Task) is { } job ? Results.Ok(job)
                : Results.Json(new { error = "Ya hay un trabajo de mantenimiento en curso.", code = "busy" }, statusCode: StatusCodes.Status429TooManyRequests);
        });
        app.MapPost("/api/upkeep/cancel", async (HttpContext http) =>
        {
            var (input, problem) = await Read<UpkeepCancelInput>(http);
            if (problem is not null) return problem;
            return jobs.Cancel(input!.Job) ? Results.Ok(new { stopping = true }) : Refuse(StatusCodes.Status409Conflict, "Ese trabajo ya no está en curso.");
        });

        async Task<(T? Input, IResult? Problem)> Read<T>(HttpContext http) where T : class
        {
            if (!SameOrigin(http)) return (null, Results.StatusCode(StatusCodes.Status403Forbidden));
            if (!ctx.IsAdmin(http)) return (null, Refuse(StatusCodes.Status403Forbidden, "Solo un administrador hace mantenimiento."));
            if (!http.Request.HasJsonContentType()) return (null, Results.StatusCode(StatusCodes.Status415UnsupportedMediaType));
            try
            {
                var input = await http.Request.ReadFromJsonAsync<T>(Wire.Json, http.RequestAborted);
                return input is null ? (null, Refuse(StatusCodes.Status400BadRequest, "Falta la solicitud.")) : (input, null);
            }
            catch (JsonException) { return (null, Refuse(StatusCodes.Status400BadRequest, "La solicitud tiene campos desconocidos o inválidos.")); }
        }
    }

    /// <summary>Órdenes para respaldar y comprobar con el programa detenido, con las rutas de esta instalación.</summary>
    private static object Commands(string state)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
        const string package = "RUTA-DEL-PAQUETE.zip";
        return new
        {
            create = $"dotnet Rag.Cli.dll backup create --state {Quote(state)} --output {Quote(package)} --offline-confirmed true",
            verify = $"dotnet Rag.Cli.dll backup verify --package {Quote(package)}"
        };
    }
}
