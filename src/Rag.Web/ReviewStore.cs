using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

internal sealed record ReviewSettings(DocumentHybridContextSpec Retrieval, DocumentVectorSpace Embeddings,
    int EmbeddingsTimeoutSeconds, DocumentAnswerGeneratorIdentity Generator);

internal sealed record ReviewCapture(DocumentLibraryReviewScope Scope, ReviewSettings Settings, string? AnswerVersion,
    string? ContextRequestSha256, DocumentAnswerGeneration? Generation);

internal sealed record ReviewMetadata(Guid Id, DateTimeOffset SavedUtc, string LibraryId, string QuestionSha256,
    string Mode, string? IndexSha256, ReviewCapture Capture);

internal sealed record SavedReview(ReviewMetadata Metadata, string Question, SearchResult Result);
internal sealed record ReviewSummary(ReviewMetadata Metadata, string? Question, string? Status);
internal sealed record ReviewView(ReviewMetadata Metadata, string? Question, SearchResult? Result, List<ClaimJudgment>? Judgments = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Historical { get; init; }
}
internal sealed record ReviewComparison(ReviewView Left, ReviewView Right, string Compatibility, List<string> Differences,
    JudgmentComparison? References);

internal sealed partial class ReviewStore(string directory)
{
    public SavedReview? Read(Guid id)
    {
        Paths.NoLinks(directory);
        var path = FilePath(id);
        if (!File.Exists(path)) return null;
        Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "El registro no puede ser un enlace.");
        using var stream = File.OpenRead(path);
        Wire.Require(stream.Length <= 128 * 1024, "El registro excede el tamaño permitido.");
        try
        {
            var record = JsonSerializer.Deserialize<SavedReview>(stream, Wire.Json);
            Wire.Require(record?.Metadata.Id == id, "El registro no corresponde a su identificador.");
            return record;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("El registro de revisión no es legible.");
        }
    }

    public IEnumerable<SavedReview> Recent()
    {
        Paths.NoLinks(directory);
        if (!Directory.Exists(directory)) yield break;
        foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.json")
                     .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal).Take(100))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var id) && Read(id) is { } record)
                yield return record;
        }
    }

    public void Save(SavedReview record, CancellationToken cancellation)
        => WriteNew(FilePath(record.Metadata.Id), record, cancellation);

    private static void WriteNew<T>(string path, T record, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var parent = Path.GetDirectoryName(path)!;
        Paths.NoLinks(parent);
        Directory.CreateDirectory(parent);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, record, Wire.Json);
            stream.Flush(flushToDisk: true);
        }
        if (cancellation.IsCancellationRequested)
        {
            File.Delete(temporary);
            cancellation.ThrowIfCancellationRequested();
        }
        File.Move(temporary, path);
    }

    private string FilePath(Guid id) => Path.Combine(directory, id.ToString("N") + ".json");
}
