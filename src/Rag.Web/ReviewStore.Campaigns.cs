using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

internal enum CampaignCaseState { Pending = 1, Failed, Saved }
internal sealed record CampaignCaseInput(string? Key, string? Label, CampaignCaseState State,
    Guid? ReviewId, string? EvaluationId, string? FailureScope);
internal sealed record CampaignInput(string? Title, string? ParentId, List<CampaignCaseInput>? Cases);
internal sealed record CampaignCase(string Key, string Label, CampaignCaseState State,
    Guid? ReviewId, string? ReviewSha256, string? EvaluationId, string? FailureScope);
internal sealed record CampaignInputs(string Version, string LibraryId, DocumentLibraryReviewScope Scope,
    string Title, string? ParentId, string? RootId, List<CampaignCase> Cases);
internal sealed record SavedCampaign(string Id, DateTimeOffset CreatedUtc, CampaignInputs Inputs);
internal sealed record CampaignSummary(string Id, DateTimeOffset CreatedUtc, string Title, string? ParentId, string RootId,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? PublicationId = null);
internal sealed record CampaignCaseView(CampaignCase Case, ReviewMetadata? Execution, string? Question, string? Status,
    string? Reason, AnswerDetails? Coverage, SavedReviewEvaluation? Evaluation, EvaluationMetric? Evidence, string? ConditionsId, JudgmentOrigins? Origins)
{
    public bool NeedsReview => Execution is not null && (Evaluation is null || Origins?.PendingHuman > 0);
}
internal sealed record CampaignConditions(string Id, List<string> CaseKeys, ReviewMetadata Example, List<string> DifferencesFromFirst,
    int EvaluatedCases, int Claims, int PendingClaims, int Supported, int Adjudicated, JudgmentOrigins Origins);
internal sealed record CampaignCounts(int Total, int Pending, int DeclaredFailures, int Saved, int Evaluated,
    int SavedWithoutEvaluation, int Answered, int Partial, int ObservedAbstentions, int OtherOutcomes, int WithOmissions);
internal sealed record CampaignView(SavedCampaign Campaign, List<CampaignCaseView> Cases, CampaignCounts Counts, List<CampaignConditions> Conditions)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Historical { get; init; }
}
internal sealed record CampaignCaseChange(string Key, List<string> Differences);
internal sealed record CampaignComparison(CampaignView Left, CampaignView Right, List<CampaignCaseChange> Cases);
internal sealed record CampaignReviewContext(string CampaignId, string CampaignTitle, string CaseKey, string CaseLabel,
    int Position, int TotalCases, string? PreviousPendingCase, string? NextPendingCase, string? EvaluationId, int? PendingClaims, int? PendingHuman,
    ReviewView Review);

internal sealed partial class ReviewStore
{
    public IEnumerable<SavedCampaign> Campaigns(string scopeKey)
    {
        var folder = CampaignDirectory(scopeKey);
        Paths.NoLinks(folder);
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json")
            .OrderByDescending(file => file.LastWriteTimeUtc).ThenBy(file => file.Name, StringComparer.Ordinal).Take(100))
        {
            if (ReadCampaign(scopeKey, Path.GetFileNameWithoutExtension(file.Name)) is { } campaign) yield return campaign;
        }
    }

    public SavedCampaign? ReadCampaign(string scopeKey, string id)
    {
        var folder = CampaignDirectory(scopeKey);
        Paths.NoLinks(folder);
        var path = Path.Combine(folder, id + ".json");
        if (!File.Exists(path)) return null;
        Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "La campaña no puede ser un enlace.");
        using var stream = File.OpenRead(path);
        Wire.Require(stream.Length <= 256 * 1024, "La campaña excede el tamaño permitido.");
        try
        {
            var saved = JsonSerializer.Deserialize<SavedCampaign>(stream, Wire.Json);
            Wire.Require(saved?.Inputs is not null && saved.Id == id && CampaignId(saved.Inputs) == id,
                "La campaña no coincide con su huella.");
            return saved;
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("La campaña guardada no es legible.");
        }
    }

    public SavedCampaign SaveCampaign(string scopeKey, CampaignInputs inputs, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var id = CampaignId(inputs);
        if (ReadCampaign(scopeKey, id) is { } prior) return prior;
        var saved = new SavedCampaign(id, DateTimeOffset.UtcNow, inputs);
        var path = Path.Combine(CampaignDirectory(scopeKey), id + ".json");
        try { WriteNew(path, saved, cancellation); }
        catch (IOException) when (File.Exists(path))
        {
            if (ReadCampaign(scopeKey, id) is { } winner) return winner;
            throw;
        }
        return saved;
    }

    private string CampaignDirectory(string scopeKey) => Path.Combine(directory, "campaigns", scopeKey);
    private static string CampaignId(CampaignInputs inputs) => Wire.Hash(Wire.Encode(inputs));
}
