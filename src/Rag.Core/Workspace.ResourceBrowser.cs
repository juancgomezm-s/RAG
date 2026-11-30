using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Rag.Core;

// F5 UX-H2: UX-010 (lista con filtros combinables, orden y paginación), UX-011 (selección individual, de página o de todo
// lo filtrado con huella del conjunto), FUN-004 (lote con resultado por recurso) y UX-013 (original frente a extracción).
public sealed record ResourceListFilter(string? Text = null, string? Extension = null, string? TagSet = null, string? Tag = null, bool? Untagged = null);
public sealed record ResourceListRow(string ResourceId, string Path, string Extension, long Bytes, string VersionId, long CatalogRevision,
    List<string> Tags, int Fields)
{
    /// <summary>UX-012: huella de la miniatura vigente, si la hay. No forma parte de la huella del filtro.</summary>
    public string? ThumbnailSha256 { get; init; }
}
public sealed record ResourceListPage(string FilterSha256, int Total, int Page, int PageSize, string Sort, List<ResourceListRow> Items,
    List<string> Extensions, string Statement);
public sealed record ResourceBatchItem(string ResourceId, string? Path, string Outcome, string? Error);
public sealed record ResourceBatchResult(string Action, int Requested, int Applied, int Unchanged, int Failed, List<ResourceBatchItem> Items, string Statement);
public sealed record ResourceComparisonSegment(int Number, string EvidenceId, string Locator, string Fidelity, string Extracted, bool ExtractedTruncated,
    string? Original, bool OriginalTruncated, string? OriginalNote);
public sealed record ResourceComparison(string ResourceId, string Path, string VersionId, string StrategyId, int Total, int Offset,
    List<ResourceComparisonSegment> Segments, string Statement);

public sealed partial class Workspace
{
    public const int ResourceBatchLimit = 500;
    private const int ComparisonTextLimit = 8000;
    public static readonly string[] ResourceListSorts = ["path", "-path", "bytes", "-bytes", "revision", "-revision"];
    private static readonly Regex ExtensionPattern = new("^\\.[a-z0-9]{1,15}$", RegexOptions.CultureInvariant);

    public ResourceListPage ListResources(string libraryId, ResourceListFilter filter, string sort, int page, int pageSize)
    {
        Wire.Require(ResourceListSorts.Contains(sort, StringComparer.Ordinal) && page >= 1 && pageSize is >= 1 and <= 200,
            "Orden (path, bytes o revision, con - para descendente), página ≥ 1 o tamaño 1-200 inválidos.");
        var (all, filtered, sha) = FilteredResources(libraryId, filter);
        IEnumerable<ResourceListRow> ordered = sort.TrimStart('-') switch
        {
            "bytes" => filtered.OrderBy(r => r.Bytes).ThenBy(r => r.Path, StringComparer.Ordinal),
            "revision" => filtered.OrderBy(r => r.CatalogRevision).ThenBy(r => r.Path, StringComparer.Ordinal),
            _ => filtered.OrderBy(r => r.Path, StringComparer.Ordinal)
        };
        if (sort.StartsWith('-')) ordered = ordered.Reverse();
        var items = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return new(sha, filtered.Count, page, pageSize, sort, items,
            all.Select(r => r.Extension).Where(e => e.Length > 0).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            "Solo lista recursos de la publicación que puedes leer. La huella identifica el conjunto filtrado: si cambia, «todo lo filtrado» se vuelve a revisar.");
    }

    /// <summary>FUN-004: aplica la etiqueta recurso por recurso; un fallo no deshace los aplicados y se informa por recurso.</summary>
    public ResourceBatchResult BatchResourceTags(string libraryId, IReadOnlyList<string>? resourceIds, ResourceListFilter? filter, string? expectedFilterSha256,
        IReadOnlyCollection<string>? exclude, string tagSet, string tag, bool present, string author)
    {
        Wire.Require((resourceIds is null) != (filter is null), "Selecciona recursos concretos o todo lo filtrado, no ambos.");
        Wire.Require(ValidName(tagSet) && ValidName(tag) && Author(author), "Conjunto, etiqueta o autor fuera de contrato.");
        List<string> targets;
        Dictionary<string, ResourceListRow> visible;
        if (resourceIds is not null)
        {
            Wire.Require(resourceIds.Count is >= 1 and <= ResourceBatchLimit && resourceIds.Distinct(StringComparer.Ordinal).Count() == resourceIds.Count
                && resourceIds.All(LibraryDigest), $"Selecciona entre 1 y {ResourceBatchLimit} recursos distintos y válidos.");
            visible = ResourceRows(libraryId).ToDictionary(r => r.ResourceId, StringComparer.Ordinal);
            targets = [.. resourceIds];
        }
        else
        {
            var (_, filtered, sha) = FilteredResources(libraryId, filter!);
            if (!string.Equals(sha, expectedFilterSha256, StringComparison.Ordinal))
                throw new ResourceCatalogConflictException("El conjunto filtrado cambió desde que lo revisaste. Vuelve a listarlo antes de aplicar.");
            var skip = (exclude ?? []).ToHashSet(StringComparer.Ordinal);
            Wire.Require(skip.Count <= ResourceBatchLimit, "Demasiadas exclusiones.");
            visible = filtered.ToDictionary(r => r.ResourceId, StringComparer.Ordinal);
            targets = filtered.Where(r => !skip.Contains(r.ResourceId)).OrderBy(r => r.Path, StringComparer.Ordinal).Select(r => r.ResourceId).ToList();
            Wire.Require(targets.Count is >= 1 and <= ResourceBatchLimit, $"Todo lo filtrado debe sumar entre 1 y {ResourceBatchLimit} recursos; acota el filtro.");
        }
        var items = new List<ResourceBatchItem>();
        foreach (var id in targets)
        {
            var row = visible.GetValueOrDefault(id);
            if (row is null) { items.Add(new(id, null, "Failed", "Recurso ajeno a la publicación accesible.")); continue; }
            var has = row.Tags.Contains(tagSet + "/" + tag, StringComparer.Ordinal);
            if (has == present) { items.Add(new(id, row.Path, "Unchanged", null)); continue; }
            try
            {
                SetResourceTag(libraryId, id, row.CatalogRevision, tagSet, tag, present, ResourceTagOrigin.Manual, author);
                items.Add(new(id, row.Path, "Applied", null));
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                items.Add(new(id, row.Path, "Failed", error.Message));
            }
        }
        return new(present ? "tag-add" : "tag-remove", items.Count, items.Count(i => i.Outcome == "Applied"), items.Count(i => i.Outcome == "Unchanged"),
            items.Count(i => i.Outcome == "Failed"), items,
            "Cada recurso se aplica por separado: los fallidos no deshacen los aplicados. Reintenta solo los fallidos tras revisar su causa.");
    }

    /// <summary>UX-013: cada fragmento publicado junto al rango del original del que procede, con su fidelidad.</summary>
    public ResourceComparison CompareResource(string libraryId, string resourceId, int offset, int limit)
    {
        Wire.Require(offset >= 0 && limit is >= 1 and <= 50, "Desplazamiento ≥ 0 y límite 1-50.");
        var document = RequireVisibleResource(libraryId, resourceId);
        var evidence = ResourceEvidenceIds(libraryId, resourceId);
        var fidelity = ResourceFidelity(libraryId, resourceId, 1000).Rows.ToDictionary(r => r.EvidenceId, StringComparer.Ordinal);
        var segments = new List<ResourceComparisonSegment>();
        foreach (var (id, index) in evidence.Select((id, index) => (id, index)).Skip(offset).Take(limit))
        {
            var citation = ResolveDocumentLibraryCitation(libraryId, id);
            var location = citation.Segment.Location;
            string? original = null, note = null;
            if (location.Docx is not null) note = "El original es un DOCX: el texto proviene de un bloque OOXML; abre el original para verlo con formato.";
            else if (location.PdfPage is { } page) note = "El original es un PDF: el texto proviene de la página " + page + "; abre el original para verla.";
            else if (citation.TextBytes is { } bytes && location.ByteOffset >= 0 && location.ByteOffset + location.ByteLength <= bytes.Length)
            {
                var span = bytes.AsSpan((int)location.ByteOffset, (int)location.ByteLength);
                try { original = new UTF8Encoding(false, true).GetString(span); }
                catch (DecoderFallbackException) { original = Encoding.Latin1.GetString(span); note = "El rango no es UTF-8 válido; se muestra como Latin-1."; }
            }
            else note = "El rango citado ya no está en el original.";
            var row = fidelity.GetValueOrDefault(id);
            var (extracted, extractedCut) = Cut(citation.Segment.Text);
            var (shown, originalCut) = original is null ? (null, false) : Cut(original);
            segments.Add(new(index, id, row?.Locator ?? "", row?.Fidelity.ToString() ?? "Unknown", extracted, extractedCut, shown, originalCut, note));
        }
        return new(document.ResourceId, document.Path, document.VersionId, StrategyFor(document), evidence.Count, offset, segments,
            "Muestra el texto publicado y el rango original del que se extrajo. La fidelidad compara bytes; no juzga la calidad semántica.");
    }

    private static (string Text, bool Truncated) Cut(string text) => text.Length <= ComparisonTextLimit ? (text, false) : (text[..ComparisonTextLimit], true);

    private (List<ResourceListRow> All, List<ResourceListRow> Filtered, string Sha256) FilteredResources(string libraryId, ResourceListFilter filter)
    {
        var text = string.IsNullOrWhiteSpace(filter.Text) ? null : filter.Text.Trim();
        var extension = string.IsNullOrWhiteSpace(filter.Extension) ? null : filter.Extension.Trim().ToLowerInvariant();
        var tagSet = string.IsNullOrWhiteSpace(filter.TagSet) ? null : filter.TagSet.Trim();
        var tag = string.IsNullOrWhiteSpace(filter.Tag) ? null : filter.Tag.Trim();
        Wire.Require((text?.Length ?? 0) <= 200 && (extension is null || ExtensionPattern.IsMatch(extension))
            && (tagSet is null || ValidName(tagSet)) && (tag is null || tagSet is not null && ValidName(tag))
            && !(filter.Untagged == true && tagSet is not null),
            "Filtro inválido: texto ≤ 200, extensión .abc, etiqueta solo con su conjunto y «sin etiquetas» sin conjunto.");
        var all = ResourceRows(libraryId);
        var filtered = all.Where(r => (text is null || r.Path.Contains(text, StringComparison.OrdinalIgnoreCase))
            && (extension is null || r.Extension == extension)
            && (tagSet is null || r.Tags.Any(t => tag is null ? t.StartsWith(tagSet + "/", StringComparison.Ordinal) : t == tagSet + "/" + tag))
            && (filter.Untagged != true || r.Tags.Count == 0)).ToList();
        // La huella cubre el filtro normalizado y el estado de cada recurso que entra en él: cualquier alta, baja o cambio la altera.
        var canonical = new StringBuilder().Append(libraryId).Append('\n').Append(text).Append('\n').Append(extension).Append('\n')
            .Append(tagSet).Append('\n').Append(tag).Append('\n').Append(filter.Untagged == true);
        foreach (var r in filtered.OrderBy(r => r.ResourceId, StringComparer.Ordinal))
            canonical.Append('\n').Append(r.ResourceId).Append(':').Append(r.VersionId).Append(':').Append(r.CatalogRevision);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
        return (all, filtered, sha);
    }

    private List<ResourceListRow> ResourceRows(string libraryId)
    {
        Wire.Require(ValidLibraryId(libraryId), "Identificador de biblioteca inválido.");
        var documents = _store.Read(state => VisibleLibraryDocuments(RequireLibrary(state, libraryId)).Select(x => x.Document).ToList());
        var rows = CatalogLocked(state => (documents.Select(d =>
        {
            var entry = state.Entries.GetValueOrDefault(Key(libraryId, d.ResourceId)) ?? Empty(libraryId, d.ResourceId);
            return new ResourceListRow(d.ResourceId, d.Path, System.IO.Path.GetExtension(d.Path).ToLowerInvariant(), d.Bytes, d.VersionId, entry.Revision,
                entry.Tags.Select(t => t.TagSet + "/" + t.Tag).ToList(), entry.Fields.Count);
        }).ToList(), false));
        var thumbnails = ThumbnailLocked(state => (state.Items, false));
        return rows.Select(r => thumbnails.GetValueOrDefault(Key(libraryId, r.ResourceId)) is { Bytes: > 0 } t ? r with { ThumbnailSha256 = t.Sha256 } : r).ToList();
    }
}
