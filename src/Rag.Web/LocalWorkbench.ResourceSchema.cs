using Rag.Core;

namespace Rag.Web;

internal sealed record ResourceSchemaInput(string? PreviewId, bool? Strict, List<ResourceSchemaField>? Fields);
internal sealed record DeriveSummaryInput(long? ExpectedRevision, string? Field, string? Policy, int? MaxSegments);

// F3-H4: esquema del catálogo y contenido derivado en la Web.
internal sealed partial class LocalWorkbench
{
    public ResourceSchema? ResourceSchema() => _workspace.ResourceSchemaFor(CatalogLibrary());

    public ResourceCatalogView ResourceCatalog(string resourceId, bool includeRestricted) =>
        _workspace.ReadResourceCatalog(CatalogLibrary(), resourceId, includeRestricted);

    public ResourceSchemaPreview PreviewResourceSchema(ResourceSchemaInput input)
    {
        Wire.Require(ManagesLibrary && input.Strict.HasValue && input.Fields is not null, "Indica si el esquema es estricto y sus campos.");
        return _workspace.PreviewResourceSchema(CatalogLibrary(), input.Strict.Value, input.Fields);
    }

    public ResourceSchema ApplyResourceSchema(ResourceSchemaInput input)
    {
        Wire.Require(ManagesLibrary && input.PreviewId is not null && input.Strict.HasValue && input.Fields is not null,
            "Aplica el esquema con la vista previa revisada, si es estricto y sus campos.");
        return _workspace.ApplyResourceSchema(CatalogLibrary(), input.PreviewId, input.Strict.Value, input.Fields);
    }

    public ResourceCatalogView DeriveSummary(string resourceId, DeriveSummaryInput input)
    {
        var policy = input.Policy switch
        {
            "Replace" => DerivedWritePolicy.Replace, "Append" => DerivedWritePolicy.Append, "Skip" => DerivedWritePolicy.Skip,
            _ => throw new InvalidOperationException("Indica la política Replace, Append o Skip.")
        };
        Wire.Require(ManagesLibrary && input.ExpectedRevision is >= 0 && input.Field is not null, "Indica revisión esperada y campo derivado.");
        return _workspace.DeriveExtractiveSummary(CatalogLibrary(), resourceId, input.ExpectedRevision.Value, input.Field, policy, input.MaxSegments ?? 3);
    }
}
