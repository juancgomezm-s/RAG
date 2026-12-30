using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rag.Core;

namespace Rag.Web;

internal sealed record QualityTaskInput(string? Task);
internal sealed record QualityCancelInput(string? Job);
internal sealed record QualityQuestionInput(string? Id, int? Revision, string? Question, bool Answerable, List<string>? Documents, List<string>? Texts, string? Note, bool Active);
internal sealed record QualityDeleteInput(string? Id, int Revision);
internal sealed record QualityFindingInput(string? Key, string? Stamp);
internal sealed record QualityAcceptInput(List<QualityFindingInput>? Findings, bool Accepted);
internal sealed record QualityScheduleInput(bool Enabled, int Day, int Hour, bool Questions);

// Pantalla «Calidad»: banco de preguntas y revisión de los documentos. Solo administración, porque abarca toda la biblioteca.
internal static class QualityEndpoints
{
    private const int History = 12;

    public static void Map(WebApplication app, ProductContext ctx)
    {
        if (ctx.Quality is not { } quality) return;
        var store = quality.Store; var workbench = ctx.Workbench;
        bool SameOrigin(HttpContext http) => http.Request.Headers.Origin.ToString() == "http://" + ctx.Authority;
        static IResult Refuse(int status, string error) => Results.Json(new { error }, statusCode: status);

        // Toda petición que pueda necesitar el turno de consultas lo encuentra libre, aunque el banco esté midiendo.
        app.Use(async (http, next) =>
        {
            if (HttpMethods.IsPost(http.Request.Method) && !http.Request.Path.StartsWithSegments("/api/quality")) await quality.YieldAsync(http.RequestAborted);
            await next(http);
        });
        app.Lifetime.ApplicationStarted.Register(() => quality.Start());
        app.Lifetime.ApplicationStopping.Register(quality.Dispose);

        app.MapGet("/api/quality", (HttpContext http) => ctx.IsAdmin(http) ? Guarded(() => Results.Ok(View(quality, workbench))) : Refuse(StatusCodes.Status403Forbidden, "Solo un administrador ve la calidad de una biblioteca."));
        app.MapGet("/api/quality/status", (HttpContext http) => ctx.IsAdmin(http) ? Results.Ok(new { running = quality.Running }) : Refuse(StatusCodes.Status403Forbidden, "Solo un administrador ve la calidad de una biblioteca."));

        Post<QualityTaskInput>("/api/quality/start", (http, input) =>
        {
            if (input.Task is not (QualityService.Search or QualityService.Answer or QualityService.Review)) return Refuse(StatusCodes.Status400BadRequest, "Trabajo desconocido.");
            if (workbench.Publication is null) return Refuse(StatusCodes.Status409Conflict, "Todavía no hay documentos publicados.");
            if (input.Task == QualityService.Answer && !workbench.CanMeasureAnswers) return Refuse(StatusCodes.Status409Conflict, "Esta instalación no redacta respuestas. Mide la búsqueda.");
            if (input.Task != QualityService.Review && !store.Questions().Any(q => q.Content.Active)) return Refuse(StatusCodes.Status409Conflict, "El banco no tiene preguntas activas.");
            return quality.Launch(input.Task, RequestIdentity.Author(http)) is { } job ? Results.Ok(job)
                : Results.Json(new { error = "Ya hay un trabajo en curso.", code = "busy" }, statusCode: StatusCodes.Status429TooManyRequests);
        });
        Post<QualityCancelInput>("/api/quality/cancel", (_, input) => quality.Cancel(input.Job ?? "") ? Results.Ok(new { stopping = true }) : Refuse(StatusCodes.Status409Conflict, "Ese trabajo ya no está en curso."));
        Post<QualityQuestionInput>("/api/quality/questions/save", (http, input) =>
        {
            var content = new QualityQuestionContent(input.Question ?? "", input.Answerable, input.Documents ?? [], input.Texts ?? [], input.Note, input.Active);
            var published = workbench.AnsweringDocuments();
            // Lo que ya estaba en la pregunta puede haberse retirado después; lo que se añade ahora tiene que existir.
            var before = input.Id is null ? null : store.Questions().FirstOrDefault(q => q.Id == input.Id);
            var unknown = content.Documents.Select(d => TeamMemoryText.Collapse(d ?? "")).Where(d => d.Length > 0 && !published.Contains(d) && before?.Content.Documents.Contains(d) != true).ToList();
            if (unknown.Count > 0) return Refuse(StatusCodes.Status400BadRequest, "No hay un documento publicado con ese nombre: " + string.Join(", ", unknown) + ".");
            return Results.Ok(new { saved = store.Save(input.Id, input.Revision, content, RequestIdentity.Author(http)).Id });
        });
        Post<QualityDeleteInput>("/api/quality/questions/delete", (_, input) => { store.Delete(input.Id ?? "", input.Revision); return Results.Ok(new { deleted = true }); });
        Post<QualityAcceptInput>("/api/quality/findings/accept", (http, input) =>
        {
            if (input.Findings is not { Count: > 0 and <= 1000 } findings || findings.Any(f => f?.Key is null || f.Stamp is null)) return Refuse(StatusCodes.Status400BadRequest, "Indica qué avisos.");
            var saved = store.Accept([.. findings.Select(f => (f.Key!, f.Stamp!))], input.Accepted, RequestIdentity.Author(http));
            return saved == findings.Count ? Results.Ok(new { saved }) : Refuse(StatusCodes.Status409Conflict, "Algún aviso cambió con una revisión posterior. Míralo de nuevo.");
        });
        Post<QualityScheduleInput>("/api/quality/schedule", (_, input) => { store.SaveSchedule(input.Enabled, input.Day, input.Hour, input.Questions); return Results.Ok(new { saved = true }); });

        void Post<T>(string route, Func<HttpContext, T, IResult> action) where T : class => app.MapPost(route, async (HttpContext http) =>
        {
            if (!SameOrigin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!ctx.IsAdmin(http)) return Refuse(StatusCodes.Status403Forbidden, "Solo un administrador cambia el banco de preguntas y las revisiones.");
            if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            T? input;
            try { input = await http.Request.ReadFromJsonAsync<T>(Wire.Json, http.RequestAborted); }
            catch (JsonException) { return Refuse(StatusCodes.Status400BadRequest, "La solicitud tiene campos desconocidos o inválidos."); }
            return input is null ? Refuse(StatusCodes.Status400BadRequest, "Falta la solicitud.") : Guarded(() => action(http, input));
        });
        static IResult Guarded(Func<IResult> action)
        {
            try { return action(); }
            catch (KeyNotFoundException ex) { return Refuse(StatusCodes.Status404NotFound, ex.Message); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { return Refuse(StatusCodes.Status409Conflict, ex.Message); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException) { return Refuse(StatusCodes.Status503ServiceUnavailable, "No se pudo leer o guardar el banco de preguntas."); }
        }
    }

    private static object View(QualityService quality, LocalWorkbench workbench)
    {
        var store = quality.Store; var questions = store.Questions(); var published = workbench.AnsweringDocuments();
        var search = Measure(store, QualityService.Search); var answer = Measure(store, QualityService.Answer);
        var schedule = store.Schedule(); var findings = store.Findings(); var reviews = store.Runs(QualityService.Review, limit: History);
        return new
        {
            published = workbench.Publication is not null, canMeasureAnswers = workbench.CanMeasureAnswers, running = quality.Running,
            schedule = new { schedule.Enabled, schedule.Day, schedule.Hour, schedule.Questions, next = schedule.Enabled ? schedule.Around(DateTimeOffset.UtcNow, TimeZoneInfo.Local).Next : (DateTimeOffset?)null },
            questions = questions.Select(q => new
            {
                q.Id, q.Revision, q.Content.Question, q.Content.Answerable, q.Content.Texts, q.Content.Note, q.Content.Active, q.UpdatedUtc, q.UpdatedBy,
                documents = q.Content.Documents.Select(d => new { path = d, published = published.Contains(d) }).ToList(),
                search = Outcome(search, q), answer = Outcome(answer, q)
            }).ToList(),
            search = Summary(search, questions, workbench.Publication, workbench.QualityEngine(false)), answer = Summary(answer, questions, workbench.Publication, workbench.QualityEngine(true)),
            review = new
            {
                last = reviews.FirstOrDefault(r => r.State == "Done"), attempt = Attempt(reviews),
                findings = findings.Select(f => new { f.Finding.Key, f.Finding.Stamp, f.Finding.Kind, f.Finding.Document, f.Finding.Detail, f.Finding.Others, f.FirstSeenUtc, f.New, f.AcceptedUtc, f.AcceptedBy }).ToList()
            }
        };
    }

    private sealed record Measured(List<QualityRun> Runs, QualityRun? Last, QualityRun? Before, Dictionary<string, QualityOutcome> After, Dictionary<string, QualityOutcome> Earlier);

    private static Measured Measure(QualityStore store, string task)
    {
        var runs = store.Runs(task); var done = runs.Where(r => r.State == "Done").Take(2).ToList();
        return new(runs, done.ElementAtOrDefault(0), done.ElementAtOrDefault(1), done.Count > 0 ? store.Outcomes(done[0].Id) : [], done.Count > 1 ? store.Outcomes(done[1].Id) : []);
    }

    /// <summary>El último resultado de una pregunta; nada si cambió lo que se espera de ella desde entonces.</summary>
    private static object? Outcome(Measured measured, QualityQuestion question) =>
        measured.After.GetValueOrDefault(question.Id) is not { } o || o.Revision != question.Revision ? null
            : new { o.Outcome, o.Reason, o.Position, o.Milliseconds, o.Found, change = QualityStore.Compare(measured.Earlier.GetValueOrDefault(question.Id), o).ToString() };

    /// <summary>Lo último que se intentó, cuando no llegó a terminar.</summary>
    private static QualityRun? Attempt(List<QualityRun> runs) => runs.FirstOrDefault(r => r.State != "Running") is { State: not "Done" } last ? last : null;

    /// <summary>Qué hay distinto entre una medición y otra, o entre una medición y lo que RAG usa ahora.</summary>
    private static List<string> Differences(QualityRun? run, string? publication, string? engine, string? version)
    {
        var differences = new List<string>(); if (run is null) return differences;
        if (run.Publication != publication) differences.Add("los documentos publicados");
        if (run.Engine != engine) differences.Add("el modelo o la forma de buscar");
        if (run.Version != version) differences.Add("la versión de RAG");
        return differences;
    }

    private static object Summary(Measured measured, List<QualityQuestion> questions, string? publication, string engine)
    {
        var known = questions.ToDictionary(q => q.Id, StringComparer.Ordinal); var (last, before) = (measured.Last, measured.Before);
        var changes = measured.After.Values.Where(o => known.ContainsKey(o.Question)).Select(o => QualityStore.Compare(measured.Earlier.GetValueOrDefault(o.Question), o)).ToList();
        return new
        {
            last, before, attempt = Attempt(measured.Runs), better = changes.Count(c => c == QualityChange.Better), worse = changes.Count(c => c == QualityChange.Worse), changed = before is null ? [] : Differences(last, before.Publication, before.Engine, before.Version), outdated = Differences(last, publication, engine, QualityService.Version),
            milliseconds = measured.After.Count == 0 ? (long?)null : (long)measured.After.Values.Average(o => o.Milliseconds),
            history = measured.Runs.Where(r => r.State == "Done").Take(History).Select(r => new { r.StartedUtc, r.Right, r.Wrong, r.Unmeasured, r.Scheduled }).ToList()
        };
    }
}
