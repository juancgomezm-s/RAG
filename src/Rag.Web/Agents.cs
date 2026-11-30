using Rag.Core;

namespace Rag.Web;

// F5 UX-H5: agentes (UX-006) con configuración versionada de fuentes y papeles de modelo (UX-023).
// Solo se ofrecen las capacidades que este servidor ejecuta de verdad: una configuración que pida un modelo o papel
// inexistente no se publica, y cada ejecución informa las fuentes, modelos y límites realmente usados.
internal sealed record AgentRoles(string? Planning = null, string? Execution = null, string? Reformulation = null, string? Summary = null);
internal sealed record AgentConfig(string? Mode = null, int? TopK = null, int? MaxResources = null, double? MinCosine = null, int? NeighborRadius = null,
    List<string>? Sources = null, AgentRoles? Roles = null);
internal sealed record AgentVersion(int Version, AgentConfig Config, string ConfigSha256, string PublishedBy, DateTimeOffset PublishedUtc);
internal sealed record AgentRecord(string Id, string Name, string Description, long Revision, AgentConfig Draft, List<AgentVersion> Versions,
    string CreatedBy, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);
internal sealed record AgentAudit(DateTimeOffset AtUtc, string Actor, string Action, string AgentId, string AgentName, string? Detail);
internal sealed class AgentState
{
    public int Format { get; set; } = 1;
    public List<AgentRecord> Items { get; set; } = [];
    public List<AgentAudit> Audit { get; set; } = [];
}
internal sealed record AgentDiagnostic(string Path, string Code, string Message);
internal sealed record AgentCapability(string Role, string Value, bool Available, string Detail);

internal sealed record AgentCreateInput(string? Name, string? Description, AgentConfig? Config);
internal sealed record AgentUpdateInput(long? ExpectedRevision, string? Name, string? Description, AgentConfig? Config);
internal sealed record AgentRevisionInput(long? ExpectedRevision);
internal sealed record AgentDeleteInput(string? PreviewId);
internal sealed record AgentValidateInput(AgentConfig? Config);
internal sealed record AgentAskInput(string? Question, string? RequestId, string? SessionId);

internal sealed class AgentCatalog(string directory, LocalWorkbench workbench)
{
    public const int MaxAgents = 50;
    private readonly JsonStateFile<AgentState> _file = new(directory, "agents.json");
    /// <summary>Lo inyecta el catálogo de experiencias: nombres que usan el agente y qué hacer con ellas al borrarlo.</summary>
    public Func<string, List<string>> ReferencedBy { get; set; } = _ => [];
    public Action<string, string> OnDeleted { get; set; } = (_, _) => { };

    public string? LibrarySpace => workbench.LibraryId is { } id ? "library:" + id : null;

    public List<AgentCapability> Capabilities()
    {
        var emb = workbench.EmbeddingsConfiguration; var gen = workbench.GenerationConfiguration; var library = LibrarySpace;
        return
        [
            new("source", library ?? "(ninguna)", library is not null, library is null ? "Esta Web no sirve una biblioteca: ningún agente es ejecutable." : "Biblioteca publicada que sirve esta Web."),
            new("mode", "lexical", library is not null, "Búsqueda por palabras; no usa modelos."),
            new("mode", "hybrid", library is not null && emb is not null, emb is null ? "No hay perfil de embeddings configurado." : "Embeddings vigentes: " + emb.Space.Model),
            new("mode", "answer", library is not null && emb is not null && gen is not null, gen is null ? "No hay perfil de generación configurado." : "Generación vigente: " + gen.Status.Model),
            new("execution", "ninguno", true, "Sin generación: devuelve los pasajes recuperados."),
            new("execution", "generacion", gen is not null, gen is null ? "No hay perfil de generación configurado." : "Generación vigente: " + gen.Status.Model),
            new("planning", "ninguno", true, "Una sola recuperación con la pregunta."),
            new("planning", "generacion", false, "Este servidor no planifica con un modelo; la opción no existe aquí."),
            new("reformulation", "ninguno", true, "La pregunta se usa tal cual."),
            new("reformulation", "generacion", false, "Este servidor no reformula preguntas con un modelo; la opción no existe aquí."),
            new("summary", "ninguno", true, "Sin resumen posterior."),
            new("summary", "generacion", false, "Este servidor no resume respuestas con un modelo; la opción no existe aquí.")
        ];
    }

    public List<AgentDiagnostic> Validate(AgentConfig? c)
    {
        var d = new List<AgentDiagnostic>();
        if (c is null) { d.Add(new("config", "required", "Falta la configuración.")); return d; }
        var caps = Capabilities();
        if (c.Mode is not ("lexical" or "hybrid" or "answer")) d.Add(new("config.mode", "invalid", "Modo inválido: lexical, hybrid o answer."));
        else if (caps.First(x => x.Role == "mode" && x.Value == c.Mode) is { Available: false } mode) d.Add(new("config.mode", "unavailable", mode.Detail));
        var sources = c.Sources ?? [];
        if (sources.Count != 1) d.Add(new("config.sources", "count", "Indica exactamente una fuente: la biblioteca de esta Web."));
        for (var i = 0; i < sources.Count; i++)
            if (sources[i] != LibrarySpace) d.Add(new($"config.sources[{i}]", "unknown", $"La fuente «{sources[i]}» no existe en esta Web o no es consultable."));
        var roles = c.Roles ?? new AgentRoles();
        foreach (var (name, value) in new[] { ("planning", roles.Planning), ("execution", roles.Execution), ("reformulation", roles.Reformulation), ("summary", roles.Summary) })
        {
            var cap = caps.FirstOrDefault(x => x.Role == name && x.Value == (value ?? "ninguno"));
            if (cap is null) d.Add(new($"config.roles.{name}", "invalid", "Valor inválido: ninguno o generacion."));
            else if (!cap.Available) d.Add(new($"config.roles.{name}", "unavailable", cap.Detail));
        }
        var execution = roles.Execution ?? "ninguno";
        if (c.Mode == "answer" && execution != "generacion")
            d.Add(new("config.roles.execution", "required", "El modo answer genera la respuesta: el papel de ejecución debe ser «generacion»."));
        if (c.Mode is "lexical" or "hybrid" && execution != "ninguno")
            d.Add(new("config.roles.execution", "unused", "Este modo no genera respuesta: el papel de ejecución debe ser «ninguno»."));
        if (c.TopK is not null and not (>= 1 and <= 20)) d.Add(new("config.topK", "range", "topK debe estar entre 1 y 20."));
        if (c.MaxResources is not null and not (>= 1 and <= 10)) d.Add(new("config.maxResources", "range", "maxResources debe estar entre 1 y 10."));
        if (c.MinCosine is not null and not (>= 0 and <= 1)) d.Add(new("config.minCosine", "range", "minCosine debe estar entre 0 y 1."));
        if (c.NeighborRadius is not null and not (>= 0 and <= 3)) d.Add(new("config.neighborRadius", "range", "neighborRadius debe estar entre 0 y 3."));
        var anyLimit = c.TopK is not null || c.MaxResources is not null || c.MinCosine is not null || c.NeighborRadius is not null;
        if (c.Mode == "answer" && anyLimit)
            d.Add(new("config.limits", "fixed", "En modo answer los límites son fijos (3 pasajes, 3 recursos): deja los límites vacíos."));
        if (c.Mode == "lexical" && c.MinCosine is not null) d.Add(new("config.minCosine", "unused", "El coseno mínimo solo se aplica en modo hybrid."));
        if (c.Mode == "lexical" && anyLimit && workbench.EmbeddingsConfiguration is null)
            d.Add(new("config.limits", "unavailable", "Los límites ajustables usan la ruta híbrida del servidor, que no tiene embeddings: deja los límites vacíos."));
        return d;
    }

    private static string CleanName(string? name)
    {
        Wire.Require(StudioHttp.PlainText(name, 1, 80), "El nombre debe tener 1-80 caracteres sin controles.");
        return name!.Trim();
    }

    private static string CleanDescription(string? description)
    {
        Wire.Require(description is null || StudioHttp.PlainText(description, 0, 500), "La descripción admite hasta 500 caracteres sin controles.");
        return (description ?? "").Trim();
    }

    private static int Index(AgentState s, string id) => s.Items.FindIndex(a => a.Id == id) is var i and >= 0 ? i : throw new KeyNotFoundException("Agente inexistente.");

    private object View(AgentRecord a, bool admin) => admin
        ? new { a.Id, a.Name, a.Description, a.Revision, draft = a.Draft, diagnostics = Validate(a.Draft), versions = a.Versions,
            published = a.Versions.LastOrDefault(), draftChanged = a.Versions.LastOrDefault()?.ConfigSha256 != StudioHttp.Sha(a.Draft),
            a.CreatedBy, a.CreatedUtc, a.UpdatedUtc, usedBy = ReferencedBy(a.Id) }
        : new { a.Id, a.Name, a.Description, version = a.Versions.Last().Version, mode = a.Versions.Last().Config.Mode };

    public object List(bool admin) => _file.Read(s => new
    {
        capabilities = admin ? Capabilities() : null,
        items = s.Items.Where(a => admin || a.Versions.Count > 0).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Select(a => View(a, admin)).ToList()
    });

    public object? Get(string id, bool admin) => _file.Read(s => s.Items.SingleOrDefault(a => a.Id == id && (admin || a.Versions.Count > 0)) is { } a ? View(a, admin) : null);

    public AgentRecord? Find(string id) => _file.Read(s => s.Items.SingleOrDefault(a => a.Id == id));

    public object Audit(int limit) => _file.Read(s => s.Audit.AsEnumerable().Reverse().Take(Math.Clamp(limit, 1, 200)).ToList());

    public object Create(AgentCreateInput input, string actor) => _file.Use(s =>
    {
        var name = CleanName(input.Name);
        Wire.Require(s.Items.Count < MaxAgents, $"Hay {MaxAgents} agentes; elimina alguno antes de crear otro.");
        if (s.Items.Any(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new StudioException(409, "Ya existe un agente con ese nombre.", code: "duplicate");
        var now = DateTimeOffset.UtcNow;
        var config = input.Config ?? new AgentConfig("lexical", Sources: LibrarySpace is { } l ? [l] : [], Roles: new AgentRoles("ninguno", "ninguno", "ninguno", "ninguno"));
        var agent = new AgentRecord(StudioHttp.NewId(), name, CleanDescription(input.Description), 1, config, [], actor, now, now);
        s.Items.Add(agent);
        s.Audit.Add(new(now, actor, "create", agent.Id, name, null));
        return (View(agent, true), true);
    });

    public object Update(string id, AgentUpdateInput input, string actor) => _file.Use(s =>
    {
        var i = Index(s, id); var a = s.Items[i];
        StudioHttp.Expect(a.Revision, input.ExpectedRevision, "El agente");
        var name = input.Name is null ? a.Name : CleanName(input.Name);
        if (s.Items.Any(x => x.Id != id && x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) throw new StudioException(409, "Ya existe un agente con ese nombre.", code: "duplicate");
        var next = a with { Name = name, Description = input.Description is null ? a.Description : CleanDescription(input.Description),
            Draft = input.Config ?? a.Draft, Revision = a.Revision + 1, UpdatedUtc = DateTimeOffset.UtcNow };
        s.Items[i] = next;
        s.Audit.Add(new(next.UpdatedUtc, actor, "update", id, name, null));
        return (View(next, true), true);
    });

    public object Publish(string id, long? expected, string actor) => _file.Use(s =>
    {
        var i = Index(s, id); var a = s.Items[i];
        StudioHttp.Expect(a.Revision, expected, "El agente");
        var diagnostics = Validate(a.Draft);
        if (diagnostics.Count > 0) throw new StudioException(409, "La configuración tiene errores y no se publica.", new { diagnostics }, "invalid");
        var sha = StudioHttp.Sha(a.Draft);
        if (a.Versions.LastOrDefault()?.ConfigSha256 == sha) throw new StudioException(409, "La versión publicada ya es esta configuración.", code: "unchanged");
        var now = DateTimeOffset.UtcNow;
        var next = a with { Versions = [.. a.Versions, new(a.Versions.Count + 1, a.Draft, sha, actor, now)], Revision = a.Revision + 1, UpdatedUtc = now };
        s.Items[i] = next;
        s.Audit.Add(new(now, actor, "publish", id, a.Name, "versión " + next.Versions.Count));
        return (View(next, true), true);
    });

    private object Effects(AgentRecord a) => new
    {
        experiences = ReferencedBy(a.Id),
        versions = a.Versions.Count,
        notice = "Borrar elimina el agente y sus versiones. Las experiencias que lo usan quedan retiradas; las conversaciones guardadas no se borran " +
                 "y sus turnos conservan la referencia. Los demás agentes no cambian."
    };

    public object DeletePreview(string id) => _file.Read(s =>
    {
        var a = s.Items[Index(s, id)];
        var effects = Effects(a);
        return new { previewId = StudioHttp.Sha(new { a.Id, a.Revision, effects }), agent = new { a.Id, a.Name }, effects };
    });

    public object Delete(string id, AgentDeleteInput input, string actor)
    {
        var (deleted, effects) = _file.Use(s =>
        {
            var a = s.Items[Index(s, id)];
            var effects = Effects(a);
            if (input.PreviewId != StudioHttp.Sha(new { a.Id, a.Revision, effects }))
                throw new StudioException(409, "El agente o sus efectos cambiaron desde la confirmación. Revísalos de nuevo.", code: "preview");
            s.Items.Remove(a);
            s.Audit.Add(new(DateTimeOffset.UtcNow, actor, "delete", a.Id, a.Name, Wire.Encode(effects)));
            return ((a, effects), true);
        });
        OnDeleted(deleted.Id, deleted.Name);
        return new { deleted = deleted.Id, effects, notice = "Agente eliminado. Queda registrado en la auditoría de agentes." };
    }

    /// <summary>Ejecuta la versión indicada (o la última publicada) y declara lo que se usó de verdad.</summary>
    public async Task<(SearchResult Result, object Execution)> RunAsync(string id, int? version, string question, CancellationToken token)
    {
        var a = Find(id) ?? throw new KeyNotFoundException("Agente inexistente.");
        var v = (version is { } n ? a.Versions.SingleOrDefault(x => x.Version == n) : a.Versions.LastOrDefault())
            ?? throw new StudioException(409, "El agente no tiene esa versión publicada.", code: "unpublished");
        var diagnostics = Validate(v.Config);
        if (diagnostics.Count > 0)
            throw new StudioException(409, "La versión publicada ya no es ejecutable con las capacidades actuales del servidor.", new { diagnostics }, "not_executable");
        var c = v.Config;
        var input = c.Mode == "answer" ? new SearchInput(question, "answer", null)
            : new SearchInput(question, c.Mode, null, TopK: c.TopK, MinCosine: c.MinCosine, NeighborRadius: c.NeighborRadius, MaxResources: c.MaxResources);
        var result = await workbench.SearchWithSourcePagesAsync(input, token);
        var applied = result.RetrievalConfiguration;
        object limits = applied is not null
            ? new { applied.TopK, applied.MaxResources, MinCosine = c.Mode == "hybrid" ? applied.MinCosine : (double?)null, NeighborRadius = applied.NeighborRadius, origin = "configuración del agente" }
            : new { TopK = 3, MaxResources = 3, MinCosine = (double?)null, NeighborRadius = 0, origin = "límites fijos del servidor" };
        object execution = new
        {
            agentId = a.Id, agentName = a.Name, version = v.Version, configSha256 = v.ConfigSha256, mode = c.Mode,
            sources = new[] { new { space = LibrarySpace, indexSha256 = result.IndexSha256 } },
            models = new
            {
                embeddings = c.Mode == "lexical" ? null : workbench.EmbeddingsConfiguration?.Space.Model,
                generation = c.Mode == "answer" ? workbench.GenerationConfiguration?.Status.Model : null
            },
            roles = new { planning = "ninguno", execution = c.Roles?.Execution ?? "ninguno", reformulation = "ninguno", summary = "ninguno" },
            limits
        };
        return (result, execution);
    }
}

internal static class AgentEndpoints
{
    public static void Map(WebApplication app, AgentCatalog agents, QuerySessionStore? sessions, string authority, SemaphoreSlim gate, Func<HttpContext, bool> isAdmin)
    {
        IResult Forbidden() => Results.Json(new { error = "Solo un administrador gestiona agentes." }, statusCode: 403);
        app.MapGet("/api/agents", (HttpContext http) => Results.Ok(agents.List(isAdmin(http))));
        app.MapGet("/api/agents/{id}", (string id, HttpContext http) => StudioHttp.Get(() => agents.Get(id, isAdmin(http))));
        app.MapGet("/api/agents/audit", (HttpContext http, int? limit) => isAdmin(http) ? Results.Ok(agents.Audit(limit ?? 50)) : Forbidden());
        app.MapGet("/api/agents/{id}/sessions", (string id, HttpContext http) =>
            sessions is null ? Results.Ok(new { items = Array.Empty<object>() })
                : StudioHttp.Get(() => agents.Get(id, isAdmin(http)) is null ? null : new { items = sessions.ListByReference(RequestIdentity.Author(http), "agent:" + id + "@") }));
        app.MapPost("/api/agents/validate", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<AgentValidateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(new { diagnostics = agents.Validate(input.Config), capabilities = agents.Capabilities() }) : Forbidden())));
        app.MapPost("/api/agents/create", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<AgentCreateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(agents.Create(input, RequestIdentity.Author(http))) : Forbidden())));
        app.MapPost("/api/agents/{id}/update", (string id, HttpContext http) => StudioHttp.Post<AgentUpdateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(agents.Update(id, input, RequestIdentity.Author(http))) : Forbidden()));
        app.MapPost("/api/agents/{id}/publish", (string id, HttpContext http) => StudioHttp.Post<AgentRevisionInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(agents.Publish(id, input.ExpectedRevision, RequestIdentity.Author(http))) : Forbidden()));
        app.MapPost("/api/agents/{id}/delete/preview", (string id, HttpContext http) => StudioHttp.Post<AgentRevisionInput>(http, authority, _ =>
            isAdmin(http) ? Results.Ok(agents.DeletePreview(id)) : Forbidden()));
        app.MapPost("/api/agents/{id}/delete", (string id, HttpContext http) => StudioHttp.Post<AgentDeleteInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(agents.Delete(id, input, RequestIdentity.Author(http))) : Forbidden()));
        app.MapPost("/api/agents/{id}/ask", (string id, HttpContext http) => StudioHttp.Post<AgentAskInput>(http, authority, async input =>
        {
            var agent = agents.Find(id);
            if (agent is null || agent.Versions.Count == 0 && !isAdmin(http)) return Results.NotFound(new { error = "Agente inexistente o sin publicar." });
            var version = agent.Versions.LastOrDefault()?.Version;
            return await StudioTurns.AskAsync(http, sessions, gate, input.SessionId, input.RequestId, input.Question,
                agent.Versions.LastOrDefault()?.Config.Mode ?? "lexical", $"agent:{id}@{version}", null,
                token => agents.RunAsync(id, null, (input.Question ?? "").Trim(), token), isAdmin);
        }));
    }
}
