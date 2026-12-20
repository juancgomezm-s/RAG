using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

// F5 UX-H3: sesiones de consulta por persona. UX-034 (listar, buscar, paginar, inspeccionar y retirar con propietario y periodo),
// UX-037 (conversaciones visibles con apertura y retirada diferenciadas), UX-039 (cancelación solicitada frente a confirmada) y
// UX-040 (una pregunta reenviada con el mismo requestId nunca se ejecuta dos veces).
internal sealed record QueryTurnCitation(string ResultId, string Id, string UnitPath, int? Page, string Text)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueryCodeEvidence? Code { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public PassagePreview? Preview { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? QueryWordMatch { get; init; }
    public string? SourceSha256 { get; init; }
    public string? ContentVersionId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SourcePageOrigin? SourcePage { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Walkthrough { get; init; }
    /// <summary>F6-H2 (SEG-022): el documento citado ya no es visible; el texto guardado no se devuelve.</summary>
    public bool Withheld { get; init; }
}
internal sealed record QueryTurn(string RequestId, string Question, string? Mode, DateTimeOffset AskedUtc, string State, DateTimeOffset? FinishedUtc,
    string? Status, string? Message, string? Answer, List<QueryTurnCitation> Citations, string? Error)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueryCodeEvidence? CodeContext {get;init;}
    /// <summary>F5 UX-006/UX-025: agente y experiencia que respondieron el turno («agent:ID@versión», «experience:ID@versión»).</summary>
    public string? Agent { get; init; }
    public string? Experience { get; init; }
    /// <summary>F6-H2 (SEG-022): la respuesta guardada citaba un documento revocado y no se devuelve.</summary>
    public bool Withheld { get; init; }
    /// <summary>F8-W: resultados web del turno (enlace, título, extracto y fecha de consulta), guardados aunque la página cambie.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WebSearchOutcome? Web { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SourcePageAnswer? SourcePage { get; init; }
}
internal sealed record QuerySession(string Id, string Owner, string Title, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, long Revision,
    DateTimeOffset? RetiredUtc, List<QueryTurn> Turns);
internal sealed record QuerySessionSummary(string Id, string Owner, string Title, DateTimeOffset CreatedUtc, DateTimeOffset UpdatedUtc, long Revision,
    bool Retired, int Turns, string? LastQuestion);
internal sealed record QuerySessionPage(int Total, int Page, int PageSize, List<QuerySessionSummary> Items);
internal sealed record QuerySessionCreate(string? Title);
internal sealed record QuerySessionChange(long? ExpectedRevision, string? Title);
internal sealed record QuerySessionAsk(string? RequestId, string? Question, string? Mode, bool? Web = null);

internal sealed class QuerySessionStore(string directory)
{
    public const int MaxSessionsPerOwner = 200, MaxTurns = 100, MaxQuestion = 2048, MaxAnswer = 8000, MaxCitations = 12;
    private sealed record StoreState(int Format, List<QuerySession> Sessions);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private readonly object _gate = new();
    private string FilePath => Path.Combine(directory, "query-sessions.json");

    /// <summary>
    /// F6-H2 (SEG-022): visibilidad vigente de un documento citado (ruta relativa). Se evalúa en cada lectura, así que una revocación
    /// posterior llega al contexto guardado de las conversaciones: sin texto de la cita ni respuesta que pudiera contenerlo.
    /// </summary>
    public Func<Func<string, bool>>? Visibility { get; set; }
    public Func<Func<QueryTurnCitation, bool>>? EvidenceVisibility { get; set; }
    public Func<QueryCodeEvidence,bool>? CodeContextVisibility {get;set;}
    public Func<QueryTurn,bool>? RuntimeTurnVisibility {get;set;}
    private static QueryTurn WithholdContext(QueryTurn turn)=>turn with{Answer=null,SourcePage=null,Web=null,Message=WithheldNotice,Withheld=true,CodeContext=null,Citations=turn.Citations.Select(_=>new QueryTurnCitation("","","",null,""){Withheld=true}).ToList()};
    private QueryTurn RedactedContext(QueryTurn turn)=>turn.CodeContext is null||CodeContextVisibility?.Invoke(turn.CodeContext)==true?turn:
        WithholdContext(turn);
    private QueryTurn RedactedRuntime(QueryTurn turn)=>RuntimeTurnVisibility?.Invoke(turn)==true?turn:WithholdContext(turn);

    public const string WithheldNotice = "La fuente citada ya no se puede verificar para esta versión o acceso: la respuesta y las citas guardadas no se muestran.";

    internal static QueryTurn Redact(QueryTurn turn, Func<string, bool> visible)
        => RedactEvidence(turn,c=>visible(c.UnitPath));
    internal static QueryTurn RedactEvidence(QueryTurn turn,Func<QueryTurnCitation,bool> visible)
    {
        if (turn.Citations.All(visible)) return turn;
        return turn with
        {
            Answer = null, SourcePage = null, Message = WithheldNotice, Withheld = true, CodeContext = null,
            Citations = turn.Citations.Select(c => visible(c) ? c : new QueryTurnCitation("","","",null,""){Withheld=true}).ToList()
        };
    }

    private QuerySession? Redacted(QuerySession? session)
    {
        if (session is null) return session;
        var evidence=EvidenceVisibility?.Invoke();var visible=Visibility?.Invoke();
        return session with{Turns=session.Turns.Select(t=>t.CodeContext?.Runtime is not null?RedactedRuntime(t):
            evidence is not null?RedactEvidence(RedactedContext(t),evidence):visible is not null?Redact(RedactedContext(t),visible):RedactedContext(t)).ToList()};
    }

    private QueryTurn RedactedTurn(QueryTurn turn) {if(turn.CodeContext?.Runtime is not null)return RedactedRuntime(turn);turn=RedactedContext(turn);return EvidenceVisibility is not null?RedactEvidence(turn,EvidenceVisibility()):Visibility is null ? turn : Redact(turn, Visibility());}

    private StoreState Load()
    {
        if (!File.Exists(FilePath)) return new(1, []);
        var state = JsonSerializer.Deserialize<StoreState>(File.ReadAllBytes(FilePath), Json) ?? new(1, []);
        Wire.Require(state.Format == 1, "Formato de sesiones desconocido.");
        return state;
    }

    private void Save(StoreState state)
    {
        Directory.CreateDirectory(directory);
        var temp = FilePath + ".tmp-" + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Json));
        File.Move(temp, FilePath, overwrite: true);
    }

    private T Locked<T>(Func<StoreState, (T Result, bool Write)> action)
    {
        lock (_gate)
        {
            var state = Load();
            var (result, write) = action(state);
            if (write) Save(state);
            return result;
        }
    }

    private static bool Visible(QuerySession s, string owner, bool admin) => admin || s.Owner == owner;
    private static QuerySessionSummary Summary(QuerySession s) =>
        new(s.Id, s.Owner, s.Title, s.CreatedUtc, s.UpdatedUtc, s.Revision, s.RetiredUtc is not null, s.Turns.Count, s.Turns.LastOrDefault()?.Question);

    private static string CleanTitle(string? title)
    {
        var t = (title ?? "").Trim();
        Wire.Require(t.Length is >= 1 and <= 120 && !t.Any(char.IsControl), "El título debe tener 1-120 caracteres sin controles.");
        return t;
    }

    public QuerySessionPage List(string owner, bool admin, bool all, string? text, bool retired, DateTimeOffset? from, DateTimeOffset? to, int page, int pageSize)
    {
        Wire.Require(page >= 1 && pageSize is >= 1 and <= 100 && (text?.Length ?? 0) <= 200 && (from is null || to is null || from <= to),
            "Página, tamaño (1-100), texto (≤ 200) o periodo inválidos.");
        Wire.Require(!all || admin, "Solo un administrador ve las sesiones de otras personas.");
        return Locked(state =>
        {
            var rows = state.Sessions.Where(s => (all ? admin : s.Owner == owner) && (s.RetiredUtc is not null) == retired
                    && (from is null || s.UpdatedUtc >= from) && (to is null || s.UpdatedUtc <= to)
                    && (string.IsNullOrWhiteSpace(text) || s.Title.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase)
                        || s.Turns.Any(t => t.Question.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase))))
                .OrderByDescending(s => s.UpdatedUtc).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
            return (new QuerySessionPage(rows.Count, page, pageSize, rows.Skip((page - 1) * pageSize).Take(pageSize).Select(Summary).ToList()), false);
        });
    }

    public QuerySession Create(string owner, string? title) => Locked(state =>
    {
        Wire.Require(state.Sessions.Count(s => s.Owner == owner && s.RetiredUtc is null) < MaxSessionsPerOwner,
            $"Tienes {MaxSessionsPerOwner} conversaciones activas; retira alguna antes de crear otra.");
        var now = DateTimeOffset.UtcNow;
        var session = new QuerySession(Guid.NewGuid().ToString("N"), owner, CleanTitle(title ?? "Conversación " + now.ToString("yyyy-MM-dd HH:mm")), now, now, 1, null, []);
        state.Sessions.Add(session);
        return (session, true);
    });

    /// <summary>Devuelve la sesión si quien consulta es su propietario o administrador; si no, se comporta como inexistente.</summary>
    public QuerySession? Get(string id, string owner, bool admin) => Redacted(Locked(state => (state.Sessions.SingleOrDefault(s => s.Id == id && Visible(s, owner, admin)), false)));

    private QuerySession Change(string id, string owner, bool admin, long? expectedRevision, Func<QuerySession, QuerySession> change) => Locked(state =>
    {
        var index = state.Sessions.FindIndex(s => s.Id == id && Visible(s, owner, admin));
        if (index < 0) throw new KeyNotFoundException("Conversación inexistente.");
        var current = state.Sessions[index];
        if (expectedRevision is { } expected && expected != current.Revision)
            throw new ResourceCatalogConflictException("La conversación cambió desde la última lectura (revisión " + current.Revision + "). Vuelve a abrirla.");
        var next = change(current) with { Revision = current.Revision + 1, UpdatedUtc = DateTimeOffset.UtcNow };
        state.Sessions[index] = next;
        return (next, true);
    });

    public QuerySession Rename(string id, string owner, bool admin, QuerySessionChange input) =>
        Redacted(Change(id, owner, admin, input.ExpectedRevision, s => s with { Title = CleanTitle(input.Title) }))!;

    /// <summary>Retirar oculta la conversación de la lista activa sin borrar nada; se puede restaurar.</summary>
    public QuerySession Retire(string id, string owner, bool admin, long? expectedRevision, bool retire) =>
        Redacted(Change(id, owner, admin, expectedRevision, s =>
        {
            Wire.Require((s.RetiredUtc is null) == retire, retire ? "La conversación ya está retirada." : "La conversación no está retirada.");
            return s with { RetiredUtc = retire ? DateTimeOffset.UtcNow : null };
        }))!;

    /// <summary>Purgar borra definitivamente una conversación ya retirada. No toca documentos, índices ni evidencias.</summary>
    public void Purge(string id, string owner, bool admin, long? expectedRevision) => Locked(state =>
    {
        var session = state.Sessions.SingleOrDefault(s => s.Id == id && Visible(s, owner, admin)) ?? throw new KeyNotFoundException("Conversación inexistente.");
        Wire.Require(session.RetiredUtc is not null, "Solo se purga una conversación retirada.");
        if (expectedRevision is { } expected && expected != session.Revision)
            throw new ResourceCatalogConflictException("La conversación cambió desde la última lectura. Vuelve a abrirla.");
        state.Sessions.Remove(session);
        return (true, true);
    });

    /// <summary>F5 UX-006: conversaciones propias con turnos de un agente o una experiencia.</summary>
    public List<QuerySessionSummary> ListByReference(string owner, string prefix) => Locked(state => (state.Sessions
        .Where(s => s.Owner == owner && s.Turns.Any(t => (t.Agent ?? "").StartsWith(prefix, StringComparison.Ordinal) || (t.Experience ?? "").StartsWith(prefix, StringComparison.Ordinal)))
        .OrderByDescending(s => s.UpdatedUtc).Take(50).Select(Summary).ToList(), false));

    public static bool ValidRequestId(string? id) => id is { Length: >= 16 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Registra el turno como en curso, o devuelve el existente si ese requestId ya llegó (idempotencia).</summary>
    public (QueryTurn Turn, bool Existing) BeginTurn(string id, string owner, bool admin, QuerySessionAsk input, string? agent = null, string? experience = null)
    {
        Wire.Require(ValidRequestId(input.RequestId), "requestId debe tener 16-64 letras, dígitos, guion o guion bajo.");
        var question = (input.Question ?? "").Trim();
        Wire.Require(question.Length is >= 1 and <= MaxQuestion, $"La pregunta debe tener 1-{MaxQuestion} caracteres.");
        Wire.Require(input.Mode is null || input.Mode.Length is >= 1 and <= 20 && input.Mode.All(char.IsAsciiLetterLower), "Modo de consulta inválido.");
        QueryTurn? existing = null;
        var turn = new QueryTurn(input.RequestId!, question, input.Mode, DateTimeOffset.UtcNow, "Running", null, null, null, null, [], null) { Agent = agent, Experience = experience };
        Change(id, owner, admin, null, s =>
        {
            existing = s.Turns.SingleOrDefault(t => t.RequestId == input.RequestId);
            if (existing is not null) return s;
            Wire.Require(s.RetiredUtc is null, "La conversación está retirada; restáurala para seguir preguntando.");
            Wire.Require(s.Turns.Count < MaxTurns, $"La conversación llegó a {MaxTurns} preguntas; abre otra.");
            // Un turno en curso de más de 10 minutos se considera huérfano (p. ej., el servidor se reinició) y no bloquea.
            Wire.Require(s.Turns.All(t => t.State != "Running" || t.AskedUtc < DateTimeOffset.UtcNow.AddMinutes(-10)), "Ya hay una pregunta en curso en esta conversación.");
            return s with { Turns = [.. s.Turns, turn] };
        });
        if (existing is not null)
        {
            Wire.Require(existing.Question == question, "Ese requestId ya se usó con otra pregunta.");
            return (RedactedTurn(existing), true);
        }
        return (turn, false);
    }

    public QueryTurn FinishTurn(string id, string requestId, string state, SearchResult? result, string? error)
    {
        QueryTurn? finished = null;
        Locked(store =>
        {
            var index = store.Sessions.FindIndex(s => s.Id == id);
            if (index < 0) return (false, false);
            var session = store.Sessions[index];
            var turns = session.Turns.Select(t =>
            {
                if (t.RequestId != requestId || t.State != "Running") return t;
                var answer = result?.Answer is { Length: > MaxAnswer } full ? full[..MaxAnswer] : result?.Answer;
                var citations = result?.Citations.ToList() ?? [];
                var card = result?.SourcePage;
                if (card?.Citation is {} cardCitation && card.Origin is {} origin)
                {
                    // Native PDFs already have a physical page; a derived text citation also needs its PDF locator.
                    if (cardCitation.Page is null) cardCitation = cardCitation with { SourcePage = origin with { Text = "" } };
                    citations.RemoveAll(c => c.ResultId == cardCitation.ResultId && c.Id == cardCitation.Id);
                    citations.Insert(0, cardCitation);
                    card = card with { Citation = cardCitation };
                }
                return finished = t with
                {
                    State = state, FinishedUtc = DateTimeOffset.UtcNow, Status = result?.Status, Message = result?.Message, Answer = answer, Error = error, Web = result?.Web, SourcePage = card, CodeContext=result?.CodeContext,
                    Citations = citations.Take(MaxCitations).Select(c => new QueryTurnCitation(c.ResultId, c.Id, c.UnitPath, c.Page,
                        c.Text.Length > 600 ? c.Text[..600] : c.Text){Code=c.Code,Preview=PassagePreviews.Create(c.Text,t.Question,c.UnitPath),SourceSha256=c.SourceSha256,ContentVersionId=c.SnapshotId,Walkthrough=c.Walkthrough,SourcePage=c.SourcePage,QueryWordMatch=c.QueryWordMatch}).ToList()
                };
            }).ToList();
            store.Sessions[index] = session with { Turns = turns, UpdatedUtc = DateTimeOffset.UtcNow, Revision = session.Revision + 1 };
            return (true, finished is not null);
        });
        return RedactedTurn(finished ?? throw new InvalidOperationException("El turno ya no está en curso."));
    }
}

internal static class QuerySessionEndpoints
{
    public static void Map(WebApplication app, LocalWorkbench workbench, QuerySessionStore store, string authority, SemaphoreSlim gate, Func<HttpContext, bool> isAdmin)
    {
        store.EvidenceVisibility=workbench.QueryCitationVisibility;
        store.CodeContextVisibility=workbench.QueryCodeContextVisible;
        store.RuntimeTurnVisibility=workbench.QueryRuntimeTurnVisible;
        app.MapGet("/api/sessions/{id}/turns/{requestId}/code-evidence/{evidenceId}", (string id,string requestId,string evidenceId,HttpContext http)=>
        {
            http.Response.Headers.CacheControl="no-store";
            var turn=store.Get(id,RequestIdentity.Author(http),isAdmin(http))?.Turns.SingleOrDefault(t=>t.RequestId==requestId);
            var citation=turn is {Withheld:false}?turn.Citations.SingleOrDefault(c=>c.Id==evidenceId&&c.Code is not null):null;
            if(citation is null)return Results.NotFound();
            try{return Results.Ok(workbench.QueryCodeCitation(citation,http.RequestAborted));}
            catch(Exception e)when(CodeRelationQueries.Unavailable(e)){return Results.NotFound();}
        });
        static IResult Missing() => Results.NotFound(new { error = "Conversación inexistente o ajena." });
        bool SameOrigin(HttpContext http) => http.Request.Headers.Origin.ToString() == "http://" + authority;
        async Task<IResult> Post<T>(HttpContext http, Func<T, string, bool, IResult> action) where T : class
        {
            if (!SameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            T? input;
            try { input = await http.Request.ReadFromJsonAsync<T>(Wire.Json, http.RequestAborted); }
            catch (JsonException) { return Results.BadRequest(new { error = "La solicitud tiene campos desconocidos o inválidos." }); }
            if (input is null) return Results.BadRequest(new { error = "Falta la solicitud." });
            try { return action(input, RequestIdentity.Author(http), isAdmin(http)); }
            catch (KeyNotFoundException) { return Missing(); }
        }

        app.MapGet("/api/sessions", (HttpContext http, string? text, bool? retired, bool? all, DateTimeOffset? from, DateTimeOffset? to, int? page, int? pageSize) =>
            Results.Ok(store.List(RequestIdentity.Author(http), isAdmin(http), all == true, text, retired == true, from, to, page ?? 1, pageSize ?? 20)));
        app.MapGet("/api/sessions/{id}", (string id, HttpContext http) =>
        {http.Response.Headers.CacheControl="no-store";return store.Get(id, RequestIdentity.Author(http), isAdmin(http)) is { } s ? Results.Ok(s) : Missing();});
        app.MapGet("/api/sessions/{id}/turns/{requestId}", (string id, string requestId, HttpContext http) =>
        {http.Response.Headers.CacheControl="no-store";return store.Get(id, RequestIdentity.Author(http), isAdmin(http))?.Turns.SingleOrDefault(t => t.RequestId == requestId) is { } t
                ? Results.Ok(t) : Results.NotFound(new { error = "La pregunta no llegó al servidor.", code = "turn_not_found" });});
        app.MapPost("/api/sessions", (Func<HttpContext, Task<IResult>>)(http => Post<QuerySessionCreate>(http, (input, owner, _) => Results.Ok(store.Create(owner, input.Title)))));
        app.MapPost("/api/sessions/{id}/rename", (string id, HttpContext http) => Post<QuerySessionChange>(http, (input, owner, admin) => Results.Ok(store.Rename(id, owner, admin, input))));
        app.MapPost("/api/sessions/{id}/retire", (string id, HttpContext http) => Post<QuerySessionChange>(http, (input, owner, admin) => Results.Ok(store.Retire(id, owner, admin, input.ExpectedRevision, true))));
        app.MapPost("/api/sessions/{id}/restore", (string id, HttpContext http) => Post<QuerySessionChange>(http, (input, owner, admin) => Results.Ok(store.Retire(id, owner, admin, input.ExpectedRevision, false))));
        app.MapPost("/api/sessions/{id}/purge", (string id, HttpContext http) => Post<QuerySessionChange>(http, (input, owner, admin) =>
        {
            store.Purge(id, owner, admin, input.ExpectedRevision);
            return Results.Ok(new { purged = id, notice = "La conversación se borró definitivamente. Los documentos y sus evidencias no cambian." });
        }));
        app.MapPost("/api/sessions/{id}/ask", async (string id, HttpContext http) =>
        {
            if (!SameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            QuerySessionAsk? input;
            try { input = await http.Request.ReadFromJsonAsync<QuerySessionAsk>(Wire.Json, http.RequestAborted); }
            catch (JsonException) { return Results.BadRequest(new { error = "La pregunta tiene campos desconocidos o inválidos." }); }
            if (input is null) return Results.BadRequest(new { error = "Falta la pregunta." });
            var owner = RequestIdentity.Author(http);
            var admin = isAdmin(http);
            var session = store.Get(id, owner, admin);
            if (session is null) return Missing();
            // Reenvío del mismo requestId: se devuelve lo que ya hay, sin volver a consultar.
            if (session.Turns.SingleOrDefault(t => t.RequestId == input.RequestId) is { } previous)
            {
                Wire.Require(previous.Question == (input.Question ?? "").Trim(), "Ese requestId ya se usó con otra pregunta.");
                return Results.Ok(new { turn = previous, replayed = true });
            }
            // Ocupado: no se registra el turno, así que reenviar el mismo requestId después sí consulta.
            if (!await gate.WaitAsync(0, CancellationToken.None))
                return Results.Json(new { error = "Hay una consulta en curso. Intenta de nuevo cuando termine.", code = "busy" }, statusCode: 429);
            QueryTurn turn; bool existing;
            try { (turn, existing) = store.BeginTurn(id, owner, admin, input); }
            catch (KeyNotFoundException) { gate.Release(); return Missing(); }
            catch { gate.Release(); throw; }
            if (existing) { gate.Release(); return Results.Ok(new { turn, replayed = true }); }
            try
            {
                // F7-H1: sin modo o con «auto», el servidor usa el mejor modo disponible y, si no hay respuesta, los pasajes más cercanos.
                var result = turn.Mode is null or "auto"
                    ? await workbench.ProductSearchAsync(turn.Question, http.RequestAborted, input.Web == true)
                    : await workbench.SearchWithSourcePagesAsync(new SearchInput(turn.Question, turn.Mode, null), http.RequestAborted);
                var finished = store.FinishTurn(id, turn.RequestId, "Completed", result, null);
                return Results.Ok(new { turn = finished, replayed = false, result=finished.Withheld?null:result });
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
            {
                store.FinishTurn(id, turn.RequestId, "Cancelled", null, "Cancelada por quien preguntó antes de terminar.");
                return Results.Empty;
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException)
            {
                var finished = store.FinishTurn(id, turn.RequestId, "Failed", null, error.Message);
                return Results.Json(new { error = error.Message, turn = finished }, statusCode: StatusCodes.Status409Conflict);
            }
            finally { gate.Release(); }
        });
    }
}
