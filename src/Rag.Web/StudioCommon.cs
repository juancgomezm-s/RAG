using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

// F5 UX-H5..H8: piezas comunes de agentes, experiencias, flujos, invitaciones y alta guiada de espacio.

/// <summary>Fallo con estado HTTP explícito y detalle estructurado (p. ej., diagnósticos localizables).</summary>
internal sealed class StudioException(int status, string message, object? detail = null, string? code = null) : Exception(message)
{
    public int Status { get; } = status;
    public object? Detail { get; } = detail;
    public string? Code { get; } = code;
}

/// <summary>Estado en un archivo JSON propio, leído y escrito bajo un candado, con escritura atómica.</summary>
internal sealed class JsonStateFile<T>(string directory, string name) where T : class, new()
{
    private readonly string _path = Path.Combine(Paths.Full(directory), name);
    private readonly object _gate = new();

    public TResult Use<TResult>(Func<T, (TResult Result, bool Write)> action)
    {
        lock (_gate)
        {
            var state = File.Exists(_path) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(_path), Wire.Json) ?? new T() : new T();
            var (result, write) = action(state);
            if (write)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, Wire.Json));
                File.Move(temp, _path, overwrite: true);
            }
            return result;
        }
    }

    public TResult Read<TResult>(Func<T, TResult> read) => Use(s => (read(s), false));
}

internal static class StudioHttp
{
    public static bool SameOrigin(HttpContext http, string authority) => http.Request.Headers.Origin.ToString() == "http://" + authority;
    public static bool IsService(HttpContext http) => RequestIdentity.Principal(http)?.ServiceGrants is not null;
    public static string NewId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(10)).ToLowerInvariant();
    public static string Sha(object value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Wire.Encode(value)))).ToLowerInvariant();
    public static bool ValidId(string? id) => id is { Length: >= 1 and <= 64 } && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');
    public static bool PlainText(string? text, int min, int max) => text is not null && text.Trim().Length >= min && text.Length <= max && !text.Any(char.IsControl);

    public static IResult Error(Exception error) => error switch
    {
        StudioException s => Results.Json(new { error = s.Message, code = s.Code, detail = s.Detail }, statusCode: s.Status),
        KeyNotFoundException k => Results.NotFound(new { error = k.Message.Length > 0 && !k.Message.StartsWith("The given key", StringComparison.Ordinal) ? k.Message : "No existe o no es visible para ti." }),
        ResourceCatalogConflictException c => Results.Conflict(new { error = c.Message, code = "revision" }),
        ArgumentException a => Results.BadRequest(new { error = a.Message }),
        InvalidOperationException i => Results.Conflict(new { error = i.Message }),
        _ => throw error
    };

    public static async Task<IResult> Post<T>(HttpContext http, string authority, Func<T, Task<IResult>> action) where T : class
    {
        if (!SameOrigin(http, authority)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!http.Request.HasJsonContentType()) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        T? input;
        try { input = await http.Request.ReadFromJsonAsync<T>(Wire.Json, http.RequestAborted); }
        catch (JsonException) { return Results.BadRequest(new { error = "La solicitud tiene campos desconocidos o inválidos." }); }
        if (input is null) return Results.BadRequest(new { error = "Falta la solicitud." });
        try { return await action(input); }
        catch (Exception error) when (error is StudioException or KeyNotFoundException or ArgumentException or InvalidOperationException) { return Error(error); }
    }

    public static Task<IResult> Post<T>(HttpContext http, string authority, Func<T, IResult> action) where T : class =>
        Post<T>(http, authority, input => Task.FromResult(action(input)));

    public static IResult Get(Func<object?> read)
    {
        try { return read() is { } value ? Results.Ok(value) : Results.NotFound(new { error = "No existe o no es visible para ti." }); }
        catch (Exception error) when (error is StudioException or KeyNotFoundException or ArgumentException or InvalidOperationException) { return Error(error); }
    }

    public static void Expect(long current, long? expected, string what)
    {
        if (expected is null) throw new StudioException(400, "Indica expectedRevision (la revisión que leíste).");
        if (expected != current) throw new ResourceCatalogConflictException($"{what} cambió desde la última lectura (revisión {current}). Vuelve a leerlo.");
    }
}

/// <summary>Turnos de agentes y experiencias en las conversaciones propias, con la misma idempotencia por requestId.</summary>
internal static class StudioTurns
{
    public static async Task<IResult> AskAsync(HttpContext http, QuerySessionStore? sessions, SemaphoreSlim gate, string? sessionId, string? requestId,
        string? question, string mode, string agentRef, string? experienceRef, Func<CancellationToken, Task<(SearchResult Result, object Execution)>> run,
        Func<HttpContext, bool> isAdmin)
    {
        var text = (question ?? "").Trim();
        if (text.Length is < 1 or > QuerySessionStore.MaxQuestion) return Results.BadRequest(new { error = $"La pregunta debe tener 1-{QuerySessionStore.MaxQuestion} caracteres." });
        var owner = RequestIdentity.Author(http); var admin = isAdmin(http);
        if (sessionId is not null)
        {
            if (sessions is null) return Results.Conflict(new { error = "Esta Web no guarda conversaciones." });
            var session = sessions.Get(sessionId, owner, admin);
            if (session is null) return Results.NotFound(new { error = "Conversación inexistente o ajena." });
            if (session.Turns.SingleOrDefault(t => t.RequestId == requestId) is { } previous)
            {
                if (previous.Question != text) return Results.Conflict(new { error = "Ese requestId ya se usó con otra pregunta." });
                return Results.Ok(new { turn = previous, replayed = true });
            }
        }
        if (!await gate.WaitAsync(0, CancellationToken.None))
            return Results.Json(new { error = "Hay una consulta en curso. Intenta de nuevo cuando termine.", code = "busy" }, statusCode: 429);
        QueryTurn? turn = null;
        try
        {
            if (sessionId is not null)
            {
                bool existing;
                try { (turn, existing) = sessions!.BeginTurn(sessionId, owner, admin, new QuerySessionAsk(requestId, text, mode), agentRef, experienceRef); }
                catch (KeyNotFoundException) { return Results.NotFound(new { error = "Conversación inexistente o ajena." }); }
                if (existing) return Results.Ok(new { turn, replayed = true });
            }
            try
            {
                var (result, execution) = await run(http.RequestAborted);
                var finished = turn is null ? null : sessions!.FinishTurn(sessionId!, turn.RequestId, "Completed", result, null);
                return Results.Ok(new { turn = finished, replayed = false, result, execution });
            }
            catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
            {
                if (turn is not null) sessions!.FinishTurn(sessionId!, turn.RequestId, "Cancelled", null, "Cancelada por quien preguntó antes de terminar.");
                return Results.Empty;
            }
            catch (Exception error) when (error is StudioException or InvalidOperationException or ArgumentException or IOException)
            {
                var finished = turn is null ? null : sessions!.FinishTurn(sessionId!, turn.RequestId, "Failed", null, error.Message);
                return error is StudioException s
                    ? Results.Json(new { error = s.Message, code = s.Code, detail = s.Detail, turn = finished }, statusCode: s.Status)
                    : Results.Json(new { error = error.Message, turn = finished }, statusCode: StatusCodes.Status409Conflict);
            }
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException) { return StudioHttp.Error(error); }
        finally { gate.Release(); }
    }
}
