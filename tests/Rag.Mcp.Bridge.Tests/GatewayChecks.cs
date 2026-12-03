using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Runtime.Versioning;
using System.Text.Json;
using Rag.Core;
using Rag.Mcp.HttpsReadOnly;
using Rag.Mcp.LocalReadOnly;
using Rag.Web;

internal static class GatewayChecks
{
    [SupportedOSPlatform("windows")]
    internal static async Task Run(string root, X509Certificate2 certificate, string publicCa, string caSha, Action<string, bool> check, string? serverExecutable = null, string? clientExecutable = null)
    {
        var qa = Path.Combine(root, "receiver"); Directory.CreateDirectory(qa);
        var state = Path.Combine(qa, "state"); var source = Path.Combine(qa, "source"); Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "jade.md"), "# Jade\n\nEl producto sintético Jade contiene 30 unidades.\n");
        var workspace = new Workspace(state); workspace.Initialize();
        using var embeddings = new SyntheticEmbeddings();
        var sync = await workspace.SyncDocumentLibraryAsync("qa", source, embeddings);
        check("receiver-fixture-publishes-real-core-library", sync.Outcome == LibrarySyncOutcome.Published);
        var credentials = Path.Combine(qa, "credentials"); Directory.CreateDirectory(credentials);
        var store = new ServiceCredentialStore(credentials);
        var (identity, token) = store.Issue(new("qa-reader", [new("library:qa", "reader")], 1), "qa-owner", DateTimeOffset.UtcNow);
        var (_, foreign) = store.Issue(new("qa-foreign", [new("library:other", "reader")], 1), "qa-owner", DateTimeOffset.UtcNow);
        var (_, elevated) = store.Issue(new("qa-contributor", [new("library:qa", "contributor")], 1), "qa-owner", DateTimeOffset.UtcNow);
        var policy = Path.Combine(qa, "policy.json");
        await File.WriteAllTextAsync(policy, JsonSerializer.Serialize(new { version = "access-policy/1", grants = new[] { new { principal = WindowsIdentity.GetCurrent().User!.Value, role = "administrator", space = "*" } } }));
        using var reservation = new TcpListener(IPAddress.Loopback, 0); reservation.Start(); var port = ((IPEndPoint)reservation.LocalEndpoint).Port; reservation.Stop();
        var options = new ReaderHttpsOptions("mcp-reader-https/1", "127.0.0.1", "127.0.0.1", port, state, "qa", credentials, policy, "unused-memory-test-only", "UNUSED_TEST");
        var config = Path.Combine(qa, "reader.json"); await File.WriteAllTextAsync(config, JsonSerializer.Serialize(options, ReadOnlyHttpsHost.Json));
        var prepared = JsonSerializer.SerializeToElement(ReadOnlyHttpsHost.IssueReader(config, "qa-prepared"));
        var preparedId = prepared.GetProperty("Id").GetString()!;
        check("local-provisioning-is-fixed-reader-scope", store.List(DateTimeOffset.UtcNow).Single(c => c.Id == preparedId).Grants is [{ Space: "library:qa", Role: AccessRole.Reader }]);
        check("local-provisioning-stores-no-plaintext", !File.ReadAllText(Path.Combine(credentials, "service-credentials.json")).Contains(prepared.GetProperty("token").GetString()!, StringComparison.Ordinal));
        check("local-revocation-is-scoped-and-preserves-other-reader", ReadOnlyHttpsHost.RevokeReader(config, preparedId).State == "Revoked"
            && store.Resolve(token, DateTimeOffset.UtcNow) is not null);
        var before = Hashes(state);
        await using var app = ReadOnlyHttpsHost.Build(options, certificate); await app.StartAsync();
        try
        {
            var origin = "https://127.0.0.1:" + port + "/";
            Environment.SetEnvironmentVariable("RAG_MCP_RECEIVER_TEST", token);
            using var client = ReadOnlyRagWebAdapter.FromArguments(["--scope", "personal-local", "--rag-web", origin, "--token-env", "RAG_MCP_RECEIVER_TEST", "--trust-ca", publicCa, "--trust-ca-sha256", caSha]);
            LocalToolResult Ask() => client.Call("rag_search_library", JsonSerializer.SerializeToElement(new { query = "Jade" }), default);
            var result = Ask(); var data = JsonSerializer.SerializeToElement(result.StructuredContent).GetProperty("data");
            check("actual-receiver-search-has-verified-original-citation", !result.IsError && data.GetProperty("citations").GetArrayLength() == 1
                && data.GetProperty("citations")[0].GetProperty("text").GetString()!.Contains("30 unidades", StringComparison.Ordinal)
                && data.GetProperty("citations")[0].GetProperty("originalSha256").GetString() == Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(source, "jade.md")))));
            check("actual-receiver-does-not-write-library", before.SequenceEqual(Hashes(state)));
            SocketsHttpHandler Trusted() => new() { UseProxy = false, AllowAutoRedirect = false, SslOptions = new() { CertificateChainPolicy = new X509ChainPolicy
                { TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { X509CertificateLoader.LoadCertificateFromFile(publicCa) }, RevocationMode = X509RevocationMode.NoCheck } } };
            using var http = new HttpClient(Trusted());
            foreach (var route in new[] { "/", "/api/search", "/api/admin/service-credentials", "/api/evidence/x/y/original" })
                check("receiver-rejects-anonymous-" + route, (int)(await http.GetAsync(origin.TrimEnd('/') + route)).StatusCode == 401);
            http.DefaultRequestHeaders.Authorization = new("Bearer", token);
            check("receiver-has-no-remote-administration", (int)(await http.GetAsync(origin + "api/admin/service-credentials")).StatusCode == 403);
            http.DefaultRequestHeaders.Authorization = new("Bearer", foreign);
            check("receiver-rejects-foreign-library-credential", (int)(await http.PostAsJsonAsync(origin + "api/search", new { query = "Jade", mode = "lexical" })).StatusCode == 403);
            http.DefaultRequestHeaders.Authorization = new("Bearer", elevated);
            check("receiver-accepts-reader-only-not-contributor", (int)(await http.PostAsJsonAsync(origin + "api/search", new { query = "Jade", mode = "lexical" })).StatusCode == 403);
            var doc = workspace.GetDocumentLibraryAdministration("qa")!.Documents.Single().Document;
            workspace.SetPublishedDocumentReadAudiences("qa", sync.Library.PublishedId!, doc.ResourceId, [], ["restricted"]);
            var hidden = JsonSerializer.SerializeToElement(Ask().StructuredContent).GetProperty("data");
            check("receiver-applies-existing-document-audiences", hidden.GetProperty("citations").GetArrayLength() == 0 && !hidden.ToString().Contains("30 unidades", StringComparison.Ordinal));
            workspace.SetPublishedDocumentReadAudiences("qa", sync.Library.PublishedId!, doc.ResourceId, ["restricted"], []);
            workspace.SetDocumentLibraryAccess("qa", "jade.md", false);
            hidden = JsonSerializer.SerializeToElement(Ask().StructuredContent).GetProperty("data");
            check("receiver-rechecks-live-source-revocation", hidden.GetProperty("citations").GetArrayLength() == 0 && !hidden.ToString().Contains("jade.md", StringComparison.Ordinal));
            store.Revoke(identity.Id, DateTimeOffset.UtcNow);
            check("receiver-revokes-token-without-restart", JsonSerializer.SerializeToElement(Ask().StructuredContent).GetProperty("status").GetInt32() == 401);
            await File.WriteAllTextAsync(Path.Combine(qa, "result.json"), JsonSerializer.Serialize(new { origin, synthetic = true, realCoreLibrary = true,
                globalTrustChanged = false, stateOpenedReadOnly = true, listener = "loopback test only", clientMachine = "same Zephyrus; not ProArt", servicePid = Environment.ProcessId }));
        }
        finally { Environment.SetEnvironmentVariable("RAG_MCP_RECEIVER_TEST", null); await app.StopAsync(); }
        if (serverExecutable is not null && clientExecutable is not null)
        {
            workspace.SetDocumentLibraryAccess("qa", "jade.md", true);
            await GatewayProcessChecks.Run(options, certificate, publicCa, caSha, serverExecutable, clientExecutable, qa, check);
        }
    }
    private static string[] Hashes(string state) => Directory.EnumerateFiles(state, "*", SearchOption.AllDirectories)
        .Select(p => Path.GetRelativePath(state, p) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))).Order(StringComparer.Ordinal).ToArray();
    private sealed class SyntheticEmbeddings : IDocumentEmbeddings
    {
        public DocumentVectorSpace Space => new("synthetic-mcp", Wire.Hash("synthetic-mcp-v1"), 2);
        public Task<List<double[]>> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => Task.FromResult(texts.Select(_ => new double[] { 1, 0 }).ToList());
        public Task<List<double[]>> EmbedQueriesAsync(IReadOnlyList<string> texts, CancellationToken cancellation) => throw new InvalidOperationException("Lexical receiver must not embed queries.");
        public void Dispose() { }
    }
}
