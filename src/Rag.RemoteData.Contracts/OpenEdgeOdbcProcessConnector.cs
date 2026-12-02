using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Rag.RemoteData.Contracts;

/// <summary>Server-owned configuration. No SQL, destination, credential or executable comes from a query request.</summary>
public sealed record OpenEdgeOdbcOptions(string HelperScript, string HelperSha256, string TrustStore,
    AuthorizedDestination Destination, string ExpectedServerName);

public sealed record OpenEdgeOdbcCredential(string UserName, string Password)
{
    public override string ToString() => "[ODBC credential]";
}

/// <summary>One bounded x86 Windows PowerShell child per read; no listener, DSN or x86 .NET runtime install.</summary>
public sealed class OpenEdgeOdbcProcessConnector : IRemoteDataConnector, IRemoteCatalogFingerprint
{
    private readonly OpenEdgeOdbcOptions _options;
    private readonly IReadOnlyDictionary<string, AdoNetCommandDefinition> _catalog;
    private readonly AdoNetRemoteDataConnector _fingerprints;
    private readonly string[] _credentialEnvironmentVariables;
    public string ProviderId { get; }

    public OpenEdgeOdbcProcessConnector(string providerId, OpenEdgeOdbcOptions options,
        IEnumerable<AdoNetCommandDefinition> catalog, IEnumerable<string> credentialEnvironmentVariables)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The installed Windows x86 ODBC driver is required.");
        ArgumentNullException.ThrowIfNull(credentialEnvironmentVariables);
        _credentialEnvironmentVariables = credentialEnvironmentVariables.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_credentialEnvironmentVariables.Length is < 1 or > 32
            || _credentialEnvironmentVariables.Any(x => string.IsNullOrWhiteSpace(x) || x.Length > 128
                || !x.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new ArgumentException("Explicit credential environment references must be excluded from the child.");
        _options = options;
        var items = catalog.ToArray();
        // This is an intentionally small read-only subset, not an SQL sanitizer or arbitrary SQL service.
        if (items.Length == 0 || items.Any(x => !IsReadCommand(x.CommandText)))
            throw new ArgumentException("Only single, server-owned SELECT statements without comments are supported.");
        _fingerprints = new(providerId, (_, _) => throw new NotSupportedException(), items);
        _catalog = items.ToDictionary(x => x.QueryId, x => x with { Parameters = Array.AsReadOnly(x.Parameters.ToArray()) }, StringComparer.Ordinal);
        ProviderId = providerId;
        ValidateHelper();
        if (!File.Exists(options.TrustStore) || string.IsNullOrWhiteSpace(options.ExpectedServerName))
            throw new ArgumentException("An explicit trust store and certificate name are required.");
    }

    private static bool IsReadCommand(string sql) => sql.TrimStart().StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)
        && !sql.Contains(';') && !sql.Contains("--", StringComparison.Ordinal) && !sql.Contains("/*", StringComparison.Ordinal)
        && !System.Text.RegularExpressions.Regex.IsMatch(sql, @"\b(INTO|UPDATE|DELETE|INSERT|CREATE|DROP|ALTER|GRANT|REVOKE|EXEC|CALL)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public string GetQueryFingerprint(string queryId) => _fingerprints.GetQueryFingerprint(queryId);

    public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.Destination != _options.Destination || !options.Tls.IsAcceptable
            || options.Tls.ExpectedServerName != _options.ExpectedServerName
            || options.CredentialHandle is not OpenEdgeOdbcCredential)
            throw new RemoteDataException(RemoteErrorCode.InvalidProfile, "The ODBC binding is not authorized.");
        return ValueTask.FromResult<IRemoteDataSession>(new Session(this, options));
    }

    private void ValidateHelper()
    {
        if (_options.HelperSha256.Length != 64 || !File.Exists(_options.HelperScript)
            || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_options.HelperScript))),
                _options.HelperSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The installed ODBC helper does not match its approved hash.");
    }

    private sealed class Session(OpenEdgeOdbcProcessConnector owner, RemoteSessionOptions options) : IRemoteDataSession
    {
        private bool _disposed;
        public async ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters,
            int maxRows, int maxBytes, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!owner._catalog.TryGetValue(queryId, out var command))
                throw new RemoteDataException(RemoteErrorCode.QueryNotAllowed, "Unknown approved query.");
            if (maxRows is < 1 or > 10000 || maxBytes is < 2 or > 16777216)
                throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "Invalid result budget.");
            var query = new AuthorizedQuery(queryId, RemoteOperation.DataRead, command.Parameters, maxRows, maxBytes, options.Timeout, 1);
            RemoteDataDispatcher.ValidateParameters(query, parameters);
            owner.ValidateHelper();
            var credential = (OpenEdgeOdbcCredential)options.CredentialHandle;
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "SysWOW64", "WindowsPowerShell", "v1.0", "powershell.exe"))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-File", Path.GetFullPath(owner._options.HelperScript) })
                start.ArgumentList.Add(arg);
            // Keep the installed driver's ordinary environment, but never inherit the host credential bindings.
            // Match Windows variable names case-insensitively, independently of the dictionary implementation.
            foreach (var key in start.Environment.Keys.Where(key => owner._credentialEnvironmentVariables.Contains(key,
                StringComparer.OrdinalIgnoreCase)).ToArray())
                start.Environment.Remove(key);
            // Referenced credentials travel only through the anonymous stdin pipe, not inherited environment or arguments.
            var payload = JsonSerializer.Serialize(new
            {
                contract = "openedge-odbc-read/1", host = options.Destination.Host, port = options.Destination.Port,
                database = options.Destination.Database, serverName = options.Tls.ExpectedServerName,
                trustStore = Path.GetFullPath(owner._options.TrustStore), user = credential.UserName, password = credential.Password,
                sql = command.CommandText, parameters = command.Parameters.Select(x => new { name = x.Name, kind = x.Kind.ToString(), value = parameters[x.Name] }),
                maxRows, maxBytes, timeout = (int)Math.Ceiling(Math.Clamp(options.Timeout.TotalSeconds, 1, 60))
            });
            if (Encoding.UTF8.GetByteCount(payload) > 131072) throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "Request too large.");
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lifetime.CancelAfter(options.Timeout);
            using var process = Process.Start(start) ?? throw new InvalidOperationException("ODBC helper unavailable.");
            try
            {
                using var cancel = lifetime.Token.Register(() => { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } });
                var stdout = ReadBounded(process.StandardOutput, maxBytes * 6 + 8192, lifetime.Token);
                var stderr = ReadBounded(process.StandardError, 8192, lifetime.Token);
                await process.StandardInput.WriteAsync(payload.AsMemory(), lifetime.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                await Task.WhenAll(process.WaitForExitAsync(lifetime.Token), stdout, stderr).ConfigureAwait(false);
                var output = await stdout.ConfigureAwait(false);
                var errors = await stderr.ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0 || errors.Length != 0) throw Failed();
                using var document = JsonDocument.Parse(output);
                var root = document.RootElement;
                if (root.GetProperty("contract").GetString() != "openedge-odbc-read/1" || root.GetProperty("bits").GetInt32() != 32)
                    throw Failed();
                if (!root.GetProperty("ok").GetBoolean())
                {
                    var code = root.GetProperty("error").GetString();
                    throw new RemoteDataException(code switch { "PermissionDenied" => RemoteErrorCode.PermissionDenied,
                        "LimitExceeded" => RemoteErrorCode.LimitExceeded, "TimedOut" => RemoteErrorCode.TimedOut, _ => RemoteErrorCode.ProviderFailure }, "ODBC read rejected.");
                }
                var rows = root.GetProperty("rows").EnumerateArray().Select(row => new RemoteRow(row.EnumerateObject().ToDictionary(
                    x => x.Name, x => Value(x.Value), StringComparer.Ordinal))).ToArray();
                var bytes = JsonSerializer.SerializeToUtf8Bytes(rows.Select(x => x.Values)).Length;
                if (rows.Length > maxRows || bytes > maxBytes) throw new RemoteDataException(RemoteErrorCode.LimitExceeded, "Result budget exceeded.");
                return new(rows, bytes);
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        private static object? Value(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.Null => null, JsonValueKind.String => value.GetString(),
            JsonValueKind.True => true, JsonValueKind.False => false,
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.Number => value.GetDecimal(), _ => throw Failed()
        };
        private static RemoteDataException Failed() => new(RemoteErrorCode.ProviderFailure, "The ODBC read failed; no partial result was published.");
        private static async Task<string> ReadBounded(StreamReader reader, int limit, CancellationToken token)
        {
            var text = new StringBuilder(); var buffer = new char[4096]; int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
            {
                if (text.Length + count > limit) throw Failed();
                text.Append(buffer, 0, count);
            }
            return text.ToString();
        }
        public ValueTask DisposeAsync() { _disposed = true; return ValueTask.CompletedTask; }
    }
}
