namespace Rag.Core;

public interface IDocumentEmbeddings : IDisposable
{
    DocumentVectorSpace Space { get; }
    Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation);
    Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation);
}

internal sealed record DocumentEmbeddingBatch(DocumentVectorSpace Space, List<double[]> Vectors);

internal interface IRoutedDocumentEmbeddings
{
    Task<DocumentVectorSpace> SelectSpaceAsync(DocumentVectorSpace? expected, CancellationToken cancellation);
    Task<DocumentEmbeddingBatch> EmbedAsync(IReadOnlyList<string> texts, bool query,
        DocumentVectorSpace? expected, CancellationToken cancellation);
}

internal static class DocumentEmbeddingRouting
{
    internal static Task<DocumentVectorSpace> SelectSpaceAsync(IDocumentEmbeddings provider,
        DocumentVectorSpace? expected, CancellationToken cancellation) =>
        provider is IRoutedDocumentEmbeddings routed ? routed.SelectSpaceAsync(expected, cancellation)
            : Task.FromResult(RequireSpace(provider.Space, expected));

    internal static async Task<DocumentEmbeddingBatch> EmbedAsync(IDocumentEmbeddings provider,
        IReadOnlyList<string> texts, bool query, DocumentVectorSpace? expected, CancellationToken cancellation)
    {
        if (provider is IRoutedDocumentEmbeddings routed)
        {
            var result = await routed.EmbedAsync(texts, query, expected, cancellation).ConfigureAwait(false);
            RequireSpace(result.Space, expected);
            return result;
        }
        var space = RequireSpace(provider.Space, expected);
        var vectors = await (query ? provider.EmbedQueriesAsync(texts, cancellation)
            : provider.EmbedDocumentsAsync(texts, cancellation)).ConfigureAwait(false);
        return new(space, vectors);
    }

    private static DocumentVectorSpace RequireSpace(DocumentVectorSpace space, DocumentVectorSpace? expected)
    {
        Wire.Require(expected is null || space == expected, "Modelo, huella o dimensión del proveedor incompatible con el índice.");
        return space;
    }
}

public sealed record DocumentEmbeddingIndexSpec(List<string> CorpusResultIds, bool AllowPartial = false);

public enum DocumentBenchmarkRole { Rule = 1, Exception, Evidence }
public sealed record DocumentBenchmarkEvidence(string SourceId, string UnitPath, int SegmentNumber, DocumentBenchmarkRole Role);
public sealed record DocumentBenchmarkQuestion(string Key, string Query, List<DocumentBenchmarkEvidence> Expected);
public sealed record DocumentEmbeddingBenchmarkSpec(string Key, List<DocumentBenchmarkQuestion> Cases,
    string Match = "all", int TopK = 10, int LexicalWindow = 20, int VectorWindow = 20, double MinCosine = 0,
    int NeighborRadius = 1, int MaxResources = 5, int MaxSegments = 24, int MaxUtf8Bytes = 32768);
public sealed record DocumentBenchmarkTarget(DocumentBenchmarkEvidence Reference, string SegmentId, string EvidenceId);
public sealed record DocumentBenchmarkModeResult(DocumentHybridMode Mode, List<string> RankedSegmentIds, List<string> CitedEvidenceIds,
    double? RecallAtK, double? ReciprocalRank, double? CitationRecall, List<DocumentBenchmarkTarget> MissingCitations, bool Limited);
public sealed record DocumentBenchmarkQuestionResult(string Key, string QueryVectorSha256, List<DocumentBenchmarkTarget> Expected,
    List<DocumentBenchmarkModeResult> Modes);
public sealed record DocumentBenchmarkSummary(DocumentHybridMode Mode, int QuestionsWithEvidence, int QuestionsWithoutEvidence,
    double? MeanRecallAtK, double? MeanReciprocalRank, double? MeanCitationRecall, int NoEvidenceWithHits);
public sealed record DocumentEmbeddingBenchmarkReport(string Version, string IndexSha256, string ReferenceSha256,
    DocumentVectorSpace Space, DocumentEmbeddingBenchmarkSpec Reference, List<DocumentBenchmarkQuestionResult> Questions,
    List<DocumentBenchmarkSummary> Summary);
