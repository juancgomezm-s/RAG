namespace Rag.Core;

public sealed partial class Workspace
{
    public async Task<DocumentAnswerReport> AnswerDocumentsAsync(DocumentHybridIndex index, DocumentHybridContextSpec spec,
        IDocumentEmbeddings embeddings, DocumentGeneration generator, CancellationToken cancellation = default)
    {
        Wire.Require(generator is not null, "Falta el generador de respuesta documental.");
        var context = await BuildDocumentEmbeddingContextAsync(index, spec, embeddings, cancellation).ConfigureAwait(false);
        var report = await SelectDocumentAnswerAsync(context, generator, cancellation).ConfigureAwait(false);
        return _store.Read(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            foreach (var corpus in context.Search.Corpora) RequireDocumentResult(state, corpus.ResultId);
            return report;
        });
    }

    private static async Task<DocumentAnswerReport> SelectDocumentAnswerAsync(DocumentHybridContextReport context,
        DocumentGeneration generator, CancellationToken cancellation)
    {
        var status = DocumentAnswerStatus.InsufficientEvidence;
        var prepared = generator.PrepareSelection(context, cancellation);
        var scope = new DocumentAnswerScope(
            context.Search.TotalCandidates > context.Search.Hits.Count
                || context.Search.LexicalMatches > context.Search.Lexical.Count || context.Search.VectorMatches > context.Search.Vector.Count,
            context.Context.PartialInput, context.Context.Exclusions.Count,
            context.Citations.Count - prepared.Citations.Count, prepared.Utf8Bytes, prepared.MaxUtf8Bytes,
            prepared.Citations.Select(c => c.Evidence.Id).ToList());
        var contextLimited = scope.PartialCorpus || scope.ContextOmissions > 0 || scope.PromptOmissions > 0;
        var reason = scope.PromptOmissions > 0 ? DocumentAnswerReason.PromptBudgetExhausted
            : scope.ContextOmissions > 0 ? DocumentAnswerReason.ContextBudgetExhausted : DocumentAnswerReason.NoRetrievedEvidence;
        DocumentAnswerGeneration? generation = null;
        string? narrative = null, unpriced = null;
        List<DocumentContextCitation> citations = [];
        var synthesizes = generator.Style == DocumentAnswerStyle.Synthesis;
        List<DocumentAnswerClaim>? claims = synthesizes ? [] : null;
        if (prepared.Citations.Count > 0)
        {
            var (choice, observed) = await generator.SelectAsync(prepared, DocumentGeneration.AskedQuestion(context.Search), contextLimited, cancellation).ConfigureAwait(false);
            generation = observed;
            claims = choice.Claims;
            narrative = choice.Narrative;
            if (choice.State == "insufficient") reason = DocumentAnswerReason.ModelAbstained;
            else if (choice.State == "unverified") reason = DocumentAnswerReason.UnverifiedSynthesis;
            else
            {
                var byId = prepared.Citations.ToDictionary(c => c.Fragment.CitationId, StringComparer.Ordinal);
                citations = choice.Citations.Select(id => byId[id]).ToList();
                string Source(IEnumerable<string> ids) => string.Join('\n', ids.Distinct(StringComparer.Ordinal).Select(id => byId[id].Fragment.Segment.Text));
                claims = claims?.Select(claim => claim with { Text = DocumentPrices.AsWritten(claim.Text, Source([claim.Citation, .. claim.Evidence?.Select(e => e.Citation) ?? []])) })
                    .DistinctBy(claim => (claim.Text, claim.Citation)).ToList();
                if (claims is not null) unpriced = DocumentPrices.UnpricedUnit(context.Search.Query, claims.Select(claim => claim.Text), Source(choice.Citations));
                if (narrative is not null) narrative = DocumentPrices.AsWritten(narrative, Source(choice.Citations));
                reason = choice.State == "partial" ? DocumentAnswerReason.ModelPartial
                    : contextLimited ? DocumentAnswerReason.LimitedContext : DocumentAnswerReason.SelectedEvidence;
                status = reason == DocumentAnswerReason.SelectedEvidence ? DocumentAnswerStatus.Answered : DocumentAnswerStatus.Partial;
            }
        }
        cancellation.ThrowIfCancellationRequested();
        var answer = citations.Count == 0 ? "La evidencia disponible es insuficiente para responder."
            : claims is not null ? narrative ?? generator.PresentClaims(DocumentGeneration.AskedQuestion(context.Search), claims)
            : string.Join("\n\n", citations.Select(c => $"[{c.Fragment.CitationId}] {c.Fragment.Segment.Text}"));
        return new(synthesizes ? generator.UsesMultiEvidence ? "document-synthesis-answer/2" : "document-synthesis-answer/1" : "document-extractive-answer/2", context.Search.Query,
            context.Search.IndexSha256, context.RequestSha256, status, reason, contextLimited, answer, generation, citations)
        { Scope = scope, Claims = claims, SynthesisTrace = generation?.SynthesisTrace, AbsentSubject = synthesizes ? prepared.Subject ?? context.Search.AbsentSubject : null,
            AbsentFrom = synthesizes && prepared.Subject is not null && context.Search.Names is { } names ? DocumentQuerySupport.NamesAsAsked(context.Search.Query, names) : null, UnpricedUnit = unpriced };
    }
}
