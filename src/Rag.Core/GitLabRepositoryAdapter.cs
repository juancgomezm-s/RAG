using System.Text.Json;

namespace Rag.Core;

/// <summary>Bounded, read-only importer for public GitLab.com projects pinned to a commit.</summary>
internal static class GitLabRepositoryAdapter
{
    private const int PageLength = 100;

    internal static async Task<RepositoryDownload> DownloadAsync(RepositorySourceSpec spec, string owner, string repository,
        RepositoryHttp http, CancellationToken token)
    {
        Wire.Require(spec.Provider == RepositoryProvider.GitLab && !spec.Private,
            "Este adaptador admite únicamente proyectos públicos de GitLab.com.");
        var projectId = RepositoryHttp.Segment(owner + "/" + repository);
        var projectPath = "projects/" + projectId;
        var commit = await ResolveCommit(spec, projectPath, http, token).ConfigureAwait(false);
        using (var commitReply = await http.JsonAsync(projectPath + "/repository/commits/" + commit, token).ConfigureAwait(false))
            Wire.Require(ReadString(commitReply.RootElement, "id") == commit,
                "GitLab no confirmó el commit fijado.");

        var scope = spec.Subfolder ?? "";
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var totalBytes = 0;
        var scopeMatched = scope.Length == 0;
        for (var page = 1; page <= RepositoryHttp.MaxEntries; page++)
        {
            token.ThrowIfCancellationRequested();
            var relative = projectPath + "/repository/tree?ref=" + RepositoryHttp.Segment(commit)
                + "&recursive=true&per_page=" + PageLength + "&page=" + page;
            using var reply = await http.JsonAsync(relative, token).ConfigureAwait(false);
            var root = reply.RootElement;
            Wire.Require(root.ValueKind == JsonValueKind.Array && root.GetArrayLength() <= PageLength,
                "GitLab devolvió una página de árbol inválida o fuera de límite.");
            foreach (var item in root.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                Wire.Require(item.ValueKind == JsonValueKind.Object, "El árbol de GitLab contiene una entrada inválida.");
                var path = RepositoryHttp.RelativePath(ReadString(item, "path") ?? "");
                Wire.Require(seen.Add(path), "El árbol de GitLab contiene rutas repetidas.");
                var inScope = scope.Length == 0 || path.StartsWith(scope + "/", StringComparison.Ordinal);
                if (scope.Length > 0 && (inScope || path == scope)) scopeMatched = true;
                if (!inScope) continue;
                var type = ReadString(item, "type");
                var mode = ReadString(item, "mode");
                if (mode is "120000" or "160000" || type == "commit")
                    throw new InvalidDataException($"El árbol GitLab incluye un enlace o submódulo no admitido: {path}");
                if (type == "tree") continue;
                Wire.Require(type == "blob", "GitLab devolvió un tipo de entrada no admitido.");
                var selected = scope.Length == 0 ? path : path[(scope.Length + 1)..];
                if (!RepositoryHttp.Include(selected)) continue;
                Wire.Require(files.Count < RepositoryHttp.MaxFiles, "La cantidad de archivos de GitLab excede el límite.");
                var raw = projectPath + "/repository/files/" + RepositoryHttp.Segment(path) + "/raw?ref=" + RepositoryHttp.Segment(commit);
                var bytes = await http.BytesAsync(raw, RepositoryHttp.MaxFileBytes, token).ConfigureAwait(false);
                Wire.Require(bytes.Length <= RepositoryHttp.MaxFileBytes && totalBytes + bytes.Length <= RepositoryHttp.MaxTotalBytes,
                    "El contenido de GitLab excede el presupuesto.");
                totalBytes += bytes.Length;
                Wire.Require(files.TryAdd(selected, bytes), "El árbol de GitLab produce una ruta repetida.");
            }
            if (root.GetArrayLength() < PageLength) break;
            Wire.Require(page < RepositoryHttp.MaxEntries, "El árbol de GitLab excede el límite de páginas.");
        }
        Wire.Require(scopeMatched, "La subcarpeta indicada no existe en el árbol fijado de GitLab.");
        return new(commit, files.Select(file => new RepositoryFile(file.Key, file.Value)).ToList());
    }

    private static async Task<string> ResolveCommit(RepositorySourceSpec spec, string projectPath, RepositoryHttp http,
        CancellationToken token)
    {
        string commit;
        if (spec.RefKind == RepositoryRefKind.Commit)
        {
            Wire.Require(RepositorySourceCatalog.IsCommit(spec.Revision), "GitLab requiere un commit SHA-1 completo.");
            commit = spec.Revision;
        }
        else
        {
            Wire.Require(spec.Revision.Length <= 255 && !spec.Revision.Any(char.IsControl), "La referencia GitLab es inválida.");
            var kind = spec.RefKind == RepositoryRefKind.Branch ? "branches" : "tags";
            using var reference = await http.JsonAsync(projectPath + "/repository/" + kind + "/" + RepositoryHttp.Segment(spec.Revision), token)
                .ConfigureAwait(false);
            var expectedName = ReadString(reference.RootElement, "name");
            Wire.Require(expectedName == spec.Revision, "GitLab resolvió una rama o etiqueta distinta de la solicitada.");
            var commitObject = reference.RootElement.TryGetProperty("commit", out var embedded) && embedded.ValueKind == JsonValueKind.Object
                ? embedded : default;
            commit = ReadString(commitObject, "id") ?? "";
        }
        Wire.Require(RepositorySourceCatalog.IsCommit(commit), "GitLab no resolvió la referencia a un commit SHA-1 completo.");
        return commit;
    }

    private static string? ReadString(JsonElement element, string name) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
