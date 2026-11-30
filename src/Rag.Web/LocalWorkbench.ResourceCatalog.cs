using Rag.Core;

namespace Rag.Web;

internal sealed record ResourceFieldInput(long? ExpectedRevision, string? Name, string? Kind, string? Value);
internal sealed record ResourceTagInput(long? ExpectedRevision, string? TagSet, string? Tag, bool? Present);
internal sealed record ResourceAnnotationInput(long? ExpectedRevision, string? EvidenceId, int? StartUtf16, int? LengthUtf16, string? Text);
internal sealed record ResourceTagSetInput(string? Name, long? ExpectedRevision, bool? Open, List<string>? Tags);

// F3-H3: catálogo de recursos en la Web. Toda escritura humana entra con autoridad Human y el autor verificado en servidor.
internal sealed partial class LocalWorkbench
{
    public bool HasLibrary => _library is not null;
    public string? LibraryIdForJournal => _library;

    private string CatalogLibrary()
    {
        Wire.Require(_library is not null && _snapshotFixtures is null, "El catálogo requiere una biblioteca publicada.");
        return _library;
    }

    public ResourceCatalogView ResourceCatalog(string resourceId) => _workspace.ReadResourceCatalog(CatalogLibrary(), resourceId);

    public List<ResourceTagSet> ResourceTagSets() => _workspace.ResourceTagSets(CatalogLibrary());

    public List<ResourceDuplicateGroup> ResourceDuplicates() => _workspace.ResourceDuplicates(CatalogLibrary());

    public ResourceCatalogView SetResourceField(string resourceId, ResourceFieldInput input, string author)
    {
        Wire.Require(ManagesLibrary, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.ExpectedRevision is >= 0 && input.Name is not null && input.Kind is "text" or "link",
            "Indica revisión esperada, nombre y tipo (text o link) del campo.");
        return _workspace.SetResourceField(CatalogLibrary(), resourceId, input.ExpectedRevision.Value, input.Name,
            input.Kind == "link" ? ResourceFieldKind.Link : ResourceFieldKind.Text, input.Value, ResourceFieldAuthority.Human, author);
    }

    public ResourceCatalogView SetResourceTag(string resourceId, ResourceTagInput input, string author)
    {
        Wire.Require(ManagesLibrary, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.ExpectedRevision is >= 0 && input.TagSet is not null && input.Tag is not null && input.Present.HasValue,
            "Indica revisión esperada, conjunto, etiqueta y si se añade o retira.");
        return _workspace.SetResourceTag(CatalogLibrary(), resourceId, input.ExpectedRevision.Value, input.TagSet, input.Tag,
            input.Present.Value, ResourceTagOrigin.Manual, author);
    }

    public ResourceCatalogView AddResourceAnnotation(string resourceId, ResourceAnnotationInput input, string author)
    {
        Wire.Require(ManagesLibrary, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.ExpectedRevision is >= 0 && input.EvidenceId is not null && input.StartUtf16.HasValue && input.LengthUtf16.HasValue && input.Text is not null,
            "Indica revisión esperada, cita, posición, longitud y texto de la anotación.");
        return _workspace.AddResourceAnnotation(CatalogLibrary(), resourceId, input.ExpectedRevision.Value, input.EvidenceId,
            input.StartUtf16.Value, input.LengthUtf16.Value, input.Text, author);
    }

    public ResourceTagSet DefineResourceTagSet(ResourceTagSetInput input)
    {
        Wire.Require(ManagesLibrary, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.Name is not null && input.ExpectedRevision is >= 0 && input.Open.HasValue && input.Tags is not null,
            "Indica nombre, revisión esperada, si es abierto y sus etiquetas.");
        return _workspace.DefineResourceTagSet(CatalogLibrary(), input.Name, input.ExpectedRevision.Value, input.Open.Value, input.Tags);
    }
}
