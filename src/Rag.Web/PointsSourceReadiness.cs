using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;

namespace Rag.Web;

// Administrative observation only. Never serialize business facts, exceptions or provider labels.
internal sealed record PointsReadinessView(string Contract, bool Loaded, bool Enabled, bool CanVerify,
    bool IsFictional, string State, string Cut, DateTimeOffset? CheckedUtc, string Message);
internal sealed class PointsSourceReadiness : IDisposable
{
    private readonly PointsExampleReader? _reader;
    private readonly string _cut;
    private readonly IDisposable? _owned;
    private readonly bool _loaded;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PointsSourceReadiness(bool loaded, PointsExampleReader? reader = null, string cut = "Unverified", IDisposable? owned = null)
        => (_loaded, _reader, _cut, _owned) = (loaded, reader, cut, owned);
    internal static PointsSourceReadiness Disabled() => new(false);
    // A configured business reader is NOT a safe health probe. Opening its session does no I/O.
    internal static PointsSourceReadiness Unverified() => new(true);
    // Only used with the private seeded SQLite created by MapWithVisual, never an external connector.
    internal static PointsSourceReadiness ClosedSqlite(PointsExampleReader reader) => new(true, reader, "ClosedFixture");
    // Strongly tied to the closed, in-memory HTTP transport; it cannot fall back to a network source.
    internal static PointsSourceReadiness SyntheticHttp(PointsDemoHttpSource source)
    {
        var connector = new PointsHttpReadConnector(PointsDemoHttpSource.Endpoint, "http-points-synthetic", source.Transport());
        var reader = connector.CreateReader(new HashSet<RemoteOperation> { RemoteOperation.DataRead }, new HashSet<string> { "E001" });
        return new(true, reader, "DeclaredSameCut", connector);
    }
    private PointsReadinessView View(string state, string message, DateTimeOffset? at = null, string cut = "Unverified")
        => new("points-readiness/1", _loaded, _loaded, _reader is not null, true, state, cut, at, message);
    internal PointsReadinessView Describe() => !_loaded
        ? View("Disabled", "No hay una fuente de fidelización habilitada. No se ha consultado ninguna fuente.")
        : View("Loaded", _reader is null
            ? "Fuente cargada; disponibilidad y corte sin verificar. El contrato no ofrece un sondeo sin datos de personas. Se requiere un sondeo aprobado antes de comprobar una fuente real."
            : "Ejemplo ficticio cargado; aún no verificado. La comprobación explícita sólo lee el control sintético, nunca personas reales.");
    internal async Task<PointsReadinessView> VerifyAsync(CancellationToken ct)
    {
        if (_reader is null) return Describe();
        if (!await _gate.WaitAsync(0, ct)) return View("Busy", "Ya hay una comprobación en curso; espera antes de repetirla.");
        try
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            var answer = await _reader.ReadAsync("E001", budget.Token);
            ct.ThrowIfCancellationRequested();
            var at = DateTimeOffset.UtcNow;
            return answer.Status switch
            {
                "Available" when answer.RecordFound == true && answer.Balance is not null && (_cut == "ClosedFixture" || answer.MovementsComplete == true)
                    && answer.Movements.Count > 0 && answer.LastOrder is not null => View("Ready",
                    _cut == "ClosedFixture"
                        ? "Lista para el control ficticio local: saldo, movimientos y último pedido disponibles en la fixture cerrada. No acredita disponibilidad ni corte de una fuente externa."
                        : "Lista para el control ficticio: saldo, movimientos y último pedido completos, con el mismo corte declarado. No acredita otros clientes ni disponibilidad futura.", at, _cut),
                "SourceUnavailable" => View("Unavailable", "Fuente no disponible o respuesta no válida. No se ha confirmado la disponibilidad de los datos.", at),
                "SourceChanged" => View("Changed", "El corte cambió durante la lectura. No se pueden combinar saldo, movimientos y pedido.", at),
                _ => View("Partial", "Fuente parcial: no se pudo verificar el conjunto completo de saldo, movimientos y último pedido. Los datos desconocidos no son cero.", at)
            };
        }
        catch (Exception) when (ct.IsCancellationRequested)
        { throw new OperationCanceledException(ct); }
        catch (RemoteDataException ex) when (ex.Code == RemoteErrorCode.PermissionDenied)
        { return View("AccessDenied", "Acceso rechazado: revisar autenticación y permisos en el host. La respuesta no permite distinguir ambos motivos.", DateTimeOffset.UtcNow); }
        catch (Exception ex) when (ex is RemoteDataException or HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        { return View("Unavailable", "Fuente no disponible o tiempo de comprobación agotado. No se han confirmado datos.", DateTimeOffset.UtcNow); }
        finally { _gate.Release(); }
    }
    public void Dispose() { _owned?.Dispose(); _gate.Dispose(); }
}
internal static class PointsSourceReadinessEndpoints
{
    private sealed record VerifyInput;
    internal static void Map(WebApplication app, PointsSourceReadiness readiness, string authority, Func<HttpContext, bool> admin)
    {
        bool Allowed(HttpContext http) => !StudioHttp.IsService(http) && admin(http);
        app.MapGet("/api/admin/points-source", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Allowed(http) ? Results.Ok(readiness.Describe()) : Results.StatusCode(403);
        });
        app.MapPost("/api/admin/points-source/verify", (Func<HttpContext, Task<IResult>>)(http =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!Allowed(http)) return Task.FromResult<IResult>(Results.StatusCode(403));
            return StudioHttp.Post<VerifyInput>(http, authority, async _ => Results.Ok(await readiness.VerifyAsync(http.RequestAborted)));
        }));
        app.Lifetime.ApplicationStopped.Register(readiness.Dispose);
    }
}
