using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Rag.Mcp.HttpsReadOnly;
using Rag.Web;

[SupportedOSPlatform("windows")]
internal static class GatewayProcessChecks
{
    internal static async Task Run(ReaderHttpsOptions options, X509Certificate2 certificate, string publicCa, string caSha,
        string serverExecutable, string clientExecutable, string qa, Action<string, bool> check)
    {
        var pfx = Path.Combine(Path.GetTempPath(), "rag-mcp-test-leaf-" + Guid.NewGuid().ToString("N") + ".pfx");
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using (var privateFile = new FileStream(pfx, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await privateFile.WriteAsync(certificate.Export(X509ContentType.Pfx, password));
        var config = Path.Combine(qa, "process-reader.json");
        var o = options with { Certificate = pfx, CertificatePasswordEnvironment = "RAG_TEST_PFX_PASSWORD" };
        await File.WriteAllTextAsync(config, JsonSerializer.Serialize(o, ReadOnlyHttpsHost.Json));
        var store = new ServiceCredentialStore(o.CredentialDirectory);
        var (identity, token) = store.Issue(new("qa-process-reader", [new("library:qa", "reader")], 1), "synthetic-test", DateTimeOffset.UtcNow);
        ProcessStartInfo Info(string exe)
        {
            var info = new ProcessStartInfo(Path.GetFullPath(exe)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            info.Environment.Clear();
            foreach (var key in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "USERPROFILE", "LOCALAPPDATA", "APPDATA" }) info.Environment[key] = Environment.GetEnvironmentVariable(key);
            return info;
        }
        var hostInfo = Info(serverExecutable); hostInfo.ArgumentList.Add("--config"); hostInfo.ArgumentList.Add(config);
        hostInfo.Environment[o.CertificatePasswordEnvironment] = password;
        using var host = Process.Start(hostInfo)!;
        var hostOutput = host.StandardOutput.ReadToEndAsync(); var hostError = host.StandardError.ReadToEndAsync();
        try
        {
            var origin = "https://127.0.0.1:" + o.Port;
            using var root = X509CertificateLoader.LoadCertificateFromFile(publicCa);
            using var transport = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromSeconds(1), AllowAutoRedirect = false,
                SslOptions = new() { CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { root }, RevocationMode = X509RevocationMode.NoCheck } } };
            using var http = new HttpClient(transport) { Timeout = TimeSpan.FromSeconds(2) };
            bool ready = false; int? lastStatus = null; var startup = Stopwatch.StartNew();
            for (var n = 0; n < 100 && startup.Elapsed < TimeSpan.FromSeconds(20) && !host.HasExited; n++)
            {
                try { using var response = await http.GetAsync(origin + "/"); lastStatus = (int)response.StatusCode; if (response.StatusCode == HttpStatusCode.Unauthorized) { ready = true; break; } }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) { } // Bounded connection timeout while the own child starts; not an authorization diagnosis.
                await Task.Delay(100);
            }
            await File.WriteAllTextAsync(Path.Combine(qa, "packaged-startup.json"), JsonSerializer.Serialize(new { ready, lastStatus, milliseconds = startup.ElapsedMilliseconds,
                serverPid = host.Id, exited = host.HasExited, exitCode = host.HasExited ? host.ExitCode : (int?)null }));
            check("packaged-receiver-config-pfx-tls-and-anonymous-rejection", ready);
            var clientInfo = Info(clientExecutable); clientInfo.Environment["RAG_TEST_CLIENT_TOKEN"] = token;
            foreach (var arg in new[] { "--scope", "personal-local", "--rag-web", origin, "--token-env", "RAG_TEST_CLIENT_TOKEN", "--trust-ca", publicCa, "--trust-ca-sha256", caSha, "--protocol", "2025-11-25" }) clientInfo.ArgumentList.Add(arg);
            using var client = Process.Start(clientInfo)!;
            try
            {
                var output = client.StandardOutput.ReadToEndAsync(); var error = client.StandardError.ReadToEndAsync();
                await client.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\",\"capabilities\":{},\"clientInfo\":{\"name\":\"isolated-packaged-client\",\"version\":\"1\"}}}");
                await client.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                await client.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\",\"params\":{}}");
                await client.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"rag_search_library\",\"arguments\":{\"query\":\"Jade\"}}}");
                client.StandardInput.Close(); using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30)); await client.WaitForExitAsync(limit.Token);
                var text = await output; var diagnostics = await error;
                var frames = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToArray();
                var result = frames[2].GetProperty("result");
                check("both-packaged-processes-query-real-core-citation", client.ExitCode == 0 && frames.Length == 3
                    && frames[1].GetProperty("result").GetProperty("tools").GetArrayLength() == 4 && !result.GetProperty("isError").GetBoolean()
                    && result.GetProperty("structuredContent").GetProperty("data").GetProperty("citations")[0].GetProperty("text").GetString()!.Contains("30 unidades", StringComparison.Ordinal));
                check("packaged-process-channel-has-no-secrets", !text.Contains(token, StringComparison.Ordinal) && !diagnostics.Contains(token, StringComparison.Ordinal) && !diagnostics.Contains(password, StringComparison.Ordinal));
                await File.WriteAllTextAsync(Path.Combine(qa, "packaged-processes.json"), JsonSerializer.Serialize(new { serverPid = host.Id, clientPid = client.Id,
                    clientExited = client.HasExited, serverExecutable = hostInfo.FileName, clientExecutable = clientInfo.FileName,
                    serverDllSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(hostInfo.FileName)!, "Rag.Mcp.HttpsReadOnly.dll")))),
                    clientDllSha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(clientInfo.FileName)!, "Rag.Mcp.LocalReadOnly.dll")))),
                    transport = "STDIO -> HTTPS -> actual read-only Core library; both processes on Zephyrus", secondMachine = false }));
            }
            finally { if (!client.HasExited) { client.Kill(true); await client.WaitForExitAsync(); } }
            await host.StandardInput.WriteLineAsync("stop"); host.StandardInput.Close();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await host.WaitForExitAsync(stop.Token);
            check("packaged-receiver-stops-gracefully", host.ExitCode == 0 && !(await hostOutput).Contains(token, StringComparison.Ordinal)
                && !(await hostError).Contains(password, StringComparison.Ordinal));
        }
        finally
        {
            if (!host.HasExited) { host.Kill(true); await host.WaitForExitAsync(); }
            store.Revoke(identity.Id, DateTimeOffset.UtcNow);
            File.Delete(pfx); // Only the exact newly created encrypted test PFX, outside synced folders.
        }
    }
}
