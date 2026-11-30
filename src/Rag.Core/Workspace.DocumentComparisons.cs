namespace Rag.Core;

public sealed partial class Workspace
{
    private static (DocumentComparisonSpec Spec, DocumentProposalResult Before, DocumentProposalResult After,
        DocumentKnowledgeHeader BeforeHeader, DocumentKnowledgeHeader AfterHeader, bool FamilyChanged) DocumentComparisonInput(WorkspaceState state, DocumentComparisonSpec spec)
    {
        spec = DocumentComparisonProjection.Validate(spec);
        var before = DocumentKnowledgeInput(state, spec.BeforeResultId, true);
        var after = DocumentKnowledgeInput(state, spec.AfterResultId, false);
        Wire.Require(before.Result.RegisteredRevision < after.Result.RegisteredRevision, "El extremo anterior debe preceder al posterior en el registro local.");
        var familyChanged = state.DocumentProposalPlans[before.Result.PlanId].Spec.Key != state.DocumentProposalPlans[after.Result.PlanId].Spec.Key;
        Wire.Require(spec.AllowFamilyChange || !familyChanged,
            "Cambio de familia de expediente requiere aceptación explícita.");
        return (spec, before.Result, after.Result, before.Header, after.Header, familyChanged);
    }
    public DocumentComparisonReport CompareDocumentKnowledge(DocumentComparisonSpec spec, CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = DocumentComparisonInput(state, spec);
        return DocumentComparisonProjection.Build(input.Spec, input.Before, input.After, input.BeforeHeader, input.AfterHeader, input.FamilyChanged, cancellation);
    });
    public DocumentComparisonImpact DocumentKnowledgeReviewImpact(DocumentComparisonSpec spec, DocumentImpactLimits? limits = null,
        CancellationToken cancellation = default) => _store.Read(state =>
    {
        var input = DocumentComparisonInput(state, spec);
        var report = DocumentComparisonProjection.Build(input.Spec, input.Before, input.After, input.BeforeHeader, input.AfterHeader, input.FamilyChanged, cancellation);
        return DocumentComparisonProjection.Impact(report, input.After, limits ?? new(), cancellation);
    });
}
