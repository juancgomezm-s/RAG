using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Rag.Core;

/// <summary>Modelo ficticio en este equipo: vectores por palabras y respuestas que copian el pasaje más parecido a la pregunta. Se puede hacer lento o apagar.</summary>
internal sealed class FakeModel : IAsyncDisposable
{
    private readonly WebApplication _app;
    public int Port { get; }
    public TimeSpan Delay { get; set; }
    public bool Down { get; set; }
    public int Chats; public int Cancelled;

    private FakeModel(WebApplication app, int port) { _app = app; Port = port; }

    public static async Task<FakeModel> Start()
    {
        var port = Panel.FreePort(); var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders(); builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var app = builder.Build(); var model = new FakeModel(app, port);
        app.MapGet("/v1/models", () => Results.Json(new { @object = "list", data = new[] { "vectores", "redactor" }.Select(id => new { id, @object = "model" }) }));
        app.MapPost("/v1/embeddings", async (HttpContext http) =>
        {
            var request = (await JsonNode.ParseAsync(http.Request.Body))!; var inputs = request["input"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            return Results.Json(new { @object = "list", model = "vectores", data = inputs.Select((text, index) => new { @object = "embedding", index, embedding = Vector(text) }), usage = new { prompt_tokens = 1, total_tokens = 1 } });
        });
        app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            var request = (await JsonNode.ParseAsync(http.Request.Body))!; Interlocked.Increment(ref model.Chats);
            if (model.Down) return Results.StatusCode(503);
            try { if (model.Delay > TimeSpan.Zero) await Task.Delay(model.Delay, http.RequestAborted); }
            catch (OperationCanceledException) { Interlocked.Increment(ref model.Cancelled); throw; }
            var content = Answer(request["response_format"]!["json_schema"]!["schema"]!["properties"]!.AsObject(), JsonNode.Parse(request["messages"]![1]!["content"]!.GetValue<string>())!);
            return Results.Json(new { id = "x", @object = "chat.completion", model = "redactor", choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } }, usage = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 } });
        });
        await app.StartAsync(); return model;
    }

    public string Embeddings => JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = $"http://127.0.0.1:{Port}/", model = "vectores", modelRevision = "ficticio-1", dimensions = 64, batchSize = 16, timeoutSeconds = 10 });
    public string Generation => JsonSerializer.Serialize(new { provider = "openai-compatible", endpoint = $"http://127.0.0.1:{Port}/", model = "redactor", modelRevision = "ficticio-1", timeoutSeconds = 20, maxOutputTokens = 384, maxPromptUtf8Bytes = 12288 });

    private static IEnumerable<string> Words(string text) => DocumentReviewText.Plain(text).Split(' ').Select(w => new string([.. w.Where(char.IsLetterOrDigit)])).Where(w => w.Length > 3);

    private static double[] Vector(string text)
    {
        var vector = new double[64]; vector[0] = 0.01;
        foreach (var word in Words(text)) vector[Convert.ToInt32(Wire.Hash(word)[..4], 16) % 64] += 1;
        var norm = Math.Sqrt(vector.Sum(v => v * v)); return [.. vector.Select(v => v / norm)];
    }

    private static string Answer(JsonObject properties, JsonNode input)
    {
        if (properties.ContainsKey("claims"))
        {
            var asked = Words(input.ToJsonString().Split("\"passages\"")[0]).ToHashSet(StringComparer.Ordinal);
            var best = input["passages"]!.AsObject().Select(p => (p.Key, Text: p.Value!.GetValue<string>())).OrderByDescending(p => Words(p.Text).Count(asked.Contains)).First();
            var stated = best.Text.TrimStart('#', ' '); return JsonSerializer.Serialize(new { state = "answered", claims = new[] { new { text = stated[..Math.Min(300, stated.Length)], citation = best.Key } } });
        }
        if (properties.ContainsKey("relevant")) { var ids = Enumerable.Range(1, input["claims"]!.AsArray().Count).ToArray(); return JsonSerializer.Serialize(new { supported = ids, relevant = ids, complete = true }); }
        if (properties.ContainsKey("supported"))
        {
            var claims = input["claims"]!.AsArray();
            if (properties["supported"]!["items"]!["type"]!.GetValue<string>() != "object") return JsonSerializer.Serialize(new { supported = Enumerable.Range(1, claims.Count), coverage = "complete" });
            return JsonSerializer.Serialize(new { supported = claims.Select((claim, i) => { var quote = claim!["quote"]!.GetValue<string>(); return new { id = i + 1, evidence = claim["whole"]?.GetValue<bool>() == true ? "" : quote[..Math.Min(200, quote.Length)].Trim() }; }), coverage = "complete" });
        }
        return JsonSerializer.Serialize(new { state = "answered", citations = new[] { input["fragments"]![0]!["id"]!.GetValue<string>() } });
    }

    public async ValueTask DisposeAsync() { await _app.StopAsync(); await _app.DisposeAsync(); }
}
