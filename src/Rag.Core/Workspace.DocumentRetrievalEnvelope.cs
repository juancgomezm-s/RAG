using System.Text;

namespace Rag.Core;

// Retrieval text is exactly the LF-joined, revalidated literal references; never arbitrary context.
public sealed record DocumentRetrievalDraft(string Key, string RetrievalText, List<string> EvidenceIds);
public sealed record DocumentLiteralReference(string ResourceId, string VersionId, string SourceSha256,
    string EvidenceId, string SegmentSha256, string LiteralText, EvidenceLocation Location);
public sealed record DocumentRetrievalEntry(string Key, string RetrievalText, List<DocumentLiteralReference> Citations);
public sealed record DocumentRetrievalEnvelope(string Version, string LibraryId, string PublicationId,
    List<DocumentRetrievalEntry> Entries, string Sha256);
public sealed record DocumentRetrievalEnvelopeHit(int Rank, DocumentRetrievalEntry Entry, List<string> MatchedTerms);
public sealed record DocumentRetrievalEnvelopeSearch(string Version, string PublicationId, string EnvelopeSha256,
    List<DocumentRetrievalEnvelopeHit> Hits, int TotalMatches, bool Limited);

public sealed partial class Workspace
{
    private const string RetrievalEnvelopeVersion = "document-retrieval-envelope/2";
    private static readonly UTF8Encoding RetrievalUtf8 = new(false, true);

    public DocumentRetrievalEnvelope BuildDocumentRetrievalEnvelope(string libraryId, string publicationId,
        List<DocumentRetrievalDraft> drafts, CancellationToken cancellation = default)
    {
        Wire.Require(drafts is { Count: >= 1 and <= 128 }, "Seleccione entre 1 y 128 fragmentos de recuperación.");
        using var access = OpenLibraryLock("access", sharedRead: true);
        var library = RequireRetrievalPublication(libraryId, publicationId);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<DocumentRetrievalEntry>();
        var cache = new Dictionary<string, DocumentLiteralReference>(StringComparer.Ordinal);
        var bytes = 0;
        foreach (var draft in drafts)
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(draft is not null && draft.Key is { Length: >= 1 and <= 128 } && keys.Add(draft.Key)
                && draft.EvidenceIds is { Count: >= 1 and <= 16 }
                && draft.EvidenceIds.All(LibraryDigest)
                && draft.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == draft.EvidenceIds.Count,
                "Fragmento repetido, sin evidencia o fuera de presupuesto.");
            bytes += RetrievalTextSize(draft.RetrievalText, 16384);
            Wire.Require(bytes <= 262144, "El contexto de recuperación excede 256 KiB.");
            var citations = new List<DocumentLiteralReference>();
            foreach (var evidence in draft.EvidenceIds)
            {
                if (!cache.TryGetValue(evidence, out var citation))
                {
                    Wire.Require(cache.Count < 256, "La selección excede 256 citas distintas.");
                    citation = ResolveRetrievalLiteral(library, publicationId, evidence, cancellation);
                    cache.Add(evidence, citation);
                }
                bytes += RetrievalTextSize(citation.LiteralText, 65536);
                Wire.Require(bytes <= 262144, "El contexto y sus citas exceden 256 KiB.");
                citations.Add(citation);
            }
            // Fail closed: no untracked generated headings, summaries or cross-source context.
            var derivedText = string.Join("\n", citations.Select(c => c.LiteralText));
            Wire.Require(draft.RetrievalText == derivedText,
                "El texto de recuperación debe ser exactamente las evidencias seleccionadas, unidas por LF.");
            entries.Add(new(draft.Key, derivedText, citations));
        }
        return new(RetrievalEnvelopeVersion, libraryId, publicationId, entries,
            RetrievalEnvelopeDigest(libraryId, publicationId, entries));
    }

    public DocumentRetrievalEnvelopeSearch SearchDocumentRetrievalEnvelope(DocumentRetrievalEnvelope envelope,
        string query, int topK = 10, CancellationToken cancellation = default)
    {
        Wire.Require(envelope is not null && envelope.Version == RetrievalEnvelopeVersion
            && envelope.Entries is { Count: >= 1 and <= 128 }, "Contrato de recuperación incompatible.");
        Wire.Require(query is { Length: >= 1 and <= 512 } && topK is >= 1 and <= 10,
            "Consulta de recuperación fuera de presupuesto.");
        using var access = OpenLibraryLock("access", sharedRead: true);
        // Rebuild from the active publication, not from client-supplied quote text or hashes.
        Wire.Require(envelope.Entries.All(e => e is not null && e.Citations is { Count: >= 1 and <= 16 }
            && e.Citations.All(c => c is not null)), "Faltan referencias literales.");
        var suppliedBytes = 0;
        foreach (var entry in envelope.Entries)
        foreach (var citation in entry.Citations)
        {
            suppliedBytes += RetrievalTextSize(citation.LiteralText, 65536);
            Wire.Require(suppliedBytes <= 262144, "Las citas recibidas exceden 256 KiB.");
        }
        var actual = BuildDocumentRetrievalEnvelope(envelope.LibraryId, envelope.PublicationId,
            envelope.Entries.Select(e => new DocumentRetrievalDraft(e.Key, e.RetrievalText,
                e.Citations.Select(c => c.EvidenceId).ToList())).ToList(), cancellation);
        Wire.Require(envelope.Sha256 == actual.Sha256
            && envelope.Entries.Zip(actual.Entries).All(pair => pair.First.Key == pair.Second.Key
                && pair.First.RetrievalText == pair.Second.RetrievalText
                && pair.First.Citations.SequenceEqual(pair.Second.Citations)),
            "La atribución literal o la huella no coincide con la publicación vigente.");
        var terms = DocumentLexicalSearch.Terms(query);
        Wire.Require(terms.Count > 0, "La consulta requiere al menos un término.");
        var matches = actual.Entries.Select(entry =>
        {
            cancellation.ThrowIfCancellationRequested();
            var words = DocumentLexicalSearch.Terms(entry.RetrievalText).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (Entry: entry, Terms: terms.Where(words.Contains).ToList());
        }).Where(x => x.Terms.Count > 0).OrderByDescending(x => x.Terms.Count)
            .ThenBy(x => x.Entry.Key, StringComparer.Ordinal).ToList();
        return new(RetrievalEnvelopeVersion, actual.PublicationId, actual.Sha256,
            matches.Take(topK).Select((x, i) => new DocumentRetrievalEnvelopeHit(i + 1, x.Entry, x.Terms)).ToList(),
            matches.Count, matches.Count > topK);
    }

    private DocumentLibraryState RequireRetrievalPublication(string libraryId, string publicationId)
    {
        Wire.Require(ValidLibraryId(libraryId) && LibraryDigest(publicationId), "Identidad de publicación inválida.");
        var library = _store.Read(state => RequireLibrary(state, libraryId));
        Wire.Require(RequireLibraryPublication(library).Manifest.Id == publicationId,
            "El contrato pertenece a otra publicación. Reconstruya el contexto explícitamente.");
        return library;
    }

    private DocumentLiteralReference ResolveRetrievalLiteral(DocumentLibraryState library, string publicationId,
        string evidenceId, CancellationToken cancellation)
    {
        var citation = ResolveDocumentLibraryCitation(library.Id, evidenceId, cancellation, publicationId);
        // Also guard unmanaged libraries against a changed current original.
        try { VerifyLibraryBytes(library.Root, citation.Document, citation.Document.Path, cancellation); }
        catch (LibrarySourceChangedException ex) { throw new InvalidOperationException(ex.Message, ex); }
        return new(citation.Document.ResourceId, citation.Document.VersionId, citation.Document.Sha256,
            evidenceId, citation.Segment.Sha256, citation.Segment.Text, citation.Segment.Location);
    }

    private static int RetrievalTextSize(string text, int max)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(text), "Texto de recuperación vacío.");
        int bytes;
        try { bytes = RetrievalUtf8.GetByteCount(text); }
        catch (EncoderFallbackException) { throw new InvalidOperationException("Texto de recuperación Unicode inválido."); }
        Wire.Require(bytes <= max, "Texto de recuperación fuera de presupuesto.");
        return bytes;
    }

    private static string RetrievalEnvelopeDigest(string library, string publication, List<DocumentRetrievalEntry> entries) =>
        Wire.Id(RetrievalEnvelopeVersion, library, publication, Wire.Encode(entries));
}
