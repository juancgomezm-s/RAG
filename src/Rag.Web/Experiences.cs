using Rag.Core;

namespace Rag.Web;

// F5 UX-H6: experiencias internas (UX-025) vinculadas a una versión publicada de un agente, con apariencia accesible (UX-026)
// y voz opcional solo local (UX-027). La vista previa usa el borrador y no publica; publicar copia el borrador a la versión vigente.
internal sealed record ExperienceAppearance(string? Language = "es", string? Theme = "system", string? Size = "normal", string? InsufficientMessage = null);
internal sealed record ExperienceVoice(bool ReadAloud = false, bool Dictation = false);
internal sealed record ExperienceSettings(string? AgentId = null, int? AgentVersion = null, ExperienceAppearance? Appearance = null, ExperienceVoice? Voice = null);
internal sealed record ExperienceRecord(string Id, string Name, long Revision, ExperienceSettings Draft, ExperienceSettings? Published, int PublishedVersion,
    DateTimeOffset? RetiredUtc, string? RetiredReason, string? DuplicatedFrom, string CreatedBy, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc);
internal sealed class ExperienceState
{
    public int Format { get; set; } = 1;
    public List<ExperienceRecord> Items { get; set; } = [];
}

internal sealed record ExperienceCreateInput(string? Name, ExperienceSettings? Settings);
internal sealed record ExperienceUpdateInput(long? ExpectedRevision, ExperienceSettings? Settings);
internal sealed record ExperienceRenameInput(long? ExpectedRevision, string? Name);
internal sealed record ExperienceAskInput(string? Question, string? RequestId, string? SessionId, bool Preview = false);

internal sealed class ExperienceCatalog
{
    public const int MaxExperiences = 50, MaxMessage = 280;
    private readonly JsonStateFile<ExperienceState> _file;
    private readonly AgentCatalog _agents;

    public ExperienceCatalog(string directory, AgentCatalog agents)
    {
        _file = new(directory, "experiences.json");
        _agents = agents;
        agents.ReferencedBy = id => _file.Read(s => s.Items.Where(e => e.RetiredUtc is null && (e.Draft.AgentId == id || e.Published?.AgentId == id)).Select(e => e.Name).ToList());
        agents.OnDeleted = (id, name) => _file.Use(s =>
        {
            var changed = false;
            for (var i = 0; i < s.Items.Count; i++)
                if (s.Items[i] is { RetiredUtc: null } e && (e.Draft.AgentId == id || e.Published?.AgentId == id))
                {
                    s.Items[i] = e with { RetiredUtc = DateTimeOffset.UtcNow, RetiredReason = $"Se eliminó el agente «{name}».", Revision = e.Revision + 1 };
                    changed = true;
                }
            return (true, changed);
        });
    }

    public List<AgentDiagnostic> Validate(ExperienceSettings? settings)
    {
        var d = new List<AgentDiagnostic>();
        if (settings is null) { d.Add(new("settings", "required", "Faltan los ajustes.")); return d; }
        var agent = settings.AgentId is null ? null : _agents.Find(settings.AgentId);
        if (agent is null) d.Add(new("settings.agentId", "unknown", "Elige un agente existente."));
        else if (settings.AgentVersion is not { } v || agent.Versions.All(x => x.Version != v))
            d.Add(new("settings.agentVersion", "unpublished", "Elige una versión publicada del agente: la experiencia se vincula a una configuración versionada."));
        var a = settings.Appearance ?? new ExperienceAppearance();
        if (a.Language is not ("es" or "en")) d.Add(new("settings.appearance.language", "invalid", "Idioma: es o en."));
        if (a.Theme is not ("system" or "light" or "dark")) d.Add(new("settings.appearance.theme", "invalid", "Tema: system, light o dark."));
        if (a.Size is not ("compact" or "normal" or "wide")) d.Add(new("settings.appearance.size", "invalid", "Tamaño: compact, normal o wide."));
        if (a.InsufficientMessage is not null && !StudioHttp.PlainText(a.InsufficientMessage, 1, MaxMessage))
            d.Add(new("settings.appearance.insufficientMessage", "invalid", $"El mensaje de datos insuficientes admite 1-{MaxMessage} caracteres de texto sin controles."));
        return d;
    }

    private static string CleanName(string? name)
    {
        Wire.Require(StudioHttp.PlainText(name, 1, 80), "El nombre debe tener 1-80 caracteres sin controles.");
        return name!.Trim();
    }

    private static int Index(ExperienceState s, string id) => s.Items.FindIndex(e => e.Id == id) is var i and >= 0 ? i : throw new KeyNotFoundException("Experiencia inexistente.");

    private object View(ExperienceRecord e) => new
    {
        e.Id, e.Name, e.Revision, draft = e.Draft, published = e.Published, e.PublishedVersion, state = e.RetiredUtc is not null ? "Retired" : e.Published is null ? "Draft" : "Published",
        draftChanged = e.Published is not null && StudioHttp.Sha(e.Published) != StudioHttp.Sha(e.Draft), diagnostics = Validate(e.Draft),
        e.RetiredUtc, e.RetiredReason, e.DuplicatedFrom, e.CreatedBy, e.CreatedUtc, e.UpdatedUtc
    };

    public object List(bool admin) => _file.Read(s => new
    {
        items = s.Items.Where(e => admin || e.Published is not null && e.RetiredUtc is null).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(e => admin ? View(e) : new { e.Id, e.Name, e.PublishedVersion }).ToList()
    });

    public object? Get(string id) => _file.Read(s => s.Items.SingleOrDefault(e => e.Id == id) is { } e ? View(e) : null);

    private object Change(string id, long? expected, Func<ExperienceRecord, ExperienceRecord> change) => _file.Use(s =>
    {
        var i = Index(s, id); var current = s.Items[i];
        StudioHttp.Expect(current.Revision, expected, "La experiencia");
        var next = change(current) with { Revision = current.Revision + 1, UpdatedUtc = DateTimeOffset.UtcNow };
        s.Items[i] = next;
        return (View(next), true);
    });

    public object Create(ExperienceCreateInput input, string actor) => _file.Use(s =>
    {
        var name = CleanName(input.Name);
        Wire.Require(s.Items.Count < MaxExperiences, $"Hay {MaxExperiences} experiencias; retira o duplica menos.");
        var now = DateTimeOffset.UtcNow;
        var e = new ExperienceRecord(StudioHttp.NewId(), name, 1, input.Settings ?? new ExperienceSettings(Appearance: new(), Voice: new()), null, 0, null, null, null, actor, now, now);
        s.Items.Add(e);
        return (View(e), true);
    });

    public object Update(string id, ExperienceUpdateInput input) => Change(id, input.ExpectedRevision, e =>
    {
        Wire.Require(e.RetiredUtc is null, "La experiencia está retirada; restáurala para editarla.");
        Wire.Require(input.Settings is not null, "Faltan los ajustes.");
        return e with { Draft = input.Settings };
    });

    public object Rename(string id, ExperienceRenameInput input) => Change(id, input.ExpectedRevision, e => e with { Name = CleanName(input.Name) });

    /// <summary>Copia solo las opciones del borrador: identidad nueva, sin versión publicada, sin historial ni conversaciones.</summary>
    public object Duplicate(string id, ExperienceRenameInput input, string actor) => _file.Use(s =>
    {
        var source = s.Items[Index(s, id)];
        Wire.Require(s.Items.Count < MaxExperiences, $"Hay {MaxExperiences} experiencias.");
        var now = DateTimeOffset.UtcNow;
        var copy = new ExperienceRecord(StudioHttp.NewId(), CleanName(input.Name ?? "Copia de " + source.Name), 1, source.Draft, null, 0, null, null, source.Id, actor, now, now);
        s.Items.Add(copy);
        return (View(copy), true);
    });

    public object Publish(string id, long? expected)
    {
        var current = _file.Read(s => s.Items[Index(s, id)]);
        var diagnostics = Validate(current.Draft);
        if (diagnostics.Count > 0) throw new StudioException(409, "Los ajustes tienen errores y la experiencia no se publica.", new { diagnostics }, "invalid");
        return Change(id, expected, e =>
        {
            Wire.Require(e.RetiredUtc is null, "La experiencia está retirada; restáurala para publicarla.");
            Wire.Require(StudioHttp.Sha(e.Draft) == StudioHttp.Sha(current.Draft), "El borrador cambió durante la publicación; vuelve a intentarlo.");
            return e with { Published = e.Draft, PublishedVersion = e.PublishedVersion + 1 };
        });
    }

    public object Retire(string id, long? expected, bool retire) => Change(id, expected, e =>
    {
        Wire.Require((e.RetiredUtc is null) == retire, retire ? "La experiencia ya está retirada." : "La experiencia no está retirada.");
        if (!retire && e.Published?.AgentId is { } agent) Wire.Require(_agents.Find(agent) is not null, "El agente de la versión publicada ya no existe; edita y publica otra versión.");
        return e with { RetiredUtc = retire ? DateTimeOffset.UtcNow : null, RetiredReason = retire ? "Retirada por administración." : null };
    });

    /// <summary>Lo que necesita la página: vigente para cualquiera; borrador solo en vista previa de administración.</summary>
    public (ExperienceRecord Record, ExperienceSettings Settings) Resolve(string id, bool preview)
    {
        var e = _file.Read(s => s.Items.SingleOrDefault(x => x.Id == id)) ?? throw new KeyNotFoundException("Experiencia inexistente.");
        if (preview) return (e, e.Draft);
        if (e.RetiredUtc is not null || e.Published is null) throw new KeyNotFoundException("Experiencia inexistente, retirada o sin publicar.");
        return (e, e.Published);
    }

    public object Runtime(string id, bool preview)
    {
        var (e, settings) = Resolve(id, preview);
        var agent = settings.AgentId is null ? null : _agents.Find(settings.AgentId);
        return new
        {
            e.Id, e.Name, preview, version = preview ? (int?)null : e.PublishedVersion,
            appearance = settings.Appearance ?? new ExperienceAppearance(), voice = settings.Voice ?? new ExperienceVoice(),
            agent = agent is null ? null : new { agent.Id, agent.Name, version = settings.AgentVersion },
            diagnostics = preview ? Validate(settings) : new List<AgentDiagnostic>(),
            notice = preview ? "Vista previa del borrador: no está publicada y nadie más la ve." : null
        };
    }
}

internal static class ExperienceEndpoints
{
    public static void Map(WebApplication app, ExperienceCatalog experiences, AgentCatalog agents, QuerySessionStore? sessions, string authority, SemaphoreSlim gate,
        Func<HttpContext, bool> isAdmin)
    {
        IResult Forbidden() => Results.Json(new { error = "Solo un administrador gestiona experiencias." }, statusCode: 403);
        app.MapGet("/api/experiences", (HttpContext http) => Results.Ok(experiences.List(isAdmin(http))));
        app.MapGet("/api/experiences/{id}", (string id, HttpContext http) => isAdmin(http) ? StudioHttp.Get(() => experiences.Get(id)) : Forbidden());
        app.MapGet("/api/experiences/{id}/runtime", (string id, bool? preview, HttpContext http) =>
            preview == true && !isAdmin(http) ? Forbidden() : StudioHttp.Get(() => experiences.Runtime(id, preview == true)));
        app.MapPost("/api/experiences/create", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<ExperienceCreateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Create(input, RequestIdentity.Author(http))) : Forbidden())));
        app.MapPost("/api/experiences/{id}/update", (string id, HttpContext http) => StudioHttp.Post<ExperienceUpdateInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Update(id, input)) : Forbidden()));
        app.MapPost("/api/experiences/{id}/rename", (string id, HttpContext http) => StudioHttp.Post<ExperienceRenameInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Rename(id, input)) : Forbidden()));
        app.MapPost("/api/experiences/{id}/duplicate", (string id, HttpContext http) => StudioHttp.Post<ExperienceRenameInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Duplicate(id, input, RequestIdentity.Author(http))) : Forbidden()));
        app.MapPost("/api/experiences/{id}/publish", (string id, HttpContext http) => StudioHttp.Post<AgentRevisionInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Publish(id, input.ExpectedRevision)) : Forbidden()));
        app.MapPost("/api/experiences/{id}/retire", (string id, HttpContext http) => StudioHttp.Post<AgentRevisionInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Retire(id, input.ExpectedRevision, true)) : Forbidden()));
        app.MapPost("/api/experiences/{id}/restore", (string id, HttpContext http) => StudioHttp.Post<AgentRevisionInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(experiences.Retire(id, input.ExpectedRevision, false)) : Forbidden()));
        app.MapPost("/api/experiences/{id}/ask", (string id, HttpContext http) => StudioHttp.Post<ExperienceAskInput>(http, authority, async input =>
        {
            if (input.Preview && !isAdmin(http)) return Forbidden();
            var (record, settings) = experiences.Resolve(id, input.Preview);
            if (input.Preview && experiences.Validate(settings) is { Count: > 0 } diagnostics)
                return Results.Json(new { error = "El borrador tiene errores; corrígelos para probarlo.", detail = new { diagnostics } }, statusCode: 409);
            var agentId = settings.AgentId!; var version = settings.AgentVersion;
            var mode = agents.Find(agentId)?.Versions.SingleOrDefault(v => v.Version == version)?.Config.Mode ?? "lexical";
            // La vista previa no guarda turnos en conversaciones: no publica nada ni deja historial.
            return await StudioTurns.AskAsync(http, sessions, gate, input.Preview ? null : input.SessionId, input.RequestId, input.Question, mode,
                $"agent:{agentId}@{version}", input.Preview ? null : $"experience:{record.Id}@{record.PublishedVersion}",
                token => agents.RunAsync(agentId, version, (input.Question ?? "").Trim(), token), isAdmin);
        }));
    }
}
