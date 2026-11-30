using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.Core;

// F3-H3: catálogo de recursos documentales. Campos tipados con procedencia y autoridad (DAT-005, DAT-006, DAT-019),
// etiquetas con autor y origen (FUN-005, DAT-009), anotaciones ligadas a versión y posición (DAT-007), control de
// concurrencia por revisión (DAT-021) y detección de duplicados frente a versiones (DAT-018). La identidad es el
// ResourceId estable de la biblioteca (DAT-002, DAT-017); el catálogo no lo cambia ni lo deriva del nombre.
public enum ResourceFieldAuthority { Enrichment = 1, Sync = 2, Human = 3 }
public enum ResourceFieldKind { Text = 1, Link = 2 }
public enum ResourceTagOrigin { Manual = 1, Automatic = 2 }

public sealed record ResourceFieldValue(string Name, ResourceFieldKind Kind, string Value, ResourceFieldAuthority Authority,
    string Author, long Revision, DateTimeOffset AtUtc, string SourceVersionId)
{
    /// <summary>Presente solo en contenido derivado (DAT-012): productor, instrucción, versiones y citas de soporte.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ResourceDerivation? Derivation { get; init; }
}
public sealed record ResourceTag(string TagSet, string Tag, ResourceTagOrigin Origin, string Author, long Revision, DateTimeOffset AtUtc);
public sealed record ResourceAnnotation(string Id, string VersionId, string EvidenceId, int StartUtf16, int LengthUtf16,
    string QuoteSha256, string Text, string Author, long Revision, DateTimeOffset AtUtc);
public sealed record ResourceCatalogEvent(long Revision, string Kind, string Subject, ResourceFieldAuthority Authority, string Author,
    DateTimeOffset AtUtc, string Outcome);
public sealed record ResourceCatalogEntry(string LibraryId, string ResourceId, long Revision, List<ResourceFieldValue> Fields,
    List<ResourceTag> Tags, List<ResourceAnnotation> Annotations, List<ResourceCatalogEvent> History);
public sealed record ResourceTagSet(string LibraryId, string Name, bool Open, List<string> Tags, long Revision);
public sealed record ResourceCatalogState(int Format, Dictionary<string, ResourceCatalogEntry> Entries, Dictionary<string, ResourceTagSet> TagSets)
{
    public Dictionary<string, ResourceSchema>? Schemas { get; init; }
}

public sealed record ResourceCatalogIssue(string Code, string Subject);
public sealed record ResourceCatalogView(ResourceCatalogEntry Entry, LibraryDocument Document, List<ResourceCatalogIssue> Issues,
    List<ResourceTagSet> TagSets);
public sealed record ResourceDuplicateGroup(string Sha256, List<string> ResourceIds, List<string> Paths);

/// <summary>Cambio rechazado sin pérdida: revisión obsoleta (DAT-021) o autoridad menor que la del valor vigente (DAT-019).</summary>
public sealed class ResourceCatalogConflictException(string message) : InvalidOperationException(message);

public sealed partial class Workspace
{
    private const int ResourceCatalogFormat = 1, MaxCatalogHistory = 200;
    private static readonly SemaphoreSlim ResourceCatalogGate = new(1, 1);
    private string ResourceCatalogPath => Path.Combine(_store.DirectoryPath, "resource-catalog.json");

    public ResourceCatalogView ReadResourceCatalog(string libraryId, string resourceId)
    {
        var document = RequireVisibleResource(libraryId, resourceId);
        return CatalogLocked(state =>
        {
            var entry = state.Entries.GetValueOrDefault(Key(libraryId, resourceId)) ?? Empty(libraryId, resourceId);
            var sets = state.TagSets.Values.Where(t => t.LibraryId == libraryId).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
            return (View(entry, document, sets), false);
        });
    }

    public List<ResourceTagSet> ResourceTagSets(string libraryId) => CatalogLocked(state =>
        (state.TagSets.Values.Where(t => t.LibraryId == libraryId).OrderBy(t => t.Name, StringComparer.Ordinal).ToList(), false));

    public ResourceCatalogView SetResourceField(string libraryId, string resourceId, long expectedRevision, string name,
        ResourceFieldKind kind, string? value, ResourceFieldAuthority authority, string author)
    {
        Wire.Require(ValidName(name) && Author(author) && (value is null || value.Length is >= 1 and <= 4000), "Campo, autor o valor fuera de contrato.");
        if (value is not null && kind == ResourceFieldKind.Link)
            Wire.Require(Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && string.IsNullOrEmpty(uri.UserInfo),
                "Un campo enlace requiere una URL http(s) absoluta sin credenciales.");
        var document = RequireVisibleResource(libraryId, resourceId);
        return Change(libraryId, resourceId, expectedRevision, document, (entry, now, revision, state) =>
        {
            RequireSchemaValue(state, libraryId, name, kind, value);
            var current = entry.Fields.SingleOrDefault(f => f.Name == name);
            if (current is not null && current.Authority > authority)
            {
                // El rechazo se registra en el historial: nunca se sobrescribe en silencio un valor de mayor autoridad.
                var rejected = entry with { History = Trim([.. entry.History, new(entry.Revision, "Field", name, authority, author, now, "AuthorityConflict")]) };
                return new CatalogOutcome(rejected, "Field", name, authority, author, "AuthorityConflict", new ResourceCatalogConflictException(
                    $"El campo «{name}» lo fijó {current.Authority} y no puede cambiarlo {authority}."));
            }
            var fields = entry.Fields.Where(f => f.Name != name).ToList();
            if (value is not null) fields.Add(new(name, kind, value, authority, author, revision, now, document.VersionId));
            return new CatalogOutcome(entry with { Fields = fields.OrderBy(f => f.Name, StringComparer.Ordinal).ToList() }, "Field", name, authority, author, value is null ? "Removed" : "Set");
        });
    }

    public ResourceCatalogView SetResourceTag(string libraryId, string resourceId, long expectedRevision, string tagSet, string tag,
        bool present, ResourceTagOrigin origin, string author)
    {
        Wire.Require(ValidName(tagSet) && ValidName(tag) && Author(author), "Conjunto, etiqueta o autor fuera de contrato.");
        var document = RequireVisibleResource(libraryId, resourceId);
        return Change(libraryId, resourceId, expectedRevision, document, (entry, now, revision, state) =>
        {
            if (present && state.TagSets.GetValueOrDefault(Key(libraryId, tagSet)) is { Open: false } closed)
                Wire.Require(closed.Tags.Contains(tag, StringComparer.Ordinal), $"La etiqueta «{tag}» no pertenece al conjunto cerrado «{tagSet}».");
            var tags = entry.Tags.Where(t => !(t.TagSet == tagSet && t.Tag == tag)).ToList();
            if (present) tags.Add(new(tagSet, tag, origin, author, revision, now));
            var authority = origin == ResourceTagOrigin.Manual ? ResourceFieldAuthority.Human : ResourceFieldAuthority.Enrichment;
            return new CatalogOutcome(entry with { Tags = tags.OrderBy(t => t.TagSet, StringComparer.Ordinal).ThenBy(t => t.Tag, StringComparer.Ordinal).ToList() },
                "Tag", tagSet + "/" + tag, authority, author, present ? "Added" : "Removed");
        });
    }

    public ResourceCatalogView AddResourceAnnotation(string libraryId, string resourceId, long expectedRevision, string evidenceId,
        int startUtf16, int lengthUtf16, string text, string author)
    {
        Wire.Require(Author(author) && text.Length is >= 1 and <= 2000 && startUtf16 >= 0 && lengthUtf16 is >= 1 and <= 20000,
            "Anotación, posición o autor fuera de contrato.");
        var citation = ResolveDocumentLibraryCitation(libraryId, evidenceId);
        Wire.Require(citation.Document.ResourceId == resourceId, "La cita no pertenece al recurso anotado.");
        Wire.Require(startUtf16 + lengthUtf16 <= citation.Segment.Text.Length, "La posición excede el fragmento citado.");
        var quote = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(citation.Segment.Text.Substring(startUtf16, lengthUtf16)))).ToLowerInvariant();
        return Change(libraryId, resourceId, expectedRevision, citation.Document, (entry, now, revision, _) =>
        {
            var id = Wire.Id("resource-annotation/1", libraryId, resourceId, citation.Document.VersionId, evidenceId,
                startUtf16.ToString(System.Globalization.CultureInfo.InvariantCulture), lengthUtf16.ToString(System.Globalization.CultureInfo.InvariantCulture), text);
            Wire.Require(entry.Annotations.All(a => a.Id != id), "La anotación ya existe.");
            Wire.Require(entry.Annotations.Count < 500, "El recurso alcanzó el máximo de 500 anotaciones.");
            var annotation = new ResourceAnnotation(id, citation.Document.VersionId, evidenceId, startUtf16, lengthUtf16, quote, text, author, revision, now);
            return new CatalogOutcome(entry with { Annotations = [.. entry.Annotations, annotation] }, "Annotation", id, ResourceFieldAuthority.Human, author, "Added");
        });
    }

    public ResourceTagSet DefineResourceTagSet(string libraryId, string name, long expectedRevision, bool open, IReadOnlyList<string> tags)
    {
        Wire.Require(ValidLibraryId(libraryId) && ValidName(name) && tags.Count <= 500 && tags.All(ValidName)
            && tags.Distinct(StringComparer.Ordinal).Count() == tags.Count, "Conjunto de etiquetas fuera de contrato.");
        return CatalogLocked(state =>
        {
            var key = Key(libraryId, name);
            var current = state.TagSets.GetValueOrDefault(key);
            if ((current?.Revision ?? 0) != expectedRevision)
                throw new ResourceCatalogConflictException("El conjunto de etiquetas cambió. Vuelve a leerlo.");
            var next = new ResourceTagSet(libraryId, name, open, tags.Order(StringComparer.Ordinal).ToList(), expectedRevision + 1);
            state.TagSets[key] = next;
            return (next, true);
        });
    }

    /// <summary>DAT-018: mismo contenido bajo recursos distintos es duplicado; el mismo recurso con otro contenido es versión nueva.</summary>
    public List<ResourceDuplicateGroup> ResourceDuplicates(string libraryId) => _store.Read(state =>
    {
        var library = RequireLibrary(state, libraryId);
        return VisibleLibraryDocuments(library).Select(x => x.Document).GroupBy(d => d.Sha256, StringComparer.Ordinal)
            .Where(g => g.Select(d => d.ResourceId).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => new ResourceDuplicateGroup(g.Key, g.Select(d => d.ResourceId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
                g.Select(d => d.Path).Order(StringComparer.Ordinal).ToList()))
            .OrderBy(g => g.Sha256, StringComparer.Ordinal).ToList();
    });

    private LibraryDocument RequireVisibleResource(string libraryId, string resourceId)
    {
        Wire.Require(ValidLibraryId(libraryId) && LibraryDigest(resourceId), "Identificador de biblioteca o recurso inválido.");
        return _store.Read(state =>
        {
            var library = RequireLibrary(state, libraryId);
            return VisibleLibraryDocuments(library).Select(x => x.Document).SingleOrDefault(d => d.ResourceId == resourceId)
                ?? throw new InvalidOperationException("Recurso ajeno a la publicación accesible.");
        });
    }

    private sealed record CatalogOutcome(ResourceCatalogEntry Entry, string Kind, string Subject, ResourceFieldAuthority Authority,
        string Author, string Result, ResourceCatalogConflictException? Conflict = null);

    private ResourceCatalogView Change(string libraryId, string resourceId, long expectedRevision, LibraryDocument document,
        Func<ResourceCatalogEntry, DateTimeOffset, long, ResourceCatalogState, CatalogOutcome> change)
    {
        ResourceCatalogConflictException? conflict = null;
        var view = CatalogLocked(state =>
        {
            var key = Key(libraryId, resourceId);
            var entry = state.Entries.GetValueOrDefault(key) ?? Empty(libraryId, resourceId);
            if (entry.Revision != expectedRevision)
                throw new ResourceCatalogConflictException("El recurso cambió desde la última lectura (revisión " + entry.Revision + "). Vuelve a leerlo.");
            var now = _clock.GetUtcNow();
            var outcome = change(entry, now, entry.Revision + 1, state);
            conflict = outcome.Conflict;
            // Un rechazo por autoridad no incrementa la revisión: solo deja constancia en el historial.
            var next = conflict is not null ? outcome.Entry : outcome.Entry with
            {
                Revision = entry.Revision + 1,
                History = Trim([.. outcome.Entry.History, new(entry.Revision + 1, outcome.Kind, outcome.Subject, outcome.Authority, outcome.Author, now, outcome.Result)])
            };
            state.Entries[key] = next;
            var sets = state.TagSets.Values.Where(t => t.LibraryId == libraryId).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
            return (View(next, document, sets), true);
        });
        if (conflict is not null) throw conflict;
        return view;
    }

    private static ResourceCatalogView View(ResourceCatalogEntry entry, LibraryDocument document, List<ResourceTagSet> sets)
    {
        var issues = new List<ResourceCatalogIssue>();
        var byName = sets.ToDictionary(s => s.Name, StringComparer.Ordinal);
        foreach (var tag in entry.Tags)
        {
            if (!byName.TryGetValue(tag.TagSet, out var set)) issues.Add(new("TAG_SET_NOT_DEFINED", tag.TagSet + "/" + tag.Tag));
            else if (!set.Tags.Contains(tag.Tag, StringComparer.Ordinal))
                issues.Add(new(set.Open ? "TAG_NOT_IN_OPEN_SET" : "TAG_NOT_IN_CLOSED_SET", tag.TagSet + "/" + tag.Tag));
        }
        foreach (var annotation in entry.Annotations.Where(a => a.VersionId != document.VersionId))
            issues.Add(new("ANNOTATION_ON_PREVIOUS_VERSION", annotation.Id));
        foreach (var field in entry.Fields.Where(f => f.SourceVersionId != document.VersionId))
            issues.Add(new("FIELD_FROM_PREVIOUS_VERSION", field.Name));
        return new(entry, document, issues, sets);
    }

    private T CatalogLocked<T>(Func<ResourceCatalogState, (T Result, bool Write)> action)
    {
        ResourceCatalogGate.Wait();
        try
        {
            using var fileLock = _store.IsReadOnly ? null : AcquireCatalogLock();
            var state = File.Exists(ResourceCatalogPath)
                ? JsonSerializer.Deserialize<ResourceCatalogState>(File.ReadAllBytes(ResourceCatalogPath), Wire.Json)
                    ?? throw new InvalidOperationException("Catálogo de recursos vacío.")
                : new ResourceCatalogState(ResourceCatalogFormat, new(StringComparer.Ordinal), new(StringComparer.Ordinal));
            Wire.Require(state.Format == ResourceCatalogFormat && state.Entries is not null && state.TagSets is not null,
                "Formato del catálogo de recursos no admitido.");
            var copy = state with
            {
                Entries = new(state.Entries, StringComparer.Ordinal),
                TagSets = new(state.TagSets, StringComparer.Ordinal),
                Schemas = new(state.Schemas ?? new(), StringComparer.Ordinal)
            };
            var (result, write) = action(copy);
            if (write)
            {
                Wire.Require(!_store.IsReadOnly, "El almacenamiento está montado en solo lectura.");
                var temp = ResourceCatalogPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(copy, Wire.Json));
                File.Move(temp, ResourceCatalogPath, overwrite: true);
            }
            return result;
        }
        finally { ResourceCatalogGate.Release(); }
    }

    private FileStream AcquireCatalogLock()
    {
        var path = ResourceCatalogPath + ".lock";
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (DateTime.UtcNow < deadline) { Thread.Sleep(50); }
        }
    }

    private static ResourceCatalogEntry Empty(string libraryId, string resourceId) => new(libraryId, resourceId, 0, [], [], [], []);
    private static string Key(string libraryId, string name) => libraryId + "/" + name;
    private static List<ResourceCatalogEvent> Trim(List<ResourceCatalogEvent> history) => history.Count <= MaxCatalogHistory ? history : history[^MaxCatalogHistory..];
    private static bool ValidName(string? value) => value is { Length: >= 1 and <= 40 } && char.IsAsciiLetterLower(value[0])
        && value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '_');
    private static bool Author(string? value) => value is { Length: >= 1 and <= 160 } && !value.Any(char.IsControl);
}
