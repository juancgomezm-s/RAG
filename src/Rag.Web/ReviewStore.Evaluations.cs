using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

internal sealed record ReviewEvaluationInput(List<Guid?>? JudgmentIds);
internal sealed record ReviewJudgmentPin(Guid Id, string Sha256);
internal sealed record ReviewEvaluationInputs(string Version, Guid ReviewId, string ReviewSha256, List<ReviewJudgmentPin?> Pins);
internal sealed record SavedReviewEvaluation(string Id, DateTimeOffset CreatedUtc, ReviewEvaluationInputs Inputs, string MeasurementSha256);
internal sealed record ReviewEvaluationSummary(string Id, DateTimeOffset CreatedUtc);
internal sealed record ReviewEvaluationView(SavedReviewEvaluation Evaluation, ReviewView Review, EvaluationMetric Evidence)
{
    public JudgmentOrigins Origins => JudgmentOrigins.From(Evidence.Claims, Review.Judgments ?? []);
}
internal sealed record ReviewEvaluationComparison(ReviewEvaluationView Left, ReviewEvaluationView Right,
    string Compatibility, List<string> Differences, JudgmentComparison? References);

internal sealed partial class ReviewStore
{
    public SavedReviewEvaluation? ReadEvaluation(Guid reviewId, string id)
    {
        var folder = EvaluationDirectory(reviewId);
        Paths.NoLinks(folder);
        var path = Path.Combine(folder, id + ".json");
        if (!File.Exists(path)) return null;
        Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "La evaluación no puede ser un enlace.");
        using var stream = File.OpenRead(path);
        Wire.Require(stream.Length <= 16 * 1024, "La evaluación excede el tamaño permitido.");
        try
        {
            var saved = JsonSerializer.Deserialize<SavedReviewEvaluation>(stream, Wire.Json);
            Wire.Require(saved?.Inputs?.ReviewId == reviewId && saved.Id == id && EvaluationId(saved.Inputs, saved.MeasurementSha256) == id,
                "La evaluación no coincide con sus huellas.");
            return saved;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("La evaluación guardada no es legible.");
        }
    }

    public List<ReviewEvaluationSummary> Evaluations(Guid reviewId)
    {
        var folder = EvaluationDirectory(reviewId);
        Paths.NoLinks(folder);
        if (!Directory.Exists(folder)) return [];
        return new DirectoryInfo(folder).EnumerateFiles("*.json")
            .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal).Take(100)
            .Select(file => ReadEvaluation(reviewId, Path.GetFileNameWithoutExtension(file.Name)))
            .OfType<SavedReviewEvaluation>().Select(saved => new ReviewEvaluationSummary(saved.Id, saved.CreatedUtc)).ToList();
    }

    public SavedReviewEvaluation SaveEvaluation(ReviewEvaluationInputs inputs, string measurementSha256, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var id = EvaluationId(inputs, measurementSha256);
        if (ReadEvaluation(inputs.ReviewId, id) is { } prior) return prior;
        var saved = new SavedReviewEvaluation(id, DateTimeOffset.UtcNow, inputs, measurementSha256);
        var path = Path.Combine(EvaluationDirectory(inputs.ReviewId), id + ".json");
        try { WriteNew(path, saved, cancellation); }
        catch (IOException) when (File.Exists(path))
        {
            if (ReadEvaluation(inputs.ReviewId, id) is { } winner) return winner;
            throw;
        }
        return saved;
    }

    private string EvaluationDirectory(Guid reviewId) => Path.Combine(directory, "evaluations", reviewId.ToString("N"));
    internal static string EvaluationId(ReviewEvaluationInputs inputs, string measurementSha256) =>
        Wire.Id(Wire.Hash(Wire.Encode(inputs)), measurementSha256);
}
