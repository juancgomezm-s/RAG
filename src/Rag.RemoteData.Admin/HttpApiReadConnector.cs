using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

internal sealed class HttpApiReadConnector : IRemoteDataConnector, IRemoteCatalogFingerprint, IDisposable
{
    private readonly HttpApiSourceBinding _binding;
    private readonly string _document;
    private readonly Dictionary<string, HttpApiReadOperation> _operations;
    private readonly HttpClient _client;
    public string ProviderId => "http-" + _binding.Id;
    internal AuthorizedDestination Destination => new(_binding.Uri.IdnHost, _binding.Uri.Port, _binding.Id);
    internal HttpApiReadConnector(HttpApiSourceBinding binding, string document, List<HttpApiReadOperation> operations, HttpMessageHandler? handler = null)
    {
        binding.Validate(); _binding = binding; _document = document;
        foreach (var op in operations)
            OpenApiReadContract.Require(OpenApiReadContract.ValidPath(op.Path) && binding.Allows(op.Path) && op.Id == "read." + OpenApiReadContract.Hash(op.Path)[..24] && op.Parameters.Count <= 8 && op.Fields.Count is > 0 and <= 16, "Definición HTTP no admitida.");
        _operations = operations.ToDictionary(x => x.Id, StringComparer.Ordinal);
        _client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false, AutomaticDecompression = DecompressionMethods.None }) { Timeout = Timeout.InfiniteTimeSpan };
    }
    public string GetQueryFingerprint(string queryId) => OpenApiReadContract.Hash(new { binding = _binding.Fingerprint, document = _document, operation = Operation(queryId) });
    private HttpApiReadOperation Operation(string id) => _operations.GetValueOrDefault(id) ?? throw Error(RemoteErrorCode.QueryNotAllowed);
    public ValueTask<IRemoteDataSession> OpenSessionAsync(RemoteSessionOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (options.Destination != Destination || !options.Tls.IsAcceptable || options.Tls.ExpectedServerName != _binding.Uri.Host) throw Error(RemoteErrorCode.DestinationNotAllowed);
        return ValueTask.FromResult<IRemoteDataSession>(new Session(this));
    }
    internal static IReadOnlyDictionary<string, object?> Parameters(HttpApiReadOperation op, IReadOnlyDictionary<string, JsonElement> parameters)
    {
        if (parameters.Count != op.Parameters.Count || op.Parameters.Any(x => !parameters.ContainsKey(x.Name))) throw Error(RemoteErrorCode.InvalidParameters);
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in op.Parameters)
        {
            var v = parameters[p.Name]; object value = p.Kind switch
            {
                ParameterKind.Text when v.ValueKind == JsonValueKind.String && v.GetString() is { } s && s.Length <= p.MaxLength && !s.Any(char.IsControl) => s,
                ParameterKind.Integer when v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && (p.Minimum is null || n >= p.Minimum) && (p.Maximum is null || n <= p.Maximum) => n,
                ParameterKind.Boolean when v.ValueKind is JsonValueKind.True or JsonValueKind.False => v.GetBoolean(),
                _ => throw Error(RemoteErrorCode.InvalidParameters)
            };
            if (p.Location == "path" && !Regex.IsMatch(Convert.ToString(value, CultureInfo.InvariantCulture)!, "^[A-Za-z0-9][A-Za-z0-9._-]{0,127}$", RegexOptions.CultureInvariant)) throw Error(RemoteErrorCode.InvalidParameters);
            result.Add(p.Name, value);
        }
        return result;
    }
    private sealed class Session(HttpApiReadConnector owner) : IRemoteDataSession
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public async ValueTask<RemoteQueryResult> ExecuteAsync(string queryId, IReadOnlyDictionary<string, object?> parameters, int maxRows, int maxBytes, CancellationToken ct)
        {
            var op = owner.Operation(queryId);
            // Revalidate direct dispatcher callers too, before constructing a URI.
            var input = parameters.ToDictionary(x => x.Key, x => JsonSerializer.SerializeToElement(x.Value));
            _ = Parameters(op, input);
            var path = op.Path;
            static string Text(object? x) => x is bool b ? b ? "true" : "false" : Convert.ToString(x, CultureInfo.InvariantCulture)!;
            foreach (var p in op.Parameters.Where(p => p.Location == "path")) path = path.Replace("{" + p.Name + "}", Uri.EscapeDataString(Text(parameters[p.Name])), StringComparison.Ordinal);
            var uri = new Uri(owner._binding.Uri, path.TrimStart('/'));
            var query = string.Join('&', op.Parameters.Where(x => x.Location == "query").Select(x => Uri.EscapeDataString(x.Name) + "=" + Uri.EscapeDataString(Text(parameters[x.Name]))));
            if (query.Length > 0) uri = new UriBuilder(uri) { Query = query }.Uri;
            if (uri.Scheme != owner._binding.Uri.Scheme || uri.Host != owner._binding.Uri.Host || uri.Port != owner._binding.Uri.Port || !uri.AbsolutePath.StartsWith(owner._binding.Uri.AbsolutePath, StringComparison.Ordinal)) throw Error(RemoteErrorCode.DestinationNotAllowed);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri); request.Headers.Accept.ParseAdd("application/json");
            using var reply = await owner._client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) throw Error(RemoteErrorCode.PermissionDenied);
            if (reply.StatusCode != HttpStatusCode.OK || reply.Content.Headers.ContentType?.MediaType != "application/json" || reply.Content.Headers.ContentEncoding.Count != 0) throw Error(RemoteErrorCode.ProviderFailure);
            if (reply.Content.Headers.ContentLength > maxBytes) throw Error(RemoteErrorCode.LimitExceeded);
            await using var stream = await reply.Content.ReadAsStreamAsync(ct); using var output = new MemoryStream(); var buffer = new byte[4096]; int n;
            while ((n = await stream.ReadAsync(buffer, ct)) > 0) { if (output.Length + n > maxBytes) throw Error(RemoteErrorCode.LimitExceeded); output.Write(buffer, 0, n); }
            var bytes = output.ToArray(); using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 }); OpenApiReadContract.CheckJson(doc.RootElement, false);
            var root = doc.RootElement; var rows = new List<RemoteRow>();
            if (op.Array) { if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() > maxRows) throw Error(RemoteErrorCode.LimitExceeded); foreach (var row in root.EnumerateArray()) rows.Add(Row(op, row)); }
            else rows.Add(Row(op, root));
            return new(rows, bytes.Length) { Provenance = new(owner._binding.Id, owner._document, Convert.ToHexStringLower(SHA256.HashData(bytes)), false) };
        }
        private static RemoteRow Row(HttpApiReadOperation op, JsonElement row)
        {
            if (row.ValueKind != JsonValueKind.Object || row.EnumerateObject().Any(p => op.Fields.All(f => f.Name != p.Name)) || op.Fields.Any(f => f.Required && !row.TryGetProperty(f.Name, out _))) throw Error(RemoteErrorCode.ProviderFailure);
            var values = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var field in op.Fields)
            {
                if (!row.TryGetProperty(field.Name, out var v)) continue;
                object? value;
                if (v.ValueKind == JsonValueKind.Null && field.Nullable) value = null;
                else value = field.Type switch
                {
                    "string" when v.ValueKind == JsonValueKind.String && v.GetString()!.Length <= field.MaxLength => v.GetString(),
                    "integer" when v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var number) => number,
                    "number" when v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var number) => number,
                    "boolean" when v.ValueKind is JsonValueKind.True or JsonValueKind.False => v.GetBoolean(),
                    _ => throw Error(RemoteErrorCode.ProviderFailure)
                };
                values.Add(field.Name, value);
            }
            return new(values);
        }
    }
    private static RemoteDataException Error(RemoteErrorCode code) => new(code, "La lectura HTTP no cumple el contrato aprobado.");
    public void Dispose() => _client.Dispose();
}
