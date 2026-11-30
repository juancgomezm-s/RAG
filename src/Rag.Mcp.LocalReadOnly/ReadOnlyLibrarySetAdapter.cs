using System.Text.Json;
using Rag.Core;

namespace Rag.Mcp.LocalReadOnly;

/// <summary>Caller selection is restricted to the immutable owner-configured allowlist.</summary>
public sealed class ReadOnlyLibrarySetAdapter
{
    private readonly Dictionary<string, ReadOnlyDocumentLibraryAdapter> _adapters;
    public IReadOnlyList<string> LibraryIds { get; }

    public ReadOnlyLibrarySetAdapter(Workspace workspace, string stateDirectory, IEnumerable<string> libraryIds)
    {
        var ids = libraryIds.ToArray();
        if (ids.Length is < 2 or > 8 || ids.Any(id => !ReadOnlyWorkspaceGuard.ValidLibraryId(id))
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new ArgumentException("Configure between two and eight distinct fixed library ids.");
        LibraryIds = Array.AsReadOnly(ids);
        _adapters = ids.ToDictionary(id => id, id => new ReadOnlyDocumentLibraryAdapter(workspace, stateDirectory, id), StringComparer.Ordinal);
    }

    public LocalToolResult Call(string name, JsonElement arguments, CancellationToken cancellation = default)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty("libraryId", out var property)
            || property.ValueKind != JsonValueKind.String || !_adapters.TryGetValue(property.GetString()!, out var adapter))
            return new(new { error = new { code = "library_not_allowed", message = "Select a library from the fixed startup allowlist." } }, true);
        var fields = arguments.EnumerateObject().ToArray();
        if (fields.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != fields.Length)
            return new(new { error = new { code = "invalid_arguments", message = "Duplicate arguments are not allowed." } }, true);
        // The single-library adapter retains every validation, bound, revocation and physical-citation check.
        var forwarded = fields.Where(p => p.Name != "libraryId").ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        return adapter.Call(name, JsonSerializer.SerializeToElement(forwarded), cancellation);
    }
}
