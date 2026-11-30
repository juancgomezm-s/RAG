namespace Rag.Core;

public sealed partial class Workspace
{
    private static (DocumentRetrievalSpec Spec, List<DocumentProposalResult> Results, List<DocumentKnowledgeHeader> Models) DocumentRetrievalInput(
        WorkspaceState state, DocumentRetrievalSpec spec)
    {
        spec = DocumentRetrievalProjection.Validate(spec);
        var inputs = spec.ResultIds.Select(id => DocumentKnowledgeInput(state, id, false)).ToList();
        Wire.Require(spec.AllowLimitedContext || inputs.All(i => !i.Header.LimitedContext), "La selección incluye contexto limitado; requiere aceptación explícita.");
        return (spec, inputs.Select(i => i.Result).ToList(), inputs.Select(i => i.Header).ToList());
    }
    public DocumentRetrievalReport SearchDocumentKnowledge(DocumentRetrievalSpec spec, CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = DocumentRetrievalInput(state, spec);
        return DocumentRetrievalProjection.Search(input.Spec, input.Results, input.Models, cancellation);
    });
    public DocumentRetrievalContext BuildDocumentKnowledgeContext(DocumentRetrievalContextSpec spec, CancellationToken cancellation = default) => _store.Read(state =>
    {
        Wire.Require(spec is not null, "Especificación de contexto nula.");
        var input = DocumentRetrievalInput(state, spec.Search);
        var normalized = spec with { Search = input.Spec };
        var search = DocumentRetrievalProjection.Search(input.Spec, input.Results, input.Models, cancellation);
        return DocumentRetrievalProjection.Context(state, normalized, search, input.Results, cancellation);
    });
}
