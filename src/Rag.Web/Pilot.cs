using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

// F6: piloto interno.
// F6-H2 SEG-023: matriz de almacenes con propietario, acceso, borrado, restauración, retención y lo que permanece. La retención la
//               fija una política acordada (retention-policy.json); sin ella se muestra «sin política acordada» y no se borra nada.
// F6-H3 OPE-021: salud, versiones, dependencias y trabajos bloqueados con responsable y recuperación; nunca instala ni actualiza.
//       NFR-002: RPO, duración de restauración, latencia y capacidad medidos con su muestra; un objetivo sin acordar o sin medir queda
//                pendiente, no aprobado. Los valores los acuerda Juan: el servidor no inventa objetivos.
//       EVA-011: puerta de promoción. Una fuga o mezcla de sesiones observada, o una incertidumbre sin resolver, la bloquean. El
//                mejor resultado posible es «sin bloqueos observados»; aceptar el piloto es una decisión humana aparte.
//       UX-043: recorridos por rol (teclado, pantalla reducida, errores y cancelación) registrados como evidencia de la puerta.
internal sealed record PilotObjectives(int? RpoMinutes, int? RtoMinutes, int? QueryP95Ms, int? MaxStateMegabytes, string Owner, string Users,
    string? BackupDirectory, string AgreedBy, string RecordedBy, DateTimeOffset RecordedUtc);
internal sealed record PilotObjectivesInput(int? RpoMinutes = null, int? RtoMinutes = null, int? QueryP95Ms = null, int? MaxStateMegabytes = null,
    string? Owner = null, string? Users = null, string? BackupDirectory = null, string? AgreedBy = null);
internal sealed record PilotIncident(string Id, string Kind, string Description, string ReportedBy, DateTimeOffset ReportedUtc, string State,
    string? Resolution, string? ClosedBy, DateTimeOffset? ClosedUtc);
internal sealed record PilotIncidentInput(string? Kind = null, string? Description = null, string? Resolution = null);
internal sealed record PilotWalkthrough(string Id, string Role, string Page, bool Keyboard, bool SmallScreen, bool ErrorsAndCancel, string? Notes,
    string RecordedBy, DateTimeOffset RecordedUtc);
internal sealed record PilotWalkthroughInput(string? Role = null, string? Page = null, bool? Keyboard = null, bool? SmallScreen = null,
    bool? ErrorsAndCancel = null, string? Notes = null);
internal sealed class PilotState
{
    public int Format { get; set; } = 1;
    public PilotObjectives? Objectives { get; set; }
    public List<PilotIncident> Incidents { get; set; } = [];
    public List<PilotWalkthrough> Walkthroughs { get; set; } = [];
}
internal sealed record RetentionRule(int Days, string AgreedBy);
internal sealed class RetentionPolicyFile
{
    public int Format { get; set; } = 1;
    public Dictionary<string, RetentionRule> Stores { get; set; } = [];
}

internal sealed class PilotService(string state, LocalWorkbench workbench, ActivityJournal? journal, string? policyPath)
{
    public static readonly string[] IncidentKinds = ["fuga", "mezcla-sesiones", "otro"];
    public static readonly string[] Roles = ["lector", "administrador"];
    public static readonly string[] QueryRoutes = ["/api/search", "/api/sessions/{id}/ask", "/api/agents/{id}/ask", "/api/experiences/{id}/ask"];
    private readonly JsonStateFile<PilotState> _file = new(state, "pilot.json");

    private static string Version() => typeof(PilotService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(PilotService).Assembly.GetName().Version?.ToString() ?? "desconocida";

    private static (int Files, long Bytes) Measure(string path)
    {
        if (File.Exists(path)) return (1, new FileInfo(path).Length);
        if (!Directory.Exists(path)) return (0, 0);
        var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        return (files.Count, files.Sum(f => f.Length));
    }

    private PilotObjectives? Objectives() => _file.Read(s => s.Objectives);

    public object ReadObjectives() => _file.Read(s => new
    {
        objectives = s.Objectives,
        notice = s.Objectives is null ? "Sin objetivos acordados: RPO, RTO, latencia, capacidad, usuarios y responsable quedan pendientes." : null
    });

    /// <summary>Registra objetivos acordados por una persona. Un valor vacío queda pendiente; el servidor no propone cifras.</summary>
    public object SetObjectives(PilotObjectivesInput input, string actor)
    {
        static bool Range(int? v, int max) => v is null or >= 1 && (v ?? 0) <= max;
        if (!Range(input.RpoMinutes, 525600) || !Range(input.RtoMinutes, 525600) || !Range(input.QueryP95Ms, 600000) || !Range(input.MaxStateMegabytes, 10485760))
            throw new StudioException(400, "Los objetivos deben ser enteros positivos dentro de rango, o quedar vacíos.", code: "range");
        if (!StudioHttp.PlainText(input.Owner, 1, 120) || !StudioHttp.PlainText(input.AgreedBy, 1, 120) || !StudioHttp.PlainText(input.Users, 1, 500))
            throw new StudioException(400, "Indica responsable de operación, usuarios del piloto y quién acordó los objetivos.", code: "required");
        if (input.BackupDirectory is { Length: > 0 } dir && (!Path.IsPathFullyQualified(dir) || !Directory.Exists(dir)))
            throw new StudioException(400, "La carpeta de respaldos debe ser una ruta absoluta existente.", code: "backup");
        var value = new PilotObjectives(input.RpoMinutes, input.RtoMinutes, input.QueryP95Ms, input.MaxStateMegabytes, input.Owner!.Trim(), input.Users!.Trim(),
            input.BackupDirectory is { Length: > 0 } d ? Path.GetFullPath(d) : null, input.AgreedBy!.Trim(), actor, DateTimeOffset.UtcNow);
        _file.Use(s => { s.Objectives = value; return (true, true); });
        return new { objectives = value, notice = "Objetivos registrados. Se evalúan contra mediciones; los vacíos quedan pendientes." };
    }

    private sealed record Component(string Name, string State, string Detail, string Owner, string Recovery);

    public object Status()
    {
        var objectives = Objectives();
        var owner = objectives?.Owner ?? "sin responsable asignado";
        var components = new List<Component>();
        try
        {
            var report = new Workspace(state).Report();
            components.Add(new("estado", "correcto", $"Almacenamiento legible (revisión {report.Revision}).", owner, "—"));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or InvalidOperationException or UnauthorizedAccessException)
        { components.Add(new("estado", "ausente", "El almacenamiento no se pudo leer: " + ex.Message, owner, "Restaurar desde el último respaldo contrastado.")); }

        var library = workbench.LibraryId;
        DocumentLibraryStatus? libraryStatus = null;
        if (library is not null)
        {
            libraryStatus = new Workspace(state).GetDocumentLibraryAdministration(library)?.Library;
            components.Add(libraryStatus is null ? new("biblioteca", "ausente", $"La biblioteca {library} no tiene publicación.", owner, "Sincronizar la biblioteca desde su fuente.")
                : libraryStatus.Blocked is { } reason ? new("biblioteca", "bloqueado", $"La sincronización de {library} está bloqueada: {reason}", owner, "Resolver la causa en Mantenimientos y reintentar.")
                : new("biblioteca", "correcto", $"{library}: {libraryStatus.PublishedDocuments} documentos publicados, {libraryStatus.AccessibleDocuments} accesibles.", owner, "—"));
        }
        var embeddings = workbench.EmbeddingsConfiguration; var published = workbench.PublishedSpace;
        components.Add(embeddings is null
            ? new("embeddings", published is null ? "correcto" : "ausente", published is null ? "Sin embeddings: búsqueda por palabras." : $"La publicación usa {published.Model} y no hay embeddings configurados.", owner, "Configurar el perfil en Mantenimientos → Inferencia; no se instala nada automáticamente.")
            : published is not null && !embeddings.ResolvesExecutionAtUse && embeddings.Space != published
                ? new("embeddings", "incompatible", $"Configurado {embeddings.Space.Model}; la publicación usa {published.Model} ({published.Revision}).", owner, "Reindexar con el perfil vigente o volver al perfil de la publicación.")
                : new("embeddings", "correcto", $"{embeddings.Space.Model} ({embeddings.Status.Provider}); última adquisición: {embeddings.Status.LastAcquisition}.", owner, "—"));
        var generation = workbench.GenerationConfiguration;
        components.Add(new("generacion", "correcto", generation is null ? "Sin generación: respuestas extractivas." : $"{generation.Status.Model} ({generation.Status.Provider}).", owner, "—"));
        components.Add(journal is null
            ? new("diario-actividad", "ausente", "El diario de actividad está apagado: no hay latencias medidas.", owner, "Arrancar la Web con --activity-journal true.")
            : new("diario-actividad", "correcto", $"Activo con retención de {journal.RetentionDays} días.", owner, "—"));
        components.Add(objectives?.BackupDirectory is not { } backups
            ? new("respaldos", "ausente", "Sin carpeta de respaldos declarada: el RPO no se puede medir.", owner, "Declararla en los objetivos y crear respaldos con «rag pilot backup».")
            : Directory.Exists(backups) ? new("respaldos", "correcto", "Carpeta de respaldos: " + backups, owner, "—")
            : new("respaldos", "ausente", "La carpeta de respaldos declarada no existe: " + backups, owner, "Restablecer la carpeta o declarar otra."));

        List<object> blocked = [];
        try
        {
            blocked = new Workspace(state).Tasks().Where(t => t.EffectiveState is WorkState.Bloqueada or WorkState.Fallida)
                .Take(20).Select(t => (object)new { id = t.Task.Id, state = t.EffectiveState.ToString(), blockers = t.Blockers }).ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or InvalidOperationException) { }

        return new
        {
            versions = new
            {
                application = Version(), runtime = RuntimeInformation.FrameworkDescription, os = RuntimeInformation.OSDescription,
                publication = libraryStatus?.PublishedId, embeddings = embeddings?.Space.Model, generation = generation?.Status.Model
            },
            components, blockedJobs = blocked, owner,
            notice = "El servidor muestra versiones y dependencias; no instala ni actualiza nada por sí mismo."
        };
    }

    private sealed record Measurement(string Name, string Unit, double? Objective, double? Measured, int Sample, string Outcome, string Detail);

    private static string Evaluate(double? objective, double? measured, bool lowerIsBetter = true) =>
        objective is null ? "pendiente: sin objetivo acordado" : measured is null ? "pendiente: sin medición"
        : (lowerIsBetter ? measured <= objective : measured >= objective) ? "cumple" : "no cumple";

    private static double? Percentile(List<long> sorted, double p) => sorted.Count == 0 ? null : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];

    public object Measurements()
    {
        var rows = MeasurementRows(out var o);
        return new
        {
            measured = DateTimeOffset.UtcNow, objectives = o, rows,
            notice = "Un objetivo sin acordar o sin medición queda pendiente, no aprobado. Las mediciones son de este equipo y su carga real."
        };
    }

    private List<Measurement> MeasurementRows(out PilotObjectives? objectives)
    {
        var o = objectives = Objectives();
        var rows = new List<Measurement>();
        var (backups, restores) = o?.BackupDirectory is { } dir ? PilotContinuity.Scan(dir) : ([], []);
        var last = backups.FirstOrDefault();
        double? rpo = last is null ? null : Math.Round((DateTimeOffset.UtcNow - last.CreatedUtc).TotalMinutes, 1);
        rows.Add(new("rpo", "minutos", o?.RpoMinutes, rpo, backups.Count, Evaluate(o?.RpoMinutes, rpo),
            last is null ? o?.BackupDirectory is null ? "Sin carpeta de respaldos declarada." : "No hay respaldos de piloto en la carpeta declarada." : $"Antigüedad del último respaldo ({last.CreatedUtc:O}); es la pérdida máxima si fallara ahora."));
        var restore = restores.FirstOrDefault(r => r.Accepted);
        double? rto = restore is null ? null : Math.Round(restore.DurationMs / 60000.0, 2);
        rows.Add(new("restauracion", "minutos", o?.RtoMinutes, rto, restores.Count, Evaluate(o?.RtoMinutes, rto),
            restore is null ? "No hay un contraste de restauración aceptado." : $"Último contraste aceptado ({restore.StartedUtc:O}). Mide restaurar y contrastar; no incluye reponer modelos ni avisar a usuarios."));
        var latencies = journal?.Durations(QueryRoutes, DateTimeOffset.UtcNow.AddDays(-7)).Order().ToList() ?? [];
        var p95 = Percentile(latencies, 0.95);
        rows.Add(new("latencia-consulta-p95", "ms", o?.QueryP95Ms, p95, latencies.Count, Evaluate(o?.QueryP95Ms, p95),
            journal is null ? "Diario de actividad apagado." : latencies.Count == 0 ? "Sin consultas en los últimos 7 días."
            : $"p50 {Percentile(latencies, 0.5)} ms, p95 {p95} ms, p99 {Percentile(latencies, 0.99)} ms sobre {latencies.Count} consultas de 7 días{(latencies.Count < 30 ? "; muestra pequeña" : "")}."));
        var (files, bytes) = Measure(state);
        double megabytes = Math.Round(bytes / 1048576.0, 1);
        rows.Add(new("capacidad-estado", "MiB", o?.MaxStateMegabytes, megabytes, files, Evaluate(o?.MaxStateMegabytes, megabytes), $"{files} archivos en el almacenamiento."));
        return rows;
    }

    public object Incidents() => _file.Read(s => new { items = s.Incidents.OrderByDescending(i => i.ReportedUtc).ToList(), kinds = IncidentKinds });

    public object Report(PilotIncidentInput input, string actor)
    {
        if (!IncidentKinds.Contains(input.Kind)) throw new StudioException(400, "Tipo de incidente: fuga, mezcla-sesiones u otro.", code: "kind");
        if (!StudioHttp.PlainText(input.Description, 5, 1000)) throw new StudioException(400, "Describe lo observado (5-1000 caracteres).", code: "description");
        var incident = new PilotIncident(StudioHttp.NewId(), input.Kind!, input.Description!.Trim(), actor, DateTimeOffset.UtcNow, "abierto", null, null, null);
        _file.Use(s => { s.Incidents.Add(incident); return (true, true); });
        return new { incident, notice = incident.Kind is "fuga" or "mezcla-sesiones" ? "Incidente abierto: bloquea la promoción del piloto hasta cerrarlo con su resolución." : "Incidente abierto." };
    }

    public object Close(string id, PilotIncidentInput input, string actor) => _file.Use(s =>
    {
        var index = s.Incidents.FindIndex(i => i.Id == id);
        if (index < 0) throw new KeyNotFoundException("Incidente inexistente.");
        if (s.Incidents[index].State != "abierto") throw new StudioException(409, "El incidente ya está cerrado.", code: "closed");
        if (!StudioHttp.PlainText(input.Resolution, 5, 1000)) throw new StudioException(400, "Indica la resolución y cómo se verificó (5-1000 caracteres).", code: "resolution");
        s.Incidents[index] = s.Incidents[index] with { State = "cerrado", Resolution = input.Resolution!.Trim(), ClosedBy = actor, ClosedUtc = DateTimeOffset.UtcNow };
        return ((object)new { incident = s.Incidents[index] }, true);
    });

    public object Walkthroughs() => _file.Read(s => new { items = s.Walkthroughs.OrderByDescending(w => w.RecordedUtc).ToList(), roles = Roles });

    public object Record(PilotWalkthroughInput input, string actor)
    {
        if (!Roles.Contains(input.Role)) throw new StudioException(400, "Rol del recorrido: lector o administrador.", code: "role");
        if (input.Page is not { Length: >= 1 and <= 120 } page || !page.StartsWith('/') || page.Any(char.IsControl)) throw new StudioException(400, "Indica la página recorrida (ruta que empieza por /).", code: "page");
        if (input.Keyboard is null || input.SmallScreen is null || input.ErrorsAndCancel is null) throw new StudioException(400, "Indica el resultado de teclado, pantalla reducida y errores con cancelación.", code: "result");
        if (input.Notes is not null && !StudioHttp.PlainText(input.Notes, 0, 1000)) throw new StudioException(400, "Las notas admiten hasta 1000 caracteres.", code: "notes");
        var item = new PilotWalkthrough(StudioHttp.NewId(), input.Role!, page, input.Keyboard.Value, input.SmallScreen.Value, input.ErrorsAndCancel.Value, input.Notes?.Trim(), actor, DateTimeOffset.UtcNow);
        _file.Use(s => { s.Walkthroughs.Add(item); return (true, true); });
        return new { walkthrough = item };
    }

    /// <summary>Conversaciones con dueño vacío o identificador repetido: indicios de mezcla de sesiones.</summary>
    private static (int Sessions, List<string> Problems) SessionIntegrity(string directory)
    {
        var path = Path.Combine(directory, "query-sessions.json");
        if (!File.Exists(path)) return (0, []);
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var sessions = document.RootElement.GetProperty("sessions").EnumerateArray().ToList();
        var problems = new List<string>();
        var duplicated = sessions.GroupBy(s => s.GetProperty("id").GetString()).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        if (duplicated.Count > 0) problems.Add($"{duplicated.Count} identificadores de conversación repetidos.");
        var ownerless = sessions.Count(s => string.IsNullOrWhiteSpace(s.GetProperty("owner").GetString()));
        if (ownerless > 0) problems.Add($"{ownerless} conversaciones sin propietario.");
        return (sessions.Count, problems);
    }

    private sealed record GateItem(string Check, string Outcome, string Detail);

    public object Gate()
    {
        var items = new List<GateItem>();
        var (incidents, walkthroughs) = _file.Read(s => (s.Incidents.ToList(), s.Walkthroughs.ToList()));
        var open = incidents.Where(i => i.State == "abierto" && i.Kind is "fuga" or "mezcla-sesiones").ToList();
        items.Add(new("incidentes", open.Count > 0 ? "bloquea" : "correcto", open.Count > 0
            ? $"{open.Count} incidentes de fuga o mezcla de sesiones abiertos: {string.Join("; ", open.Select(i => i.Description))}" : "Sin fugas ni mezclas de sesiones abiertas."));
        var (count, problems) = SessionIntegrity(state);
        items.Add(new("sesiones", problems.Count > 0 ? "bloquea" : "correcto", problems.Count > 0 ? string.Join(" ", problems) : $"{count} conversaciones con propietario único."));
        foreach (var m in MeasurementRows(out _))
            items.Add(new("objetivo:" + m.Name, m.Outcome == "cumple" ? "correcto" : "bloquea", $"{m.Outcome}. {m.Detail}"));
        foreach (var role in Roles)
        {
            var done = walkthroughs.Where(w => w.Role == role).ToList();
            var complete = done.Any(w => w.Keyboard && w.SmallScreen && w.ErrorsAndCancel);
            items.Add(new("accesibilidad:" + role, complete ? "correcto" : "bloquea", done.Count == 0 ? "Sin recorridos registrados para este rol."
                : complete ? $"{done.Count} recorridos; al menos uno completo con teclado, pantalla reducida, errores y cancelación."
                : "Hay recorridos, pero ninguno completo con teclado, pantalla reducida, errores y cancelación."));
        }
        var blocking = items.Where(i => i.Outcome == "bloquea").ToList();
        return new
        {
            decision = blocking.Count > 0 ? "bloqueado" : "sin bloqueos observados", items,
            notice = blocking.Count > 0 ? "La promoción queda bloqueada hasta resolver cada punto. Una incertidumbre sin resolver bloquea igual que un fallo."
                : "No se observaron bloqueos. No equivale a aceptar el piloto: esa decisión es de quien lo patrocina."
        };
    }

    private sealed record Store(string Id, string Label, string Location, string Owner, string Access, string Deletion, string Restoration, string Remains,
        string Retention, int Files, long Bytes);

    public object Retention()
    {
        var policy = File.Exists(Path.Combine(state, "retention-policy.json"))
            ? JsonSerializer.Deserialize<RetentionPolicyFile>(File.ReadAllBytes(Path.Combine(state, "retention-policy.json")), Wire.Json) ?? new() : null;
        string Rule(string id, string? configured = null) => policy?.Stores.GetValueOrDefault(id) is { } r ? $"{r.Days} días (acordado por {r.AgreedBy})"
            : configured ?? "sin política acordada: no se borra nada automáticamente";
        Store Item(string id, string label, string location, string owner, string access, string deletion, string restoration, string remains, string? configured = null)
        {
            var (files, bytes) = Measure(location);
            return new(id, label, location, owner, access, deletion, restoration, remains, Rule(id, configured), files, bytes);
        }
        var objectives = Objectives();
        var roots = new Workspace(state).DocumentLibraries().Select(l => l.Id + ": " + (WorkspaceStore.OpenReadOnly(state).Read(s => s.DocumentLibraries?.GetValueOrDefault(l.Id)?.Root) ?? "?")).ToList();
        var policyCopies = policyPath is null ? [] : Directory.EnumerateFiles(Path.GetDirectoryName(policyPath)!, Path.GetFileName(policyPath) + ".anterior-*.json").ToList();
        var stores = new List<Store>
        {
            new("originales", "Documentos originales", roots.Count == 0 ? "(sin bibliotecas)" : string.Join("; ", roots), "Área dueña de cada fuente", "Fuera del RAG",
                "En la fuente, fuera del RAG", "En la fuente, fuera del RAG (no se respaldan)", "El RAG solo lee; retirar acceso no borra el original.", Rule("originales", "la decide el dueño de la fuente"), 0, 0),
            Item("derivados", "Índices, segmentos y publicaciones", Path.Combine(state, "workspace.json"), "Responsable de operación", "Según la política de acceso por espacio",
                "Retirar el documento (revocación) o sincronizar sin él", "Desde el respaldo del estado; se reaplican las revocaciones vigentes",
                "Las publicaciones anteriores y los respaldos conservan el texto hasta su propia retención."),
            Item("sesiones", "Conversaciones (incluye el contexto guardado)", Path.Combine(state, "query-sessions.json"), "Cada persona", "Su propietario y administración",
                "Retirar y después purgar", "Desde el respaldo del estado", "Las citas de documentos revocados se ocultan al leer; el texto sigue en el archivo y en respaldos hasta purgar."),
            new("memoria", "Memoria persistente", "(no existe)", "—", "—", "—", "—", "No hay memoria fuera de las conversaciones: ninguna consulta reutiliza turnos anteriores como contexto.", "no aplica", 0, 0),
            Item("registros", "Diario de actividad", Path.Combine(state, "activity"), "Responsable de operación", "Solo administración",
                "Automático al vencer la retención", "Desde el respaldo del estado", "Sin cuerpos, cabeceras ni consultas.", journal is null ? "diario apagado" : $"{journal.RetentionDays} días (--activity-retention-days)"),
            new("exportaciones", "Exportaciones de registros", "(no se guardan en el servidor)", "Quien las descarga", "Solo administración al exportar",
                "Las borra quien las descargó", "No aplica", "La copia descargada queda bajo custodia de quien la pidió.", Rule("exportaciones", "fuera del servidor"), 0, 0),
            Item("respaldos", "Respaldos de piloto", objectives?.BackupDirectory ?? "(sin carpeta declarada)", objectives?.Owner ?? "sin responsable asignado", "Quien administra el equipo",
                "Borrar la carpeta del respaldo (manual)", "Son el punto de retorno", "Contienen todo el estado de su fecha, incluidas conversaciones y documentos revocados después."),
            Item("estudio", "Agentes, experiencias, flujos, invitaciones y espacios", Path.Combine(state, "agents.json"), "Administración", "Administración",
                "Retirar o eliminar desde Agentes y experiencias", "Desde el respaldo del estado", "Las auditorías de borrado se conservan."),
            Item("espacios", "Almacenamiento de espacios declarados", Path.Combine(state, "spaces"), "Administración", "Administración",
                "Retirar el espacio no lo borra; borrarlo es manual", "Desde el respaldo del estado", "Se conserva tras retirar el espacio."),
            new("politica", "Política de acceso y sus copias", policyPath ?? "(sin identidad Windows)", "Administración", "Administración",
                "Editar desde Administración; las copias .anterior se borran a mano", "Desde la copia anterior o el respaldo de piloto",
                $"{policyCopies.Count} copias anteriores junto a la política.", Rule("politica"), policyCopies.Count, policyCopies.Sum(f => new FileInfo(f).Length))
        };
        return new
        {
            policy = policy is null ? "sin política de retención acordada" : "retention-policy.json", stores,
            notice = "Ningún borrado es total sin contar sus copias: respaldos, exportaciones descargadas y publicaciones anteriores conservan datos hasta su propia retención."
        };
    }
}

internal static class PilotEndpoints
{
    public static void Map(WebApplication app, PilotService pilot, ActivityJournal? journal, string authority, Func<HttpContext, bool> isAdmin)
    {
        IResult Forbidden() => Results.Json(new { error = "Solo administración opera el piloto." }, statusCode: 403);
        IResult Admin(HttpContext http, Func<object?> read) => isAdmin(http) ? StudioHttp.Get(read) : Forbidden();
        app.MapGet("/api/admin/pilot/status", (HttpContext http) => Admin(http, pilot.Status));
        app.MapGet("/api/admin/pilot/measurements", (HttpContext http) => Admin(http, pilot.Measurements));
        app.MapGet("/api/admin/pilot/gate", (HttpContext http) => Admin(http, pilot.Gate));
        app.MapGet("/api/admin/pilot/objectives", (HttpContext http) => Admin(http, pilot.ReadObjectives));
        app.MapPost("/api/admin/pilot/objectives", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<PilotObjectivesInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(pilot.SetObjectives(input, RequestIdentity.Author(http))) : Forbidden())));
        app.MapGet("/api/admin/pilot/incidents", (HttpContext http) => Admin(http, pilot.Incidents));
        app.MapPost("/api/admin/pilot/incidents", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<PilotIncidentInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(pilot.Report(input, RequestIdentity.Author(http))) : Forbidden())));
        app.MapPost("/api/admin/pilot/incidents/{id}/close", (string id, HttpContext http) => StudioHttp.Post<PilotIncidentInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(pilot.Close(id, input, RequestIdentity.Author(http))) : Forbidden()));
        app.MapGet("/api/admin/pilot/walkthroughs", (HttpContext http) => Admin(http, pilot.Walkthroughs));
        app.MapPost("/api/admin/pilot/walkthroughs", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<PilotWalkthroughInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(pilot.Record(input, RequestIdentity.Author(http))) : Forbidden())));
        app.MapGet("/api/admin/retention", (HttpContext http) => Admin(http, pilot.Retention));
        // SEG-019: exportación paginada (NDJSON o CSV) del diario redactado; solo administración, así que una cuenta revocada no la descarga.
        app.MapGet("/api/admin/activity/export", (HttpContext http, string? format, long? after, int? limit) =>
        {
            if (!isAdmin(http)) return Forbidden();
            if (journal is null) return Results.NotFound(new { error = "El diario de actividad está apagado (--activity-journal true)." });
            if (format is not (null or "ndjson" or "csv")) return Results.BadRequest(new { error = "Formato: ndjson o csv." });
            if (limit is not (null or (>= 1 and <= 1000))) return Results.BadRequest(new { error = "Límite de 1-1000 registros por página." });
            var (body, count, total, next) = journal.Export(format ?? "ndjson", after ?? 0, limit ?? 1000);
            http.Response.Headers["X-Activity-Count"] = count.ToString(CultureInfo.InvariantCulture);
            http.Response.Headers["X-Activity-Total"] = total.ToString(CultureInfo.InvariantCulture);
            if (next is { } n) http.Response.Headers["X-Activity-Next"] = n.ToString(CultureInfo.InvariantCulture);
            var name = $"actividad-{DateTime.UtcNow:yyyyMMddHHmmss}-{after ?? 0}.{format ?? "ndjson"}";
            return Results.File(System.Text.Encoding.UTF8.GetBytes(body), format == "csv" ? "text/csv; charset=utf-8" : "application/x-ndjson", name);
        });
    }
}
