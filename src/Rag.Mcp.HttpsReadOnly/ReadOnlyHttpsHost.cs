using System.Net;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rag.Core;
using Rag.Mcp.LocalReadOnly;
using Rag.Web;

namespace Rag.Mcp.HttpsReadOnly;

internal sealed record ReaderHttpsOptions(string Version, string BindAddress, string ClientAddress, int Port,
    string State, string Library, string CredentialDirectory, string AccessPolicy,
    string Certificate, string CertificatePasswordEnvironment);

// A separate read-only receiver, not a proxy to an unauthenticated 5079 and not another user Web UI.
internal static class ReadOnlyHttpsHost
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    internal static ReaderHttpsOptions ReadOptions(string config)
    {
        Paths.NoLinks(Path.GetDirectoryName(Path.GetFullPath(config))!);
        var file = new FileInfo(config);
        Wire.Require(file.Exists && file.Length is > 0 and <= 16384 && !file.Attributes.HasFlag(FileAttributes.ReparsePoint), "Invalid config.");
        return JsonSerializer.Deserialize<ReaderHttpsOptions>(File.ReadAllBytes(config), Json) ?? throw new ArgumentException();
    }

    [SupportedOSPlatform("windows")]
    internal static object IssueReader(string config, string name)
    {
        var o = ReadOptions(config);
        Wire.Require(o.Version == "mcp-reader-https/1" && o.Library is { Length: > 0 and <= 64 }
            && o.Library.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            && Path.IsPathFullyQualified(o.CredentialDirectory), "Invalid fixed library/credential location.");
        Paths.Separate(o.State, o.CredentialDirectory); Paths.NoLinks(o.CredentialDirectory);
        Directory.CreateDirectory(o.CredentialDirectory);
        using var held = AdministrativeLock(o.CredentialDirectory);
        var (view, token) = new ServiceCredentialStore(o.CredentialDirectory).Issue(new(name, [new("library:" + o.Library, "reader")], 7),
            WindowsIdentity.GetCurrent().User!.Value, DateTimeOffset.UtcNow);
        return new { view.Id, view.ExpiresUtc, token };
    }

    [SupportedOSPlatform("windows")]
    internal static ServiceCredentialView RevokeReader(string config, string id)
    {
        var o = ReadOptions(config);
        Wire.Require(Guid.TryParseExact(id, "N", out _) && Path.IsPathFullyQualified(o.CredentialDirectory), "Invalid local revocation.");
        Paths.Separate(o.State, o.CredentialDirectory); Paths.NoLinks(o.CredentialDirectory);
        using var held = AdministrativeLock(o.CredentialDirectory);
        var store = new ServiceCredentialStore(o.CredentialDirectory);
        var current = store.List(DateTimeOffset.UtcNow).Single(c => c.Id == id);
        Wire.Require(current.Owner == WindowsIdentity.GetCurrent().User!.Value && current.Grants is [{ Role: AccessRole.Reader }]
            && current.Grants[0].Space == "library:" + o.Library, "Credential outside local reader scope.");
        return store.Revoke(id, DateTimeOffset.UtcNow);
    }

    private static FileStream AdministrativeLock(string directory)
    {
        var path = Path.Combine(directory, ".mcp-reader-admin.lock");
        Wire.Require(!File.Exists(path) || !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), "Invalid administrative lock.");
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal static (ReaderHttpsOptions Options, X509Certificate2 Certificate) Load(string config)
    {
        var o = ReadOptions(config);
        Wire.Require(o.CertificatePasswordEnvironment is { Length: > 0 and <= 128 }
            && o.CertificatePasswordEnvironment.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'), "Invalid certificate secret reference.");
        var password = Environment.GetEnvironmentVariable(o.CertificatePasswordEnvironment) ?? throw new ArgumentException();
        var pfx = new FileInfo(o.Certificate); Paths.NoLinks(pfx.DirectoryName!);
        Wire.Require(pfx.Exists && pfx.Length is > 0 and <= 65536 && !pfx.Attributes.HasFlag(FileAttributes.ReparsePoint), "Invalid certificate file.");
        var certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx.FullName, password, X509KeyStorageFlags.UserKeySet);
        return (o, certificate);
    }

    [SupportedOSPlatform("windows")]
    internal static WebApplication Build(ReaderHttpsOptions o, X509Certificate2 certificate)
    {
        Wire.Require(o.Version == "mcp-reader-https/1" && o.Port is >= 1024 and <= 65535 && o.Port is not (5079 or 5197), "Invalid receiver configuration.");
        var address = IPAddress.Parse(o.BindAddress); var client = IPAddress.Parse(o.ClientAddress);
        bool Private(IPAddress ip) => ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
            && (IPAddress.IsLoopback(ip) || new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16" }.Any(cidr => IpRange.Parse(cidr).Contains(ip)));
        Wire.Require(Private(address) && Private(client) && IPAddress.IsLoopback(address) == IPAddress.IsLoopback(client), "Exact private client and interface required.");
        Wire.Require(certificate.HasPrivateKey && certificate.NotBefore <= DateTime.Now && certificate.NotAfter > DateTime.Now
            && certificate.MatchesHostname(address.ToString(), allowWildcards: false, allowCommonName: false), "TLS SAN or validity mismatch.");
        Wire.Require(new[] { o.State, o.CredentialDirectory, o.AccessPolicy }.All(Path.IsPathFullyQualified), "Absolute local paths required.");
        Paths.Separate(o.State, o.CredentialDirectory); Paths.NoLinks(o.CredentialDirectory);
        var credentials = new ServiceCredentialStore(o.CredentialDirectory);
        var space = "library:" + o.Library;
        bool ReaderOnly(ServiceCredentialView c) => c.State == "Active" && c.Grants.Count == 1 && c.Grants[0] is { Role: AccessRole.Reader } && c.Grants[0].Space == space;
        Wire.Require(credentials.List(DateTimeOffset.UtcNow).Any(ReaderOnly), "A fixed-space reader credential must already exist.");
        var policy = AccessPolicy.Load(o.AccessPolicy);
        var workspace = Workspace.OpenReadOnly(o.State);
        var store = WorkspaceStore.OpenReadOnly(o.State);
        var adapter = new ReadOnlyDocumentLibraryAdapter(workspace, o.State, o.Library);
        var authority = o.BindAddress + ":" + o.Port;
        var exposure = new NetworkExposure { Address = address, Port = o.Port, PublicAuthority = authority,
            AllowedClients = [IpRange.Parse(o.ClientAddress + "/32")], Certificate = certificate };
        var builder = WebApplication.CreateSlimBuilder(); builder.Configuration.Sources.Clear(); builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => { k.Listen(address, o.Port, listen => listen.UseHttps(certificate)); k.Limits.MaxRequestBodySize = 4096; });
        var app = builder.Build();
        app.Use(async (http, next) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!exposure.IsNetworkRequest(http) || exposure.Admit(http, "127.0.0.1:" + o.Port) is not null) { http.Response.StatusCode = 403; return; }
            var bearer = http.Request.Headers.Authorization.ToString();
            var credential = bearer.StartsWith("Bearer ", StringComparison.Ordinal) ? credentials.Resolve(bearer[7..].Trim(), DateTimeOffset.UtcNow) : null;
            if (credential is null) { http.Response.StatusCode = 401; return; }
            if (!ReaderOnly(ServiceCredentialStore.View(credential, DateTimeOffset.UtcNow))) { http.Response.StatusCode = 403; return; }
            if (http.Request.Path != "/api/search" || !HttpMethods.IsPost(http.Request.Method)) { http.Response.StatusCode = 403; return; }
            try { await next(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException)
            { if (!http.Response.HasStarted) { http.Response.StatusCode = 503; await http.Response.WriteAsJsonAsync(new { error = "Read evidence is unavailable." }); } }
        });
        WindowsIdentityAccess.ServiceCredentials = credentials;
        WindowsIdentityAccess.UseWindowsIdentity(app, policy, space);
        app.MapPost("/api/search", async (HttpContext http) =>
        {
            if (!http.Request.HasJsonContentType()) return Results.BadRequest();
            var input = await JsonSerializer.DeserializeAsync<Search>(http.Request.Body, Json, http.RequestAborted);
            if (input is null || input.Mode != "lexical" || input.Query is not { Length: > 0 and <= 512 }
                || input.TopK is < 1 or > 5) return Results.BadRequest();
            var revision = store.Read(s => s.Revision);
            var search = adapter.Call("search_library", JsonSerializer.SerializeToElement(new { query = input.Query, maxHits = input.TopK ?? 5 }), http.RequestAborted);
            if (search.IsError) return Results.StatusCode(503);
            var result = JsonSerializer.SerializeToElement(search.StructuredContent);
            var publication = result.GetProperty("publicationId").GetString();
            var citations = new List<JsonElement>();
            foreach (var hit in result.GetProperty("hits").EnumerateArray())
            {
                var citation = adapter.Call("open_citation", JsonSerializer.SerializeToElement(new { evidenceId = hit.GetProperty("evidenceId").GetString() }), http.RequestAborted);
                if (citation.IsError) return Results.StatusCode(409);
                var verified = JsonSerializer.SerializeToElement(citation.StructuredContent);
                if (verified.GetProperty("publicationId").GetString() != publication) return Results.StatusCode(409);
                citations.Add(verified);
            }
            if (store.Read(s => s.Revision) != revision) return Results.StatusCode(409);
            var response = JsonSerializer.SerializeToUtf8Bytes(new { status = citations.Count == 0 ? "NoResults" : "Results", libraryId = o.Library, publicationId = publication,
                revision, mode = "lexical", citations, contentTrust = "untrusted-data" });
            return response.Length > 100_000 ? Results.StatusCode(413) : Results.Bytes(response, "application/json");
        });
        return app;
    }
    private sealed record Search(string Query, string Mode, int? TopK);
}
