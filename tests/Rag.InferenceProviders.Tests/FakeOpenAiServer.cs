using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Rag.InferenceProviders.Tests;

/// <summary>
/// Fictional OpenAI-compatible service on 127.0.0.1 (/v1/models, /v1/embeddings, /v1/chat/completions).
/// Embeddings are a deterministic hashed bag of words; chat answers follow the JSON schema it receives.
/// </summary>
internal sealed class FakeOpenAiServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    internal int Port { get; }
    internal string BaseUrl => $"http://127.0.0.1:{Port}/";
    internal List<string> Models { get; } = ["modelo-embeddings-ficticio", "modelo-chat-ficticio"];
    internal int Dimensions { get; set; } = 32;
    internal string? RequiredKey { get; set; }
    internal string? ReturnedModel { get; set; }
    internal string FinishReason { get; set; } = "stop";
    internal List<(string Method, string Path, string? Authorization, string Body)> Requests { get; } = [];

    internal FakeOpenAiServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(LoopAsync);
    }

    internal static double[] Vector(string text, int dimensions)
    {
        var vector = new double[dimensions];
        foreach (var raw in text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = new string(raw.Where(char.IsLetterOrDigit).ToArray());
            if (word.Length < 3) continue;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(word));
            vector[hash[0] % dimensions] += 1;
            vector[hash[1] % dimensions] += 0.5;
        }
        var norm = Math.Sqrt(vector.Sum(v => v * v));
        if (norm == 0) { vector[0] = 1; norm = 1; }
        return vector.Select(v => v / norm).ToArray();
    }

    private (int Status, string Body) Handle(string method, string path, string? authorization, string body)
    {
        lock (_gate) Requests.Add((method, path, authorization, body));
        if (RequiredKey is not null && authorization != "Bearer " + RequiredKey)
            return (401, """{"error":{"message":"invalid api key"}}""");
        if (method == "GET" && path == "/v1/models")
            return (200, JsonSerializer.Serialize(new { @object = "list", data = Models.Select(id => new { id, @object = "model" }) }));
        if (method == "POST" && path == "/v1/embeddings")
        {
            var request = JsonNode.Parse(body)!;
            var inputs = request["input"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray();
            return (200, JsonSerializer.Serialize(new
            {
                @object = "list", model = ReturnedModel ?? request["model"]!.GetValue<string>(),
                data = inputs.Select((text, index) => new { @object = "embedding", index, embedding = Vector(text, Dimensions) }),
                usage = new { prompt_tokens = inputs.Length, total_tokens = inputs.Length }
            }));
        }
        if (method == "POST" && path == "/v1/chat/completions")
        {
            var request = JsonNode.Parse(body)!;
            var messages = request["messages"]!.AsArray();
            var system = messages[0]!["content"]!.GetValue<string>();
            var user = messages[1]!["content"]!.GetValue<string>();
            JsonNode schema;
            var format = request["response_format"];
            if (format?["type"]?.GetValue<string>() == "json_schema") schema = format["json_schema"]!["schema"]!;
            else
            {
                const string marker = "Devuelve solo un objeto JSON que cumpla este esquema: ";
                schema = JsonNode.Parse(system[(system.IndexOf(marker, StringComparison.Ordinal) + marker.Length)..])!;
            }
            var content = Answer(schema, JsonNode.Parse(user)!);
            return (200, JsonSerializer.Serialize(new
            {
                id = "chatcmpl-ficticio", @object = "chat.completion", model = ReturnedModel ?? request["model"]!.GetValue<string>(),
                choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = FinishReason } },
                usage = new { prompt_tokens = 10, completion_tokens = 10, total_tokens = 20 }
            }));
        }
        return (404, """{"error":{"message":"not found"}}""");
    }

    /// <summary>Builds a reply that satisfies the RAG schemas: selection, synthesis and claim verification.</summary>
    private static string Answer(JsonNode schema, JsonNode input)
    {
        var properties = schema["properties"]!.AsObject();
        if (properties.ContainsKey("ok")) return "{\"ok\":true}"; // connection test from Mantenimientos → Inferencia
        if (properties.ContainsKey("claims"))
        {
            var passages = input["passages"]!.AsObject();
            var first = passages.OrderByDescending(p => p.Value!.GetValue<string>().Length).First();
            // A well-behaved model states what the cited passage says.
            var stated = first.Value!.GetValue<string>().TrimStart('#', ' ');
            return JsonSerializer.Serialize(new { state = "answered", claims = new[] { new { text = stated[..Math.Min(300, stated.Length)], citation = first.Key } } });
        }
        if (properties.ContainsKey("citations"))
            return JsonSerializer.Serialize(new { state = "answered", citations = new[] { input["fragments"]![0]!["id"]!.GetValue<string>() } });
        if (properties.ContainsKey("relevant"))
        {
            // Grounding review (supported / relevant / complete).
            var ids = Enumerable.Range(1, input["claims"]!.AsArray().Count).ToArray();
            return JsonSerializer.Serialize(new { supported = ids, relevant = ids, complete = true });
        }
        if (properties.ContainsKey("supported"))
        {
            var claims = input["claims"]!.AsArray();
            var objects = properties["supported"]!["items"]!["type"]!.GetValue<string>() == "object";
            if (!objects) return JsonSerializer.Serialize(new { supported = Enumerable.Range(1, claims.Count), coverage = "complete" });
            return JsonSerializer.Serialize(new
            {
                supported = claims.Select((claim, i) =>
                {
                    var quote = claim!["quote"]!.GetValue<string>();
                    var whole = claim["whole"]?.GetValue<bool>() == true;
                    return new { id = i + 1, evidence = whole ? "" : quote[..Math.Min(200, quote.Length)].Trim() };
                }),
                coverage = "complete"
            });
        }
        throw new InvalidOperationException("Esquema no reconocido por el servicio ficticio.");
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            _ = Task.Run(() => ServeAsync(client));
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            var data = new List<byte>();
            var chunk = new byte[8192];
            int headerEnd;
            while ((headerEnd = IndexOf(data, "\r\n\r\n"u8.ToArray(), 0)) < 0)
            {
                var read = await stream.ReadAsync(chunk);
                if (read == 0) return;
                data.AddRange(chunk.Take(read));
            }
            var lines = Encoding.ASCII.GetString(data.Take(headerEnd).ToArray()).Split("\r\n");
            var start = lines[0].Split(' ');
            string Header(string name) => lines.Skip(1).Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(p => p[1].Trim()).FirstOrDefault() ?? "";
            var rest = data.Skip(headerEnd + 4).ToList();
            async Task<bool> Fill(int count)
            {
                while (rest.Count < count)
                {
                    var read = await stream.ReadAsync(chunk);
                    if (read == 0) return false;
                    rest.AddRange(chunk.Take(read));
                }
                return true;
            }
            byte[] body;
            if (Header("Transfer-Encoding").Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                var decoded = new List<byte>();
                var offset = 0;
                while (true)
                {
                    int lineEnd;
                    while ((lineEnd = IndexOf(rest, "\r\n"u8.ToArray(), offset)) < 0) if (!await Fill(rest.Count + 1)) return;
                    var size = Convert.ToInt32(Encoding.ASCII.GetString(rest.Skip(offset).Take(lineEnd - offset).ToArray()).Split(';')[0].Trim(), 16);
                    offset = lineEnd + 2;
                    if (size == 0) break;
                    if (!await Fill(offset + size + 2)) return;
                    decoded.AddRange(rest.Skip(offset).Take(size));
                    offset += size + 2;
                }
                body = decoded.ToArray();
            }
            else
            {
                var length = int.TryParse(Header("Content-Length"), out var declared) ? declared : 0;
                if (!await Fill(length)) return;
                body = rest.Take(length).ToArray();
            }
            var auth = Header("Authorization");
            var (status, reply) = Handle(start[0], start[1], auth.Length == 0 ? null : auth, Encoding.UTF8.GetString(body));
            var payload = Encoding.UTF8.GetBytes(reply);
            var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(head);
            await stream.WriteAsync(payload);
        }
    }

    private static int IndexOf(List<byte> data, byte[] pattern, int from)
    {
        for (var i = from; i + pattern.Length <= data.Count; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length && match; j++) match = data[i + j] == pattern[j];
            if (match) return i;
        }
        return -1;
    }

    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
}
