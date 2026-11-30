using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Rag.Core;

namespace Rag.InferenceProviders.Tests;

public static class Program
{
    private static int _checks;
    private static string _work = "";
    private static string _root = "";
    private static readonly List<string> Skipped = [];

    internal static void Check(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }

    public static int Main(string[] args)
    {
        _root = Path.GetFullPath(args.ElementAtOrDefault(0) ?? throw new ArgumentException("Indica la raíz del proyecto RAG."));
        _work = Path.Combine(Path.GetFullPath(args.ElementAtOrDefault(1) ?? Path.GetTempPath()), "rag-inference-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff"));
        Directory.CreateDirectory(_work);
        var only = args.ElementAtOrDefault(2);
        (string Name, Action Run)[] cases =
        [
            ("Perfiles: openai-compatible, política local/nube, secretos y compatibilidad con ollama/omniik", Profiles),
            ("Embeddings openai-compatible: pipeline de biblioteca, espacio vectorial, prefijos, clave y rechazos", Embeddings),
            ("Generación openai-compatible: síntesis citada, json_schema/json_object y rechazos", Generation),
            ("Web: Rag.Web configurado solo con perfiles openai-compatible (sincronizar, sintetizar, estado)", WebEndToEnd),
            ("Servicio real: Ollama a través de su API /v1 (sin el protocolo nativo)", RealService),
            ("Web: Mantenimientos → Inferencia (probar, aplicar, reindexar, persistir y volver al arranque)", WebSettings)
        ];
        var passed = 0;
        var report = new List<object>();
        foreach (var (name, run) in cases)
        {
            if (only is not null && !name.StartsWith(only, StringComparison.OrdinalIgnoreCase)) continue;
            var before = _checks;
            var skippedBefore = Skipped.Count;
            try
            {
                run();
                passed++;
                var skipped = Skipped.Count > skippedBefore ? " — OMITIDO: " + Skipped[^1] : "";
                Console.WriteLine($"OK {name} ({_checks - before} comprobaciones){skipped}");
                report.Add(new { name, ok = true, checks = _checks - before, skipped = skipped.Length > 0 ? Skipped[^1] : null });
            }
            catch (Exception ex) { Console.WriteLine($"FALLO {name}: {ex.Message}"); report.Add(new { name, ok = false, checks = _checks - before, error = ex.ToString() }); }
        }
        var total = only is null ? cases.Length : cases.Count(c => c.Name.StartsWith(only, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Casos: {passed}/{total}; comprobaciones: {_checks}; omitidos: {Skipped.Count}; trabajo: {_work}");
        File.WriteAllText(Path.Combine(_work, "resultado.json"), JsonSerializer.Serialize(new { passed, total, checks = _checks, skipped = Skipped, cases = report },
            new JsonSerializerOptions { WriteIndented = true }));
        return passed == total ? 0 : 1;
    }

    private static string EmbeddingProfile(FakeOpenAiServer server, object? overrides = null) => Merge(new JsonObject
    {
        ["provider"] = "openai-compatible", ["endpoint"] = server.BaseUrl, ["model"] = "modelo-embeddings-ficticio",
        ["modelRevision"] = "sha256:ficticio-embeddings-1", ["dimensions"] = server.Dimensions, ["batchSize"] = 3,
        ["timeoutSeconds"] = 30, ["documentPrefix"] = "documento: ", ["queryPrefix"] = "consulta: "
    }, overrides);

    private static string GenerationProfile(FakeOpenAiServer server, object? overrides = null) => Merge(new JsonObject
    {
        ["provider"] = "openai-compatible", ["endpoint"] = server.BaseUrl, ["model"] = "modelo-chat-ficticio",
        ["modelRevision"] = "sha256:ficticio-chat-1", ["timeoutSeconds"] = 30, ["maxOutputTokens"] = 384, ["maxPromptUtf8Bytes"] = 12288
    }, overrides);

    private static string Merge(JsonObject profile, object? overrides)
    {
        if (overrides is not null)
            foreach (var (key, value) in JsonNode.Parse(JsonSerializer.Serialize(overrides))!.AsObject())
            {
                if (value is null) profile.Remove(key);
                else profile[key] = value.DeepClone();
            }
        return profile.ToJsonString();
    }

    private static void Throws(Action action, string fragment, string label)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException)
        {
            Check(ex.Message.Contains(fragment, StringComparison.Ordinal), $"{label}: mensaje inesperado «{ex.Message}».");
            return;
        }
        Check(false, label + ": no se rechazó.");
    }

    private static void Profiles()
    {
        using var server = new FakeOpenAiServer();
        var providers = DocumentInferenceProviders.Default;
        var embeddings = providers.ReadEmbeddings(EmbeddingProfile(server));
        Check(embeddings.Status.Provider == "openai-compatible" && embeddings.Status.Backend == "Local"
            && embeddings.Status.Device == server.BaseUrl.TrimEnd('/') && embeddings.Space.Model == "modelo-embeddings-ficticio"
            && embeddings.Space.Dimensions == server.Dimensions && embeddings.Space.Revision.Length == 64, "Estado o espacio del perfil de embeddings inesperado.");
        var changed = providers.ReadEmbeddings(EmbeddingProfile(server, new { modelRevision = "sha256:ficticio-embeddings-2" }));
        Check(changed.Space.Revision != embeddings.Space.Revision, "Cambiar modelRevision no cambió el espacio vectorial.");
        var prefixed = providers.ReadEmbeddings(EmbeddingProfile(server, new { queryPrefix = "pregunta: " }));
        Check(prefixed.Space.Revision != embeddings.Space.Revision, "Cambiar los prefijos no cambió el espacio vectorial.");
        var v1 = providers.ReadEmbeddings(EmbeddingProfile(server, new { endpoint = server.BaseUrl + "v1" }));
        Check(v1.Status.Device == embeddings.Status.Device && v1.Space == embeddings.Space, "Un endpoint terminado en /v1 no se normalizó.");
        var generation = providers.ReadGeneration(GenerationProfile(server));
        Check(generation.Status.Provider == "openai-compatible" && generation.Status.Model == "modelo-chat-ficticio", "Estado del perfil de generación inesperado.");

        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { modelRevision = (string?)null })), "modelRevision", "Sin modelRevision");
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { endpoint = "http://usuario:clave@127.0.0.1:1/" })), "sin credenciales", "Credenciales en la URL");
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { endpoint = "https://inferencia.ejemplo.com/" })), "\"remote\": true", "Remoto sin declarar");
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { endpoint = "http://inferencia.ejemplo.com/", remote = true })), "https", "Remoto por http");
        Environment.SetEnvironmentVariable(DocumentInferenceProviders.AllowRemoteVariable, null);
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { endpoint = "https://inferencia.ejemplo.com/", remote = true })),
            DocumentInferenceProviders.AllowRemoteVariable, "Remoto sin habilitar el proceso");
        Environment.SetEnvironmentVariable(DocumentInferenceProviders.AllowRemoteVariable, "true");
        try
        {
            var remote = providers.ReadEmbeddings(EmbeddingProfile(server, new { endpoint = "https://inferencia.ejemplo.com/v1/", remote = true }));
            Check(remote.Status.Backend == "Remoto" && remote.Status.Device == "https://inferencia.ejemplo.com"
                && remote.Status.RoutingReason!.Contains("explícitamente", StringComparison.Ordinal), "El remoto habilitado no quedó identificado como tal.");
        }
        finally { Environment.SetEnvironmentVariable(DocumentInferenceProviders.AllowRemoteVariable, null); }
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { remote = true })), "es local", "Loopback marcado como remoto");
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { apiKeyVariable = "sk-abc123" })), "NOMBRE", "Clave en lugar de nombre");
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { apiKeyVariable = "RAG_TEST_CLAVE_NO_DEFINIDA" })), "RAG_TEST_CLAVE_NO_DEFINIDA", "Variable de clave ausente");
        Throws(() => providers.ReadEmbeddings(EmbeddingProfile(server, new { dimensions = 0 })), "Dimensión", "Dimensión inválida");
        Throws(() => providers.ReadGeneration(GenerationProfile(server, new { structuredOutput = "texto" })), "json_schema", "Salida no estructurada");
        Throws(() => providers.ReadGeneration(GenerationProfile(server, new { maxOutputTokens = 4096 })), "Presupuesto", "Presupuesto excesivo");
        Throws(() => providers.ReadEmbeddings("{\"provider\":\"desconocido\"}"), "openai-compatible", "Proveedor desconocido sin lista de opciones");

        // Existing providers keep working exactly as before.
        var ollama = providers.ReadEmbeddings("""{"provider":"ollama","endpoint":"http://127.0.0.1:11434/","model":"bge-m3:latest","digest":"7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab","dimensions":1024}""");
        var legacy = providers.ReadEmbeddings("""{"endpoint":"http://127.0.0.1:11434/","model":"bge-m3:latest","digest":"7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab","dimensions":1024}""");
        Check(ollama.Status.Provider == "ollama" && legacy.Status.Provider == "ollama" && ollama.Space == legacy.Space,
            "Los perfiles Ollama (explícito y heredado sin provider) cambiaron.");
        var piloto = Path.Combine(_root, "artifacts", "piloto-progress", "ollama", "generacion-local.json");
        if (File.Exists(piloto)) Check(providers.ReadGeneration(File.ReadAllText(piloto)).Status.Provider == "ollama", "El perfil de generación del piloto dejó de leerse.");
    }

    private static (Workspace Workspace, string State, string Root) Library(string name, params (string File, string Text)[] files)
    {
        var root = Path.Combine(_work, name);
        var state = Path.Combine(root, "estado");
        var source = Path.Combine(root, "fuente");
        Directory.CreateDirectory(source);
        foreach (var (file, text) in files) File.WriteAllText(Path.Combine(source, file), text);
        var workspace = new Workspace(state);
        workspace.Initialize();
        return (workspace, state, source);
    }

    private static DocumentHybridContextSpec Question(string query, DocumentHybridMode mode = DocumentHybridMode.Hybrid) =>
        new(new DocumentHybridSearchSpec(query, mode, TopK: 3, MinCosine: 0.1), NeighborRadius: 0);

    private static readonly (string, string)[] Corpus =
    [
        ("citas.md", "# Citas\n\nEl endpoint ask acepta el parámetro citations con dos modos: llm_footnotes y default.\n"),
        ("audio.md", "# Audio\n\nSe pueden ingerir archivos de audio MP3 y WAV; se transcriben antes de indexarse.\n"),
        ("filtros.md", "# Filtros\n\nEl parámetro filter_expression combina filtros de campos y de etiquetas.\n")
    ];

    private static void Embeddings()
    {
        using var server = new FakeOpenAiServer { RequiredKey = "clave-ficticia-NO-REAL" };
        Environment.SetEnvironmentVariable("RAG_TEST_OPENAI_KEY", "clave-ficticia-NO-REAL");
        try
        {
            var providers = DocumentInferenceProviders.Default;
            var configuration = providers.ReadEmbeddings(EmbeddingProfile(server, new { apiKeyVariable = "RAG_TEST_OPENAI_KEY" }));
            var (workspace, _, source) = Library("embeddings", Corpus);
            using (var embeddings = configuration.Create())
            {
                var sync = workspace.SyncDocumentLibraryAsync("biblioteca", source, embeddings).GetAwaiter().GetResult();
                Check(sync.Outcome == LibrarySyncOutcome.Published && sync.Library.PublishedDocuments == 3, "La biblioteca no se publicó con el proveedor genérico: " + sync.Outcome);
                var hits = workspace.SearchDocumentLibraryAsync("biblioteca", Question("archivos de audio MP3"), embeddings).GetAwaiter().GetResult();
                Check(hits.Context!.Citations.First().Fragment.Segment.Text.Contains("MP3", StringComparison.Ordinal), "La búsqueda híbrida no devolvió el documento de audio.");
                var vector = workspace.SearchDocumentLibraryAsync("biblioteca", Question("parámetro citations modos llm_footnotes", DocumentHybridMode.Vector), embeddings).GetAwaiter().GetResult();
                Check(vector.Context!.Citations.First().Fragment.Segment.Text.Contains("llm_footnotes", StringComparison.Ordinal), "La búsqueda vectorial no usó los vectores del servicio.");
            }
            var embedRequests = server.Requests.Where(r => r.Path == "/v1/embeddings").ToList();
            Check(embedRequests.Count >= 2 && server.Requests.Where(r => r.Path == "/v1/models").Any()
                && server.Requests.All(r => r.Authorization == "Bearer clave-ficticia-NO-REAL"), "No se verificó el modelo o no se envió la clave en cada solicitud.");
            var bodies = embedRequests.Select(r => JsonNode.Parse(r.Body)!).ToList();
            Check(bodies.Any(b => b["input"]!.AsArray().Any(i => i!.GetValue<string>().StartsWith("documento: ", StringComparison.Ordinal)))
                && bodies.Any(b => b["input"]!.AsArray().Any(i => i!.GetValue<string>().StartsWith("consulta: ", StringComparison.Ordinal)))
                && bodies.All(b => b["input"]!.AsArray().Count <= 3 && b["encoding_format"]!.GetValue<string>() == "float" && b["dimensions"] is null),
                "No se aplicaron prefijos, lotes o formato de vectores.");
            Check(!configuration.Status.ToString().Contains("clave-ficticia", StringComparison.Ordinal), "El estado expone la clave.");

            // A different model revision is a different vector space: the existing index is refused, never mixed.
            using (var other = providers.ReadEmbeddings(EmbeddingProfile(server, new { apiKeyVariable = "RAG_TEST_OPENAI_KEY", modelRevision = "sha256:otro" })).Create())
                Throws(() => workspace.SearchDocumentLibraryAsync("biblioteca", Question("audio", DocumentHybridMode.Vector), other).GetAwaiter().GetResult(),
                    "incompatible", "Consulta con otro espacio vectorial");

            void Fails(Action<FakeOpenAiServer> arrange, object overrides, string fragment, string label)
            {
                using var bad = new FakeOpenAiServer();
                arrange(bad);
                using var provider = providers.ReadEmbeddings(EmbeddingProfile(bad, overrides)).Create();
                Throws(() => provider.EmbedQueriesAsync(["hola mundo"], default).GetAwaiter().GetResult(), fragment, label);
            }
            Fails(s => s.Dimensions = 16, new { dimensions = 32 }, "16 dimensiones", "Dimensiones distintas");
            Fails(s => s.Models.Clear(), new { }, "no anuncia el modelo", "Modelo no listado");
            Fails(s => s.RequiredKey = "otra", new { }, "HTTP 401", "Clave rechazada");
            Fails(s => { s.Models.Clear(); }, new { verifyModel = false, endpoint = "http://127.0.0.1:1/" }, "No se pudo conectar", "Servicio caído");
            using (var noList = new FakeOpenAiServer())
            {
                noList.Models.Clear();
                using var relaxed = providers.ReadEmbeddings(EmbeddingProfile(noList, new { verifyModel = false })).Create();
                Check(relaxed.EmbedQueriesAsync(["hola mundo"], default).GetAwaiter().GetResult().Single().Length == noList.Dimensions,
                    "verifyModel=false no permitió un servicio sin /v1/models.");
            }
        }
        finally { Environment.SetEnvironmentVariable("RAG_TEST_OPENAI_KEY", null); }
    }

    private static void Generation()
    {
        using var server = new FakeOpenAiServer();
        var providers = DocumentInferenceProviders.Default;
        var (workspace, _, source) = Library("generacion", Corpus);
        using var embeddings = providers.ReadEmbeddings(EmbeddingProfile(server)).Create();
        workspace.SyncDocumentLibraryAsync("biblioteca", source, embeddings).GetAwaiter().GetResult();
        DocumentLibraryQuery Ask(string profile, DocumentAnswerStyle style)
        {
            using var generator = providers.ReadGeneration(profile).Create(style);
            return workspace.AnswerDocumentLibraryAsync("biblioteca", Question("¿qué modos de citations acepta ask?"), embeddings, generator).GetAwaiter().GetResult();
        }

        var synthesis = Ask(GenerationProfile(server), DocumentAnswerStyle.Synthesis).Answer!;
        Check(synthesis.Status == DocumentAnswerStatus.Answered && synthesis.Answer.Length > 10 && synthesis.Claims?.Count >= 1
            && synthesis.Citations.Count >= 1 && synthesis.Generation!.Model == "modelo-chat-ficticio", "La síntesis no se completó con el proveedor genérico: " + synthesis.Status);
        var chats = server.Requests.Where(r => r.Path == "/v1/chat/completions").Select(r => JsonNode.Parse(r.Body)!).ToList();
        Check(chats.Count >= 2 && chats.All(c => c["response_format"]!["type"]!.GetValue<string>() == "json_schema"
            && c["temperature"]!.GetValue<int>() == 0 && c["max_tokens"]!.GetValue<int>() == 384 && c["stream"]!.GetValue<bool>() == false
            && c["messages"]!.AsArray().Count == 2 && c["messages"]![0]!["role"]!.GetValue<string>() == "system"),
            "La solicitud de chat no fijó esquema, temperatura, límite o roles.");
        var extractive = Ask(GenerationProfile(server), DocumentAnswerStyle.Extractive).Answer!;
        Check(extractive.Status == DocumentAnswerStatus.Answered && extractive.Citations.Count == 1, "La respuesta extractiva falló con el proveedor genérico.");
        var jsonObject = Ask(GenerationProfile(server, new { structuredOutput = "json_object" }), DocumentAnswerStyle.Synthesis).Answer!;
        Check(jsonObject.Status == DocumentAnswerStatus.Answered
            && JsonNode.Parse(server.Requests.Last(r => r.Path == "/v1/chat/completions").Body)!["response_format"]!["type"]!.GetValue<string>() == "json_object",
            "El modo json_object no funcionó.");

        server.FinishReason = "length";
        Throws(() => Ask(GenerationProfile(server), DocumentAnswerStyle.Synthesis), "maxOutputTokens", "Respuesta cortada");
        server.FinishReason = "stop";
        server.ReturnedModel = "alias-del-servidor";
        Throws(() => Ask(GenerationProfile(server), DocumentAnswerStyle.Synthesis), "otro modelo", "Modelo distinto en la respuesta");
        var alias = Ask(GenerationProfile(server, new { verifyResponseModel = false, verifyModel = false }), DocumentAnswerStyle.Synthesis).Answer!;
        Check(alias.Status == DocumentAnswerStatus.Answered, "verifyResponseModel=false no aceptó un alias.");
    }

    private static void WebEndToEnd()
    {
        using var server = new FakeOpenAiServer();
        var root = Path.Combine(_work, "web");
        var source = Path.Combine(root, "fuente");
        Directory.CreateDirectory(source);
        foreach (var (file, text) in Corpus) File.WriteAllText(Path.Combine(source, file), text);
        File.WriteAllText(Path.Combine(root, "embeddings.json"), EmbeddingProfile(server));
        File.WriteAllText(Path.Combine(root, "generacion.json"), GenerationProfile(server));
        var dll = Path.Combine(_root, "artifacts", "bin", "Rag.Web", "Release", "net10.0", "Rag.Web.dll");
        Check(File.Exists(dll), "Falta compilar Rag.Web en Release.");
        var port = FreePort();
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        foreach (var arg in new[] { dll, "--state", Path.Combine(root, "estado"), "--library", "principal", "--provider", Path.Combine(root, "embeddings.json"),
                     "--generator", Path.Combine(root, "generacion.json"), "--manage-library", "true", "--source", source, "--port", port.ToString() })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var log = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
            http.DefaultRequestHeaders.Add("Origin", $"http://127.0.0.1:{port}");
            JsonNode? workspace = null;
            for (var i = 0; i < 80 && workspace is null; i++)
            {
                Check(!process.HasExited, "La Web terminó al iniciar: " + log);
                try { workspace = JsonNode.Parse(http.GetStringAsync("/api/workspace").GetAwaiter().GetResult()); }
                catch (HttpRequestException) { Thread.Sleep(250); }
            }
            Check(workspace is not null, "La Web no respondió.");
            var inference = workspace!["inference"]!;
            Check(inference["embeddings"]!["provider"]!.GetValue<string>() == "openai-compatible" && inference["generation"]!["provider"]!.GetValue<string>() == "openai-compatible"
                && inference["embeddings"]!["backend"]!.GetValue<string>() == "Local", "La Web no informa el proveedor genérico: " + inference.ToJsonString());
            for (var i = 0; i < 5; i++)
            {
                var sync = http.PostAsJsonAsync("/api/library/sync", new { maxDocuments = 8 }).GetAwaiter().GetResult();
                var text = sync.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                Check(sync.IsSuccessStatusCode, "La sincronización falló: " + text);
                if (!text.Contains("\"Pending\"", StringComparison.Ordinal)) break;
            }
            var search = http.PostAsJsonAsync("/api/search", new { query = "¿qué modos de citations acepta ask?", mode = "synthesis" }).GetAwaiter().GetResult();
            var answer = JsonNode.Parse(search.Content.ReadAsStringAsync().GetAwaiter().GetResult())!;
            Check(search.IsSuccessStatusCode && answer["status"]!.GetValue<string>() == "Answered"
                && answer["answer"]!.GetValue<string>().Length > 10
                && answer["citations"]!.AsArray().Count >= 1, "La síntesis por la Web no se completó: " + answer.ToJsonString()[..Math.Min(500, answer.ToJsonString().Length)]);
            Check(server.Requests.Any(r => r.Path == "/v1/chat/completions") && server.Requests.Any(r => r.Path == "/v1/embeddings"),
                "La Web no usó el servicio configurado.");
            var shell = http.GetStringAsync("/app.js").GetAwaiter().GetResult();
            Check(shell.Contains("openai-compatible", StringComparison.Ordinal), "La interfaz no rotula el proveedor genérico.");
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); process.WaitForExit(10000); }
        }
    }

    private sealed class WebInstance : IDisposable
    {
        internal required Process Process { get; init; }
        internal required HttpClient Http { get; init; }
        internal required StringBuilder Log { get; init; }
        public void Dispose()
        {
            Http.Dispose();
            if (!Process.HasExited) { Process.Kill(entireProcessTree: true); Process.WaitForExit(10000); }
            Process.Dispose();
        }
    }

    private static WebInstance StartWeb(string root, string[] args)
    {
        var dll = Path.Combine(_root, "artifacts", "bin", "Rag.Web", "Release", "net10.0", "Rag.Web.dll");
        Check(File.Exists(dll), "Falta compilar Rag.Web en Release.");
        var port = FreePort();
        var info = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
        info.ArgumentList.Add(dll);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        info.ArgumentList.Add("--port");
        info.ArgumentList.Add(port.ToString());
        var process = Process.Start(info)!;
        var log = new StringBuilder();
        process.OutputDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.Add("Origin", $"http://127.0.0.1:{port}");
        for (var i = 0; i < 80; i++)
        {
            Check(!process.HasExited, "La Web terminó al iniciar: " + log);
            try { if (http.GetAsync("/api/workspace").GetAwaiter().GetResult().IsSuccessStatusCode) return new() { Process = process, Http = http, Log = log }; }
            catch (HttpRequestException) { }
            Thread.Sleep(250);
        }
        throw new InvalidOperationException("La Web no respondió: " + log);
    }

    private static JsonNode Read(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        Check(response.StatusCode == expected, $"Se esperaba HTTP {(int)expected} y llegó {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? new JsonObject() : JsonNode.Parse(text)!;
    }

    private static void WebSettings()
    {
        using var serviceA = new FakeOpenAiServer();
        using var serviceB = new FakeOpenAiServer { Dimensions = 24 };
        var root = Path.Combine(_work, "web-config");
        var source = Path.Combine(root, "fuente");
        Directory.CreateDirectory(source);
        foreach (var (file, text) in Corpus) File.WriteAllText(Path.Combine(source, file), text);
        File.WriteAllText(Path.Combine(root, "embeddings.json"), EmbeddingProfile(serviceA));
        File.WriteAllText(Path.Combine(root, "generacion.json"), GenerationProfile(serviceA));
        string[] args = ["--state", Path.Combine(root, "estado"), "--library", "principal", "--provider", Path.Combine(root, "embeddings.json"),
            "--generator", Path.Combine(root, "generacion.json"), "--manage-library", "true", "--source", source];
        JsonNode Settings(HttpClient http) => Read(http.GetAsync("/api/inference").GetAwaiter().GetResult());
        HttpResponseMessage Post(HttpClient http, string path, object body) => http.PostAsJsonAsync(path, body).GetAwaiter().GetResult();
        JsonNode Synthesis(HttpClient http) => Read(Post(http, "/api/search", new { query = "¿qué modos de citations acepta ask?", mode = "synthesis" }));
        var embeddingsB = JsonNode.Parse(EmbeddingProfile(serviceB, new { modelRevision = "sha256:servicio-b" }))!;
        var generationB = JsonNode.Parse(GenerationProfile(serviceB))!;

        using (var web = StartWeb(root, args))
        {
            var http = web.Http;
            for (var i = 0; i < 5; i++)
                if (!Read(Post(http, "/api/library/sync", new { maxDocuments = 8 })).ToJsonString().Contains("\"Pending\"", StringComparison.Ordinal)) break;
            var shell = http.GetStringAsync("/").GetAwaiter().GetResult();
            Check(shell.Contains("data-maintenance-nav=\"inferencia\"", StringComparison.Ordinal) && shell.Contains("/inference-maintenance.js", StringComparison.Ordinal)
                && http.GetAsync("/inference-maintenance.js").GetAwaiter().GetResult().IsSuccessStatusCode, "La interfaz no incluye la pestaña Inferencia.");
            var initial = Settings(http);
            Check(initial["revision"]!.GetValue<long>() == 0 && initial["embeddings"]!["source"]!.GetValue<string>() == "arranque"
                && initial["embeddings"]!["profile"]!["endpoint"]!.GetValue<string>() == serviceA.BaseUrl && initial["canReindex"]!.GetValue<bool>()
                && !initial["remoteAllowed"]!.GetValue<bool>(), "Estado inicial de inferencia inesperado: " + initial.ToJsonString());

            var probe = Read(Post(http, "/api/inference/test", new { kind = "generation", profile = generationB }));
            Check(probe["result"]!["ok"]!.GetValue<bool>() && serviceB.Requests.Any(r => r.Path == "/v1/chat/completions"), "La prueba de generación no usó el servicio B.");
            var probeEmbeddings = Read(Post(http, "/api/inference/test", new { kind = "embeddings", profile = embeddingsB }));
            Check(probeEmbeddings["result"]!["ok"]!.GetValue<bool>() && probeEmbeddings["result"]!["dimensions"]!.GetValue<int>() == 24
                && probeEmbeddings["requiresReindex"]!.GetValue<bool>(), "La prueba de embeddings no anunció la reindexación: " + probeEmbeddings.ToJsonString());
            var dead = Read(Post(http, "/api/inference/test", new { kind = "embeddings", profile = JsonNode.Parse(EmbeddingProfile(serviceB, new { endpoint = "http://127.0.0.1:1/" })) }));
            Check(!dead["result"]!["ok"]!.GetValue<bool>(), "Un servicio caído pasó la prueba.");

            using (var anonymous = new HttpClient { BaseAddress = http.BaseAddress })
                Check(anonymous.PostAsJsonAsync("/api/inference/apply", new { kind = "generation", profile = generationB, expectedRevision = 0 }).GetAwaiter().GetResult().StatusCode
                    == HttpStatusCode.Forbidden, "Una escritura sin Origin local no se rechazó.");
            Read(Post(http, "/api/inference/apply", new { kind = "generation", profile = JsonNode.Parse(GenerationProfile(serviceB, new { apiKey = "sk-ficticia" })), expectedRevision = 0 }),
                HttpStatusCode.BadRequest);
            Read(Post(http, "/api/inference/apply", new { kind = "embeddings", profile = JsonNode.Parse(EmbeddingProfile(serviceB, new { endpoint = "https://inferencia.ejemplo.com/", remote = true })), expectedRevision = 0 }),
                HttpStatusCode.BadRequest);

            var chatsA = serviceA.Requests.Count(r => r.Path == "/v1/chat/completions");
            var applied = Read(Post(http, "/api/inference/apply", new { kind = "generation", profile = generationB, expectedRevision = 0 }));
            Check(applied["revision"]!.GetValue<long>() == 1, "La generación no se aplicó.");
            Read(Post(http, "/api/inference/apply", new { kind = "generation", profile = generationB, expectedRevision = 0 }), HttpStatusCode.Conflict);
            var chatsB = serviceB.Requests.Count(r => r.Path == "/v1/chat/completions");
            var answer = Synthesis(http);
            Check(answer["status"]!.GetValue<string>() == "Answered" && serviceB.Requests.Count(r => r.Path == "/v1/chat/completions") > chatsB
                && serviceA.Requests.Count(r => r.Path == "/v1/chat/completions") == chatsA, "La síntesis no pasó al servicio B en caliente.");

            var spaceBefore = Settings(http)["publishedSpace"]!.ToJsonString();
            Read(Post(http, "/api/inference/apply", new { kind = "embeddings", profile = JsonNode.Parse(EmbeddingProfile(serviceB, new { endpoint = "http://127.0.0.1:1/" })), expectedRevision = 1 }),
                HttpStatusCode.BadRequest);
            Check(Settings(http)["publishedSpace"]!.ToJsonString() == spaceBefore && Settings(http)["revision"]!.GetValue<long>() == 1,
                "Un perfil fallido cambió la publicación o la configuración.");
            var reindexed = Read(Post(http, "/api/inference/apply", new { kind = "embeddings", profile = embeddingsB, expectedRevision = 1 }));
            var after = Settings(http);
            Check(reindexed["revision"]!.GetValue<long>() == 2 && reindexed["reindex"]!["publishedDocuments"]!.GetValue<int>() == 3
                && after["publishedSpace"]!["dimensions"]!.GetValue<int>() == 24 && after["embeddings"]!["status"]!["device"]!.GetValue<string>() == serviceB.BaseUrl.TrimEnd('/'),
                "Los embeddings no se reindexaron con el servicio B: " + after.ToJsonString());
            var embedB = serviceB.Requests.Count(r => r.Path == "/v1/embeddings");
            Check(Synthesis(http)["status"]!.GetValue<string>() == "Answered" && serviceB.Requests.Count(r => r.Path == "/v1/embeddings") > embedB,
                "La consulta no usó los embeddings del servicio B tras reindexar.");
        }

        // Restart: settings persist and are re-applied over the start-up profiles.
        using (var web = StartWeb(root, args))
        {
            var http = web.Http;
            var settings = Settings(http);
            Check(settings["embeddings"]!["source"]!.GetValue<string>() == "interfaz" && settings["generation"]!["source"]!.GetValue<string>() == "interfaz"
                && settings["embeddings"]!["status"]!["device"]!.GetValue<string>() == serviceB.BaseUrl.TrimEnd('/') && settings["warnings"]!.AsArray().Count == 0
                && settings["history"]!.AsArray().Count == 2, "La configuración no persistió tras reiniciar: " + settings.ToJsonString());
            Check(Synthesis(http)["status"]!.GetValue<string>() == "Answered", "Tras reiniciar no se pudo responder con la configuración guardada.");
            var chatsA = serviceA.Requests.Count(r => r.Path == "/v1/chat/completions");
            Read(Post(http, "/api/inference/reset", new { kind = "generation", expectedRevision = 2 }));
            Check(Settings(http)["generation"]!["source"]!.GetValue<string>() == "arranque", "No se volvió al perfil de arranque.");
            Synthesis(http);
            Check(serviceA.Requests.Count(r => r.Path == "/v1/chat/completions") > chatsA, "Tras volver al arranque la generación no usó el servicio A.");
            var stored = File.ReadAllText(Path.Combine(root, "estado", "inference-settings", "settings.json"));
            Check(!stored.Contains("sk-ficticia", StringComparison.Ordinal), "La configuración guardada contiene una clave.");
        }
    }
    private static void RealService()
    {
        const string ollama = "http://127.0.0.1:11434/";
        using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        List<string> models;
        try
        {
            var list = JsonNode.Parse(probe.GetStringAsync(ollama + "v1/models").GetAwaiter().GetResult())!;
            models = list["data"]!.AsArray().Select(m => m!["id"]!.GetValue<string>()).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Skipped.Add("no hay un servicio en 127.0.0.1:11434; no se afirma compatibilidad real.");
            return;
        }
        if (!models.Contains("bge-m3:latest") || !models.Contains("qwen8-base:latest"))
        {
            Skipped.Add("el servicio local no tiene bge-m3:latest y qwen8-base:latest.");
            return;
        }
        var providers = DocumentInferenceProviders.Default;
        var embeddingProfile = JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = ollama + "v1/", model = "bge-m3:latest",
            modelRevision = "ollama:7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab", dimensions = 1024, batchSize = 8, timeoutSeconds = 240 });
        var generationProfile = JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = ollama, model = "qwen8-base:latest",
            modelRevision = "ollama:500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41", timeoutSeconds = 300, maxOutputTokens = 512, maxPromptUtf8Bytes = 12288 });
        var (workspace, _, source) = Library("servicio-real", Corpus);
        using var embeddings = providers.ReadEmbeddings(embeddingProfile).Create();
        var sync = workspace.SyncDocumentLibraryAsync("biblioteca", source, embeddings).GetAwaiter().GetResult();
        Check(sync.Outcome == LibrarySyncOutcome.Published, "No se publicó con embeddings reales vía /v1.");
        var hits = workspace.SearchDocumentLibraryAsync("biblioteca", Question("¿se pueden ingerir grabaciones de voz?", DocumentHybridMode.Vector), embeddings).GetAwaiter().GetResult();
        Check(hits.Context!.Citations.First().Fragment.Segment.Text.Contains("audio", StringComparison.Ordinal),
            "La búsqueda vectorial real (sin coincidencia léxica) no encontró el documento de audio.");
        using var generator = providers.ReadGeneration(generationProfile).Create(DocumentAnswerStyle.Synthesis);
        var watch = Stopwatch.StartNew();
        var answer = workspace.AnswerDocumentLibraryAsync("biblioteca", Question("¿Qué modos acepta el parámetro citations del endpoint ask?"), embeddings, generator)
            .GetAwaiter().GetResult().Answer!;
        File.WriteAllText(Path.Combine(_work, "servicio-real.json"), JsonSerializer.Serialize(new
        {
            answer.Status, answer.Reason, answer.Answer, ms = watch.ElapsedMilliseconds, citations = answer.Citations.Select(c => c.Fragment.Segment.Text)
        }, new JsonSerializerOptions { WriteIndented = true }));
        Check(answer.Status is DocumentAnswerStatus.Answered or DocumentAnswerStatus.Partial && answer.Answer.Contains("llm_footnotes", StringComparison.Ordinal),
            $"La síntesis real vía /v1 no respondió con el dato citado ({answer.Status}): {answer.Answer}");
    }

    private static int FreePort()
    {
        for (var port = 5160; port <= 5179; port++)
        {
            try { using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, port); listener.Start(); listener.Stop(); return port; }
            catch (System.Net.Sockets.SocketException) { }
        }
        throw new InvalidOperationException("No hay puertos libres.");
    }
}
