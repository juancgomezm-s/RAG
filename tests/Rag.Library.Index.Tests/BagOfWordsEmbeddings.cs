using Rag.Core;

/// <summary>Deterministic local embeddings for tests: a signed projection of the bag of words. No network, no model.</summary>
internal sealed class BagOfWordsEmbeddings(int dimensions) : IDocumentEmbeddings
{
    public DocumentVectorSpace Space { get; } = new("prueba-bolsa-de-palabras", "1", dimensions);
    public int DocumentTexts { get; private set; }
    public int QueryTexts { get; private set; }

    public static double[] Embed(string text, int dimensions)
    {
        var vector = new double[dimensions];
        foreach (var term in text.Split((char[])[' ', '.', ',', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            var hash = Wire.Hash(term.ToLowerInvariant());
            for (var k = 0; k < 3; k++)
            {
                var slot = Convert.ToInt32(hash.Substring(k * 8, 6), 16) % dimensions;
                vector[slot] += (Convert.ToInt32(hash.Substring(k * 8 + 6, 2), 16) & 1) == 0 ? 1 : -1;
            }
        }
        if (vector.All(v => v == 0)) vector[0] = 1;
        // Integer counts make different texts tie exactly, and float32 vs double would then order the tie at random.
        // A small per-text component keeps distinct texts apart; identical texts still tie and break by source.
        for (var i = 0; i < dimensions; i += 32)
        {
            var hash = Wire.Hash(text + "#" + i);
            for (var j = 0; j < 32 && i + j < dimensions; j++)
                vector[i + j] += Convert.ToInt32(hash.Substring(j * 2, 2), 16) / 255.0 * 0.05;
        }
        return vector;
    }

    public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
    {
        DocumentTexts += texts.Count;
        return Task.FromResult(texts.Select(text => Embed(text, Space.Dimensions)).ToList());
    }

    public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation)
    {
        QueryTexts += texts.Count;
        return Task.FromResult(texts.Select(text => Embed(text, Space.Dimensions)).ToList());
    }

    public void Dispose() { }
}
