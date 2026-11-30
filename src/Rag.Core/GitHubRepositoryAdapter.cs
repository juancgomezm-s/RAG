using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>Reads an allowlisted source tree from a GitHub repository and pins every result to a commit.</summary>
internal static class GitHubRepositoryAdapter
{
    private static readonly Regex Sha1 = new("^[0-9a-f]{40}$", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private const int MaxAnnotatedTagDepth = 8;
    private const string LfsPointerPrefix = "version https://git-lfs.github.com/spec/v1\n";

    internal static async Task<RepositoryDownload> DownloadAsync(RepositorySourceSpec spec, string owner, string repository,
        RepositoryHttp http, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(http);
        token.ThrowIfCancellationRequested();
        Wire.Require(spec.Provider == RepositoryProvider.GitHub,
            "El adaptador de GitHub recibió otra plataforma.");
        Wire.Require(Slug(owner) && RepositorySlug(repository),
            "El propietario o repositorio GitHub no es válido.");

        var prefix = $"repos/{RepositoryHttp.Segment(owner)}/{RepositoryHttp.Segment(repository)}/";
        var commit = await ResolveCommitAsync(spec, prefix, http, token).ConfigureAwait(false);
        using var commitReply = await http.JsonAsync(prefix + "commits/" + commit, token).ConfigureAwait(false);
        var verifiedCommit = RequiredString(commitReply.RootElement, "sha");
        Wire.Require(Sha1.IsMatch(verifiedCommit) && verifiedCommit == commit,
            "GitHub devolvió un commit distinto al fijado.");
        var treeSha = RequiredString(
            RequiredObject(RequiredObject(commitReply.RootElement, "commit"), "tree"), "sha");
        Wire.Require(Sha1.IsMatch(treeSha), "GitHub devolvió una raíz de árbol inválida.");

        using var treeReply = await http.JsonAsync(prefix + "git/trees/" + treeSha + "?recursive=1", token).ConfigureAwait(false);
        var root = treeReply.RootElement;
        if (!(root.ValueKind == JsonValueKind.Object && RequiredString(root, "sha") == treeSha && root.TryGetProperty("truncated", out var truncated)
            && truncated.ValueKind == JsonValueKind.False && root.TryGetProperty("tree", out var entries)
            && entries.ValueKind == JsonValueKind.Array && entries.GetArrayLength() <= RepositoryHttp.MaxEntries))
            throw new InvalidOperationException("GitHub devolvió un árbol recursivo incompleto o fuera de límite.");

        var scope = ValidateSubfolder(spec.Subfolder);
        var selected = new SortedDictionary<string, BlobEntry>(StringComparer.Ordinal);
        var entryPaths = new HashSet<string>(StringComparer.Ordinal);
        var scopeMatched = scope.Length == 0;
        foreach (var item in entries.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            Wire.Require(item.ValueKind == JsonValueKind.Object, "El árbol contiene una entrada inválida.");
            var path = RepositoryHttp.RelativePath(RequiredString(item, "path"));
            Wire.Require(entryPaths.Add(path), "El árbol contiene rutas duplicadas.");
            var mode = RequiredString(item, "mode");
            var type = RequiredString(item, "type");
            var sha = RequiredString(item, "sha");
            Wire.Require(Sha1.IsMatch(sha), "El árbol contiene una huella Git inválida.");
            var inScope = IsInScope(path, scope);
            if (scope.Length > 0 && (inScope || path == scope && type == "tree")) scopeMatched = true;
            if (!inScope) continue;

            if (type == "commit" || mode == "160000")
                throw new InvalidDataException($"El snapshot de GitHub incluye un submódulo que requiere resolver aparte: {path}");
            if (mode == "120000")
                throw new InvalidDataException($"El snapshot de GitHub incluye un enlace simbólico no admitido: {path}");
            if (type == "tree")
            {
                Wire.Require(mode == "040000", "El árbol contiene un directorio con modo inválido.");
                continue;
            }
            Wire.Require(type == "blob" && mode is "100644" or "100755",
                "El árbol contiene un tipo o modo de archivo no admitido.");
            if (!RepositoryHttp.Include(path)) continue;

            var relative = scope.Length == 0 ? path : path[(scope.Length + 1)..];
            relative = RepositoryHttp.RelativePath(relative);
            var blobSize = item.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number
                && size.TryGetInt32(out var parsedSize) ? parsedSize : -1;
            Wire.Require(selected.TryAdd(relative, new(sha, blobSize)),
                "La selección del árbol produce una ruta repetida.");
            Wire.Require(selected.Count <= RepositoryHttp.MaxFiles,
                "La cantidad de archivos de GitHub excede el límite del snapshot.");
        }
        Wire.Require(scopeMatched, "La subcarpeta indicada no existe en el árbol fijado de GitHub.");

        var totalBytes = 0;
        var files = new List<RepositoryFile>(selected.Count);
        foreach (var (path, entry) in selected)
        {
            token.ThrowIfCancellationRequested();
            Wire.Require(entry.Size is >= 0 and <= RepositoryHttp.MaxFileBytes,
                $"El archivo excede el límite de tamaño: {path}");
            totalBytes = checked(totalBytes + entry.Size);
            Wire.Require(totalBytes <= RepositoryHttp.MaxTotalBytes,
                "El contenido de GitHub excede el límite total del snapshot.");

            using var blob = await http.JsonAsync(prefix + "git/blobs/" + entry.Sha, token).ConfigureAwait(false);
            var blobRoot = blob.RootElement;
            if (!(blobRoot.ValueKind == JsonValueKind.Object
                && RequiredString(blobRoot, "sha") == entry.Sha
                && RequiredString(blobRoot, "encoding") == "base64"
                && blobRoot.TryGetProperty("content", out var raw) && raw.ValueKind == JsonValueKind.String))
                throw new InvalidOperationException($"GitHub devolvió un blob distinto o con codificación desconocida: {path}");
            var reportedSize = RequiredInt32(blobRoot, "size");
            Wire.Require(reportedSize == entry.Size, $"Cambió el tamaño registrado del blob: {path}");
            byte[] bytes;
            try { bytes = Convert.FromBase64String(raw.GetString()!); }
            catch (FormatException ex) { throw new InvalidDataException($"El blob no contiene Base64 válido: {path}", ex); }
            Wire.Require(bytes.Length == reportedSize && GitBlobSha(bytes) == entry.Sha,
                $"El contenido del blob no coincide con la huella Git del árbol: {path}");
            Wire.Require(!IsLfsPointer(bytes), $"El archivo usa Git LFS y no se descarga como contenido fuente: {path}");
            files.Add(new(path, bytes));
        }

        return new(commit, files);
    }

    private static async Task<string> ResolveCommitAsync(RepositorySourceSpec spec, string prefix, RepositoryHttp http,
        CancellationToken token)
    {
        string sha;
        switch (spec.RefKind)
        {
            case RepositoryRefKind.Commit:
                Wire.Require(Sha1.IsMatch(spec.Revision), "El commit de GitHub debe indicar una huella SHA-1 completa.");
                sha = spec.Revision;
                break;
            case RepositoryRefKind.Branch:
            case RepositoryRefKind.Tag:
                Wire.Require(spec.Revision is { Length: >= 1 and <= 255 }
                    && !spec.Revision.StartsWith('/') && !spec.Revision.EndsWith('/')
                    && !spec.Revision.Contains("//", StringComparison.Ordinal)
                    && !spec.Revision.Split('/').Any(segment => segment is "" or "." or "..")
                    && !spec.Revision.Any(char.IsControl), "La rama o etiqueta GitHub no tiene un nombre permitido.");
                var referenceKind = spec.RefKind == RepositoryRefKind.Branch ? "heads" : "tags";
                using (var reference = await http.JsonAsync(
                    prefix + "git/ref/" + referenceKind + "/" + RepositoryHttp.Segment(spec.Revision), token).ConfigureAwait(false))
                {
                var refName = RequiredString(reference.RootElement, "ref");
                    Wire.Require(refName == $"refs/{referenceKind}/{spec.Revision}",
                        "GitHub resolvió una referencia distinta a la solicitada.");
                    var gitObject = RequiredObject(reference.RootElement, "object");
                    var objectSha = RequiredString(gitObject, "sha");
                    Wire.Require(Sha1.IsMatch(objectSha), "GitHub devolvió una referencia con huella inválida.");
                    var objectType = RequiredString(gitObject, "type");
                    if (spec.RefKind == RepositoryRefKind.Branch)
                    {
                        Wire.Require(objectType == "commit", "La rama de GitHub no apunta directamente a un commit.");
                        sha = objectSha;
                    }
                    else
                    {
                        sha = await ResolveTagAsync(objectType, objectSha, prefix, http, token).ConfigureAwait(false);
                    }
                }
                break;
            default:
                throw new InvalidDataException("Tipo de referencia GitHub no admitido.");
        }
        Wire.Require(Sha1.IsMatch(sha), "No se pudo fijar la referencia de GitHub a un commit.");
        return sha;
    }

    private static async Task<string> ResolveTagAsync(string type, string sha, string prefix, RepositoryHttp http,
        CancellationToken token)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        for (var depth = 0; type == "tag" && depth < MaxAnnotatedTagDepth; depth++)
        {
            token.ThrowIfCancellationRequested();
            Wire.Require(visited.Add(sha), "La etiqueta anotada de GitHub contiene un ciclo.");
            using var tag = await http.JsonAsync(prefix + "git/tags/" + sha, token).ConfigureAwait(false);
            Wire.Require(RequiredString(tag.RootElement, "sha") == sha, "GitHub resolvió otra etiqueta anotada.");
            var target = RequiredObject(tag.RootElement, "object");
            sha = RequiredString(target, "sha");
            type = RequiredString(target, "type");
            Wire.Require(Sha1.IsMatch(sha) && type is "tag" or "commit",
                "La etiqueta de GitHub apunta a un tipo de objeto no admitido.");
        }
        Wire.Require(type == "commit", "La etiqueta de GitHub excede el límite de etiquetas anidadas.");
        return sha;
    }

    private static bool Slug(string value) => value is { Length: >= 1 and <= 100 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.');

    private static bool RepositorySlug(string value) => value is { Length: >= 1 and <= 100 }
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static string ValidateSubfolder(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var segments = value.Split('/');
        Wire.Require(value.Length <= 512 && !value.StartsWith('/') && !value.EndsWith('/')
            && segments.All(segment => segment.Length > 0 && segment is not "." and not ".."
                && !segment.Any(char.IsControl) && !segment.Contains('\\') && !segment.Contains(':')),
            "La subcarpeta GitHub debe ser una ruta relativa del repositorio.");
        return value;
    }

    private static bool IsInScope(string path, string scope) => scope.Length == 0
        || path.StartsWith(scope + "/", StringComparison.Ordinal);

    private static string GitBlobSha(byte[] bytes)
    {
        var header = Encoding.ASCII.GetBytes($"blob {bytes.Length}\0");
        var payload = new byte[header.Length + bytes.Length];
        header.CopyTo(payload, 0);
        bytes.CopyTo(payload, header.Length);
        return Convert.ToHexString(SHA1.HashData(payload)).ToLowerInvariant();
    }

    private static bool IsLfsPointer(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith(Encoding.UTF8.GetBytes(LfsPointerPrefix));

    private static JsonElement RequiredObject(JsonElement parent, string property)
    {
        if (!(parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(property, out var result)
            && result.ValueKind == JsonValueKind.Object))
            throw new InvalidOperationException($"GitHub omitió el objeto {property}.");
        return result;
    }

    private static string RequiredString(JsonElement parent, string property)
    {
        if (!(parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(property, out var result)
            && result.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(result.GetString())))
            throw new InvalidOperationException($"GitHub omitió el texto {property}.");
        return result.GetString()!;
    }

    private static int RequiredInt32(JsonElement parent, string property)
    {
        if (!(parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(property, out var result)
            && result.ValueKind == JsonValueKind.Number && result.TryGetInt32(out var value) && value >= 0))
            throw new InvalidOperationException($"GitHub omitió el tamaño {property}.");
        return value;
    }

    private sealed record BlobEntry(string Sha, int Size);
}
