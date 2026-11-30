using Rag.Core;

namespace Rag.Web;

// F5 UX-H8: alta guiada de un espacio de conocimiento (UX-003, con FUN-001 y DAT-001). Muestra los modelos que este servidor tiene
// verificados, la anonimización realmente disponible y los permisos iniciales antes de confirmar. La confirmación exige la vista
// previa revisada y no termina con una selección inválida. El alta declara el espacio, fija su almacenamiento e invita a sus
// miembros; la primera ingesta ocurre al servir la biblioteca con ese identificador.
internal sealed record SpaceMemberInput(string? Principal, string? Role);
internal sealed record SpaceSetupInput(string? PreviewId = null, string? Id = null, string? Name = null, string? Description = null, string? Scope = null,
    string? SourcePath = null, string? Embeddings = null, string? Generation = null, string? Anonymization = null, List<SpaceMemberInput>? Members = null);
internal sealed record SpaceDeclaration(string Id, string Name, string Description, string Scope, string SourcePath, string StorageDirectory,
    string Embeddings, string? EmbeddingsModel, string Generation, string? GenerationModel, string Anonymization, List<string> Invitations,
    string CreatedBy, DateTimeOffset CreatedUtc)
{
    /// <summary>F6-H2 (OPE-003): retirada auditada. El registro se conserva y el identificador no se reutiliza.</summary>
    public DateTimeOffset? RetiredUtc { get; init; }
    public string? RetiredBy { get; init; }
    public string? RetirementReason { get; init; }
    public int? GrantsRemoved { get; init; }
    public int? InvitationsCancelled { get; init; }
}
internal sealed record SpaceRetireInput(string? PreviewId = null, string? Reason = null);
internal sealed class SpaceDeclarationState
{
    public int Format { get; set; } = 1;
    public List<SpaceDeclaration> Items { get; set; } = [];
}

internal sealed class SpaceSetup(string state, LocalWorkbench workbench, Func<IEnumerable<string>> existingLibraries)
{
    private readonly JsonStateFile<SpaceDeclarationState> _file = new(state, "space-declarations.json");
    private readonly object _confirmGate = new();
    /// <summary>Con identidad Windows: evalúa e invita miembros. Sin identidad queda nulo y no se admiten miembros.</summary>
    public Func<string, List<(string Principal, string Role)>, object>? PreviewMembers { get; set; }
    public Func<string, List<(string Principal, string Role)>, string, (int Issued, List<string> Ids, bool AllValid)>? InviteMembers { get; set; }
    public Func<string, List<(string Principal, string Role)>, bool>? MembersValid { get; set; }
    /// <summary>Con identidad Windows: concesiones e invitaciones pendientes del espacio, y su retirada efectiva.</summary>
    public Func<string, (List<string> Grants, List<string> PendingInvitations)>? RetirementEffects { get; set; }
    public Func<string, string, (int GrantsRemoved, int InvitationsCancelled)>? ApplyRetirement { get; set; }

    private (List<string> Grants, List<string> Pending, string PreviewId) CurrentEffects(SpaceDeclaration d)
    {
        var (grants, pending) = RetirementEffects?.Invoke("library:" + d.Id) ?? ([], []);
        return (grants, pending, StudioHttp.Sha(new { d.Id, grants, pending }));
    }

    private SpaceDeclaration Active(string id) => _file.Read(s => s.Items.SingleOrDefault(x => x.Id == id)) switch
    {
        null => throw new KeyNotFoundException("Espacio no declarado."),
        { RetiredUtc: not null } => throw new StudioException(409, "El espacio ya está retirado.", code: "retired"),
        var d => d
    };

    /// <summary>F6-H2 (OPE-003): alcance, efectos y conservación antes de confirmar. No cambia nada.</summary>
    public object PreviewRetirement(string id)
    {
        var d = Active(id);
        var (grants, pending, previewId) = CurrentEffects(d);
        return new
        {
            previewId, declaration = d,
            effects = new
            {
                space = "library:" + d.Id, grants, pendingInvitations = pending.Count, storage = d.StorageDirectory, source = d.SourcePath,
                removed = new[]
                {
                    grants.Count > 0 ? $"Se quitan {grants.Count} concesiones de la política; se guarda copia de la anterior." : "No hay concesiones de la política para este espacio.",
                    pending.Count > 0 ? $"Se cancelan {pending.Count} invitaciones pendientes." : "No hay invitaciones pendientes."
                },
                kept = new[]
                {
                    "El almacenamiento del espacio y sus derivados se conservan según la matriz de retención; retirar no los borra.",
                    "La carpeta de documentos de origen no se toca.",
                    "El registro del espacio y su retirada quedan auditados; el identificador no se reutiliza."
                }
            },
            identity = "Retirar el espacio no borra ni desactiva cuentas de Windows: solo quita el acceso a este espacio.",
            cancel = "Si cancelas, no cambia nada."
        };
    }

    /// <summary>Exige la vista previa vigente: si las concesiones o invitaciones cambiaron, 409 y no se retira nada.</summary>
    public object Retire(string id, SpaceRetireInput input, string actor)
    {
        lock (_confirmGate)
        {
            var d = Active(id);
            var (_, _, previewId) = CurrentEffects(d);
            if (input.PreviewId != previewId) throw new StudioException(409, "Los efectos cambiaron desde la vista previa. Revísalos de nuevo.", code: "preview");
            if (!StudioHttp.PlainText(input.Reason, 1, 280)) throw new StudioException(400, "Indica el motivo de la retirada (1-280 caracteres).", code: "reason");
            var (removed, cancelled) = ApplyRetirement?.Invoke("library:" + d.Id, actor) ?? (0, 0);
            var retired = d with { RetiredUtc = DateTimeOffset.UtcNow, RetiredBy = actor, RetirementReason = input.Reason!.Trim(), GrantsRemoved = removed, InvitationsCancelled = cancelled };
            _file.Use(s => { s.Items[s.Items.FindIndex(x => x.Id == id)] = retired; return (true, true); });
            return new { space = retired, notice = $"Espacio retirado: {removed} concesiones quitadas y {cancelled} invitaciones canceladas. El almacenamiento se conserva." };
        }
    }

    public static readonly (string Id, string Label, bool Available, string Detail)[] Anonymization =
    [
        ("sin-datos-personales", "Sin datos personales", true, "Declaras que la fuente no contiene datos personales; el RAG no lo comprueba."),
        ("anonimizada-en-origen", "Anonimizada en origen", true, "La fuente llega ya anonimizada por un proceso externo; el RAG no lo comprueba."),
        ("automatica", "Anonimización automática", false, "Este servidor no tiene anonimización automática; la opción no existe aquí.")
    ];

    public object Options() => new
    {
        models = new
        {
            embeddings = workbench.EmbeddingsConfiguration is { } e ? new { available = true, model = (string?)e.Space.Model, detail = "Embeddings configurados en esta Web." }
                : new { available = false, model = (string?)null, detail = "No hay perfil de embeddings: el espacio solo admitirá búsqueda por palabras." },
            generation = workbench.GenerationConfiguration is { } g ? new { available = true, model = (string?)g.Status.Model, detail = "Generación configurada en esta Web." }
                : new { available = false, model = (string?)null, detail = "No hay perfil de generación: el espacio no ofrecerá respuestas generadas." }
        },
        explanation = workbench.EmbeddingsConfiguration is null && workbench.GenerationConfiguration is null
            ? "Esta Web no tiene modelos configurados. Puedes crear el espacio para búsqueda por palabras o configurar modelos en Mantenimientos → Inferencia antes del alta." : null,
        anonymization = Anonymization.Select(a => new { id = a.Id, label = a.Label, available = a.Available, detail = a.Detail }),
        identity = PreviewMembers is not null,
        roles = new[] { "reader", "contributor" },
        storage = Path.Combine(Paths.Full(state), "spaces")
    };

    private (List<AgentDiagnostic> Diagnostics, object? Members, object Summary) Evaluate(SpaceSetupInput input)
    {
        var d = new List<AgentDiagnostic>();
        if (!StudioHttp.ValidId(input.Id)) d.Add(new("id", "invalid", "Identificador: 1-64 minúsculas, dígitos, guion o guion bajo."));
        else if (_file.Read(s => s.Items.Any(x => x.Id == input.Id)) || existingLibraries().Contains(input.Id, StringComparer.Ordinal))
            d.Add(new("id", "duplicate", "Ya existe un espacio o una biblioteca con ese identificador."));
        if (!StudioHttp.PlainText(input.Name, 1, 80)) d.Add(new("name", "required", "El nombre es obligatorio (1-80 caracteres)."));
        if (input.Description is not null && !StudioHttp.PlainText(input.Description, 0, 500)) d.Add(new("description", "invalid", "La descripción admite hasta 500 caracteres."));
        if (!StudioHttp.PlainText(input.Scope, 1, 120)) d.Add(new("scope", "required", "Indica el alcance organizativo (área, equipo o proceso; 1-120 caracteres)."));
        var stateRoot = Paths.Full(state);
        if (input.SourcePath is not { Length: >= 3 and <= 260 } source || !Path.IsPathFullyQualified(source)) d.Add(new("sourcePath", "invalid", "Indica la ruta absoluta de la carpeta de documentos."));
        else if (!Directory.Exists(source)) d.Add(new("sourcePath", "missing", "La carpeta de documentos no existe."));
        else if ((new DirectoryInfo(source).Attributes & FileAttributes.ReparsePoint) != 0) d.Add(new("sourcePath", "link", "La carpeta es un enlace; indica la carpeta real."));
        else if (Path.GetFullPath(source).TrimEnd('\\', '/').StartsWith(stateRoot.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            d.Add(new("sourcePath", "state", "La fuente no puede estar dentro del almacenamiento del RAG."));
        if (input.Embeddings is not ("vigente" or "ninguno")) d.Add(new("embeddings", "invalid", "Embeddings: vigente o ninguno."));
        else if (input.Embeddings == "vigente" && workbench.EmbeddingsConfiguration is null) d.Add(new("embeddings", "unavailable", "Esta Web no tiene embeddings configurados; elige «ninguno»."));
        if (input.Generation is not ("vigente" or "ninguno")) d.Add(new("generation", "invalid", "Generación: vigente o ninguno."));
        else if (input.Generation == "vigente" && workbench.GenerationConfiguration is null) d.Add(new("generation", "unavailable", "Esta Web no tiene generación configurada; elige «ninguno»."));
        else if (input.Generation == "vigente" && input.Embeddings != "vigente") d.Add(new("generation", "requires", "La respuesta generada necesita también los embeddings vigentes."));
        var anonymization = Anonymization.SingleOrDefault(a => a.Id == input.Anonymization);
        if (anonymization.Id is null) d.Add(new("anonymization", "invalid", "Elige cómo se tratan los datos personales."));
        else if (!anonymization.Available) d.Add(new("anonymization", "unavailable", anonymization.Detail));
        var members = (input.Members ?? []).Select(m => ((m.Principal ?? "").Trim(), m.Role ?? "")).ToList();
        object? memberResults = null;
        if (members.Count > 20) d.Add(new("members", "count", "Invita como máximo a 20 personas en el alta; el resto, desde Administración."));
        else if (members.Count > 0 && PreviewMembers is null) d.Add(new("members", "identity", "Sin identidad Windows no hay permisos por persona: el espacio queda para el usuario local."));
        else if (members.Count > 0 && StudioHttp.ValidId(input.Id))
        {
            memberResults = PreviewMembers!("library:" + input.Id, members);
            if (!MembersValid!("library:" + input.Id, members)) d.Add(new("members", "entries", "Hay miembros con errores; revisa cada entrada."));
        }
        var summary = new
        {
            space = "library:" + input.Id, input.Name, input.Scope, source = input.SourcePath, storage = Path.Combine(stateRoot, "spaces", input.Id ?? ""),
            models = new { embeddings = input.Embeddings == "vigente" ? workbench.EmbeddingsConfiguration?.Space.Model : null, generation = input.Generation == "vigente" ? workbench.GenerationConfiguration?.Status.Model : null },
            anonymization = anonymization.Label, members = members.Count
        };
        return (d, memberResults, summary);
    }

    private static string PreviewId(SpaceSetupInput input) => StudioHttp.Sha(input with { PreviewId = null });

    public object Preview(SpaceSetupInput input)
    {
        var (diagnostics, members, summary) = Evaluate(input);
        return new { previewId = PreviewId(input), valid = diagnostics.Count == 0, diagnostics, members, summary };
    }

    public object Confirm(SpaceSetupInput input, string actor)
    {
        lock (_confirmGate)
        {
            if (input.PreviewId != PreviewId(input)) throw new StudioException(409, "La propuesta cambió desde la vista previa. Revísala de nuevo.", code: "preview");
            var (diagnostics, _, summary) = Evaluate(input);
            if (diagnostics.Count > 0) throw new StudioException(400, "La selección tiene errores; el alta no se completa.", new { diagnostics }, "invalid");
            var storage = Path.Combine(Paths.Full(state), "spaces", input.Id!);
            Directory.CreateDirectory(storage);
            var members = (input.Members ?? []).Select(m => (m.Principal!.Trim(), m.Role!)).ToList();
            var invitations = members.Count > 0 ? InviteMembers!("library:" + input.Id, members, actor).Ids : new List<string>();
            var declaration = new SpaceDeclaration(input.Id!, input.Name!.Trim(), (input.Description ?? "").Trim(), input.Scope!.Trim(), Path.GetFullPath(input.SourcePath!), storage,
                input.Embeddings!, input.Embeddings == "vigente" ? workbench.EmbeddingsConfiguration?.Space.Model : null,
                input.Generation!, input.Generation == "vigente" ? workbench.GenerationConfiguration?.Status.Model : null, input.Anonymization!, invitations, actor, DateTimeOffset.UtcNow);
            _file.Use(s => { s.Items.Add(declaration); return (true, true); });
            return new
            {
                space = declaration, summary,
                next = $"Para ingerir y servir el espacio, arranca la Web con --library {input.Id} --source \"{declaration.SourcePath}\" --manage-library true y sincroniza la biblioteca.",
                notice = invitations.Count > 0 ? "Los miembros reciben una invitación: el acceso rige cuando cada uno la acepta." : "Espacio declarado."
            };
        }
    }

    public object Declared() => _file.Read(s => new { items = s.Items.OrderByDescending(x => x.CreatedUtc).ToList() });
}

internal static class SpaceSetupEndpoints
{
    public static void Map(WebApplication app, SpaceSetup setup, string authority, Func<HttpContext, bool> isAdmin)
    {
        IResult Forbidden() => Results.Json(new { error = "Solo un administrador da de alta espacios." }, statusCode: 403);
        app.MapGet("/api/space-setup/options", (HttpContext http) => isAdmin(http) ? Results.Ok(setup.Options()) : Forbidden());
        app.MapGet("/api/space-setup/declared", (HttpContext http) => isAdmin(http) ? Results.Ok(setup.Declared()) : Forbidden());
        app.MapPost("/api/space-setup/preview", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<SpaceSetupInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(setup.Preview(input)) : Forbidden())));
        app.MapPost("/api/space-setup/{id}/retire/preview", (string id, HttpContext http) => StudioHttp.Post<SpaceRetireInput>(http, authority, _ =>
            isAdmin(http) ? Results.Ok(setup.PreviewRetirement(id)) : Forbidden()));
        app.MapPost("/api/space-setup/{id}/retire", (string id, HttpContext http) => StudioHttp.Post<SpaceRetireInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(setup.Retire(id, input, RequestIdentity.Author(http))) : Forbidden()));
        app.MapPost("/api/space-setup/confirm", (Func<HttpContext, Task<IResult>>)(http => StudioHttp.Post<SpaceSetupInput>(http, authority, input =>
            isAdmin(http) ? Results.Ok(setup.Confirm(input, RequestIdentity.Author(http))) : Forbidden())));
    }
}
