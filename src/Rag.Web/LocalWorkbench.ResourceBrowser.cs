using Rag.Core;

namespace Rag.Web;

internal sealed record ResourceBatchInput(string? Action, string? TagSet, string? Tag, List<string>? ResourceIds, ResourceListFilter? Filter,
    string? FilterSha256, List<string>? Exclude);

// F5 UX-H2: navegación de recursos, selección y lotes. La UI no decide qué entra en «todo lo filtrado»: el servidor lo recalcula
// y exige la huella del conjunto que la persona revisó.
internal sealed partial class LocalWorkbench
{
    public ResourceListPage ListResources(ResourceListFilter filter, string? sort, int? page, int? pageSize) =>
        _workspace.ListResources(CatalogLibrary(), filter, sort ?? "path", page ?? 1, pageSize ?? 50);

    public ResourceBatchResult BatchResources(ResourceBatchInput input, string author)
    {
        Wire.Require(ManagesLibrary, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.Action is "tag-add" or "tag-remove" && input.TagSet is not null && input.Tag is not null,
            "Indica la acción (tag-add o tag-remove), el conjunto y la etiqueta.");
        Wire.Require(input.Filter is null || input.FilterSha256 is { Length: 64 }, "Todo lo filtrado requiere la huella del conjunto revisado.");
        Wire.Require(input.Filter is not null || input.Exclude is null, "Las exclusiones solo aplican a todo lo filtrado.");
        return _workspace.BatchResourceTags(CatalogLibrary(), input.ResourceIds, input.Filter, input.FilterSha256, input.Exclude,
            input.TagSet, input.Tag, input.Action == "tag-add", author);
    }

    public ResourceComparison CompareResource(string resourceId, int? offset, int? limit) =>
        _workspace.CompareResource(CatalogLibrary(), resourceId, offset ?? 0, limit ?? 10);
}
