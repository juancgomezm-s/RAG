using System.Net;
using System.Diagnostics;
using System.Net.Security;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Rag.Mcp.LocalReadOnly;
using Rag.Web;

if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The actual Windows identity middleware check requires Windows.");
await RunAsync(args);

[SupportedOSPlatform("windows")]
static async Task RunAsync(string[] args)
{
    var evidence = Path.GetFullPath(args[0]);
    if (Directory.Exists(evidence)) throw new ArgumentException("Use a new synthetic evidence directory.");
    Directory.CreateDirectory(evidence);
    var checks = new List<object>();
    void Check(string name, bool pass)
    {
        checks.Add(new { name, pass }); File.WriteAllText(Path.Combine(evidence, "checks.json"), JsonSerializer.Serialize(checks));
        if (!pass) throw new InvalidOperationException(name); Console.WriteLine("PASS " + name);
    }
    foreach (var origin in new[] { "https://rag.example.test:5443", "https://127.0.0.1:5443", "http://127.0.0.1:5184" })
        Check("valid-configured-origin-" + new Uri(origin).Scheme + "-" + new Uri(origin).Host, ReadOnlyRagWebAdapter.ValidateOrigin(origin).IsAbsoluteUri);
    foreach (var origin in new[] { "http://192.0.2.1", "http://localhost", "https://user:password@example.test", "https://example.test/api", "https://example.test/?q=1", "https://example.test/#private", "file:///c:/x" })
    {
        bool rejected = false; try { ReadOnlyRagWebAdapter.ValidateOrigin(origin); } catch (ArgumentException) { rejected = true; }
        Check("reject-origin-" + checks.Count, rejected);
    }
    using var caKey = RSA.Create(2048);
    var caRequest = new CertificateRequest("CN=RAG synthetic test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
    caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
    using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
    using var key = RSA.Create(2048);
    var request = new CertificateRequest("CN=RAG synthetic test server", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder(); san.AddIpAddress(IPAddress.Loopback); request.CertificateExtensions.Add(san.Build());
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
    request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, true));
    using var issued = request.Create(ca, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(30), RandomNumberGenerator.GetBytes(16));
    using var keyed = issued.CopyWithPrivateKey(key);
    // Windows Schannel requires a transient user key container. No trust-store installation or PersistKeySet;
    // disposing the imported certificate releases the test key. The CA key never leaves this process.
    using var certificate = X509CertificateLoader.LoadPkcs12(keyed.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.UserKeySet);
    var policyFile = Path.Combine(evidence, "access-policy.json");
    File.WriteAllText(policyFile, JsonSerializer.Serialize(new { version = "access-policy/1", grants = new[] { new { principal = WindowsIdentity.GetCurrent().User!.Value, role = "administrator", space = "*" } } }));
    var policy = AccessPolicy.Load(policyFile);
    var store = new ServiceCredentialStore(evidence);
    var (reader, token) = store.Issue(new("synthetic-reader", [new("library:synthetic", "reader")], 1), "synthetic-owner", DateTimeOffset.UtcNow);
    var (_, forbiddenToken) = store.Issue(new("synthetic-other", [new("library:other", "reader")], 1), "synthetic-owner", DateTimeOffset.UtcNow);
    var builder = WebApplication.CreateSlimBuilder(); builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, 0, o => o.UseHttps(certificate)); k.Listen(IPAddress.Loopback, 0); });
    await using var app = builder.Build();
    WindowsIdentityAccess.UseWindowsIdentity(app, policy, "library:synthetic");
    WindowsIdentityAccess.MapServiceCredentials(app, store);
    var searches = 0; var redirects = 0; var captured = 0; var redirect = false;
    app.MapGet("/api/operations/catalog", () => Results.Ok(new { operations = new[] { new { id = "synthetic.read" } }, synthetic = true }));
    app.MapPost("/api/search", (HttpContext context) =>
    {
        searches++;
        if (redirect) { redirects++; return Results.Redirect("/capture"); }
        return Results.Ok(new { status = "Answered", synthetic = true, answer = "Synthetic item", citations = new[] { new { page = 2, version = "synthetic-v1" } } });
    });
    app.MapGet("/capture", () => { captured++; return Results.Ok(); });
    app.MapGet("/api/inference", () => Results.Ok(new { reserved = true }));
    await app.StartAsync();
    try
    {
        var addresses = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses;
        var origin = addresses.Single(s => s.StartsWith("https:", StringComparison.Ordinal));
        SocketsHttpHandler Trusted() => new()
        {
            UseProxy = false, AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions { CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { ca }, RevocationMode = X509RevocationMode.NoCheck } }
        }; // Only this in-process test trusts its ephemeral root. Production always uses OS trust; no callback or bypass.
        using var bridge = new ReadOnlyRagWebAdapter(new Uri(origin), token, Trusted());
        JsonElement Json(object value) => JsonSerializer.SerializeToElement(value);
        JsonElement Data(LocalToolResult result) => JsonSerializer.SerializeToElement(result.StructuredContent);
        var answer = bridge.Call("rag_search_library", Json(new { query = "synthetic" }), default);
        File.WriteAllText(Path.Combine(evidence, "first-read.json"), JsonSerializer.Serialize(answer.StructuredContent));
        if (answer.IsError)
        {
            using var diagnosis = new HttpClient(Trusted());
            try { using var response = await diagnosis.GetAsync(origin + "/api/operations/catalog"); File.WriteAllText(Path.Combine(evidence, "tls-diagnostic.json"), JsonSerializer.Serialize(new { status = (int)response.StatusCode })); }
            catch (HttpRequestException ex) { File.WriteAllText(Path.Combine(evidence, "tls-diagnostic.json"), JsonSerializer.Serialize(new { type = ex.GetType().Name, detail = ex.InnerException?.Message })); }
        }
        Check("tls-valid-name-chain-and-permitted-search", !answer.IsError && Data(answer).GetProperty("data").GetProperty("citations")[0].GetProperty("page").GetInt32() == 2);
        var publicRoot = Path.Combine(evidence, "synthetic-client-ca.cer");
        File.WriteAllBytes(publicRoot, ca.Export(X509ContentType.Cert));
        var rootSha = ca.GetCertHashString(HashAlgorithmName.SHA256);
        string[] Pinned(string endpoint, string? hash = null) => ["--scope", "personal-local", "--rag-web", endpoint,
            "--token-env", SetToken(token), "--trust-ca", publicRoot, "--trust-ca-sha256", hash ?? rootSha];
        using (var scoped = ReadOnlyRagWebAdapter.FromArguments(Pinned(origin)))
            Check("production-client-scoped-root-validates-real-https", !scoped.Call("rag_search_library", Json(new { query = "synthetic" }), default).IsError);
        using (var mismatch = ReadOnlyRagWebAdapter.FromArguments(Pinned(origin.Replace("127.0.0.1", "localhost"))))
            Check("production-scoped-trust-still-checks-server-name", mismatch.Call("rag_operations_catalog", Json(new { }), default).IsError);
        bool badPin = false; try { using var invalid = ReadOnlyRagWebAdapter.FromArguments(Pinned(origin, new string('0', 64))); } catch (ArgumentException) { badPin = true; }
        Check("changed-ca-file-or-pin-fails-closed", badPin);
        bool httpRoot = false; try { using var invalid = ReadOnlyRagWebAdapter.FromArguments(Pinned("http://127.0.0.1:1")); } catch (ArgumentException) { httpRoot = true; }
        Check("scoped-root-cannot-enable-non-tls", httpRoot);
        var privateFile = Path.Combine(evidence, "private-input-canary.pem");
        File.WriteAllText(privateFile, ca.ExportCertificatePem() + "\n-----BEGIN PRIVATE KEY-----\nSYNTHETIC CANARY ONLY\n-----END PRIVATE KEY-----");
        bool privateRejected = false; try { using var invalid = ReadOnlyRagWebAdapter.LoadPublicRoot(privateFile, rootSha); } catch (ArgumentException) { privateRejected = true; }
        Check("client-rejects-private-key-material", privateRejected);
        using (var expired = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddHours(-1)))
        {
            var expiredFile = Path.Combine(evidence, "expired-ca.cer"); File.WriteAllBytes(expiredFile, expired.Export(X509ContentType.Cert));
            bool rejected = false; try { using var invalid = ReadOnlyRagWebAdapter.LoadPublicRoot(expiredFile, expired.GetCertHashString(HashAlgorithmName.SHA256)); } catch (ArgumentException) { rejected = true; }
            Check("expired-public-root-is-rejected", rejected);
        }
        using (var foreignKey = RSA.Create(2048))
        {
            var foreignRequest = new CertificateRequest("CN=RAG unrelated synthetic CA", foreignKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            foreignRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
            using var foreign = foreignRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(30));
            var foreignFile = Path.Combine(evidence, "foreign-ca.cer"); File.WriteAllBytes(foreignFile, foreign.Export(X509ContentType.Cert));
            var foreignArgs = Pinned(origin); foreignArgs[7] = foreignFile; foreignArgs[9] = foreign.GetCertHashString(HashAlgorithmName.SHA256);
            using var wrongRoot = ReadOnlyRagWebAdapter.FromArguments(foreignArgs);
            Check("scoped-client-does-not-trust-another-chain", wrongRoot.Call("rag_operations_catalog", Json(new { }), default).IsError);
        }
        var exposure = new NetworkExposure { Address = IPAddress.Parse("192.0.2.10"), Port = 5443, PublicAuthority = "192.0.2.10:5443",
            AllowedClients = [IpRange.Parse("192.0.2.20/32")], Certificate = keyed };
        DefaultHttpContext Incoming(string remote, string scheme = "https", string authority = "192.0.2.10:5443")
        {
            var http = new DefaultHttpContext(); http.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            http.Request.Scheme = scheme; http.Request.Host = new HostString(authority); return http;
        }
        Check("synthetic-native-client-gate-allows-only-one-address", exposure.Admit(Incoming("192.0.2.20"), "127.0.0.1:5184") is null
            && exposure.Admit(Incoming("192.0.2.21"), "127.0.0.1:5184") == "client");
        Check("synthetic-native-client-gate-rejects-http-and-other-host", exposure.Admit(Incoming("192.0.2.20", "http"), "127.0.0.1:5184") == "https"
            && exposure.Admit(Incoming("192.0.2.20", authority: "other.example.test"), "127.0.0.1:5184") == "host");
        using (var untrusted = ReadOnlyRagWebAdapter.FromArguments(["--scope", "personal-local", "--rag-web", origin, "--token-env", SetToken(token)]))
            Check("production-rejects-untrusted-root", untrusted.Call("rag_operations_catalog", Json(new { }), default).IsError);
        using (var wrongName = new ReadOnlyRagWebAdapter(new Uri(origin.Replace("127.0.0.1", "localhost")), token, Trusted()))
            Check("tls-rejects-hostname-mismatch", wrongName.Call("rag_operations_catalog", Json(new { }), default).IsError);
        using (var anonymous = new HttpClient(Trusted()))
            Check("actual-middleware-rejects-anonymous", (int)(await anonymous.GetAsync(origin + "/api/operations/catalog")).StatusCode == 401);
        using (var other = new ReadOnlyRagWebAdapter(new Uri(origin), forbiddenToken, Trusted()))
            Check("actual-middleware-rejects-wrong-space", Data(other.Call("rag_search_library", Json(new { query = "synthetic" }), default)).GetProperty("status").GetInt32() == 403);
        using (var direct = new HttpClient(Trusted()))
        {
            direct.DefaultRequestHeaders.Authorization = new("Bearer", token);
            Check("reader-cannot-administer", (int)(await direct.GetAsync(origin + "/api/inference")).StatusCode == 403);
        }
        var count = searches;
        Check("no-admin-or-arbitrary-url-tool", bridge.Call("rag_admin", Json(new { }), default).IsError && bridge.Call("rag_search_library", Json(new { query = "synthetic", url = "https://example.test" }), default).IsError && searches == count);
        redirect = true;
        var redirected = bridge.Call("rag_search_library", Json(new { query = "synthetic" }), default);
        Check("redirect-is-not-followed-and-token-not-forwarded", redirected.IsError && Data(redirected).GetProperty("status").GetInt32() == 302 && redirects == 1 && captured == 0);
        redirect = false;
        string Frame(int id, string method, object parameters) => JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters });
        async Task<JsonElement[]> RunProtocol(bool legacy, params string[] frames)
        {
            using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join('\n', frames) + "\n")); using var output = new MemoryStream(); var log = new StringWriter();
            await new McpProtocolServer(bridge, legacy).RunAsync(input, output, log);
            var text = Encoding.UTF8.GetString(output.ToArray());
            Check((legacy ? "legacy" : "stateless") + "-no-secret-in-protocol-or-log", !text.Contains(token, StringComparison.Ordinal) && !log.ToString().Contains(token, StringComparison.Ordinal));
            return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonDocument.Parse(s).RootElement.Clone()).ToArray();
        }
        var legacy = await RunProtocol(true,
            Frame(1, "initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "rag-dotnet-stdio-regression-client", version = "1.0" } }),
            "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", Frame(2, "tools/list", new { }),
            Frame(3, "tools/call", new { name = "rag_search_library", arguments = new { query = "synthetic" } }));
        Check("legacy-initialize-tools-list-and-permitted-query", legacy.Length == 3 && legacy[0].GetProperty("result").GetProperty("protocolVersion").GetString() == "2025-11-25" && legacy[1].GetProperty("result").GetProperty("tools").GetArrayLength() == 4 && !legacy[2].GetProperty("result").GetProperty("isError").GetBoolean());
        var premature = await RunProtocol(true, Frame(4, "tools/list", new { }));
        Check("legacy-requires-initialization", premature[0].TryGetProperty("error", out _));
        var meta = new Dictionary<string, object> { ["io.modelcontextprotocol/protocolVersion"] = McpProtocolServer.ProtocolVersion, ["io.modelcontextprotocol/clientCapabilities"] = new { } };
        var stateless = await RunProtocol(false, Frame(5, "server/discover", new { _meta = meta }), Frame(6, "tools/list", new { _meta = meta }));
        Check("existing-stateless-contract-preserved", stateless.Length == 2 && stateless.All(s => s.TryGetProperty("result", out _)));
        if (args.Length >= 2)
        {
            var childInfo = new ProcessStartInfo(Path.GetFullPath(args[1])) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            childInfo.Environment.Clear();
            foreach (var name in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP" }) childInfo.Environment[name] = Environment.GetEnvironmentVariable(name);
            childInfo.Environment["RAG_MCP_SYNTHETIC_TEST_TOKEN"] = token;
            foreach (var argument in new[] { "--scope", "personal-local", "--rag-web", origin, "--token-env", "RAG_MCP_SYNTHETIC_TEST_TOKEN", "--trust-ca", publicRoot, "--trust-ca-sha256", rootSha, "--protocol", "2025-11-25" }) childInfo.ArgumentList.Add(argument);
            using var child = Process.Start(childInfo)!;
            try
            {
                var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
                await child.StandardInput.WriteLineAsync(Frame(1, "initialize", new { protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "rag-dotnet-process-stdio-client", version = "1.0" } }));
                await child.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                await child.StandardInput.WriteLineAsync(Frame(2, "tools/list", new { }));
                await child.StandardInput.WriteLineAsync(Frame(3, "tools/call", new { name = "rag_search_library", arguments = new { query = "synthetic" } }));
                child.StandardInput.Close();
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); await child.WaitForExitAsync(deadline.Token);
                var output = await stdout; var error = await stderr;
                var replies = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => JsonDocument.Parse(s).RootElement.Clone()).ToArray();
                Check("published-executable-real-stdio-initialize-list-and-query", child.ExitCode == 0 && replies.Length == 3 && replies[1].GetProperty("result").GetProperty("tools").GetArrayLength() == 4 && !replies[2].GetProperty("result").GetProperty("isError").GetBoolean());
                Check("published-executable-no-token-on-output", !output.Contains(token, StringComparison.Ordinal) && !error.Contains(token, StringComparison.Ordinal));
                File.WriteAllText(Path.Combine(evidence, "stdio-process.json"), JsonSerializer.Serialize(new { executable = childInfo.FileName, sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(childInfo.FileName))), pid = child.Id, exited = child.HasExited, exitCode = child.ExitCode, transport = "STDIO packaged child -> real HTTPS + scoped public CA + service credential; loopback QA, no global trust" }));
            }
            finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); } }
        }
        store.Revoke(reader.Id, DateTimeOffset.UtcNow);
        Check("revocation-enforced-on-next-read", Data(bridge.Call("rag_search_library", Json(new { query = "synthetic" }), default)).GetProperty("status").GetInt32() == 401);
        Check("credential-store-does-not-contain-plaintext", !File.ReadAllText(Path.Combine(evidence, "service-credentials.json")).Contains(token, StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(evidence, "result.json"), JsonSerializer.Serialize(new { passed = checks.Count, failed = 0, origin, client = "rag-dotnet-stdio-regression-client", actualWindowsAccessMiddleware = true, tls = "production scoped-CA argument path and packaged executable; no system trust changed", secondMachine = false }));
    }
    finally { Environment.SetEnvironmentVariable("RAG_MCP_SYNTHETIC_TEST_TOKEN", null); await app.StopAsync(); }
    await GatewayChecks.Run(evidence, keyed, Path.Combine(evidence, "synthetic-client-ca.cer"), ca.GetCertHashString(HashAlgorithmName.SHA256), Check, args.Length >= 3 ? args[2] : null, args.Length >= 2 ? args[1] : null);
    File.WriteAllText(Path.Combine(evidence, "complete-result.json"), JsonSerializer.Serialize(new { passed = checks.Count, failed = 0, secondMachine = false, receiver = "real Core read-only library; synthetic documents", globalTrustChanged = false }));
}

static string SetToken(string token) { Environment.SetEnvironmentVariable("RAG_MCP_SYNTHETIC_TEST_TOKEN", token); return "RAG_MCP_SYNTHETIC_TEST_TOKEN"; }
