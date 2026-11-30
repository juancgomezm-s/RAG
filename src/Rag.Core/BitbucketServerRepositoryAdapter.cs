using System.Text.Json;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>
/// Read-only Bitbucket Server/Data Center importer. The repository host and context path are supplied only
/// by the operator-managed instance allowlist; the selected ref is pinned before file enumeration.
/// The REST response contract still requires confirmation against the deployed Bitbucket version.
/// </summary>
internal static class BitbucketServerRepositoryAdapter
{
    private const int PageLength = 100;
    private static readonly Regex FullCommit = new("^[a-fA-F0-9]{40}$", RegexOptions.CultureInvariant);

    internal static async Task<RepositoryDownload> DownloadAsync(
        RepositorySourceSpec spec,
        string project,
        string repository,
        RepositoryHttp http,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(http);
        token.ThrowIfCancellationRequested();

        if (spec.Provider != RepositoryProvider.BitbucketServerDataCenter
            || !ValidSegment(project)
            || !ValidSegment(repository)
            || spec.Private && string.IsNullOrWhiteSpace(spec.CredentialReference))
        {
            throw new InvalidOperationException("La fuente Bitbucket Server/Data Center no coincide con su URL o configuración administrada.");
        }

        var repositoryPath = $"projects/{RepositoryHttp.Segment(project)}/repos/{RepositoryHttp.Segment(repository)}";
        var commit = await ResolveCommitAsync(spec, repositoryPath, http, token).ConfigureAwait(false);
        var requestedFolder = string.IsNullOrEmpty(spec.Subfolder)
            ? ""
            : RepositoryHttp.RelativePath(spec.Subfolder);

        var paths = await ReadFilesAsync(repositoryPath, commit, http, token).ConfigureAwait(false);
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var totalBytes = 0;
        foreach (var repositoryFilePath in paths)
        {
            token.ThrowIfCancellationRequested();
            var safePath = RepositoryHttp.RelativePath(repositoryFilePath);
            if (!IsWithinFolder(safePath, requestedFolder)) continue;
            if (safePath.Equals(".gitmodules", StringComparison.OrdinalIgnoreCase)
                || safePath.EndsWith("/.gitmodules", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("El snapshot contiene un submódulo no admitido.");

            var scopedPath = StripFolder(safePath, requestedFolder);
            if (!RepositoryHttp.Include(scopedPath)) continue;
            if (files.Count >= RepositoryHttp.MaxFiles)
                throw new InvalidOperationException("El repositorio excede el límite de archivos de código.");

            var contentPath = repositoryPath + "/raw/"
                + string.Join('/', safePath.Split('/').Select(RepositoryHttp.Segment))
                + "?at=" + RepositoryHttp.Segment(commit);
            var bytes = await http.BytesAsync(contentPath, RepositoryHttp.MaxFileBytes, token).ConfigureAwait(false);
            if (bytes.Length > RepositoryHttp.MaxFileBytes
                || totalBytes + bytes.Length > RepositoryHttp.MaxTotalBytes)
                throw new InvalidOperationException("Los archivos de código del repositorio exceden el presupuesto de lectura.");
            if (LooksLikeGitLfsPointer(bytes))
                throw new InvalidOperationException("El repositorio contiene un puntero Git LFS cuyo contenido no forma parte del snapshot.");

            totalBytes += bytes.Length;
            if (!files.TryAdd(scopedPath, bytes))
                throw new InvalidOperationException("Bitbucket Server devolvió rutas de archivo repetidas.");
        }

        return new(commit, files.Select(file => new RepositoryFile(file.Key, file.Value)).ToList());
    }

    private static async Task<string> ResolveCommitAsync(
        RepositorySourceSpec spec,
        string repositoryPath,
        RepositoryHttp http,
        CancellationToken token)
    {
        if (spec.RefKind == RepositoryRefKind.Commit)
        {
            var requestedCommit = spec.Revision;
            if (requestedCommit is null || !FullCommit.IsMatch(requestedCommit))
                throw new InvalidOperationException("Indica el hash completo de 40 caracteres del commit de Bitbucket Server.");
            using var response = await http.JsonAsync(repositoryPath + "/commits/" + RepositoryHttp.Segment(requestedCommit), token)
                .ConfigureAwait(false);
            var resolved = ReadString(response.RootElement, "id");
            if (!string.Equals(resolved, requestedCommit, StringComparison.OrdinalIgnoreCase) || !FullCommit.IsMatch(resolved ?? ""))
                throw new InvalidOperationException("Bitbucket Server no confirmó el hash de commit solicitado.");
            return resolved!.ToLowerInvariant();
        }

        if (string.IsNullOrWhiteSpace(spec.Revision))
            throw new InvalidOperationException("Indica la rama o etiqueta de Bitbucket Server que quieres importar.");
        var resource = spec.RefKind switch
        {
            RepositoryRefKind.Branch => "branches",
            RepositoryRefKind.Tag => "tags",
            _ => throw new InvalidOperationException("El tipo de referencia de Bitbucket Server no está admitido.")
        };
        var matches = new List<string>();
        var seenStarts = new HashSet<int>();
        var expectedStart = 0;
        var requests = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (++requests > RepositoryHttp.MaxEntries || !seenStarts.Add(expectedStart))
                throw new InvalidOperationException("La paginación de referencias Bitbucket Server es cíclica o excede el límite.");
            var pagePath = repositoryPath + "/" + resource + "?filterText="
                + RepositoryHttp.Segment(spec.Revision) + "&limit=" + PageLength + "&start=" + expectedStart;
            using var page = await http.JsonAsync(pagePath, token).ConfigureAwait(false);
            var root = page.RootElement;
            var values = ReadPage(root, expectedStart, out var isLast, out var nextStart);
            foreach (var row in values.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("Bitbucket Server devolvió una referencia inválida.");
                var displayId = ReadString(row, "displayId");
                var referenceId = ReadString(row, "id");
                var matchesRequestedReference = spec.RefKind == RepositoryRefKind.Branch
                    ? string.Equals(displayId, spec.Revision, StringComparison.Ordinal)
                        || string.Equals(referenceId, "refs/heads/" + spec.Revision, StringComparison.Ordinal)
                    : string.Equals(referenceId, spec.Revision, StringComparison.Ordinal)
                        || string.Equals(displayId, "refs/tags/" + spec.Revision, StringComparison.Ordinal);
                if (!matchesRequestedReference) continue;
                var latestCommit = ReadString(row, "latestCommit");
                if (latestCommit is null || !FullCommit.IsMatch(latestCommit))
                    throw new InvalidOperationException("Bitbucket Server no devolvió el commit fijado para la referencia.");
                matches.Add(latestCommit.ToLowerInvariant());
            }
            if (isLast) break;
            expectedStart = nextStart;
        }

        if (matches.Count != 1)
            throw new InvalidOperationException("Bitbucket Server no resolvió una única rama o etiqueta exacta.");
        return matches[0];
    }

    private static async Task<List<string>> ReadFilesAsync(
        string repositoryPath,
        string commit,
        RepositoryHttp http,
        CancellationToken token)
    {
        var files = new List<string>();
        var unique = new HashSet<string>(StringComparer.Ordinal);
        var seenStarts = new HashSet<int>();
        var expectedStart = 0;
        var requests = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (++requests > RepositoryHttp.MaxEntries || !seenStarts.Add(expectedStart))
                throw new InvalidOperationException("La enumeración de archivos Bitbucket Server es cíclica o excede el límite.");
            var endpoint = repositoryPath + "/files?at=" + RepositoryHttp.Segment(commit)
                + "&limit=" + PageLength + "&start=" + expectedStart;
            using var page = await http.JsonAsync(endpoint, token).ConfigureAwait(false);
            var root = page.RootElement;
            var values = ReadPage(root, expectedStart, out var isLast, out var nextStart);
            foreach (var value in values.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var safePath = RepositoryHttp.RelativePath(ReadFilePath(value));
                if (!unique.Add(safePath))
                    throw new InvalidOperationException("Bitbucket Server devolvió una ruta de archivo repetida.");
                if (files.Count >= RepositoryHttp.MaxEntries)
                    throw new InvalidOperationException("El árbol Bitbucket Server excede el límite de entradas.");
                files.Add(safePath);
            }
            if (isLast) break;
            expectedStart = nextStart;
        }
        return files;
    }

    private static JsonElement ReadPage(JsonElement root, int expectedStart, out bool isLast, out int nextStart)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array
            || !root.TryGetProperty("isLastPage", out var lastPage) || lastPage.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || root.TryGetProperty("limit", out var limitValue)
                && (limitValue.ValueKind != JsonValueKind.Number || !limitValue.TryGetInt32(out var limit) || limit is < 1 or > PageLength)
            || root.TryGetProperty("start", out var startValue)
                && (startValue.ValueKind != JsonValueKind.Number || !startValue.TryGetInt32(out var start) || start != expectedStart)
            || root.TryGetProperty("size", out var sizeValue)
                && (sizeValue.ValueKind != JsonValueKind.Number || !sizeValue.TryGetInt32(out var size) || size != values.GetArrayLength()))
            throw new InvalidOperationException("Bitbucket Server devolvió una página incompleta o inválida.");

        isLast = lastPage.GetBoolean();
        nextStart = expectedStart;
        if (!isLast && (!root.TryGetProperty("nextPageStart", out var nextValue)
                || nextValue.ValueKind != JsonValueKind.Number || !nextValue.TryGetInt32(out nextStart)
                || nextStart <= expectedStart || nextStart > RepositoryHttp.MaxEntries))
            throw new InvalidOperationException("La paginación Bitbucket Server no avanza a una página válida.");
        if (isLast && root.TryGetProperty("nextPageStart", out var lastNext)
            && lastNext.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            throw new InvalidOperationException("Bitbucket Server marcó como final una página que aún tiene cursor.");
        return values;
    }

    private static string ReadFilePath(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String && value.GetString() is { } path) return path;
        if (value.ValueKind != JsonValueKind.Object || ReadString(value, "type") is { } type
            && type is not ("FILE" or "file" or "commit_file"))
            throw new InvalidOperationException("Bitbucket Server devolvió una entrada que no es un archivo admitido.");
        if (value.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String
            && mode.GetString() is "120000" or "160000")
            throw new InvalidOperationException("Bitbucket Server devolvió un enlace simbólico o submódulo no admitido.");
        return ReadString(value, "path") ?? throw new InvalidOperationException("Una entrada de Bitbucket Server no contiene ruta.");
    }

    private static bool IsWithinFolder(string path, string folder) =>
        folder.Length == 0 || path.StartsWith(folder + "/", StringComparison.Ordinal);

    private static string StripFolder(string path, string folder) =>
        folder.Length == 0 ? path : path[(folder.Length + 1)..];

    private static bool ValidSegment(string value) => value.Length is > 0 and <= 100
        && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')
        && !value.EndsWith('.') && value is not "." and not "..";

    private static string? ReadString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool LooksLikeGitLfsPointer(byte[] bytes)
    {
        ReadOnlySpan<byte> header = "version https://git-lfs.github.com/spec/v1"u8;
        return bytes.AsSpan().StartsWith(header);
    }
}
