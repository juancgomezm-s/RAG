using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Rag.Core;

namespace Rag.Web;

internal sealed record VerifiedReviewSource(CitationView Citation, string OriginalSha256, long OriginalBytes);
internal sealed record VerifiedReviewExport(string Version, DateTimeOffset VerifiedUtc, ReviewView Review,
    List<VerifiedReviewSource> Sources, string ScopeStatement);

internal sealed partial class LocalWorkbench
{
    public VerifiedReviewExport ExportVerifiedReview(Guid id, CancellationToken cancellation) => ReadReviews<VerifiedReviewExport>(scope =>
    {
        cancellation.ThrowIfCancellationRequested();
        var record = RequireReview(id);
        Wire.Require(CanRead(record, scope), "La publicación o el acceso cambiaron; no se puede exportar esta revisión.");
        var result = record.Result;
        Wire.Require(result.Citations.Count <= 8 && result.Citations.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count() == result.Citations.Count,
            "La revisión contiene citas repetidas o fuera de presupuesto.");
        var verified = new Dictionary<string, VerifiedReviewSource>(StringComparer.Ordinal);
        foreach (var saved in result.Citations)
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(saved.ResultId == scope!.PublicationId, "La cita no pertenece a la publicación seleccionada.");
            var (current, original) = EvidenceOriginal(saved.ResultId, saved.Id, cancellation);
            // A stored result identifies its source snapshot, while the library resolver reports
            // the published document version in SnapshotId; those are distinct identifiers.
            Wire.Require(original is not null && current.ResultId == saved.ResultId && current.Id == saved.Id
                && current.SourceId == saved.SourceId && current.UnitPath == saved.UnitPath
                && current.Page == saved.Page && current.ByteOffset == saved.ByteOffset && current.ByteLength == saved.ByteLength
                && current.Docx == saved.Docx && current.Csv == saved.Csv && current.Link == saved.Link
                && (saved.SourceSha256 is null || current.SourceSha256 == saved.SourceSha256),
                "La ubicación o la versión de la cita cambió desde la ejecución.");
            verified.Add(saved.Id, new(current, original!.Bytes is { } bytes ? Convert.ToHexStringLower(SHA256.HashData(bytes)) : current.SourceSha256!, original.Length));
        }
        foreach (var claim in result.Claims ?? [])
        foreach (var evidence in claim.Evidence ?? [new AnswerClaimEvidenceView(claim.EvidenceId, claim.Quote)])
        {
            Wire.Require(verified.TryGetValue(evidence.EvidenceId, out var source)
                && !string.IsNullOrWhiteSpace(evidence.Quote)
                && NormalizeReviewExcerpt(source!.Citation.Text).Contains(NormalizeReviewExcerpt(evidence.Quote), StringComparison.Ordinal),
                "Una cita literal ya no coincide con el fragmento original verificado.");
        }
        var view = View(record, scope);
        return new("verified-answer-review/1", DateTimeOffset.UtcNow, view, verified.Values.ToList(),
            "Comprobación puntual de publicación, acceso, originales y citas con espacios normalizados; no certifica el sustento semántico ni la identidad del revisor.");
    });

    private static string NormalizeReviewExcerpt(string text) => Regex.Replace(text.Trim(), @"\s+", " ");
}
