using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record DocumentEmbeddingProfile(string Endpoint, string Model, string Digest, int Dimensions,
    int BatchSize = 16, int TimeoutSeconds = 60)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Provider { get; init; }
}

public sealed class OllamaDocumentEmbeddings : IDocumentEmbeddings
{
    private readonly OllamaLocalClient _client;
    private readonly int _batchSize;
    public DocumentVectorSpace Space { get; }

    public OllamaDocumentEmbeddings(DocumentEmbeddingProfile profile, HttpMessageHandler? transport = null)
    {
        Wire.Require(profile is not null && profile.Provider is null or "ollama"
            && profile.Dimensions is >= 1 and <= 1024 && profile.BatchSize is >= 1 and <= 32,
            "Dimensión o lote de embeddings inválidos.");
        _client = new(profile.Endpoint, profile.Model, profile.Digest, profile.TimeoutSeconds, "embeddings", transport);
        _batchSize = profile.BatchSize;
        Space = new(profile.Model, profile.Digest, profile.Dimensions);
    }

    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) =>
        EmbedAsync(texts, cancellation);

    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) =>
        EmbedAsync(texts, cancellation);

    private async Task<List<double[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (texts.Count == 0) return [];
        return await _client.RunVerifiedAsync(async token =>
        {
            var vectors = new List<double[]>(texts.Count);
            foreach (var batch in texts.Chunk(_batchSize))
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "api/embed")
                {
                    Content = JsonContent.Create(new { model = Space.Model, input = batch, truncate = false, dimensions = Space.Dimensions })
                };
                var result = await _client.SendAsync<EmbeddingReply>(request, token).ConfigureAwait(false);
                Wire.Require(result.Model == Space.Model && result.Embeddings is not null && result.Embeddings.Length == batch.Length,
                    "Modelo o cantidad de vectores de respuesta incompatible.");
                foreach (var values in result.Embeddings)
                {
                    Workspace.ValidateHybridVector(values, Space.Dimensions);
                    vectors.Add(values);
                }
            }
            return vectors;
        }, cancellation).ConfigureAwait(false);
    }

    public void Dispose() => _client.Dispose();

    private sealed record EmbeddingReply(string Model, double[][] Embeddings);
}
