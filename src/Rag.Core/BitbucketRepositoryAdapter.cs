using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>
/// Read-only importer for Bitbucket Cloud. The selected ref is resolved once;
/// every tree and source request after that point names the resulting commit.
/// </summary>
internal static class BitbucketRepositoryAdapter
{
    private const int PageLength = 100;
    private static readonly Regex FullCommit = new("^[a-fA-F0-9]{40}$", RegexOptions.CultureInvariant);

    internal static async Task<RepositoryDownload> DownloadAsync(
        RepositorySourceSpec spec,
        string owner,
        string repository,
        RepositoryHttp http,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(http);
        token.ThrowIfCancellationRequested();

        if (spec.Provider != RepositoryProvider.BitbucketCloud
            || !ValidSegment(owner)
            || !ValidSegment(repository)
            || spec.Private && string.IsNullOrWhiteSpace(spec.CredentialReference))
        {
            throw new InvalidOperationException("La fuente Bitbucket Cloud no coincide con su URL canónica o configuración de acceso.");
        }

        var basePath = $"2.0/repositories/{RepositoryHttp.Segment(owner)}/{RepositoryHttp.Segment(repository)}";
        var commit = await ResolveCommitAsync(spec, basePath, http, token).ConfigureAwait(false);
        var requestedFolder = string.IsNullOrEmpty(spec.Subfolder)
            ? ""
            : RepositoryHttp.RelativePath(spec.Subfolder);

        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var visitedDirectories = new HashSet<string>(StringComparer.Ordinal);
        var visitedEntries = new HashSet<string>(StringComparer.Ordinal);
        var entryCount = 0;
        var totalBytes = 0;

        await ReadDirectoryAsync(requestedFolder).ConfigureAwait(false);
        return new(commit, files.Select(file => new RepositoryFile(file.Key, file.Value)).ToList());

        async Task ReadDirectoryAsync(string folder)
        {
            token.ThrowIfCancellationRequested();
            var safeFolder = string.IsNullOrEmpty(folder) ? "" : RepositoryHttp.RelativePath(folder);
            if (!visitedDirectories.Add(safeFolder))
                throw new InvalidOperationException("El árbol de Bitbucket contiene un directorio repetido o cíclico.");

            var endpoint = SourcePath(basePath, commit, safeFolder) + $"?pagelen={PageLength}";
            var seenPages = new HashSet<string>(StringComparer.Ordinal);
            int? directorySize = null;
            var observedDirectoryEntries = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (!seenPages.Add(endpoint) || seenPages.Count > RepositoryHttp.MaxEntries)
                    throw new InvalidOperationException("La enumeración del árbol de Bitbucket es cíclica o excede el límite de entradas.");

                using var page = await http.JsonAsync(endpoint, token).ConfigureAwait(false);
                var root = page.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("values", out var values)
                    || values.ValueKind != JsonValueKind.Array
                    || root.TryGetProperty("pagelen", out var pageSize)
                    && (pageSize.ValueKind != JsonValueKind.Number || !pageSize.TryGetInt32(out var pageLength)
                        || pageLength is < 1 or > PageLength))
                {
                    throw new InvalidOperationException("Bitbucket devolvió una página de árbol incompleta o inválida.");
                }
                if (root.TryGetProperty("size", out var sizeValue))
                {
                    if (sizeValue.ValueKind != JsonValueKind.Number || !sizeValue.TryGetInt32(out var currentSize)
                        || currentSize is < 0 or > RepositoryHttp.MaxEntries
                        || directorySize.HasValue && directorySize.Value != currentSize)
                        throw new InvalidOperationException("Bitbucket devolvió un tamaño de directorio inválido o cambiante.");
                    directorySize = currentSize;
                }
                observedDirectoryEntries += values.GetArrayLength();
                entryCount += values.GetArrayLength();
                if (entryCount > RepositoryHttp.MaxEntries
                    || directorySize.HasValue && observedDirectoryEntries > directorySize.Value)
                    throw new InvalidOperationException("La enumeración del árbol de Bitbucket excede el límite de entradas.");

                foreach (var entry in values.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (entry.ValueKind != JsonValueKind.Object
                        || !entry.TryGetProperty("type", out var typeValue) || typeValue.ValueKind != JsonValueKind.String
                        || !entry.TryGetProperty("path", out var pathValue) || pathValue.ValueKind != JsonValueKind.String)
                        throw new InvalidOperationException("Una entrada del árbol de Bitbucket no contiene tipo y ruta.");

                    var type = typeValue.GetString();
                    var repositoryPath = RepositoryHttp.RelativePath(pathValue.GetString()!);
                    if (!string.Equals(ParentFolder(repositoryPath), safeFolder, StringComparison.Ordinal))
                        throw new InvalidOperationException("Bitbucket devolvió una entrada fuera del directorio paginado.");
                    if (repositoryPath.Equals(".gitmodules", StringComparison.OrdinalIgnoreCase)
                        || repositoryPath.EndsWith("/.gitmodules", StringComparison.OrdinalIgnoreCase)
                        || HasLinkAttribute(entry))
                        throw new InvalidOperationException("El snapshot contiene un submódulo o enlace simbólico no admitido.");
                    if (!IsWithinFolder(repositoryPath, requestedFolder)
                        || !visitedEntries.Add(repositoryPath))
                        throw new InvalidOperationException("Bitbucket devolvió una ruta duplicada o fuera de la carpeta seleccionada.");

                    if (entry.TryGetProperty("commit", out var entryCommit)
                        && (entryCommit.ValueKind != JsonValueKind.Object
                            || !string.Equals(ReadString(entryCommit, "hash"), commit, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("Una entrada del árbol no corresponde al commit fijado.");

                    if (type == "commit_directory")
                    {
                        await ReadDirectoryAsync(repositoryPath).ConfigureAwait(false);
                        continue;
                    }

                    if (type != "commit_file")
                        throw new InvalidOperationException("Bitbucket devolvió un tipo de entrada no admitido.");

                    var scopedPath = StripFolder(repositoryPath, requestedFolder);
                    if (!RepositoryHttp.Include(scopedPath))
                        continue;
                    if (files.Count >= RepositoryHttp.MaxFiles)
                        throw new InvalidOperationException("El repositorio excede el límite de archivos de código.");

                    var contentPath = SourcePath(basePath, commit, repositoryPath);
                    var bytes = await http.BytesAsync(contentPath, RepositoryHttp.MaxFileBytes, token).ConfigureAwait(false);
                    if (bytes.Length > RepositoryHttp.MaxFileBytes
                        || totalBytes + bytes.Length > RepositoryHttp.MaxTotalBytes)
                        throw new InvalidOperationException("Los archivos de código del repositorio exceden el presupuesto de lectura.");
                    if (LooksLikeGitLfsPointer(bytes))
                        throw new InvalidOperationException("El repositorio contiene un puntero Git LFS cuyo contenido no forma parte del snapshot.");

                    totalBytes += bytes.Length;
                    if (!files.TryAdd(scopedPath, bytes))
                        throw new InvalidOperationException("El árbol de Bitbucket contiene rutas de archivo duplicadas.");
                }

                if (!root.TryGetProperty("next", out var next) || next.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                {
                    if (directorySize.HasValue && observedDirectoryEntries != directorySize.Value)
                        throw new InvalidOperationException("Bitbucket terminó la paginación antes de enumerar el directorio completo.");
                    break;
                }
                if (next.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(next.GetString()))
                    throw new InvalidOperationException("La paginación de Bitbucket contiene un cursor inválido.");

                endpoint = ValidateNextPage(next.GetString()!, basePath, commit, safeFolder);
            }
        }
    }

    private static async Task<string> ResolveCommitAsync(
        RepositorySourceSpec spec,
        string basePath,
        RepositoryHttp http,
        CancellationToken token)
    {
        string endpoint;
        string expectedType;
        switch (spec.RefKind)
        {
            case RepositoryRefKind.Branch:
                if (string.IsNullOrWhiteSpace(spec.Revision))
                    throw new InvalidOperationException("Indica la rama de Bitbucket que quieres importar.");
                endpoint = $"{basePath}/refs/branches/{RepositoryHttp.Segment(spec.Revision)}";
                expectedType = "branch";
                break;
            case RepositoryRefKind.Tag:
                if (string.IsNullOrWhiteSpace(spec.Revision))
                    throw new InvalidOperationException("Indica la etiqueta de Bitbucket que quieres importar.");
                endpoint = $"{basePath}/refs/tags/{RepositoryHttp.Segment(spec.Revision)}";
                expectedType = "tag";
                break;
            case RepositoryRefKind.Commit:
                if (!FullCommit.IsMatch(spec.Revision ?? ""))
                    throw new InvalidOperationException("Indica el hash completo de 40 caracteres del commit de Bitbucket.");
                endpoint = $"{basePath}/commit/{RepositoryHttp.Segment(spec.Revision!)}";
                expectedType = "commit";
                break;
            default:
                throw new InvalidOperationException("El tipo de revisión de Bitbucket no está admitido.");
        }

        using var response = await http.JsonAsync(endpoint, token).ConfigureAwait(false);
        var root = response.RootElement;
        string? resolved;
        if (expectedType == "commit")
        {
            resolved = ReadString(root, "hash");
            if (!string.Equals(resolved, spec.Revision, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Bitbucket no confirmó el hash de commit solicitado.");
        }
        else
        {
            if (ReadString(root, "type") != expectedType
                || !string.Equals(ReadString(root, "name"), spec.Revision, StringComparison.Ordinal))
                throw new InvalidOperationException("Bitbucket resolvió una rama o etiqueta distinta de la solicitada.");
            resolved = root.TryGetProperty("target", out var target) && target.ValueKind == JsonValueKind.Object
                ? ReadString(target, "hash")
                : null;
        }

        if (resolved is null || !FullCommit.IsMatch(resolved))
            throw new InvalidOperationException("Bitbucket no devolvió un hash de commit completo.");
        return resolved.ToLowerInvariant();
    }

    private static string ValidateNextPage(string value, string basePath, string commit, string folder)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host != "api.bitbucket.org"
            || uri.Port != 443
            || uri.UserInfo.Length != 0
            || uri.Fragment.Length != 0)
            throw new InvalidOperationException("La paginación de Bitbucket apunta fuera del API oficial.");

        var expectedPath = SourcePath(basePath, commit, folder).Split('?', 2)[0];
        var actualPath = uri.GetComponents(UriComponents.Path, UriFormat.UriEscaped);
        var expectedPathWithoutSlash = expectedPath.TrimStart('/');
        var pathMatches = string.Equals(actualPath, expectedPathWithoutSlash, StringComparison.Ordinal)
            || folder.Length > 0 && string.Equals(actualPath, expectedPathWithoutSlash + "/", StringComparison.Ordinal);
        if (!pathMatches)
            throw new InvalidOperationException("La paginación de Bitbucket cambió el commit o la ruta del snapshot.");

        var query = uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
        if (query.Length == 0 || query.Length > 512 || query.Any(char.IsControl))
            throw new InvalidOperationException("El cursor de paginación de Bitbucket es inválido.");
        var queryValues = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0 || separator == pair.Length - 1)
                throw new InvalidOperationException("El cursor de paginación de Bitbucket es inválido.");
            var key = Uri.UnescapeDataString(pair[..separator]);
            var item = Uri.UnescapeDataString(pair[(separator + 1)..]);
            if (key is not ("page" or "pagelen" or "cursor") || !queryValues.TryAdd(key, item))
                throw new InvalidOperationException("El cursor de paginación de Bitbucket contiene parámetros no admitidos.");
        }
        var hasPage = queryValues.TryGetValue("page", out var pageNumber)
            && int.TryParse(pageNumber, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var page) && page >= 2;
        var hasCursor = queryValues.TryGetValue("cursor", out var cursor)
            && cursor.Length is > 0 and <= 384
            && cursor.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~' or '+' or '/' or '=');
        if (hasPage == hasCursor
            || queryValues.TryGetValue("page", out _) && !hasPage
            || queryValues.TryGetValue("cursor", out _) && !hasCursor
            || queryValues.TryGetValue("pagelen", out var pageLength)
            && (!int.TryParse(pageLength, System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out var length)
                || length is < 1 or > PageLength))
            throw new InvalidOperationException("El cursor de paginación de Bitbucket no avanza una página válida.");
        return actualPath + "?" + query;
    }

    private static string SourcePath(string basePath, string commit, string path)
    {
        var result = $"{basePath}/src/{commit}";
        if (path.Length == 0) return result + "/";
        return result + "/" + string.Join('/', path.Split('/').Select(RepositoryHttp.Segment));
    }

    private static bool IsWithinFolder(string path, string folder) =>
        folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static string StripFolder(string path, string folder) =>
        folder.Length == 0 ? path : path[(folder.Length + 1)..];

    private static string ParentFolder(string path)
    {
        var separator = path.LastIndexOf('/');
        return separator < 0 ? "" : path[..separator];
    }

    private static bool ValidSegment(string value) =>
        value.Length is > 0 and <= 128
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.')
        && value is not "." and not "..";

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool HasLinkAttribute(JsonElement entry)
    {
        if (entry.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String
            && mode.GetString() is "120000" or "160000")
            return true;
        if (!entry.TryGetProperty("attributes", out var attributes)) return false;
        if (attributes.ValueKind == JsonValueKind.String)
            return attributes.GetString() is "link" or "symlink" or "submodule" or "subrepository";
        return attributes.ValueKind != JsonValueKind.Array
            || attributes.EnumerateArray().Any(value => value.ValueKind != JsonValueKind.String
                || value.GetString() is "link" or "symlink" or "submodule" or "subrepository");
    }

    private static bool LooksLikeGitLfsPointer(byte[] bytes)
    {
        ReadOnlySpan<byte> header = "version https://git-lfs.github.com/spec/v1"u8;
        return bytes.AsSpan().StartsWith(header);
    }
}
