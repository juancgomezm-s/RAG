using Rag.Core;

namespace Rag.Web;

internal sealed record EligibilityInput(ResourceEligibilityRule? Rule);
internal sealed record EligibilityDeriveInput(string? PreviewId, ResourceEligibilityRule? Rule, string? Field, string? Policy, int? MaxSegments);

// F3-H5: estrategias declaradas, fidelidad por recurso y elegibilidad con vista previa.
internal sealed partial class LocalWorkbench
{
    public LibraryCoherenceReport LibraryCoherence() => _workspace.DocumentLibraryCoherence(CatalogLibrary());

    public ResourceFidelityReport ResourceFidelity(string resourceId) => _workspace.ResourceFidelity(CatalogLibrary(), resourceId);

    public ResourceEligibilityPreview PreviewEligibility(EligibilityInput input)
    {
        Wire.Require(input.Rule is not null, "Indica la regla de elegibilidad.");
        return _workspace.PreviewResourceEligibility(CatalogLibrary(), input.Rule);
    }

    public List<ResourceBatchOutcome> DeriveForEligible(EligibilityDeriveInput input)
    {
        Wire.Require(ManagesLibrary && input.PreviewId is not null && input.Rule is not null && input.Field is not null, "Indica la vista previa, la regla y el campo derivado.");
        var policy = input.Policy switch
        {
            "Replace" => DerivedWritePolicy.Replace, "Append" => DerivedWritePolicy.Append, "Skip" => DerivedWritePolicy.Skip,
            _ => throw new InvalidOperationException("Indica la política Replace, Append o Skip.")
        };
        return _workspace.DeriveSummariesForEligible(CatalogLibrary(), input.PreviewId, input.Rule, input.Field, policy, input.MaxSegments ?? 3);
    }
}
