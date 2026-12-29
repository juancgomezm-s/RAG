using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

// F5-H2: ejecución observable. OPE-010 (correlación por petición), OPE-001 (consumo medido por periodo, espacio y tipo),
// OPE-015 (exportación paginada en ambos sentidos), SEG-019 (acceso solo administrador, retención acotada y redacción: sin
// cuerpos, cabeceras ni cadenas de consulta). Cada día es un archivo JSONL bajo el estado; nunca contiene secretos.
internal sealed record ActivityRecord(long Sequence, DateTimeOffset AtUtc, string CorrelationId, string Principal, string Method, string Route,
    string Space, string Kind, int Status, long DurationMs);
internal sealed record ActivityPage(List<ActivityRecord> Items, long? NextCursor, long? PreviousCursor, int Total, string Statement);
internal sealed record UsageRow(string Day, string Space, string Kind, int Requests, int Errors, int Denied, long TotalDurationMs);
internal sealed record UsageReport(string From, string To, List<UsageRow> Rows, int Requests, int DistinctPrincipals, string Unit, string Statement);

internal sealed class ActivityJournal
{
    public const string HeaderName = "X-Correlation-Id";
    private readonly string _directory;
    private readonly object _gate = new();
    private long _sequence;
    private static readonly JsonSerializerOptions Line = new(Wire.Json) { WriteIndented = false };
    public int RetentionDays { get; }

    public ActivityJournal(string stateDirectory, int retentionDays)
    {
        Wire.Require(retentionDays is >= 1 and <= 365, "--activity-retention-days debe estar entre 1 y 365.");
        _directory = Path.Combine(stateDirectory, "activity");
        RetentionDays = retentionDays;
        Directory.CreateDirectory(_directory);
        var limit = DateTime.UtcNow.Date.AddDays(-retentionDays);
        foreach (var file in Directory.GetFiles(_directory, "activity-*.jsonl"))
            if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file)["activity-".Length..], "yyyyMMdd", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) && day < limit)
                File.Delete(file);
        _sequence = ReadAll().Select(r => r.Sequence).DefaultIfEmpty(0).Max();
    }

    private static bool ValidCorrelation(string value) => value.Length is >= 8 and <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public async Task Observe(HttpContext http, Func<Task> next, string? librarySpace)
    {
        var supplied = http.Request.Headers[HeaderName].ToString();
        var correlation = ValidCorrelation(supplied) ? supplied : Guid.NewGuid().ToString("N");
        http.Response.Headers[HeaderName] = correlation;
        var watch = Stopwatch.StartNew();
        try { await next(); }
        finally
        {
            var endpoint = http.GetEndpoint() as RouteEndpoint;
            var pattern = endpoint?.RoutePattern.RawText ?? (http.Request.Path.StartsWithSegments("/api") ? "(sin ruta)" : "(archivo estático)");
            var space = librarySpace ?? "*";
            if (http.Request.RouteValues.TryGetValue("source", out var source) && source is string id && pattern.Contains("{source}", StringComparison.Ordinal)) space = "code:" + id;
            var kind = AccessRouteClassifier.Classify(endpoint?.RoutePattern.RawText, http.Request.Method) switch
            {
                AccessRole.Administrator => "administración", AccessRole.Contributor => "escritura", _ => "lectura"
            };
            // Una carga tiene miles de fragmentos: se anotan su inicio, lo que declara, el guardado y los fragmentos que fallan.
            if (pattern != DocumentUploadEndpoints.PiecePattern || http.Response.StatusCode != StatusCodes.Status200OK)
                Append(new(0, DateTimeOffset.UtcNow, correlation, RequestIdentity.Principal(http)?.Name ?? "local-sin-identidad", http.Request.Method, pattern,
                space, kind, http.Response.StatusCode, watch.ElapsedMilliseconds));
        }
    }

    private void Append(ActivityRecord record)
    {
        lock (_gate)
        {
            var stamped = record with { Sequence = ++_sequence };
            File.AppendAllText(Path.Combine(_directory, $"activity-{stamped.AtUtc:yyyyMMdd}.jsonl"), JsonSerializer.Serialize(stamped, Line) + "\n", Encoding.UTF8);
        }
    }

    private List<ActivityRecord> ReadAll()
    {
        lock (_gate)
            return Directory.GetFiles(_directory, "activity-*.jsonl").Order(StringComparer.Ordinal)
                .SelectMany(f => File.ReadAllLines(f).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<ActivityRecord>(l, Line)!))
                .OrderBy(r => r.Sequence).ToList();
    }

    /// <summary>Página por secuencia: after avanza, before retrocede; los cursores no dependen de posiciones que cambian.</summary>
    public ActivityPage Page(long? after, long? before, int limit, string? correlation, string? kind = null, int? status = null, string? principal = null, string? route = null,
        DateTimeOffset? from = null, DateTimeOffset? to = null)
    {
        Wire.Require(limit is >= 1 and <= 200 && (after is null || before is null), "Usa after o before (no ambos) y un límite de 1-200.");
        Wire.Require((kind?.Length ?? 0) <= 40 && (principal?.Length ?? 0) <= 160 && (route?.Length ?? 0) <= 120 && status is null or >= 100 and <= 599, "Filtros de actividad fuera de rango.");
        // UX-035: filtros combinables por tipo, estado, principal y ruta; los cursores se calculan sobre el conjunto filtrado.
        var all = ReadAll().Where(r => (correlation is null || r.CorrelationId == correlation) && (kind is null || r.Kind == kind)
            && (status is null || r.Status == status) && (principal is null || r.Principal.Contains(principal, StringComparison.OrdinalIgnoreCase))
            && (route is null || r.Route.Contains(route, StringComparison.OrdinalIgnoreCase))
            && (from is null || r.AtUtc >= from) && (to is null || r.AtUtc <= to)).ToList();
        List<ActivityRecord> items = before is { } b
            ? all.Where(r => r.Sequence < b).TakeLast(limit).ToList()
            : all.Where(r => r.Sequence > (after ?? 0)).Take(limit).ToList();
        long? next = items.Count > 0 && all.Any(r => r.Sequence > items[^1].Sequence) ? items[^1].Sequence : null;
        long? previous = items.Count > 0 && all.Any(r => r.Sequence < items[0].Sequence) ? items[0].Sequence : null;
        return new(items, next, previous, all.Count,
            $"Registro de actividad redactado: ruta declarada, método, principal, espacio, estado y duración. Sin cuerpos, cabeceras ni consultas. Retención {RetentionDays} días.");
    }

    /// <summary>F6-H3 (NFR-002): duraciones de servidor de las rutas indicadas desde una fecha, para percentiles con su muestra.</summary>
    public List<long> Durations(IReadOnlyCollection<string> routes, DateTimeOffset from) =>
        ReadAll().Where(r => r.AtUtc >= from && r.Status < 400 && routes.Contains(r.Route)).Select(r => r.DurationMs).ToList();

    private static string Csv(string value) => value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

    /// <summary>
    /// F6-H2 (SEG-019): página de exportación por secuencia. Concilia con cuenta, total y cursor; los registros ya están redactados
    /// (sin cuerpos, cabeceras ni consultas) y aquí se vuelve a descartar cualquier valor con aspecto de credencial.
    /// </summary>
    public (string Body, int Count, int Total, long? Next) Export(string format, long after, int limit)
    {
        var all = ReadAll();
        var items = all.Where(r => r.Sequence > after).Take(limit).Select(Redact).ToList();
        long? next = items.Count > 0 && all.Any(r => r.Sequence > items[^1].Sequence) ? items[^1].Sequence : null;
        var body = new StringBuilder();
        if (format == "csv")
        {
            body.Append("sequence,atUtc,correlationId,principal,method,route,space,kind,status,durationMs\n");
            foreach (var r in items)
                body.Append(string.Join(",", r.Sequence.ToString(CultureInfo.InvariantCulture), r.AtUtc.ToString("O", CultureInfo.InvariantCulture), Csv(r.CorrelationId), Csv(r.Principal),
                    r.Method, Csv(r.Route), Csv(r.Space), Csv(r.Kind), r.Status.ToString(CultureInfo.InvariantCulture), r.DurationMs.ToString(CultureInfo.InvariantCulture))).Append('\n');
        }
        else foreach (var r in items) body.Append(JsonSerializer.Serialize(r, Line)).Append('\n');
        return (body.ToString(), items.Count, all.Count, next);
    }

    private static readonly System.Text.RegularExpressions.Regex Credential = new("(bearer\\s+\\S+|(password|token|secret|apikey|api_key)=\\S+)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static ActivityRecord Redact(ActivityRecord r) => r with
    {
        Principal = Credential.Replace(r.Principal, "[redactado]"), Route = Credential.Replace(r.Route, "[redactado]"), Space = Credential.Replace(r.Space, "[redactado]")
    };

    public UsageReport Usage(DateOnly from, DateOnly to)
    {
        Wire.Require(to >= from && to.DayNumber - from.DayNumber <= 366, "Periodo de uso inválido (máximo un año).");
        var rows = ReadAll().Where(r => DateOnly.FromDateTime(r.AtUtc.UtcDateTime) is var d && d >= from && d <= to).ToList();
        var grouped = rows.GroupBy(r => (Day: r.AtUtc.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), r.Space, r.Kind))
            .Select(g => new UsageRow(g.Key.Day, g.Key.Space, g.Key.Kind, g.Count(), g.Count(r => r.Status >= 500), g.Count(r => r.Status is 401 or 403), g.Sum(r => r.DurationMs)))
            .OrderBy(r => r.Day, StringComparer.Ordinal).ThenBy(r => r.Space, StringComparer.Ordinal).ThenBy(r => r.Kind, StringComparer.Ordinal).ToList();
        return new(from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), grouped, rows.Count,
            rows.Select(r => r.Principal).Distinct(StringComparer.Ordinal).Count(), "peticiones y milisegundos de servidor",
            "Consumo medido en este servidor. No incluye costos de proveedores externos de inferencia, que no se usan en este corte.");
    }

    public static void Map(WebApplication app, ActivityJournal journal)
    {
        app.MapGet("/api/admin/activity", (long? after, long? before, int? limit, string? correlation, string? kind, int? status, string? principal, string? route, DateTimeOffset? from, DateTimeOffset? to) =>
            Results.Ok(journal.Page(after, before, limit ?? 50, correlation is { Length: > 0 } c && ValidCorrelation(c) ? c : null,
                kind is { Length: > 0 } ? kind : null, status, principal is { Length: > 0 } ? principal : null, route is { Length: > 0 } ? route : null, from, to)));
        app.MapGet("/api/admin/usage", (string? from, string? to) =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            DateOnly Parse(string? text, DateOnly fallback) => text is null ? fallback
                : DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new InvalidOperationException("Fecha inválida: usa AAAA-MM-DD.");
            return Results.Ok(journal.Usage(Parse(from, today.AddDays(-30)), Parse(to, today)));
        });
    }
}
