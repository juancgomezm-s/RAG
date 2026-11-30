using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Connectors.Tests;

/// <summary>
/// Deterministic, Ollama-compatible embeddings (hashed bag of words, 64 dimensions). Usable in-process as an
/// HttpMessageHandler or as a tiny TCP HTTP server on 127.0.0.1 for a Web process. Fictional; not a real model.
/// </summary>
internal sealed class FakeEmbeddings : HttpMessageHandler
{
    internal const string Model = "vectores-conectores-ficticios:1";
    internal static readonly string Digest = new('c', 64);
    internal const int Dimensions = 64;
    internal int EmbedCalls;

    internal static double[] Vector(string text)
    {
        var vector = new double[Dimensions];
        foreach (var raw in text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var word = new string(raw.Where(char.IsLetterOrDigit).ToArray());
            if (word.Length < 3) continue;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(word));
            vector[hash[0] % Dimensions] += 1;
            vector[hash[1] % Dimensions] += 0.5;
        }
        var norm = Math.Sqrt(vector.Sum(v => v * v));
        if (norm == 0) { vector[0] = 1; norm = 1; }
        return vector.Select(v => v / norm).ToArray();
    }

    internal static string Reply(string path, string body)
    {
        if (path.EndsWith("/api/tags", StringComparison.Ordinal))
            return JsonSerializer.Serialize(new { models = new[] { new { model = Model, digest = Digest, size = 17 } } });
        using var json = JsonDocument.Parse(body);
        var inputs = json.RootElement.GetProperty("input").EnumerateArray().Select(e => e.GetString()!).ToArray();
        return JsonSerializer.Serialize(new { model = Model, embeddings = inputs.Select(Vector).ToArray(), prompt_eval_count = inputs.Length });
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellation);
        if (request.RequestUri!.AbsolutePath.EndsWith("/api/embed", StringComparison.Ordinal)) Interlocked.Increment(ref EmbedCalls);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Reply(request.RequestUri.AbsolutePath, body), Encoding.UTF8, "application/json") };
    }
}

/// <summary>Minimal HTTP/1.1 server for the fake embeddings, bound to 127.0.0.1 only.</summary>
internal sealed class FakeEmbeddingServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    internal int Port { get; }
    internal int Requests;

    internal FakeEmbeddingServer()
    {
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(LoopAsync);
    }

    private async Task LoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
            catch { return; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            var stream = client.GetStream();
            var buffer = new List<byte>();
            var chunk = new byte[8192];
            int headerEnd;
            while ((headerEnd = IndexOf(buffer, "\r\n\r\n"u8.ToArray())) < 0)
            {
                var read = await stream.ReadAsync(chunk);
                if (read == 0) return;
                buffer.AddRange(chunk.Take(read));
            }
            var header = Encoding.ASCII.GetString(buffer.Take(headerEnd).ToArray());
            var lines = header.Split("\r\n");
            var path = lines[0].Split(' ')[1];
            string Header(string name) => lines.Select(l => l.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                .Select(p => p[1].Trim()).FirstOrDefault() ?? "";
            var rest = new List<byte>(buffer.Skip(headerEnd + 4));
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
            byte[] bodyBytes;
            if (Header("Transfer-Encoding").Contains("chunked", StringComparison.OrdinalIgnoreCase))
            {
                var decoded = new List<byte>();
                var offset = 0;
                while (true)
                {
                    int lineEnd;
                    while ((lineEnd = IndexOf(rest.Skip(offset).ToList(), "\r\n"u8.ToArray())) < 0)
                        if (!await Fill(rest.Count + 1)) return;
                    var size = Convert.ToInt32(Encoding.ASCII.GetString(rest.Skip(offset).Take(lineEnd).ToArray()).Split(';')[0].Trim(), 16);
                    offset += lineEnd + 2;
                    if (size == 0) break;
                    if (!await Fill(offset + size + 2)) return;
                    decoded.AddRange(rest.Skip(offset).Take(size));
                    offset += size + 2;
                }
                bodyBytes = decoded.ToArray();
            }
            else
            {
                var length = int.TryParse(Header("Content-Length"), out var declared) ? declared : 0;
                if (!await Fill(length)) return;
                bodyBytes = rest.Take(length).ToArray();
            }
            var body = Encoding.UTF8.GetString(bodyBytes);
            Interlocked.Increment(ref Requests);
            var payload = Encoding.UTF8.GetBytes(FakeEmbeddings.Reply(path, body));
            var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response);
            await stream.WriteAsync(payload);
        }
    }

    private static int IndexOf(List<byte> data, byte[] pattern)
    {
        for (var i = 0; i + pattern.Length <= data.Count; i++)
        {
            var match = true;
            for (var j = 0; j < pattern.Length && match; j++) match = data[i + j] == pattern[j];
            if (match) return i;
        }
        return -1;
    }

    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
}
