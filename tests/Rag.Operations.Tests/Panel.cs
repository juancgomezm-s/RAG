using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Rag.Core;
using Rag.Web;

/// <summary>Rutas del panel de uso y mantenimiento, con el servidor real, y el ajuste de memoria en la configuración.</summary>
internal static class Panel
{
    internal static async Task Run(string root, Action<string, bool, string?> check)
    {
        void Check(string name, bool pass, string? detail = null) => check(name, pass, detail);
        using var embeddings = new BagOfWordsEmbeddings(64); var input = Path.Combine(root, "fuente"); var state = Path.Combine(root, "estado d'ana");
        await Maintenance.Library(input, state, embeddings); Directory.CreateDirectory(Path.Combine(input, ".rag-state", "replaced", "x")); File.WriteAllText(Path.Combine(input, ".rag-state", "replaced", "x", "viejo.md"), "viejo");
        var provider = Path.Combine(root, "proveedor.json");
        File.WriteAllText(provider, JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = "http://127.0.0.1:9/", model = embeddings.Space.Model, modelRevision = "sintetico-pruebas-v1", dimensions = 64, batchSize = 8, timeoutSeconds = 5, remote = false }));
        var work = new LocalWorkbench(state, null, provider, null, "pruebas", true, input, null, null);
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); listener.Start(); var port = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop();
        var settings = new ProductSettings { StateDirectory = state }; settings.Overlay(new() { ["--state"] = state });
        var context = new ProductContext
        {
            Workbench = work, Settings = settings, Authority = "127.0.0.1:" + port, Port = port, Gate = new(1), Ui = "product", McpEnabled = true, NetworkAuthority = null, BusinessExample = false, ActivityJournal = false,
            IdentityEnabled = false, IsAdmin = http => http.Request.Headers["X-Rol"] == "admin", CanContribute = http => http.Request.Headers["X-Rol"] != "lector"
        };
        var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var app = builder.Build(); ProductEndpoints.Map(app, context); await app.StartAsync();
        var origin = "http://127.0.0.1:" + port; using var client = new HttpClient { BaseAddress = new(origin) };
        async Task<(int Status, JsonElement Body)> Send(HttpMethod method, string route, object? body = null, string role = "admin", string? from = null)
        {
            using var request = new HttpRequestMessage(method, route); if (body is not null) request.Content = JsonContent.Create(body);
            request.Headers.Add("X-Rol", role); if (method != HttpMethod.Get) request.Headers.Add("Origin", from ?? origin);
            using var response = await client.SendAsync(request); var text = await response.Content.ReadAsStringAsync();
            return ((int)response.StatusCode, text.Length > 0 && text[0] == '{' ? JsonDocument.Parse(text).RootElement.Clone() : default);
        }
        async Task<JsonElement> Finish(string task)
        {
            for (var i = 0; i < 300; i++, await Task.Delay(50))
                if ((await Send(HttpMethod.Get, "/api/upkeep")).Body is var view && view.GetProperty("running").ValueKind == JsonValueKind.Null)
                    return view.GetProperty("last").EnumerateArray().First(j => j.GetProperty("task").GetString() == task);
            throw new InvalidOperationException("El trabajo no terminó: " + task);
        }
        try
        {
            // Permisos.
            var closed = true;
            foreach (var role in new[] { "lector", "autor" })
                closed &= (await Send(HttpMethod.Get, "/api/upkeep", role: role)).Status == 403 && (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "medir" }, role)).Status == 403
                    && (await Send(HttpMethod.Post, "/api/upkeep/cancel", new { job = Guid.NewGuid() }, role)).Status == 403;
            Check("solo-administracion", closed && (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "medir" }, from: "http://otra.test")).Status == 403);
            Check("politica-de-rutas", new[] { ("/api/upkeep", "GET"), ("/api/upkeep/start", "POST"), ("/api/upkeep/cancel", "POST") }.All(r => AccessRouteClassifier.Classify(r.Item1, r.Item2) == AccessRole.Administrator));
            Check("trabajo-desconocido", (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "borrar" })).Status == 400 && (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "medir", otro = 1 })).Status == 400);

            // Espacio.
            var empty = (await Send(HttpMethod.Get, "/api/upkeep")).Body; Check("al-empezar-no-hay-medida", empty.GetProperty("space").ValueKind == JsonValueKind.Null && empty.GetProperty("last").GetArrayLength() == 0);
            await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "medir" }); var measured = await Finish("medir"); var view = (await Send(HttpMethod.Get, "/api/upkeep")).Body; var space = view.GetProperty("space");
            Dictionary<string, (long Bytes, long Files)> Parts(string side) => space.GetProperty(side).EnumerateArray().ToDictionary(p => p.GetProperty("part").GetString()!, p => (p.GetProperty("bytes").GetInt64(), p.GetProperty("files").GetInt64()));
            var kept = Parts("state"); var documents = Parts("documents"); var real = Directory.EnumerateFiles(state, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
            Check("mide-por-partes", measured.GetProperty("state").GetString() == "Done" && kept["originales"].Files == 60 && kept["indice"].Bytes > 0 && kept["vectores"].Bytes > 0 && kept["estado"].Bytes > 0 && documents["documentos"].Files == 60 && documents["reemplazados"] == (5, 1), string.Join(' ', kept.Select(k => k.Key + "=" + k.Value.Bytes)));
            Check("la-suma-es-lo-que-hay", kept.Sum(k => k.Value.Files) == real.Count && Math.Abs(kept.Sum(k => k.Value.Bytes) - real.Sum(f => f.Length)) < 65536);
            Check("el-respaldo-no-cuenta-los-vectores", view.GetProperty("backup").GetProperty("bytes").GetInt64() == kept.Where(k => k.Key != "vectores").Sum(k => k.Value.Bytes) && view.GetProperty("disks").GetProperty("state").GetProperty("freeBytes").GetInt64() > 0);
            Check("orden-de-respaldo-con-la-ruta-entre-comillas", view.GetProperty("backup").GetProperty("commands").GetProperty("create").GetString()!.Contains("--state '" + state.Replace("'", "''") + "'"));
            Check("memoria-visible", view.GetProperty("memory").GetProperty("vectorLimitMiB").GetInt32() == LibraryVectorMemory.LimitMebibytes && view.GetProperty("memory").GetProperty("vectorCopy").GetBoolean());

            // Comprobar y reconstruir.
            await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "comprobar" }); var checkedJob = await Finish("comprobar");
            Check("comprobar-desde-la-pantalla", checkedJob.GetProperty("findings").EnumerateArray().Select(f => f.GetProperty("part").GetString() + f.GetProperty("ok").GetBoolean()).SequenceEqual(["estadoTrue", "indiceTrue", "vectoresTrue", "originalesTrue", "memoriaTrue", "calidadTrue"]), checkedJob.GetProperty("message").GetString());
            await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "reconstruir-vectores" }); Check("reconstruir-desde-la-pantalla", (await Finish("reconstruir-vectores")).GetProperty("state").GetString() == "Done");

            // Uno a la vez y cancelable: con el estado ocupado, el trabajo espera.
            JsonElement started; int second, cancelled, unknown;
            using (new FileStream(Path.Combine(state, ".workspace.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                started = (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "comprobar" })).Body; second = (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "medir" })).Status;
                unknown = (await Send(HttpMethod.Post, "/api/upkeep/cancel", new { job = Guid.NewGuid() })).Status; cancelled = (await Send(HttpMethod.Post, "/api/upkeep/cancel", new { job = started.GetProperty("id").GetGuid() })).Status;
            }
            var stopped = await Finish("comprobar"); Check("uno-a-la-vez-y-cancelable", second == 429 && unknown == 409 && cancelled == 200 && stopped.GetProperty("state").GetString() == "Cancelled", stopped.GetProperty("message").GetString());
            Check("sigue-disponible-tras-cancelar", (await Send(HttpMethod.Post, "/api/upkeep/start", new { task = "comprobar" })).Status == 200 && (await Finish("comprobar")).GetProperty("state").GetString() == "Done");

            // Memoria como ajuste.
            async Task<(JsonElement Preview, JsonElement? Saved)> Change(int? mebibytes)
            {
                var proposed = new { version = "rag-settings/1", ui = "product", resources = new { vectorMemoryMiB = mebibytes } };
                var preview = (await Send(HttpMethod.Post, "/api/settings/preview", new { settings = proposed })).Body;
                if (!preview.GetProperty("valid").GetBoolean()) return (preview, null);
                await Send(HttpMethod.Post, "/api/settings/apply", new { settings = proposed, previewId = preview.GetProperty("previewId").GetString() });
                return (preview, JsonDocument.Parse(File.ReadAllText(Path.Combine(state, ProductSettings.FileName))).RootElement.Clone());
            }
            Dictionary<string, string> Startup(out ProductSettings loaded, params string[] options)
            { var given = new Dictionary<string, string> { ["--state"] = state }; for (var i = 0; i < options.Length; i += 2) given[options[i]] = options[i + 1]; loaded = new ProductSettings { StateDirectory = state }; loaded.Overlay(given); return given; }
            var more = await Change(512); var options = Startup(out var loaded);
            Check("ajuste-de-memoria", more.Preview.GetProperty("changes").EnumerateArray().Any(c => c.GetString() == "Memoria para vectores: 256 MiB → 512 MiB") && more.Saved!.Value.GetProperty("resources").GetProperty("vectorMemoryMiB").GetInt32() == 512
                && options["--vector-memory-mib"] == "512" && loaded.Origins["resources"] == "archivo");
            var fixedAtStart = Startup(out var command, "--vector-memory-mib", "64"); Check("el-arranque-manda", fixedAtStart["--vector-memory-mib"] == "64" && command.Origins["resources"] == "arranque");
            Environment.SetEnvironmentVariable("RAG_VECTOR_MEMORY_MIB", "32"); var fromEnvironment = Startup(out var variable); Environment.SetEnvironmentVariable("RAG_VECTOR_MEMORY_MIB", null);
            Check("la-variable-de-entorno-cuenta-como-arranque", !fromEnvironment.ContainsKey("--vector-memory-mib") && variable.Origins["resources"] == "arranque");
            var usual = await Change(256); Check("el-valor-por-defecto-no-se-escribe", usual.Saved is { } file && !file.TryGetProperty("resources", out _) && !Startup(out _).ContainsKey("--vector-memory-mib"));
            Check("valores-imposibles", (await Change(-1)).Saved is null && (await Change(70000)).Saved is null && (await Change(0)).Saved!.Value.GetProperty("resources").GetProperty("vectorMemoryMiB").GetInt32() == 0);
        }
        finally { await app.StopAsync(); await app.DisposeAsync(); }
    }
}
