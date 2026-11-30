using Rag.Core;

namespace Rag.Web;

internal sealed record CitationSearchHit(int Rank, CitationView Citation, List<string> MatchedTerms);
internal sealed record CitationSearchResult(string Version, string PublicationId, string EnvelopeSha256,
    int TotalMatches, List<CitationSearchHit> Hits, string ScopeStatement);

internal sealed partial class LocalWorkbench
{
    public CitationSearchResult SearchCitations(string publicationId, string query, List<string> evidenceIds,
        CancellationToken cancellation) => ReadReviews<CitationSearchResult>(scope =>
    {
        Wire.Require(_library is not null && scope is not null && scope.PublicationId == publicationId,
            "La publicación cambió; vuelve a consultar antes de buscar en las citas.");
        Wire.Require(query is { Length: > 0 and <= 512 } && !string.IsNullOrWhiteSpace(query),
            "Escribe una búsqueda de entre 1 y 512 caracteres.");
        Wire.Require(evidenceIds is { Count: >= 1 and <= 8 }
            && evidenceIds.All(id => id is { Length: 64 } && id.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f'))
            && evidenceIds.Distinct(StringComparer.Ordinal).Count() == evidenceIds.Count,
            "Selecciona entre una y ocho citas distintas y válidas.");
        var citations = new Dictionary<string, CitationView>(StringComparer.Ordinal);
        var drafts = new List<DocumentRetrievalDraft>();
        foreach (var id in evidenceIds)
        {
            cancellation.ThrowIfCancellationRequested();
            var citation = Evidence(publicationId, id, cancellation).View;
            citations.Add(id, citation);
            drafts.Add(new(id, citation.Text, [id]));
        }
        // The caller never supplies retrieval text. The v2 envelope revalidates every literal,
        // publication, access decision and original before ranking and returning any result.
        var envelope = _workspace.BuildDocumentRetrievalEnvelope(_library!, publicationId, drafts, cancellation);
        var report = _workspace.SearchDocumentRetrievalEnvelope(envelope, query, topK: 8, cancellation);
        return new("citation-search/1", report.PublicationId, report.EnvelopeSha256, report.TotalMatches,
            report.Hits.Select(hit => new CitationSearchHit(hit.Rank, citations[hit.Entry.Key], hit.MatchedTerms)).ToList(),
            "Búsqueda literal solo en los fragmentos de las citas seleccionadas; coincidencia no implica respaldo semántico ni busca en toda la biblioteca.");
    });
}
