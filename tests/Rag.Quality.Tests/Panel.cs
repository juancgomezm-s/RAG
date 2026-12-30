using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

/// <summary>Rutas de «Calidad» con el servidor real: permisos, mediciones, revisión, prioridad de las personas y revisión semanal.</summary>
internal static class Panel
{
    internal static int FreePort() { var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return port; }

    internal static async Task Run(string root, Action<string, bool, string?> check)
    {
        void Check(string name, bool pass, string? detail = null) => check(name, pass, detail);
        await using var model = await FakeModel.Start(); var source = Path.Combine(root, "carpeta"); var state = Path.Combine(root, "estado"); Directory.CreateDirectory(source);
        var today = DateTime.Today; var body = string.Join(' ', Enumerable.Range(0, 220).Select(i => "detalle" + i % 97 + " norma" + i));
        void Write(string name, string text, int daysAgo) { File.WriteAllText(Path.Combine(source, name), text); File.SetLastWriteTime(Path.Combine(source, name), today.AddDays(-daysAgo)); }
        Write("viaticos-2024.md", $"# Viáticos\n\nLos viáticos se reportan en 15 días.\n\nVigente hasta el 31 de diciembre de 2024.\n\n{body}\n", 400);
        Write("viaticos-2025.md", $"# Viáticos\n\nLos viáticos se reportan en 30 días.\n\n{body}\n", 20);
        Write("garantia.md", $"# Garantía\n\nLa garantía de la licuadora cubre doce meses.\n\nPróxima revisión: {today.AddDays(10):dd/MM/yyyy}\n", 5);
        Write("envios.md", "# Envíos\n\nLos envíos a la costa tardan cinco jornadas.\n", 5);
        Write("tarifa.md", "# Tarifa\n\nLa tarifa del taller es de 40 euros por hora.\n", 5); File.Copy(Path.Combine(source, "tarifa.md"), Path.Combine(source, "tarifa-copia.md"));
        File.WriteAllText(Path.Combine(root, "vectores.json"), model.Embeddings); File.WriteAllText(Path.Combine(root, "redactor.json"), model.Generation);

        LocalWorkbench work = null!; ProductContext context = null!; WebApplication app = null!; HttpClient client = null!; string origin = "", readers = "";
        async Task Open(TimeSpan? every = null)
        {
            var port = FreePort(); origin = "http://127.0.0.1:" + port;
            work = new LocalWorkbench(state, null, Path.Combine(root, "vectores.json"), Path.Combine(root, "redactor.json"), "pruebas", true, source, null, null);
            var settings = new ProductSettings { StateDirectory = state }; settings.Overlay(new() { ["--state"] = state }); var gate = new SemaphoreSlim(1);
            context = new ProductContext
            {
                Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = gate, Ui = "product", McpEnabled = true, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false,
                IdentityEnabled = false, IsAdmin = http => http.Request.Headers["X-Rol"] == "admin", CanContribute = http => http.Request.Headers["X-Rol"] != "lector",
                Quality = new(new QualityStore(state), work, gate, new TeamMemoryStore(state)) { Quiet = TimeSpan.FromMilliseconds(150) }
            };
            var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
            app = builder.Build();
            // Como la identidad del producto: el ámbito de lectura de quien pide se fija antes que nada.
            app.Use(async (http, next) => { using var scope = readers.Length > 0 ? DocumentReaderScope.Enter(new(new HashSet<string> { readers })) : null; await next(http); });
            ProductEndpoints.Map(app, context); await app.StartAsync(); client = new HttpClient { BaseAddress = new(origin), Timeout = TimeSpan.FromSeconds(60) };
        }
        async Task Close() { client.Dispose(); await app.StopAsync(); await app.DisposeAsync(); }
        async Task<(int Status, JsonElement Body)> Send(HttpMethod method, string route, object? value = null, string role = "admin", string? from = null)
        {
            using var request = new HttpRequestMessage(method, route); if (value is not null) request.Content = JsonContent.Create(value);
            request.Headers.Add("X-Rol", role); if (method != HttpMethod.Get) request.Headers.Add("Origin", from ?? origin);
            using var response = await client.SendAsync(request); var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default);
        }
        async Task<JsonElement> View() => (await Send(HttpMethod.Get, "/api/quality")).Body;
        async Task Idle() { for (var i = 0; i < 600; i++, await Task.Delay(50)) if ((await Send(HttpMethod.Get, "/api/quality/status")).Body.GetProperty("running").ValueKind == JsonValueKind.Null) return; throw new InvalidOperationException("El trabajo no terminó."); }
        async Task<JsonElement> Launch(string task) { var started = await Send(HttpMethod.Post, "/api/quality/start", new { task }); if (started.Status != 200) throw new InvalidOperationException(started.Status + " " + started.Body); await Idle(); return await View(); }
        async Task Publish()
        {
            var plan = (await Send(HttpMethod.Post, "/api/documents/plan")).Body; var published = await Send(HttpMethod.Post, "/api/documents/publish", new { planId = plan.GetProperty("planId").GetString(), visible = true });
            if (published.Status != 200) throw new InvalidOperationException("No se publicó: " + published.Body);
            for (var i = 0; i < 600; i++, await Task.Delay(50))
                if ((await Send(HttpMethod.Get, "/api/documents/publish/status")).Body.GetProperty("publishing") is { ValueKind: JsonValueKind.Object } job && job.GetProperty("state").GetString() != "Running")
                { if (job.GetProperty("state").GetString() != "Done") throw new InvalidOperationException("No se publicó: " + job); return; }
            throw new InvalidOperationException("La publicación no terminó.");
        }
        Task<(int Status, JsonElement Body)> Save(string text, string[]? documents = null, string[]? texts = null, bool answerable = true, string? id = null, int? revision = null, bool active = true) =>
            Send(HttpMethod.Post, "/api/quality/questions/save", new { id, revision, question = text, answerable, documents = documents ?? [], texts = texts ?? [], note = (string?)null, active });
        static string Outcomes(JsonElement view, string level) => string.Join(" · ", view.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty(level)).Select(o => o.ValueKind == JsonValueKind.Null ? "-" : o.GetProperty("outcome").GetString() + "/" + o.GetProperty("change").GetString()));
        static string Reasons(JsonElement view, string level) => string.Join(" · ", view.GetProperty("questions").EnumerateArray().Select(q => q.GetProperty(level)).Where(o => o.ValueKind != JsonValueKind.Null).Select(o => o.GetProperty("reason").GetString()));
        static List<string> Findings(JsonElement view, bool accepted = false) => [.. view.GetProperty("review").GetProperty("findings").EnumerateArray().Where(f => (f.GetProperty("acceptedUtc").ValueKind != JsonValueKind.Null) == accepted)
            .Select(f => f.GetProperty("kind").GetString() + ":" + (f.GetProperty("document").GetString() ?? "")).Order(StringComparer.Ordinal)];

        await Open();
        try
        {
            // ---- Permisos.
            var routes = new[] { "start", "cancel", "questions/save", "questions/delete", "findings/accept", "schedule" }; var closed = true;
            foreach (var role in new[] { "lector", "autor" })
            {
                closed &= (await Send(HttpMethod.Get, "/api/quality", role: role)).Status == 403 && (await Send(HttpMethod.Get, "/api/quality/status", role: role)).Status == 403;
                foreach (var route in routes) closed &= (await Send(HttpMethod.Post, "/api/quality/" + route, new { }, role)).Status == 403;
            }
            Check("solo-administracion", closed && (await Send(HttpMethod.Post, "/api/quality/start", new { task = "revision" }, from: "http://otra.test")).Status == 403);
            Check("politica-de-rutas", routes.All(r => AccessRouteClassifier.Classify("/api/quality/" + r, "POST") == AccessRole.Administrator) && AccessRouteClassifier.Classify("/api/quality", "GET") == AccessRole.Administrator && AccessRouteClassifier.Classify("/api/quality/status", "GET") == AccessRole.Administrator);
            var can = async (string role) => { var p = (await Send(HttpMethod.Get, "/api/product", role: role)).Body; return (p.GetProperty("can").GetProperty("quality").GetBoolean(), p.GetProperty("waiting").GetProperty("quality").GetInt32()); };
            Check("menu", await can("admin") == (true, 0) && await can("autor") == (false, 0));
            Check("sin-documentos-no-hay-nada-que-medir", (await Send(HttpMethod.Post, "/api/quality/start", new { task = "revision" })).Status == 409 && !File.Exists(Path.Combine(state, QualityStore.FileName)));

            // ---- Preguntas.
            await Publish();
            Check("rechaza-un-documento-que-no-existe", (await Save("¿Plazo?", ["no-existe.md"])) is { Status: 400 } missing && missing.Body.GetProperty("error").GetString()!.Contains("no-existe.md"));
            Check("rechaza-campos-ajenos", (await Send(HttpMethod.Post, "/api/quality/questions/save", new { question = "¿Algo?", otro = 1 })).Status == 400);
            foreach (var (text, documents, texts) in new (string, string[], string[])[] { ("¿Cuánto cubre la garantía de la licuadora?", ["garantia.md"], ["doce meses | 12 meses"]), ("¿Cuánto tardan los envíos a la costa?", ["envios.md"], []), ("¿Cuánto cuesta la tarifa del taller por hora?", ["tarifa.md", "tarifa-copia.md"], ["60 euros"]) })
                if (await Save(text, documents, texts) is { Status: not 200 } wrong) throw new InvalidOperationException(wrong.Body.ToString());
            Check("sin-respuesta-esperada", (await Save("¿Quién ganó el torneo de ajedrez?", answerable: false)).Status == 200 && (await Save("¿Quién ganó el TORNEO de ajedrez?", answerable: false)).Status == 409);

            // ---- Medir.
            var chats = model.Chats; var view = await Launch("busqueda"); var summary = view.GetProperty("search");
            Check("mide-la-busqueda-sin-el-modelo", Outcomes(view, "search") == "bien/New · bien/New · mal/New · sin-medir/New" && model.Chats == chats && summary.GetProperty("last").GetProperty("right").GetInt32() == 2, Outcomes(view, "search") + " " + Reasons(view, "search"));
            view = await Launch("respuesta");
            Check("mide-la-respuesta", Outcomes(view, "answer").StartsWith("bien/New · bien/New · mal/New · ", StringComparison.Ordinal) && Reasons(view, "answer").Contains("La respuesta no dice «60 euros»") && model.Chats > chats, Outcomes(view, "answer") + " " + Reasons(view, "answer"));
            Check("no-guarda-texto-de-las-respuestas", !await Contains(state, "licuadora cubre"));

            // Cambia un documento: la pregunta empeora y se dice qué cambió entre las dos mediciones.
            var tariff = view.GetProperty("questions")[2]; await Save(tariff.GetProperty("question").GetString()!, ["tarifa.md", "tarifa-copia.md"], ["40 euros"], id: tariff.GetProperty("id").GetString(), revision: 1);
            Check("lo-medido-antes-de-cambiarla-no-vale", Outcomes(await View(), "search") == "bien/New · bien/New · - · sin-medir/New");
            Check("lo-medido-sigue-valiendo-si-nada-cambio", view.GetProperty("search").GetProperty("outdated").GetArrayLength() == 0 && view.GetProperty("answer").GetProperty("outdated").GetArrayLength() == 0);
            Write("envios.md", "# Envíos\n\nTexto retirado.\n", 0); Write("costa.md", "# Costa\n\nLos envíos a la costa tardan nueve jornadas.\n", 0); await Publish(); view = await Launch("busqueda"); summary = view.GetProperty("search");
            Check("dice-que-empeora-y-que-cambio", Outcomes(view, "search") == "bien/Same · mal/Worse · bien/New · sin-medir/New" && summary.GetProperty("worse").GetInt32() == 1 && view.GetProperty("answer").GetProperty("outdated").GetArrayLength() == 1 && summary.GetProperty("changed").EnumerateArray().Select(x => x.GetString()).SequenceEqual(["los documentos publicados"]), Outcomes(view, "search") + " " + summary.GetProperty("changed"));

            // ---- Uno a la vez, cancelable, y las personas primero.
            model.Delay = TimeSpan.FromSeconds(4); var job = (await Send(HttpMethod.Post, "/api/quality/start", new { task = "respuesta" })).Body; for (var before = model.Chats; model.Chats == before; await Task.Delay(20)) { }
            Check("uno-a-la-vez", (await Send(HttpMethod.Post, "/api/quality/start", new { task = "revision" })).Status == 429 && (await Send(HttpMethod.Post, "/api/quality/cancel", new { job = "otro" })).Status == 409);
            model.Delay = TimeSpan.Zero; var clock = System.Diagnostics.Stopwatch.StartNew(); var asked = await Send(HttpMethod.Post, "/api/ask", new { question = "¿Cuánto cubre la garantía de la licuadora?" }, "lector");
            Check("la-persona-no-espera-ni-recibe-un-ocupado", asked.Status == 200 && asked.Body.GetProperty("state").GetString() == "answer" && clock.ElapsedMilliseconds < 3000, $"{asked.Status} en {clock.ElapsedMilliseconds} ms, {model.Cancelled} interrumpida");
            await Idle(); view = await View(); Check("la-pregunta-interrumpida-se-repite", view.GetProperty("answer").GetProperty("attempt").ValueKind == JsonValueKind.Null && view.GetProperty("answer").GetProperty("last").GetProperty("id").GetString() is not null && Outcomes(view, "answer").Split(" · ").Length == 4 && !Outcomes(view, "answer").Contains('-' + "/"), Outcomes(view, "answer"));
            model.Delay = TimeSpan.FromMilliseconds(60); var storm = (await Send(HttpMethod.Post, "/api/quality/start", new { task = "respuesta" })).Status; var people = 0;
            for (var i = 0; i < 25; i++) { var one = await Send(HttpMethod.Post, "/api/ask", new { question = "¿Cuánto cubre la garantía de la licuadora?" }, "lector"); if (one.Status == 200) people++; await Task.Delay(20); }
            await Idle(); Check("con-preguntas-seguidas-el-banco-termina", storm == 200 && people == 25 && (await View()).GetProperty("answer").GetProperty("attempt").ValueKind == JsonValueKind.Null, people + " de 25 respondidas a la primera");
            model.Delay = TimeSpan.FromSeconds(4); job = (await Send(HttpMethod.Post, "/api/quality/start", new { task = "respuesta" })).Body; await Task.Delay(300); clock.Restart();
            var cancelled = (await Send(HttpMethod.Post, "/api/quality/cancel", new { job = job.GetProperty("id").GetString() })).Status; await Idle(); view = await View(); model.Delay = TimeSpan.Zero;
            Check("cancelar", cancelled == 200 && clock.ElapsedMilliseconds < 2000 && view.GetProperty("answer").GetProperty("attempt").GetProperty("state").GetString() == "Cancelled" && Outcomes(view, "answer").Contains("bien"));
            model.Down = true; view = await Launch("respuesta"); model.Down = false;
            Check("sin-modelo-se-para-pronto-y-no-cuenta", view.GetProperty("answer").GetProperty("attempt").GetProperty("message").GetString()!.Contains("no responde") && Outcomes(view, "answer").Contains("bien"));

            // ---- Revisar documentos.
            File.WriteAllText(Path.Combine(source, "nuevo.md"), "# Nuevo\n\nTodavía sin publicar.\n"); File.Delete(Path.Combine(source, "costa.md"));
            var memory = new TeamMemoryStore(state, new Old(DateTimeOffset.UtcNow.AddDays(-20)));
            memory.Add(new("Pruebas", "correccion", "Tarifa vieja", "Cambió en enero.", "pendiente", new("proyecto", null), [new("documento", new string('a', 64) + "/" + new string('b', 64)) { Document = "tarifa.md", Passage = new string('c', 64) }], null, "40 euros", "45 euros"), new("ana", false));
            var shared = work.AnsweringDocuments(); readers = "nadie"; view = await Launch("revision"); readers = "";
            var expected = new[] { "correccion:tarifa.md", "repetido:tarifa-copia.md", "repetido:viaticos-2025.md", "sin-publicar:", "vigencia:garantia.md", "vigencia:viaticos-2024.md" };
            Check("encuentra-lo-que-hay-que-mirar", Findings(view).Select(f => f == "repetido:tarifa.md" ? "repetido:tarifa-copia.md" : f).SequenceEqual(expected), string.Join(' ', Findings(view)));
            string Detail(string kind, string document) => view.GetProperty("review").GetProperty("findings").EnumerateArray().First(f => f.GetProperty("kind").GetString() == kind && (f.GetProperty("document").GetString() ?? "").StartsWith(document, StringComparison.Ordinal)).GetProperty("detail").GetString()!;
            Check("lo-explica", Detail("vigencia", "viaticos").Contains("31 de diciembre de 2024") && Detail("repetido", "viaticos").Contains("«viaticos-2025.md»") && Detail("repetido", "tarifa").StartsWith("Son el mismo archivo", StringComparison.Ordinal) && Detail("sin-publicar", "").Contains("nuevo.md") && Detail("sin-publicar", "").Contains("costa.md") && Detail("correccion", "").Contains("«45 euros»"), Detail("repetido", "viaticos") + " " + Detail("sin-publicar", ""));
            Check("el-menu-cuenta-los-avisos", await can("admin") == (true, 6) && await can("autor") == (false, 0));
            var accepted = view.GetProperty("review").GetProperty("findings").EnumerateArray().Where(f => f.GetProperty("kind").GetString() != "sin-publicar").Select(f => new { key = f.GetProperty("key").GetString(), stamp = f.GetProperty("stamp").GetString() }).ToList();
            Check("dar-por-buenos", (await Send(HttpMethod.Post, "/api/quality/findings/accept", new { findings = accepted, accepted = true })).Status == 200 && (await Send(HttpMethod.Post, "/api/quality/findings/accept", new { findings = new[] { new { key = accepted[0].key, stamp = "viejo" } }, accepted = true })).Status == 409 && await can("admin") == (true, 1));
            Write("costa.md", "# Costa\n\nLos envíos a la costa tardan nueve jornadas.\n", 0); // sin él, publicar pide confirmar antes la retirada
            Write("viaticos-2024.md", $"# Viáticos\n\nLos viáticos se reportan en 16 días.\n\nVigente hasta el 31 de diciembre de 2024.\n\n{body}\n", 0); await Publish(); view = await Launch("revision");
            Check("solo-vuelve-lo-que-cambio", Findings(view).SequenceEqual(["repetido:viaticos-2024.md", "vigencia:viaticos-2024.md"]) && Findings(view, accepted: true).Count == 3, string.Join(' ', Findings(view)) + " | " + string.Join(' ', Findings(view, true)));

            // Una publicación que llega a mitad de la revisión: se vuelve a leer la nueva.
            Write("ultimo.md", "# Último\n\nPróxima revisión: 01/02/2020\n", 0); var racing = Launch("revision"); await Publish(); await racing; view = await Launch("revision");
            Check("publicar-durante-la-revision", view.GetProperty("review").GetProperty("attempt").ValueKind == JsonValueKind.Null && Findings(view).Contains("vigencia:ultimo.md"), string.Join(' ', Findings(view)));

            // ---- Semana.
            Check("hora-imposible", (await Send(HttpMethod.Post, "/api/quality/schedule", new { enabled = true, day = 8, hour = 7, questions = true })).Status == 409);
            var soon = DateTime.Now; Check("guardar-la-semana", (await Send(HttpMethod.Post, "/api/quality/schedule", new { enabled = true, day = soon.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)soon.DayOfWeek, hour = soon.Hour, questions = true })).Status == 200);
            view = await View(); Check("no-corre-por-la-hora-que-ya-paso", view.GetProperty("schedule").GetProperty("enabled").GetBoolean() && view.GetProperty("schedule").GetProperty("next").GetDateTimeOffset() > DateTimeOffset.Now.AddDays(6)); context.Quality!.StartIfDue(); Check("sigue-sin-correr", context.Quality.Running is null);

            // Estuvo cerrado a su hora y además se cerró a mitad de la anterior: al abrirse, la hace, con las preguntas detrás.
            await Close(); using (var database = new SqliteConnection($"Data Source={Path.Combine(state, QualityStore.FileName)};Pooling=False"))
            {
                database.Open(); using var command = database.CreateCommand(); var schedule = new QualityStore(state).Schedule() with { SavedUtc = DateTimeOffset.UtcNow.AddDays(-30) };
                command.CommandText = "UPDATE meta SET value=$v WHERE key='schedule'; UPDATE runs SET started_utc=$old WHERE task='revision'; UPDATE runs SET state='Running', finished_utc=NULL, started_utc=$recent WHERE seq=(SELECT MAX(seq) FROM runs WHERE task='revision')";
                command.Parameters.AddWithValue("$v", Wire.Encode(schedule)); command.Parameters.AddWithValue("$old", DateTimeOffset.UtcNow.AddDays(-9).ToString("O")); command.Parameters.AddWithValue("$recent", DateTimeOffset.UtcNow.ToString("O")); command.ExecuteNonQuery();
            }
            var measured = new QualityStore(state).Runs("busqueda").Count; await Open();
            for (var i = 0; i < 200 && new QualityStore(state).Runs("busqueda", "Done").Count == measured; i++) await Task.Delay(50); await Idle(); view = await View();
            Check("la-revision-semanal-se-recupera-al-abrir", view.GetProperty("review").GetProperty("last").GetProperty("scheduled").GetBoolean() && view.GetProperty("search").GetProperty("last").GetProperty("scheduled").GetBoolean() && new QualityStore(state).Runs("revision").Count(r => r.State == "Interrupted") == 1, view.GetProperty("review").GetProperty("last").GetProperty("startedBy").GetString());
            context.Quality!.StartIfDue(); Check("y-no-se-repite", context.Quality.Running is null);

            // Cerrar a mitad de una medición no se queda esperando.
            model.Delay = TimeSpan.FromSeconds(8); await Send(HttpMethod.Post, "/api/quality/start", new { task = "respuesta" }); await Task.Delay(300); clock.Restart(); await Close(); Check("cierra-sin-esperar", clock.Elapsed.TotalSeconds < 4, $"{clock.ElapsedMilliseconds} ms"); model.Delay = TimeSpan.Zero; await Open();
            for (var i = 0; i < 100 && new QualityStore(state).Runs("respuesta")[0].State == "Running"; i++) await Task.Delay(50); Check("queda-como-interrumpida", (await View()).GetProperty("answer").GetProperty("attempt").GetProperty("state").GetString() == "Interrupted");

            // ---- Mantenimiento.
            Check("entra-en-la-comprobacion-y-en-el-espacio", work.CheckLibrary(_ => { }, default).Any(f => f is { Part: "calidad", Ok: true }) && work.MeasureStorage(_ => { }, default).State.Any(p => p.Part == "calidad" && p.Bytes > 0));
        }
        finally { await Close(); }
    }

    private sealed class Old(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }

    private static async Task<bool> Contains(string state, string text)
    {
        foreach (var file in Directory.GetFiles(state, QualityStore.FileName + "*")) if (System.Text.Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)).Contains(text, StringComparison.Ordinal)) return true;
        return false;
    }
}
