using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

// F5 UX-H4: UX-012 (miniatura autorizada, separada del documento fuente) y UX-021 (sugerencias dentro del contenido autorizado).
public sealed record ResourceThumbnail(string LibraryId, string ResourceId, string MediaType, int Bytes, string Sha256, string Author,
    DateTimeOffset AtUtc, long Revision);
public sealed record ResourceThumbnailState(int Format, Dictionary<string, ResourceThumbnail> Items);
public sealed record ResourceSuggestion(string Text, string Kind);
public sealed record ResourceSuggestions(string Prefix, List<ResourceSuggestion> Items, string Notice);

public sealed partial class Workspace
{
    public const int ThumbnailMaxBytes = 256 * 1024;
    /// <summary>Formato de identificador de recurso (SHA-256 en hexadecimal minúscula), para validar lotes fuera del núcleo.</summary>
    public static bool ValidResourceId(string? id) => LibraryDigest(id);
    private static readonly SemaphoreSlim ThumbnailGate = new(1, 1);
    private static readonly Regex SuggestionWord = new("[\\p{L}\\p{Nd}]{3,}", RegexOptions.CultureInvariant);
    private string ThumbnailStatePath => Path.Combine(_store.DirectoryPath, "resource-thumbnails.json");
    private string ThumbnailBlob(string sha) => Path.Combine(_store.DirectoryPath, "resource-thumbnails", sha + ".bin");

    /// <summary>Solo PNG o JPEG, reconocidos por su firma; el tipo declarado no basta.</summary>
    public static string? ThumbnailMediaType(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 8 && bytes[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) ? "image/png"
        : bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF ? "image/jpeg"
        : null;

    private T ThumbnailLocked<T>(Func<ResourceThumbnailState, (T Result, bool Write)> action)
    {
        ThumbnailGate.Wait();
        try
        {
            var state = File.Exists(ThumbnailStatePath)
                ? JsonSerializer.Deserialize<ResourceThumbnailState>(File.ReadAllBytes(ThumbnailStatePath), Wire.Json) ?? throw new InvalidOperationException("Miniaturas vacías.")
                : new ResourceThumbnailState(1, new(StringComparer.Ordinal));
            Wire.Require(state.Format == 1 && state.Items is not null, "Formato de miniaturas no admitido.");
            var copy = state with { Items = new(state.Items, StringComparer.Ordinal) };
            var (result, write) = action(copy);
            if (write)
            {
                Wire.Require(!_store.IsReadOnly, "El almacenamiento está montado en solo lectura.");
                var temp = ThumbnailStatePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(copy, Wire.Json));
                File.Move(temp, ThumbnailStatePath, overwrite: true);
            }
            return result;
        }
        finally { ThumbnailGate.Release(); }
    }

    /// <summary>Revisión vigente (0 si nunca tuvo miniatura); una retirada conserva su revisión como marca.</summary>
    public long ResourceThumbnailRevision(string libraryId, string resourceId)
    {
        RequireVisibleResource(libraryId, resourceId);
        return ThumbnailLocked(state => (state.Items.GetValueOrDefault(Key(libraryId, resourceId))?.Revision ?? 0, false));
    }

    public ResourceThumbnail? ResourceThumbnailInfo(string libraryId, string resourceId)
    {
        RequireVisibleResource(libraryId, resourceId);
        return ThumbnailLocked(state => (state.Items.GetValueOrDefault(Key(libraryId, resourceId)) is { Bytes: > 0 } item ? item : null, false));
    }

    public (ResourceThumbnail Info, byte[] Bytes) ReadResourceThumbnail(string libraryId, string resourceId)
    {
        var info = ResourceThumbnailInfo(libraryId, resourceId) ?? throw new KeyNotFoundException("El recurso no tiene miniatura.");
        var bytes = File.ReadAllBytes(ThumbnailBlob(info.Sha256));
        Wire.Require(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() == info.Sha256, "La miniatura almacenada no coincide con su huella.");
        return (info, bytes);
    }

    /// <summary>Elige, sustituye (bytes) o retira (null) la miniatura con revisión esperada; nunca toca el documento fuente.</summary>
    public ResourceThumbnail? SetResourceThumbnail(string libraryId, string resourceId, long expectedRevision, byte[]? bytes, string author)
    {
        Wire.Require(Author(author), "Autor fuera de contrato.");
        RequireVisibleResource(libraryId, resourceId);
        string? mediaType = null, sha = null;
        if (bytes is not null)
        {
            Wire.Require(bytes.Length is >= 1 and <= ThumbnailMaxBytes, $"La miniatura debe ocupar como máximo {ThumbnailMaxBytes / 1024} KiB.");
            mediaType = ThumbnailMediaType(bytes) ?? throw new InvalidOperationException("La miniatura debe ser PNG o JPEG.");
            sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
        return ThumbnailLocked(state =>
        {
            var key = Key(libraryId, resourceId);
            var current = state.Items.GetValueOrDefault(key);
            var revision = current?.Revision ?? 0;
            if (revision != expectedRevision)
                throw new ResourceCatalogConflictException("La miniatura cambió desde la última lectura (revisión " + revision + "). Vuelve a leerla.");
            if (bytes is null)
            {
                Wire.Require(current is { Bytes: > 0 }, "El recurso no tiene miniatura que retirar.");
                // Marca de retirada: conserva la revisión para que una lectura anterior no vuelva a poner la miniatura.
                state.Items[key] = current with { MediaType = "", Bytes = 0, Sha256 = "", Author = author, AtUtc = DateTimeOffset.UtcNow, Revision = revision + 1 };
                return ((ResourceThumbnail?)null, true);
            }
            Wire.Require(!_store.IsReadOnly, "El almacenamiento está montado en solo lectura.");
            Directory.CreateDirectory(Path.GetDirectoryName(ThumbnailBlob(sha!))!);
            if (!File.Exists(ThumbnailBlob(sha!)))
            {
                var temp = ThumbnailBlob(sha!) + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, ThumbnailBlob(sha!), overwrite: true);
            }
            var next = new ResourceThumbnail(libraryId, resourceId, mediaType!, bytes.Length, sha!, author, DateTimeOffset.UtcNow, revision + 1);
            state.Items[key] = next;
            return (next, true);
        });
    }

    /// <summary>UX-021: completa palabras de rutas, etiquetas y campos de recursos que quien consulta puede leer. No responde nada.</summary>
    public ResourceSuggestions SuggestResources(string libraryId, string prefix, int limit)
    {
        var p = (prefix ?? "").Trim();
        Wire.Require(p.Length is >= 2 and <= 40 && limit is >= 1 and <= 20, "El prefijo debe tener 2-40 caracteres y el límite 1-20.");
        var rows = ResourceRows(libraryId);
        var found = new Dictionary<string, (string Kind, int Count)>(StringComparer.OrdinalIgnoreCase);
        void Add(string text, string kind)
        {
            if (!text.StartsWith(p, StringComparison.OrdinalIgnoreCase) || text.Equals(p, StringComparison.OrdinalIgnoreCase)) return;
            found[text] = found.TryGetValue(text, out var seen) ? (seen.Kind, seen.Count + 1) : (kind, 1);
        }
        foreach (var r in rows)
        {
            foreach (Match m in SuggestionWord.Matches(System.IO.Path.GetFileNameWithoutExtension(r.Path))) Add(m.Value.ToLowerInvariant(), "ruta");
            foreach (var t in r.Tags) Add(t[(t.IndexOf('/') + 1)..], "etiqueta");
        }
        var items = found.OrderByDescending(x => x.Value.Count).ThenBy(x => x.Key, StringComparer.Ordinal).Take(limit)
            .Select(x => new ResourceSuggestion(x.Key, x.Value.Kind)).ToList();
        return new(p, items, "Las sugerencias solo completan la pregunta con términos de recursos que puedes leer; no son respuestas ni evidencias.");
    }
}
