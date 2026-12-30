using Microsoft.Data.Sqlite;
using Rag.Core;

namespace Rag.Web;

internal sealed record QualityJobView(string Id, string Task, string State, DateTimeOffset StartedUtc, bool Scheduled, string Part, long Done, long Total);

/// <summary>
/// Mide el banco de preguntas y revisa los documentos, de fondo y de uno en uno, cuando un administrador lo pide o a la hora
/// semanal que eligió. Las preguntas de las personas van primero: si llega una, la pregunta del banco se abandona y se repite.
/// </summary>
internal sealed class QualityService : IDisposable
{
    public const string Search = "busqueda", Answer = "respuesta", Review = "revision";
    private const int EngineFailures = 3, PatientInterruptions = 5;
    private readonly QualityStore _store;
    private readonly LocalWorkbench _workbench;
    private readonly SemaphoreSlim _gate;
    private readonly TeamMemoryStore? _memory;
    private readonly TimeProvider _clock;
    private readonly TimeZoneInfo _zone;
    private readonly Lock _sync = new();
    private readonly CancellationTokenSource _closing = new();
    private QualityJobView? _running;
    private CancellationTokenSource? _stop, _question;
    private TaskCompletionSource? _released;
    private long _lastVisit = long.MinValue / 2;
    private bool _visited;
    private Task _work = Task.CompletedTask, _timer = Task.CompletedTask;

    public QualityService(QualityStore store, LocalWorkbench workbench, SemaphoreSlim gate, TeamMemoryStore? memory, TimeProvider? clock = null, TimeZoneInfo? zone = null)
    { (_store, _workbench, _gate, _memory, _clock, _zone) = (store, workbench, gate, memory, clock ?? TimeProvider.System, zone ?? TimeZoneInfo.Local); }

    public QualityStore Store => _store;
    /// <summary>Tiempo sin preguntas de personas que el banco espera antes de seguir.</summary>
    internal TimeSpan Quiet { get; init; } = TimeSpan.FromSeconds(2);
    /// <summary>Compilación en marcha: con otra, los resultados pueden cambiar aunque nadie toque los documentos.</summary>
    internal static string Version { get; } = Wire.Id(typeof(QualityService).Module.ModuleVersionId.ToString(), typeof(Workspace).Module.ModuleVersionId.ToString())[..12];

    /// <summary>Avisos de la revisión que nadie ha mirado; el menú no falla por ellos.</summary>
    public int Waiting()
    {
        try { return _store.Waiting(); }
        catch (Exception ex) when (Expected(ex)) { return 0; }
    }

    public QualityJobView? Running { get { lock (_sync) return _running; } }

    // ---------------------------------------------------------------- arranque, hora semanal y cierre

    public void Start(TimeSpan? every = null)
    {
        _timer = Detached(async () =>
        {
            Quietly(_store.CloseInterrupted);
            using var timer = new PeriodicTimer(every ?? TimeSpan.FromMinutes(1), _clock);
            do Quietly(StartIfDue); while (await timer.WaitForNextTickAsync(_closing.Token));
        });
    }

    /// <summary>Si pasó la hora semanal sin que hubiera una revisión, la empieza: también cuando RAG estaba cerrado a esa hora.</summary>
    internal void StartIfDue()
    {
        if (Running is not null || !_workbench.HasLibrary) return;
        var schedule = _store.Schedule();
        if (schedule.IsDue(_clock.GetUtcNow(), _store.LastReviewStarted(), _zone)) Launch(Review, "revisión semanal", scheduled: true, thenQuestions: schedule.Questions);
    }

    /// <summary>Fuera de la petición que lo pide: ni sus permisos de lectura ni su cancelación valen para un trabajo de toda la biblioteca.</summary>
    private static Task Detached(Func<Task> work) { using (ExecutionContext.SuppressFlow()) return Task.Run(work); }

    private static void Quietly(Action action) { try { action(); } catch (Exception ex) when (Expected(ex)) { } }

    private static bool Expected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException
        or System.Text.Json.JsonException or SqliteException or HttpRequestException;

    public void Dispose()
    {
        _closing.Cancel();
        try { Task.WaitAll([_work, _timer], TimeSpan.FromSeconds(10)); } catch (AggregateException) { }
    }

    // ---------------------------------------------------------------- un trabajo a la vez

    /// <summary>Null si ya hay un trabajo en curso.</summary>
    public QualityJobView? Launch(string task, string by, bool scheduled = false, bool thenQuestions = false)
    {
        lock (_sync)
        {
            if (_running is not null || _closing.IsCancellationRequested) return null;
            var stop = _stop = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
            var job = _running = new(Guid.NewGuid().ToString("N"), task, "Running", _clock.GetUtcNow(), scheduled, "", 0, 0);
            _work = Detached(async () =>
            {
                try
                {
                    await Run(task, by, scheduled, stop.Token);
                    if (thenQuestions && !stop.IsCancellationRequested && _store.Questions().Any(q => q.Content.Active))
                    {
                        lock (_sync) _running = _running! with { Task = Search, Part = "", Done = 0, Total = 0 };
                        await Run(Search, by, scheduled, stop.Token);
                    }
                }
                catch (Exception ex) when (Expected(ex)) { }
                finally { lock (_sync) { _running = null; _stop = null; } stop.Dispose(); }
            });
            return job;
        }
    }

    public bool Cancel(string id)
    {
        CancellationTokenSource stop;
        lock (_sync)
        {
            if (_running?.Id != id) return false;
            _running = _running with { State = "Stopping" };
            stop = _stop!;
        }
        Signal(stop);
        return true;
    }

    /// <summary>Fuera del candado: cancelar ejecuta allí mismo lo que esperaba. Si el trabajo ya acabó no hay nada que parar.</summary>
    private static void Signal(CancellationTokenSource source) { try { source.Cancel(); } catch (ObjectDisposedException) { } }

    private void Progress(string part, long done, long total) { lock (_sync) if (_running is not null) _running = _running with { Part = part, Done = done, Total = total }; }

    private async Task Run(string task, string by, bool scheduled, CancellationToken token)
    {
        var answer = task == Answer;
        var run = _store.Begin(task, by, scheduled, _workbench.Publication, task == Review ? null : _workbench.QualityEngine(answer), Version);
        try
        {
            if (task == Review)
            {
                var result = await ReviewAsync(token);
                _store.SaveFindings(run.Id, result.Kinds, result.Findings);
                _store.Finish(run, "Done", string.Join(" ", new[] { result.Documents == 1 ? "1 documento revisado." : $"{result.Documents} documentos revisados." }.Concat(result.Problems)));
            }
            else
            {
                var outcomes = await MeasureAsync(answer, token);
                _store.Finish(run, "Done", null, outcomes);
            }
        }
        // Al cerrarse el programa el trabajo queda «en curso» y el próximo arranque lo da por interrumpido: la revisión semanal se repite.
        catch (OperationCanceledException) when (_closing.IsCancellationRequested) { throw new IOException("RAG se está cerrando."); }
        catch (OperationCanceledException) { _store.Finish(run, "Cancelled", "Detenido antes de terminar."); throw new IOException("Detenido."); }
        catch (Exception ex) when (Expected(ex)) { _store.Finish(run, "Failed", ex is SqliteException ? "No se pudo leer o guardar una base de datos." : ex.Message); }
        catch (Exception) { _store.Finish(run, "Failed", "Error inesperado durante el trabajo."); throw; }
    }

    private async Task<QualityReviewResult> ReviewAsync(CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            var publication = _workbench.Publication;
            try { return _workbench.ReviewDocuments(_memory, _clock.GetUtcNow(), p => Progress(p.Part, p.Done, p.Total), token); }
            // Una publicación mientras se leía: se empieza otra vez con la nueva.
            catch (InvalidOperationException) when (attempt < 3 && _workbench.Publication != publication) { await Task.Delay(Quiet, token); }
        }
    }

    private async Task<List<QualityOutcome>> MeasureAsync(bool answer, CancellationToken token)
    {
        var questions = _store.Questions().Where(q => q.Content.Active).ToList();
        Wire.Require(questions.Count > 0, "El banco no tiene preguntas activas.");
        var published = _workbench.AnsweringDocuments(); var outcomes = new List<QualityOutcome>(); var down = 0;
        foreach (var question in questions)
        {
            Progress("preguntas", outcomes.Count, questions.Count);
            var (measure, milliseconds) = await AskAsync(question.Content, answer, published, token);
            outcomes.Add(new(question.Id, question.Revision, measure.Outcome, measure.Reason, measure.Position, milliseconds, measure.Found));
            down = measure.EngineDown ? down + 1 : 0;
            Wire.Require(down < EngineFailures, "El modelo que redacta las respuestas no responde. Comprueba el motor y vuelve a medir.");
        }
        return outcomes;
    }

    // ---------------------------------------------------------------- las personas, primero

    private async Task<(QualityMeasure Measure, long Milliseconds)> AskAsync(QualityQuestionContent question, bool answer, HashSet<string> published, CancellationToken token)
    {
        for (var attempt = 1; ; attempt++)
        {
            // Con preguntas de personas una detrás de otra, tras varios intentos la del banco termina y la persona la espera: si no, no acabaría nunca.
            var patient = attempt <= PatientInterruptions;
            if (patient) while (Environment.TickCount64 - Interlocked.Read(ref _lastVisit) is var since && since < Quiet.TotalMilliseconds) await Task.Delay(TimeSpan.FromMilliseconds(Quiet.TotalMilliseconds - since + 1), token);
            // Quien acaba de interrumpirla tiene que llegar antes al turno.
            else await Task.Delay(Quiet, token);
            // No se libera aquí: una petición puede estar cancelándolo. Se va con el del trabajo.
            var current = CancellationTokenSource.CreateLinkedTokenSource(token); var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var held = false;
            // Se anuncia antes de pedir el turno: quien llegue entre medias también lo encuentra libre.
            lock (_sync) (_question, _released) = (patient ? current : null, released);
            try
            {
                await _gate.WaitAsync(current.Token); held = true;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                return (await _workbench.MeasureQuestionAsync(question, answer, published, current.Token), watch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && current.IsCancellationRequested) { }
            catch (Exception ex) when (Expected(ex)) { return (new(QualityStore.Unmeasured, "No se pudo preguntar: " + ex.Message, null, []), 0); }
            finally
            {
                if (held) _gate.Release();
                lock (_sync)
                {
                    (_question, _released) = (null, null);
                    // La persona pudo esperar más que la pausa: esta cuenta desde ahora, para que llegue ella antes al turno.
                    if (_visited) { _lastVisit = Environment.TickCount64; _visited = false; }
                }
                released.TrySetResult();
            }
        }
    }

    /// <summary>Deja libre el turno para la petición que llega. Espera a que la pregunta del banco lo suelte, que casi siempre es inmediato.</summary>
    public async Task YieldAsync(CancellationToken token)
    {
        Task? released; CancellationTokenSource? question;
        Interlocked.Exchange(ref _lastVisit, Environment.TickCount64);
        lock (_sync) { (released, question) = (_released?.Task, _question); _visited |= released is not null; }
        if (released is null) return;
        if (question is not null) Signal(question);
        try { await released.WaitAsync(TimeSpan.FromSeconds(30), token); } catch (TimeoutException) { }
    }
}
