using System.Globalization;
using System.Text;
using Rag.Core;

namespace Rag.Web;

/// <summary>Ya hay notas que parecen decir lo mismo que una nueva. No se guardó nada: la persona decide si aun así quiere otra.</summary>
internal sealed class TeamMemorySimilarException(List<TeamMemoryEntry> found) : Exception("Ya hay una nota parecida. No se guardó nada: ábrela y cámbiala, o guarda la tuya si trata de otra cosa.")
{
    public List<TeamMemoryEntry> Found { get; } = found;
}

// Proponer y luego guardar, y retomar una sesión. Lo que envía un agente no entra en la memoria hasta que alguien ve el antes y el
// después y lo acepta: en la conversación, y entonces consta que lo declaró el agente, o en la pantalla.
internal sealed partial class TeamMemoryService
{
    private const int ShownProposals = 5, CompactProgress = 400, DiffCells = 250_000;

    // ---- antes y después

    /// <summary>Un campo que cambia. Cada línea lleva «-» si se quita, «+» si se añade y un espacio si sigue igual y sirve para situarse.</summary>
    private sealed record Change(string Campo, List<ChangeLine> Lineas);
    private sealed record ChangeLine(string Signo, string Texto);

    private const string ReservedDatum = "(dato de un documento que no puedes abrir)";

    private static List<Change> Changes(TeamMemoryContent? before, TeamMemoryContent after, TeamEvidenceCheck checks)
    {
        var result = new List<Change>();
        void Field(string name, string? old, string? now)
        {
            if (string.IsNullOrEmpty(old)) old = null; if (string.IsNullOrEmpty(now)) now = null;
            if (old != now) result.Add(new(name, Lines(old, now)));
        }
        static string Where(TeamMemoryContent content) => Place(content);
        string? Datum(TeamMemoryContent? content, string? words) => content?.CorrectedDocument is not { } document || checks.CanRead(document) ? words : words is null ? null : ReservedDatum;
        List<string> Evidence(TeamMemoryContent? content) => content is null ? [] : content.Evidence.Select(e => Line(checks.View(e))).ToList();

        if (before is null) { Field("proyecto", null, after.Project); Field("tipo", null, after.Kind); }
        Field("titulo", before?.Title, after.Title);
        Field("dice", Datum(before, before?.Says), Datum(after, after.Says));
        Field("debeDecir", Datum(before, before?.ShouldSay), Datum(after, after.ShouldSay));
        Field("cuerpo", before?.Body, after.Body);
        Field("quedo", before?.Progress, after.Progress);
        Field("estado", before?.Status, after.Status);
        Field("certeza", before?.Certainty, after.Certainty);
        Field("alcance", before is null ? null : Where(before), Where(after));
        var (had, has) = (Evidence(before), Evidence(after));
        if (!had.SequenceEqual(has))
        {
            List<ChangeLine> lines = [.. had.Except(has).Select(x => new ChangeLine("-", x)), .. has.Except(had).Select(x => new ChangeLine("+", x))];
            if (lines.Count > 0) result.Add(new("evidencias", lines));
        }
        return result;
    }

    private static string Line(TeamEvidenceView e) => e.Tipo + " " + (e.Tipo == "documento" ? e.Documento is { } document ? document + (e.Pagina is { } page ? ", página " + page : "") : "(cita guardada)" : e.Referencia)
        + (e.Revision is { } revision ? " @" + revision : "") + (e.Texto is { } quote ? " «" + quote + "»" : "") + (e.Nota is { } note ? " — " + note : "") + State(e);

    /// <summary>Las líneas que cambian y, alrededor, la anterior y la siguiente. Lo demás se resume con «…».</summary>
    private static List<ChangeLine> Lines(string? before, string? after)
    {
        var a = before?.Split('\n') ?? []; var b = after?.Split('\n') ?? [];
        if ((long)a.Length * b.Length > DiffCells) return [.. a.Select(x => new ChangeLine("-", x)), .. b.Select(x => new ChangeLine("+", x))];
        var common = new int[a.Length + 1, b.Length + 1];
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--) common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        var all = new List<ChangeLine>();
        for (int i = 0, j = 0; i < a.Length || j < b.Length;)
        {
            if (i < a.Length && j < b.Length && a[i] == b[j]) { all.Add(new(" ", a[i])); i++; j++; }
            else if (i < a.Length && (j == b.Length || common[i + 1, j] >= common[i, j + 1])) all.Add(new("-", a[i++]));
            else all.Add(new("+", b[j++]));
        }
        var result = new List<ChangeLine>(); var skipped = false;
        for (var i = 0; i < all.Count; i++)
        {
            var near = all[i].Signo != " " || i > 0 && all[i - 1].Signo != " " || i + 1 < all.Count && all[i + 1].Signo != " ";
            if (!near || all[i] is { Signo: " ", Texto: "" }) { skipped |= !near; continue; }
            if (skipped) { result.Add(new(" ", "…")); skipped = false; }
            result.Add(all[i]);
        }
        if (skipped) result.Add(new(" ", "…"));
        return result;
    }

    // ---- propuestas

    /// <summary>Otras propuestas sin decidir que parecen lo mismo: dos agentes pueden llegar a la vez a la misma conclusión.</summary>
    private static List<TeamMemoryProposal> Repeated(TeamMemoryProposal proposal, IReadOnlyList<TeamMemoryProposal> all) => all.Where(other => other.Id != proposal.Id && (proposal.Entry is { } entry ? other.Entry?.Id == entry.Id
        : other.Entry is null && string.Equals(other.Content.Project, proposal.Content.Project, StringComparison.OrdinalIgnoreCase) && other.Content.Kind == proposal.Content.Kind
            && (proposal.Content.Kind == "correccion" ? other.Content.Says == proposal.Content.Says && other.Content.CorrectedDocument == proposal.Content.CorrectedDocument
                : TeamMemoryStore.SameSubject(other.Content.Title, proposal.Content.Title)))).Take(3).ToList();

    private (object View, string Text) Render(TeamMemoryProposal proposal, IReadOnlyList<TeamMemoryProposal> all, TeamEvidenceCheck checks, CancellationToken token)
    {
        var content = proposal.Content; var similar = proposal.Entry is null ? store.Similar(content) : []; var repeated = Repeated(proposal, all); var changes = Changes(proposal.Before, content, checks);
        // Se enseña como la entrada que sería, con sus evidencias comprobadas y los permisos de quien mira.
        var shown = Show(new("propuesta-" + proposal.Id, proposal.Revision, 0, content, proposal.Utc, proposal.Author, proposal.Utc, proposal.Author), checks, token);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"### {(proposal.Entry is null ? "Entrada nueva" : $"Cambio de «{proposal.Before?.Title ?? proposal.Entry.Content.Title}» (id {proposal.Entry.Id}, revisión {proposal.Revision})")}\n");
        text.Append(CultureInfo.InvariantCulture, $"propuesta {proposal.Id} · {content.Project} · {proposal.Utc:yyyy-MM-dd HH:mm} UTC por {Name(proposal.Author)}{(proposal.Reason is { } reason ? " · motivo: " + reason : "")}\n");
        foreach (var change in changes)
        {
            text.Append('\n').Append(change.Campo).Append(":\n");
            foreach (var line in change.Lineas) text.Append(line.Signo).Append(' ').Append(line.Texto).Append('\n');
        }
        if (similar.Count > 0)
        {
            text.Append("\nYa hay notas parecidas. Si es lo mismo, descarta esta propuesta y cambia la que hay:\n");
            foreach (var entry in similar) text.Append(CultureInfo.InvariantCulture, $"- [{entry.Content.Kind} · {entry.Content.Status}] {entry.Content.Title} (id {entry.Id}, revisión {entry.Revision}, por {Name(entry.UpdatedBy)})\n");
        }
        if (repeated.Count > 0)
        {
            text.Append(proposal.Entry is null ? "\nOtra propuesta sin decidir parece lo mismo:\n" : "\nHay otra propuesta sin decidir para esta entrada; al guardar una, la otra dejará de valer:\n");
            foreach (var other in repeated) text.Append(CultureInfo.InvariantCulture, $"- {other.Content.Title} (propuesta {other.Id}, por {Name(other.Author)})\n");
        }
        if (proposal.Outdated) text.Append(CultureInfo.InvariantCulture, $"\nYa no se puede guardar: la entrada va por la revisión {proposal.Entry!.Revision}. Léela y vuelve a proponer el cambio.\n");
        return (new
        {
            id = proposal.Id, creada = proposal.Utc, vence = proposal.Utc.AddDays(TeamMemoryStore.ProposalDays), por = View(proposal.Author), motivo = proposal.Reason, entrada = proposal.Entry?.Id, revision = proposal.Entry is null ? (int?)null : proposal.Revision,
            desactualizada = proposal.Outdated, tituloActual = proposal.Entry?.Content.Title, contenido = View(shown), cambios = changes,
            parecidas = similar.Select(Brief).ToList(), repetidas = repeated.Select(other => new { id = other.Id, titulo = other.Content.Title, por = View(other.Author) }).ToList()
        }, text.ToString().TrimEnd());
    }

    private static object Brief(TeamMemoryEntry entry) => new
    {
        id = entry.Id, revision = entry.Revision, proyecto = entry.Content.Project, tipo = entry.Content.Kind, titulo = entry.Content.Title, estado = entry.Content.Status, certeza = entry.Content.Certainty,
        cerrada = TeamMemoryStore.IsClosed(entry.Content.Kind, entry.Content.Status), quedo = entry.Content.Progress, actualizado = entry.UpdatedUtc, por = View(entry.UpdatedBy)
    };

    public object Conflict(HttpContext http, TeamMemorySimilarException conflict) => new { error = conflict.Message, code = "parecida", parecidas = conflict.Found.Select(Brief).ToList() };

    public object Proposals(HttpContext http)
    {
        var all = store.Proposals(); var checks = Checks(http, CheckedPerReview);
        return new { propuestas = all.Select(p => Render(p, all, checks, http.RequestAborted).View).ToList() };
    }

    /// <summary>Cuántas propuestas esperan una decisión, para el menú. Si la memoria no se puede leer, la página se muestra igual.</summary>
    public int WaitingProposals()
    {
        try { return store.Waiting().Proposals; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Data.Sqlite.SqliteException) { return 0; }
    }

    /// <summary>Una corrección que vuelve a estar pendiente, o que se aprueba después de publicar, se compara otra vez con el documento.</summary>
    private void LookAgain(TeamMemoryEntry entry) { if (entry.Content.Kind == "correccion") Volatile.Write(ref _reconciled, null); }

    private void Unique(TeamMemoryContent content, string? id)
    {
        if (content.CorrectedDocument is not { } document || TeamMemoryStore.IsClosed(content.Kind, content.Status)) return;
        var same = store.PendingCorrections([document]).FirstOrDefault(e => e.Id != id && e.Content.Says == content.Says && e.Content.CorrectedPlace == content.CorrectedPlace);
        Wire.Require(same is null, $"Ya hay una corrección pendiente para ese dato (id {same?.Id}). Léela y cámbiala en vez de tener dos.");
    }

    /// <summary>Volver a una versión de una corrección respeta lo mismo que cambiarla: no se declara aplicada si el documento no lo dice.</summary>
    private void CheckReturn(TeamMemoryContent old, TeamMemoryContent now, string id, CancellationToken token)
    {
        Unique(old, id);
        if (old.Status == "aplicada" && now.Status != "aplicada")
            Wire.Require(workbench.CompareDocument(old.CorrectedDocument!, old.Says!, old.ShouldSay!, old.CorrectedPlace, token) is { Says: false } datum && (datum.ShouldSay || datum.ShouldSayElsewhere),
                "El documento publicado no dice el dato correcto: no se puede volver a una versión aplicada.");
    }

    private TeamMemoryEntry Accept(TeamMemoryProposal proposal, TeamMemoryApproval approval)
    {
        if (!proposal.Outdated) Unique(proposal.Content, proposal.Entry?.Id);
        var entry = store.Accept(proposal.Id, approval);
        LookAgain(entry);
        return entry;
    }

    private const string Undecided = "Esa propuesta no existe: ya se decidió o venció.";

    /// <summary>La decisión de una persona en la pantalla. Puede ser de una propuesta de cualquiera.</summary>
    public object Decide(HttpContext http, string id, bool accept, string? declared)
    {
        var principal = RequestIdentity.Principal(http);
        Wire.Require(principal is null || string.IsNullOrWhiteSpace(declared), "Esta instancia ya conoce a quien decide: no envíes «autor».");
        var proposal = store.Proposal(id) ?? throw new KeyNotFoundException(Undecided);
        if (!accept) { store.Discard(id); return new { descartada = true }; }
        var name = principal?.Name ?? (string.IsNullOrWhiteSpace(declared) ? Unidentified : declared.Trim());
        return new { entrada = View(Show(Accept(proposal, new(name, principal is not null, false)), Checks(http), http.RequestAborted)) };
    }

    /// <summary>
    /// Lo que envía un agente. Un cambio queda como propuesta; con <c>propuesta</c> y <c>aprobada</c> dice lo que decidió la persona. Solo
    /// puede hacerlo quien la propuso, y queda anotado que la aprobación es lo que el agente declara.
    /// </summary>
    public (object View, string Text) FromAgent(HttpContext http, TeamMemoryInput input)
    {
        var token = http.RequestAborted; var checks = Checks(http);
        if (input.Propuesta is { } id)
        {
            Wire.Require(input with { Propuesta = null, Aprobada = null, Agente = null, Autor = null } == new TeamMemoryInput(), "Con «propuesta» solo va «aprobada». Para cambiar lo que dice, haz otra propuesta y descarta esta.");
            var all = store.Proposals(); var proposal = all.FirstOrDefault(p => p.Id == id); var principal = RequestIdentity.Principal(http);
            if (proposal is null)
            {
                // Repetir la aprobación tras un corte devuelve lo que se guardó.
                if (input.Aprobada == true && store.Saved("propuesta-" + id)) return Saved(store.Accept(id, new(Unidentified, false, true)));
                throw new KeyNotFoundException(Undecided);
            }
            if (input.Aprobada is null) { var shown = Render(proposal, all, checks, token); return (new { guardada = false, propuesta = shown.View }, $"Sin guardar todavía.\n\n{shown.Text}\n\n{TeamMemoryTools.Notice}"); }
            Wire.Require(principal is null ? !proposal.Author.Verified : proposal.Author.Name == principal.Name, $"Esa propuesta es de {Name(proposal.Author)}: la decide quien la hizo, o cualquier persona del equipo en la pantalla Memoria del equipo.");
            if (input.Aprobada == false) { store.Discard(id); return (new { guardada = false, descartada = true }, "Propuesta descartada. No se guardó nada."); }
            return Saved(Accept(proposal, new(principal?.Name ?? proposal.Author.Name, false, true)));
        }
        Wire.Require(input.Aprobada is null, "«aprobada» va con el identificador de «propuesta». Primero propón el cambio y enséñaselo a la persona.");
        Wire.Require(input.AunqueHayaParecidas is null, "«aunqueHayaParecidas» es de la pantalla: aquí decides con «aprobada».");
        // La misma solicitud, ya aprobada: se devuelve lo que se guardó sin volver a comprobarlo.
        if (store.Accepted(Author(http, input), input.Solicitud) is { } done) return Saved(done);
        var (author, content, change) = Prepare(http, input, checks);
        var made = content is not null ? store.Propose(content, author, input.Motivo, input.Solicitud) : store.Propose(input.Id!, input.Revision!.Value, change!, author, input.Motivo, input.Solicitud);
        if (made.Saved is { } before) return Saved(before);
        var (view, text) = Render(made, store.Proposals(), checks, token);
        return (new { guardada = false, propuesta = view }, $"PROPUESTA: todavía no se guardó nada.\n\n{text}\n\n{TeamMemoryTools.Notice}\n\nEnseña este antes y después a la persona. Si dice que sí, llama a {TeamMemoryTools.Write} con propuesta «{made.Id}» y aprobada true; si dice que no, con aprobada false. "
            + $"No la apruebes por tu cuenta: si no hay nadie a quien preguntar, déjala, y alguien la decidirá en la pantalla Memoria del equipo. Vence a los {TeamMemoryStore.ProposalDays} días.");

        (object, string) Saved(TeamMemoryEntry entry)
        {
            var shown = Show(entry, checks, token);
            return (new { guardada = true, entrada = View(shown) }, $"{(entry.Revision == 1 ? "Entrada guardada" : "Entrada actualizada")}.\n\n{Text(shown)}\n\n{TeamMemoryTools.Notice}");
        }
    }

    // ---- retomar

    /// <summary>
    /// Lo que un agente debe saber al conectarse. Solo son números: los textos los escribe cualquiera del equipo y no pueden llegar como
    /// instrucciones del servidor.
    /// </summary>
    public string Welcome()
    {
        try
        {
            var (tasks, proposals) = store.Waiting();
            string?[] waiting = [tasks == 0 ? null : tasks == 1 ? "1 tarea en curso" : $"{tasks} tareas en curso", proposals == 0 ? null : proposals == 1 ? "1 propuesta sin decidir" : $"{proposals} propuestas sin decidir"];
            var state = tasks + proposals == 0 ? "" : "Ahora hay " + string.Join(" y ", waiting.OfType<string>()) + ". ";
            return state + "Al empezar una sesión de trabajo, llama a consultar-contexto con retomar para ver en qué quedó cada quien y qué cambió. ";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or Microsoft.Data.Sqlite.SqliteException) { return ""; }
    }

    public (object View, string Text) Resume(HttpContext http, TeamMemoryQueryInput input, bool canWrite)
    {
        var token = http.RequestAborted; Reconcile(token);
        Wire.Require(input is { Consulta: null, Alcance: null, Clave: null, Tipos: null, Estados: null, Id: null, PorRevisar: null or false, Documentos: null or false, Maximo: null, MaxCaracteres: null, IncluirCerradas: null, Historial: null or false },
            "«retomar» solo se combina con «proyecto», «agente» y «desdeCambio».");
        var principal = RequestIdentity.Principal(http);
        Wire.Require(principal is null || string.IsNullOrWhiteSpace(input.Autor), "Esta instancia ya conoce a quien pregunta: no envíes «autor».");
        var name = principal?.Name ?? (string.IsNullOrWhiteSpace(input.Autor) ? null : input.Autor.Trim()); var agent = string.IsNullOrWhiteSpace(input.Agente) ? null : input.Agente.Trim();
        var found = store.Resume(name, agent, input.Proyecto, input.DesdeCambio); var checks = Checks(http);
        var proposals = canWrite ? store.Proposals().Where(p => input.Proyecto is null || string.Equals(p.Content.Project, input.Proyecto.Trim(), StringComparison.OrdinalIgnoreCase)).ToList() : [];
        var own = found.Own.Select(entry => Show(entry, checks, token)).ToList();

        var text = new StringBuilder("# Para retomar").Append(input.Proyecto is { } project ? " · " + project.Trim() : "").Append('\n');
        text.Append(found switch
        {
            { LastChange: 0 } => "La memoria del equipo está vacía.",
            { SinceUtc: null } => $"Cambios después del número {found.Since}.",
            { FromOwn: true } => string.Create(CultureInfo.InvariantCulture, $"Tu última anotación fue el {found.SinceUtc:yyyy-MM-dd HH:mm} UTC."),
            _ => (name ?? agent) is null ? $"Di quién eres con «agente» para ver lo tuyo. Mientras, van los últimos {TeamMemoryStore.ResumeDays} días." : $"No has anotado nada todavía: van los últimos {TeamMemoryStore.ResumeDays} días."
        });
        static string Progress(TeamMemoryEntry entry) => entry.Content.Progress is not { } progress ? "" : " Quedó: " + (progress.Length <= CompactProgress ? progress : progress[..CompactProgress].TrimEnd() + "…").Replace('\n', ' ');
        static string Reference(TeamMemoryEntry entry) => string.Create(CultureInfo.InvariantCulture, $"(id {entry.Id}, revisión {entry.Revision}, {entry.Content.Project}, {entry.UpdatedUtc:yyyy-MM-dd} por {Name(entry.UpdatedBy)})");
        void Section(string title, int count, int shown, IEnumerable<string> lines)
        {
            if (count == 0) return;
            text.Append("\n\n## ").Append(title);
            foreach (var line in lines) text.Append("\n- ").Append(line);
            if (count > shown) text.Append(CultureInfo.InvariantCulture, $"\n- Hay {count - shown} más.");
        }
        Section("Tus tareas abiertas", found.OwnTotal, own.Count, own.Select(x => $"[{Label(x)}] {x.Entry.Content.Title}.{Progress(x.Entry)} {Reference(x.Entry)}"));
        Section("Qué cambió desde entonces", found.ChangesTotal, found.Changes.Count, found.Changes.Select(x =>
            $"{x.What}{(x.What == "cambiada" ? " (" + string.Join(", ", x.Fields) + ")" : "")}: [{x.Entry.Content.Kind} · {x.Entry.Content.Status}] {x.Entry.Content.Title} {Reference(x.Entry)}"));
        Section("Tareas en curso de otros", found.OthersTotal, found.Others.Count, found.Others.Select(entry => $"{entry.Content.Title}.{Progress(entry)} {Reference(entry)}"));
        Section("Lo último que anotó cada quien", found.Team.Count, found.Team.Count, found.Team.Select(x => string.Create(CultureInfo.InvariantCulture, $"{Name(x.Author)}, {x.Utc:yyyy-MM-dd HH:mm} UTC: {x.Entry.Content.Title} (id {x.Entry.Id})")));
        Section("Propuestas sin decidir", proposals.Count, Math.Min(proposals.Count, ShownProposals), proposals.Take(ShownProposals).Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Content.Title} (propuesta {p.Id}, {p.Utc:yyyy-MM-dd} por {Name(p.Author)})")));
        if (found.Waiting > 0) text.Append(CultureInfo.InvariantCulture, $"\n\nHay {found.Waiting} tareas pendientes que nadie ha empezado.");
        if (found is { LastChange: > 0, OwnTotal: 0, ChangesTotal: 0, OthersTotal: 0 }) text.Append("\n\nNo hay tareas tuyas abiertas ni cambios nuevos.");
        text.Append(CultureInfo.InvariantCulture, $"\n\nÚltimo cambio: {found.LastChange}. Pide una entrada por su id para verla completa.");
        return (new
        {
            desdeCambio = found.Since, desde = found.SinceUtc, desdeTuUltimaAnotacion = found.FromOwn, tuyas = own.Select(x => View(x)).ToList(), tuyasTotal = found.OwnTotal,
            cambios = found.Changes.Select(x => new { que = x.What, campos = x.Fields, entrada = Brief(x.Entry) }).ToList(), cambiosTotal = found.ChangesTotal,
            otras = found.Others.Select(Brief).ToList(), otrasTotal = found.OthersTotal, sinEmpezar = found.Waiting,
            equipo = found.Team.Select(x => new { por = View(x.Author), fecha = x.Utc, entrada = Brief(x.Entry) }).ToList(), propuestas = proposals.Count, ultimoCambio = found.LastChange
        }, text.ToString());
    }
}
