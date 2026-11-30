using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

/// <summary>Explicit protocol fixtures for the isolated local repository-source demonstration.</summary>
internal static class RepositoryFixtureMode
{
    private const string Marker = "repository-fixture/1";

    internal static RepositoryCodeOperations Open(string state, string revision, string? repositoryRoot = null)
    {
        Wire.Require(revision is "g1" or "g2" or "connection" or "citations-g1" or "citations-g2" or "citations-cancel" or "gitlab" or "bitbucket-server",
            "Modo ficticio de repositorios inválido. Consulta --help.");
        var fullState = Paths.Full(state);
        var volume = Path.GetPathRoot(fullState);
        Wire.Require(!fullState.StartsWith(@"\\", StringComparison.Ordinal) && volume is not null
            && fullState != volume && new DriveInfo(volume).DriveType != DriveType.Network,
            "El estado ficticio requiere una carpeta concreta de una unidad local.");
        Paths.NoLinks(fullState);
        Directory.CreateDirectory(fullState);
        Paths.NoLinks(fullState);
        var marker = Path.Combine(fullState, ".repository-fixture");
        if (File.Exists(marker))
        {
            Wire.Require(!((File.GetAttributes(marker) & FileAttributes.ReparsePoint) != 0)
                && File.ReadAllText(marker, Encoding.UTF8) == Marker,
                "El estado está marcado para otro propósito.");
        }
        else
        {
            Wire.Require(!Directory.EnumerateFileSystemEntries(fullState).Any(),
                "El modo ficticio requiere un directorio de estado vacío o marcado.");
            try
            {
                using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var bytes = Encoding.UTF8.GetBytes(Marker);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            catch (IOException ex)
            {
                throw new InvalidOperationException("No se pudo fijar el marcador de estado ficticio.", ex);
            }
        }

        if (!File.Exists(Path.Combine(fullState, "workspace.json"))
            && !File.Exists(Path.Combine(fullState, ".workspace.initialized")))
            new Workspace(fullState).Initialize();

        var profile = new AnalysisProfile
        {
            Name = "repositorio-ficticio",
            LanguageVersion = "ABL-fixture-1",
            EncodingName = "utf-8",
            SchemaVersion = "fixture-1",
            ProPath = [],
            Defines = []
        };
        List<RepositoryRegistration> registrations =
        [
            new("fixture-github", "GitHub ficticio", new(RepositoryProvider.GitHub,
                "https://github.com/fixture/guia", RepositoryRefKind.Branch, "main", "src"), profile),
            new("fixture-bitbucket", "Bitbucket Cloud ficticio", new(RepositoryProvider.BitbucketCloud,
                "https://bitbucket.org/fixture/guia", RepositoryRefKind.Branch, "main", "src"), profile)
        ];
        if (revision == "connection")
        {
            registrations.Add(new("fixture-private", "GitHub privado ficticio", new(RepositoryProvider.GitHub,
                "https://github.com/fixture/guia", RepositoryRefKind.Branch, "main", "src",
                Private: true, CredentialReference: "RAG_REPO_FIXTURE_MISSING"), profile));
        }
        if (revision == "gitlab")
            registrations.Add(new("fixture-gitlab", "GitLab ficticio", new(RepositoryProvider.GitLab,
                "https://gitlab.com/fixture/guia", RepositoryRefKind.Branch, "main", "src"), profile));
        if (revision == "bitbucket-server")
            registrations.Add(new("fixture-bitbucket-server", "Bitbucket Server ficticio", new(RepositoryProvider.BitbucketServerDataCenter,
                "https://bitbucket.example/bitbucket/scm/fixture/guia.git", RepositoryRefKind.Branch, "main", "src"), profile));
        return new RepositoryCodeOperations(fullState, registrations,
            provider => new FixtureHandler(provider, revision), credentials: _ => null, repositoryRoot: repositoryRoot,
            bitbucketServerInstances: revision == "bitbucket-server" ? ["https://bitbucket.example/bitbucket"] : []);
    }

    internal static async Task WaitForCitationDiffAsync(CancellationToken cancellation)
    {
        Console.WriteLine("Comparación ficticia iniciada.");
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(4), cancellation);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Console.WriteLine("Comparación ficticia cancelada.");
            throw;
        }
    }

    private sealed class FixtureHandler(RepositoryProvider provider, string revision) : HttpMessageHandler
    {
        private static readonly string G1 = new('1', 40), G2 = new('2', 40), CitationsG1 = new('3', 40), CitationsG2 = new('4', 40);
        private static readonly byte[] OldEntry = Encoding.UTF8.GetBytes(
            "/* FICTICIO: la regla exige revisión documentada. */\r\nRUN helper.p.\r\n");
        private static readonly byte[] NewEntry = Encoding.UTF8.GetBytes(
            "/* FICTICIO: la regla exige autorización revisada. */\r\nRUN nuevo.p.\r\n");
        private static readonly Dictionary<string, byte[]> OldFiles = new(StringComparer.Ordinal)
        {
            ["src/entry.p"] = OldEntry,
            ["src/helper.p"] = Encoding.UTF8.GetBytes("/* FICTICIO: destino local original. */\r\n")
        };
        private static readonly Dictionary<string, byte[]> NewFiles = new(StringComparer.Ordinal)
        {
            ["src/entry.p"] = NewEntry,
            ["src/nuevo.p"] = Encoding.UTF8.GetBytes("/* FICTICIO: destino local nuevo. */\r\n")
        };
        private static readonly Dictionary<string, byte[]> OldCitationFiles = new(OldFiles, StringComparer.Ordinal)
        {
            ["src/stable.p"] = Encoding.UTF8.GetBytes("RUN stable-target.p.\r\n"),
            ["src/arguments.p"] = Encoding.UTF8.GetBytes("RUN stable-target.p (INPUT 1).\r\n"),
            ["src/retired.p"] = Encoding.UTF8.GetBytes("RUN retired-target.p.\r\n"),
            ["src/ambiguous.p"] = Encoding.UTF8.GetBytes("RUN uno.p.\r\nRUN dos.p.\r\n")
        };
        private static readonly Dictionary<string, byte[]> NewCitationFiles = new(NewFiles, StringComparer.Ordinal)
        {
            ["src/stable.p"] = OldCitationFiles["src/stable.p"],
            ["src/arguments.p"] = Encoding.UTF8.GetBytes("RUN stable-target.p (INPUT 2).\r\n"),
            ["src/added.p"] = Encoding.UTF8.GetBytes("RUN added-target.p.\r\n"),
            ["src/ambiguous.p"] = Encoding.UTF8.GetBytes("RUN tres.p.\r\nRUN cuatro.p.\r\n")
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            var host = provider switch
            {
                RepositoryProvider.GitHub => "api.github.com",
                RepositoryProvider.BitbucketCloud => "api.bitbucket.org",
                RepositoryProvider.GitLab => "gitlab.com",
                RepositoryProvider.BitbucketServerDataCenter => "bitbucket.example",
                _ => "invalid"
            };
            if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != host || request.Method != HttpMethod.Get
                || request.Headers.Authorization is not null)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            var path = Uri.UnescapeDataString(uri.AbsolutePath);
            var (commit, files) = revision switch
            {
                "g2" => (G2, NewFiles),
                "citations-g1" => (CitationsG1, OldCitationFiles),
                "citations-g2" or "citations-cancel" => (CitationsG2, NewCitationFiles),
                _ => (G1, OldFiles)
            };

            if (provider == RepositoryProvider.BitbucketServerDataCenter)
            {
                const string root = "/bitbucket/rest/api/1.0/projects/fixture/repos/guia";
                var at = QueryValue(uri.Query, "at");
                if (path == root + "/branches")
                    return Json(new { size = 1, limit = 100, isLastPage = true, start = 0,
                        values = new[] { new { id = "refs/heads/main", displayId = "main", latestCommit = commit } } });
                if (path == root + "/commits/" + commit)
                    return Json(new { id = commit, displayId = commit[..12] });
                if (path == root + "/files" && at == commit)
                {
                    var values = files.Keys.Order(StringComparer.Ordinal).ToArray();
                    return Json(new { size = values.Length, limit = 100, isLastPage = true, start = 0, values });
                }
                var file = files.FirstOrDefault(pair => path.EndsWith(root + "/raw/" + pair.Key, StringComparison.Ordinal));
                if (file.Key is not null && at == commit) return Bytes(file.Value);
            }
            else if (provider == RepositoryProvider.GitLab)
            {
                var root = "/api/v4/projects/fixture/guia/repository/";
                if (path.EndsWith(root + "branches/main", StringComparison.Ordinal))
                    return Json(new { name = "main", commit = new { id = commit } });
                if (path.EndsWith(root + "commits/" + commit, StringComparison.Ordinal))
                    return Json(new { id = commit });
                if (path.EndsWith(root + "tree", StringComparison.Ordinal))
                {
                    var rows = files.Select(pair => (object)new { path = pair.Key, type = "blob", mode = "100644" }).ToArray();
                    return Json(rows);
                }
                var file = files.FirstOrDefault(pair => path.EndsWith(root + "files/" + pair.Key + "/raw", StringComparison.Ordinal));
                if (file.Key is not null) return Bytes(file.Value);
            }
            else if (provider == RepositoryProvider.GitHub)
            {
                if (path.EndsWith("/git/ref/heads/main", StringComparison.Ordinal))
                    return Json(new Dictionary<string, object>
                    { ["ref"] = "refs/heads/main", ["object"] = new { type = "commit", sha = commit } });
                if (path.EndsWith("/commits/" + commit, StringComparison.Ordinal))
                    return Json(new { sha = commit, commit = new { tree = new { sha = TreeSha(commit) } } });
                if (path.EndsWith("/git/trees/" + TreeSha(commit), StringComparison.Ordinal))
                {
                    var tree = files.Select(pair => (object)new
                    {
                        path = pair.Key, mode = "100644", type = "blob", sha = GitBlobSha(pair.Value), size = pair.Value.Length
                    }).ToArray();
                    return Json(new { sha = TreeSha(commit), truncated = false, tree });
                }
                var blob = files.FirstOrDefault(pair => path.EndsWith("/git/blobs/" + GitBlobSha(pair.Value), StringComparison.Ordinal));
                if (blob.Key is not null)
                    return Json(new { sha = GitBlobSha(blob.Value), encoding = "base64",
                        content = Convert.ToBase64String(blob.Value), size = blob.Value.Length });
            }
            else
            {
                if (path.EndsWith("/refs/branches/main", StringComparison.Ordinal))
                    return Json(new { type = "branch", name = "main", target = new { hash = commit } });
                if (path.EndsWith("/commit/" + commit, StringComparison.Ordinal)) return Json(new { hash = commit });
                if (path.Contains("/src/" + commit, StringComparison.Ordinal))
                {
                    var directoryRoot = path.TrimEnd('/').EndsWith("/src/" + commit + "/src", StringComparison.Ordinal);
                    if (directoryRoot)
                    {
                        var values = files.Select(pair => (object)new
                        { type = "commit_file", path = pair.Key, commit = new { hash = commit } }).ToArray();
                        return Json(new { pagelen = 100, values, next = (string?)null });
                    }
                    var file = files.FirstOrDefault(pair => path.EndsWith("/src/" + commit + "/" + pair.Key, StringComparison.Ordinal));
                    if (file.Key is not null) return Bytes(file.Value);
                }
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static string TreeSha(string commit) => new((char)('a' + commit[0] - '1'), 40);

        private static string GitBlobSha(byte[] bytes)
        {
            var prefix = Encoding.ASCII.GetBytes("blob " + bytes.Length + "\0");
            return Convert.ToHexString(SHA1.HashData(prefix.Concat(bytes).ToArray())).ToLowerInvariant();
        }

        private static Task<HttpResponseMessage> Json<T>(T value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") });

        private static Task<HttpResponseMessage> Bytes(byte[] value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new ByteArrayContent(value) });

        private static string? QueryValue(string query, string name)
        {
            foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = part.IndexOf('=');
                if (separator > 0 && Uri.UnescapeDataString(part[..separator]) == name)
                    return Uri.UnescapeDataString(part[(separator + 1)..]);
            }
            return null;
        }
    }
}
