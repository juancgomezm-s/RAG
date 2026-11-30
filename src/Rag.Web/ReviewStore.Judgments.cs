using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.Core;

namespace Rag.Web;

internal enum JudgmentOrigin { Human = 1, Assistant, Unspecified }
internal sealed record ClaimJudgmentInput(Guid Id, Guid? PreviousId, string? Reviewer, ClaimVerdict Verdict, string? Note,
    JudgmentOrigin? Origin = null);
internal sealed record ClaimJudgment(Guid Id, Guid? PreviousId, int ClaimIndex, int Revision, DateTimeOffset RecordedUtc,
    string Reviewer, ClaimVerdict Verdict, string? Note,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JudgmentOrigin? Origin = null);
internal sealed record JudgmentOrigins(int Human, int Assistant, int Unspecified, int PendingHuman)
{
    public static JudgmentOrigins From(int claims, IReadOnlyCollection<ClaimJudgment> judgments)
    {
        var human = judgments.Count(entry => entry.Origin == JudgmentOrigin.Human);
        var assistant = judgments.Count(entry => entry.Origin == JudgmentOrigin.Assistant);
        return new(human, assistant, judgments.Count - human - assistant, claims - human);
    }
}
internal sealed record JudgmentPair(int LeftIndex, int RightIndex, ClaimVerdict? LeftVerdict, ClaimVerdict? RightVerdict,
    JudgmentOrigin? LeftOrigin, JudgmentOrigin? RightOrigin);
internal sealed record JudgmentComparison(bool CanAlign, int LeftReviewed, int RightReviewed, List<JudgmentPair> Pairs);

internal sealed partial class ReviewStore
{
    public List<ClaimJudgment> ReadJudgments(Guid reviewId, int claimCount)
    {
        var history = new List<ClaimJudgment>();
        for (var index = 0; index < claimCount; index++) history.AddRange(ReadHistory(reviewId, index));
        return history;
    }

    public ClaimJudgment AppendJudgment(Guid reviewId, int claimIndex, ClaimJudgmentInput input, CancellationToken cancellation)
    {
        var history = ReadHistory(reviewId, claimIndex);
        var existing = history.SingleOrDefault(candidate => candidate.Id == input.Id);
        if (existing is not null) return RequireSame(existing, input);
        Wire.Require(history.LastOrDefault()?.Id == input.PreviousId,
            "El dictamen cambió. Vuelve a cargar la revisión antes de guardar.");
        var revision = history.Count + 1;
        var entry = new ClaimJudgment(input.Id, input.PreviousId, claimIndex, revision, DateTimeOffset.UtcNow,
            input.Reviewer!, input.Verdict, input.Note, input.Origin);
        var path = Path.Combine(JudgmentDirectory(reviewId, claimIndex), revision.ToString("D9", CultureInfo.InvariantCulture) + ".json");
        try { WriteNew(path, entry, cancellation); }
        catch (IOException) when (File.Exists(path))
        {
            var winner = ReadHistory(reviewId, claimIndex).SingleOrDefault(candidate => candidate.Id == input.Id);
            Wire.Require(winner is not null, "Otro dictamen se guardó primero. Vuelve a cargar la revisión.");
            return RequireSame(winner, input);
        }
        return entry;
    }

    private static ClaimJudgment RequireSame(ClaimJudgment existing, ClaimJudgmentInput input)
    {
        Wire.Require(existing.PreviousId == input.PreviousId && existing.Reviewer == input.Reviewer
            && existing.Verdict == input.Verdict && existing.Note == input.Note && existing.Origin == input.Origin,
            "El identificador ya corresponde a otro dictamen.");
        return existing;
    }

    private List<ClaimJudgment> ReadHistory(Guid reviewId, int claimIndex)
    {
        var folder = JudgmentDirectory(reviewId, claimIndex);
        Paths.NoLinks(folder);
        var history = new List<ClaimJudgment>();
        if (!Directory.Exists(folder)) return history;
        var ids = new HashSet<Guid>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "El dictamen no puede ser un enlace.");
            using var stream = File.OpenRead(path);
            Wire.Require(stream.Length <= 16 * 1024, "El dictamen excede el tamaño permitido.");
            ClaimJudgment? entry;
            try { entry = JsonSerializer.Deserialize<ClaimJudgment>(stream, Wire.Json); }
            catch (JsonException) { throw new InvalidOperationException("El dictamen guardado no es legible."); }
            Wire.Require(entry is not null && entry.ClaimIndex == claimIndex && entry.Revision == history.Count + 1
                && (entry.Origin is null || Enum.IsDefined(entry.Origin.Value))
                && entry.PreviousId == history.LastOrDefault()?.Id && ids.Add(entry.Id), "El historial de dictámenes no es consistente.");
            history.Add(entry);
        }
        return history;
    }

    private string JudgmentDirectory(Guid reviewId, int claimIndex) => Path.Combine(directory, "judgments", reviewId.ToString("N"),
        claimIndex.ToString(CultureInfo.InvariantCulture));
}
