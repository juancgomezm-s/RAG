using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.RemoteData.Contracts;

namespace Rag.RemoteData.Admin;

public sealed record HttpApiSourceBinding(string Id, string Label, string Origin, List<string> AllowedPathPrefixes, bool AllowLoopbackHttpFixture = false)
{
    internal Uri Uri => new(Origin, UriKind.Absolute);
    internal string Fingerprint => OpenApiReadContract.Hash(this);
    internal bool Allows(string path) => AllowedPathPrefixes.Any(p => p == "/" || path == p || path.StartsWith(p + "/", StringComparison.Ordinal));
    internal void Validate()
    {
        OpenApiReadContract.Require(OpenApiReadContract.Name(Id) && Label is { Length: > 0 and <= 80 } && !Label.Any(char.IsControl), "Origen HTTP no válido.");
        OpenApiReadContract.Require(System.Uri.TryCreate(Origin, UriKind.Absolute, out var u) && u.UserInfo == "" && u.Query == "" && u.Fragment == "" && u.AbsolutePath.EndsWith('/')
            && (u.AbsolutePath == "/" || OpenApiReadContract.ValidPath(u.AbsolutePath.TrimEnd('/')))
            && (u.Scheme == "https" || AllowLoopbackHttpFixture && Id.StartsWith("fixture-", StringComparison.Ordinal) && u.Scheme == "http" && u.Host == "127.0.0.1"), "Origen requiere HTTPS válido; HTTP sólo fixture explícito en 127.0.0.1.");
        OpenApiReadContract.Require(AllowedPathPrefixes is { Count: > 0 and <= 16 } && AllowedPathPrefixes.Distinct().Count() == AllowedPathPrefixes.Count && AllowedPathPrefixes.All(p => (p == "/" || OpenApiReadContract.ValidPath(p)) && !p.Contains('{')), "Prefijos de lectura no válidos.");
    }
}
public sealed record HttpApiHostConfiguration(List<HttpApiSourceBinding> Sources);
public sealed record HttpApiPreviewInput(string Document, long ExpectedRevision);
public sealed record HttpApiApprovalInput(string Document, long ExpectedRevision, string PlanToken, List<string> OperationIds, bool AcknowledgeReadOnly);
public sealed record HttpApiReadInput(long ExpectedRevision, string CatalogVersion, string OperationId, Dictionary<string, JsonElement> Parameters, string? ReviewToken = null);
public sealed record HttpApiPreview(string SourceId, long Revision, string DocumentSha256, string OpenApiVersion, string PlanToken, List<HttpApiReadOperation> Reads, List<HttpApiExcludedOperation> Excluded, string Notice);
public sealed record HttpApiCatalogState(string SourceId, long Revision, bool Enabled, string BindingFingerprint, string DocumentSha256, string CatalogVersion, string ApprovalToken, List<HttpApiReadOperation> Operations);
public sealed record HttpApiSourceView(string Id, string Label, string Origin, bool Fixture, long Revision, bool Enabled, bool BindingCurrent, string? DocumentSha256, string? CatalogVersion, List<HttpApiReadOperation> Operations);
public sealed record HttpApiReadResult(string SourceId, long Revision, string ContractSha256, string CatalogVersion, string Method, string Path, DateTimeOffset RetrievedUtc, string ResponseSha256, IReadOnlyList<RemoteRow> Rows, AuditEvent Audit, string Notice);
public sealed class HttpApiConflictException() : Exception("El contrato o la aprobación cambió; vuelva a revisar.");

public sealed class HttpApiReadService : IDisposable
{
    private readonly Dictionary<string, HttpApiSourceBinding> _sources;
    private readonly HttpApiCatalogStore _store;
    private readonly ConcurrentDictionary<string, Lazy<Bundle>> _dispatchers = new();
    private readonly Func<HttpMessageHandler>? _handlerFactory;
    public HttpApiReadService(string stateDirectory, HttpApiHostConfiguration config, Func<HttpMessageHandler>? handlerFactory = null)
    {
        OpenApiReadContract.Require(config.Sources is { Count: > 0 and <= 16 } && config.Sources.Select(x => x.Id).Distinct().Count() == config.Sources.Count, "Configuración HTTP no válida.");
        foreach (var source in config.Sources) source.Validate();
        // Round-trip fixes mutable lists supplied by the host before any preview.
        _sources = JsonSerializer.Deserialize<HttpApiHostConfiguration>(JsonSerializer.Serialize(config, OpenApiReadContract.Json), OpenApiReadContract.Json)!.Sources.ToDictionary(x => x.Id, StringComparer.Ordinal);
        _store = new(stateDirectory); _handlerFactory = handlerFactory;
    }
    public static HttpApiReadService Open(string configurationPath, string stateDirectory)
    {
        var path = Path.GetFullPath(configurationPath);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > 65536) throw new ArgumentException("Configuración HTTP no admitida.");
        var text = File.ReadAllText(path); using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 16 }); OpenApiReadContract.CheckJson(doc.RootElement, false);
        return new(stateDirectory, JsonSerializer.Deserialize<HttpApiHostConfiguration>(text, OpenApiReadContract.Json) ?? throw new ArgumentException("Configuración HTTP no válida."));
    }
    private HttpApiSourceBinding Source(string id) => _sources.GetValueOrDefault(id) ?? throw new KeyNotFoundException("Origen HTTP no configurado por el host.");
    public List<HttpApiSourceView> Sources() => _sources.Values.Select(source => _store.Read(source.Id, c => new HttpApiSourceView(source.Id, source.Label, source.Origin, source.AllowLoopbackHttpFixture, c?.Revision ?? 0, c?.Enabled == true, c is null || c.BindingFingerprint == source.Fingerprint, c?.DocumentSha256, c?.CatalogVersion, c?.Operations ?? []))).ToList();
    public HttpApiPreview Preview(string id, HttpApiPreviewInput input)
    {
        var source = Source(id); var contract = OpenApiReadContract.Parse(input.Document);
        var rejected = contract.Reads.Where(x => !source.Allows(x.Path)).Select(x => new HttpApiExcludedOperation("GET", x.Path, "Ruta fuera de los prefijos autorizados por el host."));
        var reads = contract.Reads.Where(x => source.Allows(x.Path)).ToList();
        return _store.Read<HttpApiPreview>(id, current =>
        {
            if ((current?.Revision ?? 0) != input.ExpectedRevision) throw new HttpApiConflictException();
            return new(id, input.ExpectedRevision, contract.DocumentSha256, contract.OpenApiVersion, PlanToken(source, contract.DocumentSha256, input.ExpectedRevision), reads, contract.Excluded.Concat(rejected).ToList(), "Descubrimiento local; servers se ignora. GET no garantiza ausencia de efectos: el administrador debe confirmar cada lectura. No se ejecutó ninguna petición.");
        });
    }
    private static string PlanToken(HttpApiSourceBinding source, string hash, long revision) => OpenApiReadContract.Hash(new { source = source.Fingerprint, hash, revision, contract = "http-openapi-read/1" });
    public HttpApiCatalogState Approve(string id, HttpApiApprovalInput input)
    {
        var source = Source(id); var contract = OpenApiReadContract.Parse(input.Document);
        OpenApiReadContract.Require(input.AcknowledgeReadOnly && input.OperationIds is { Count: > 0 and <= 32 } && input.OperationIds.Distinct().Count() == input.OperationIds.Count, "Confirme explícitamente las operaciones de lectura.");
        OpenApiReadContract.Require(input.PlanToken == PlanToken(source, contract.DocumentSha256, input.ExpectedRevision), "Plan de importación distinto del revisado.");
        var selected = contract.Reads.Where(x => input.OperationIds.Contains(x.Id) && source.Allows(x.Path)).OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        OpenApiReadContract.Require(selected.Count == input.OperationIds.Count, "Operación no admisible o fuera del origen autorizado.");
        using var connector = new HttpApiReadConnector(source, contract.DocumentSha256, selected, _handlerFactory?.Invoke());
        var version = CatalogVersion(connector, selected);
        return _store.Update(id, current =>
        {
            if (current is { Enabled: true } && current.ApprovalToken == input.PlanToken && current.CatalogVersion == version) return current;
            if ((current?.Revision ?? 0) != input.ExpectedRevision) throw new HttpApiConflictException();
            return new(id, checked(input.ExpectedRevision + 1), true, source.Fingerprint, contract.DocumentSha256, version, input.PlanToken, selected);
        });
    }
    public HttpApiCatalogState Revoke(string id, long expectedRevision)
    {
        _ = Source(id);
        return _store.Update(id, current => current is not null && current.Revision == expectedRevision
            ? current with { Enabled = false, Revision = checked(current.Revision + 1) } : throw new HttpApiConflictException());
    }
    private HttpApiCatalogState Current(string id, HttpApiReadInput input) => _store.Read(id, c =>
    {
        OpenApiReadContract.Require(input.Parameters is not null && input.Parameters.Count <= 8, "Parámetros no admitidos.");
        if (c is null || !c.Enabled || c.Revision != input.ExpectedRevision || c.CatalogVersion != input.CatalogVersion || c.BindingFingerprint != Source(id).Fingerprint) throw new HttpApiConflictException();
        if (!c.Operations.Any(x => x.Id == input.OperationId)) throw new RemoteDataException(RemoteErrorCode.QueryNotAllowed, "Operación no aprobada.");
        return c;
    });
    private static string ReviewToken(HttpApiCatalogState catalog, HttpApiReadInput input) => OpenApiReadContract.Hash(new { catalog.SourceId, catalog.Revision, catalog.CatalogVersion, input.OperationId, parameters = input.Parameters.OrderBy(x => x.Key, StringComparer.Ordinal).ToArray() });
    public object Review(string id, HttpApiReadInput input)
    {
        var c = Current(id, input); var op = c.Operations.Single(x => x.Id == input.OperationId);
        _ = HttpApiReadConnector.Parameters(op, input.Parameters);
        return new { sourceId = id, revision = c.Revision, catalogVersion = c.CatalogVersion, operationId = op.Id, reviewToken = ReviewToken(c, input), method = "GET", path = op.Path, notice = "Revisión sin conexión; confirme Leer para ejecutar esta petición parametrizada." };
    }
    public async Task<HttpApiReadResult> ReadAsync(string id, HttpApiReadInput input, CancellationToken cancellation)
        => await ReadAuthorizedAsync(id, input, new HashSet<RemoteOperation> { RemoteOperation.DataRead }, cancellation);
    // Reader-facing adapters must supply the capability obtained from a fresh, server-side scope grant.
    public async Task<HttpApiReadResult> ReadAuthorizedAsync(string id, HttpApiReadInput input, IReadOnlySet<RemoteOperation> grantedOperations, CancellationToken cancellation)
    {
        var c = Current(id, input);
        OpenApiReadContract.Require(input.ReviewToken is not null && input.ReviewToken == ReviewToken(c, input), "Revise los parámetros antes de ejecutar.");
        var op = c.Operations.Single(x => x.Id == input.OperationId); var parameters = HttpApiReadConnector.Parameters(op, input.Parameters);
        var source = Source(id); var key = id + ":" + c.CatalogVersion;
        if (_dispatchers.Count >= 256 && !_dispatchers.ContainsKey(key)) throw new IOException("Límite de catálogos de proceso; reinicie el host en una ventana autorizada.");
        var bundle = _dispatchers.GetOrAdd(key, _ => new(() => CreateBundle(source, c))).Value;
        var result = await bundle.Dispatcher.ExecuteAsync(bundle.Profile, grantedOperations, new(op.Id, parameters), cancellation);
        // Authorization is re-read after transport; an in-flight revoked response is not returned.
        _ = Current(id, input);
        var proof = result.Provenance ?? throw new RemoteDataException(RemoteErrorCode.ProviderFailure, "Falta procedencia.");
        var audit = new AuditEvent(DateTimeOffset.UtcNow, bundle.Profile.ProviderId, $"{source.Uri.IdnHost}:{source.Uri.Port}/{id}", op.Id, RemoteOperation.DataRead, "success", result.Rows.Count, result.BytesRead, null);
        return new(id, c.Revision, c.DocumentSha256, c.CatalogVersion, "GET", op.Path, DateTimeOffset.UtcNow, proof.ResponseSha256, result.Rows, audit, "Respuesta del servicio configurado; la versión identifica el contrato aprobado, no un corte de datos ni cobertura global. Sin inferencia.");
    }
    private Bundle CreateBundle(HttpApiSourceBinding source, HttpApiCatalogState c)
    {
        var connector = new HttpApiReadConnector(source, c.DocumentSha256, c.Operations, _handlerFactory?.Invoke());
        if (CatalogVersion(connector, c.Operations) != c.CatalogVersion) { connector.Dispose(); throw new IOException("Catálogo HTTP alterado."); }
        var profile = new RemoteDataProfile(connector.ProviderId, connector.Destination, new("secret-ref:http-api-anonymous"), new(true, true, source.Uri.Host), new HashSet<RemoteOperation> { RemoteOperation.DataRead });
        return new(connector, new([connector], [connector.Destination], c.Operations.Select(Query), new Anonymous()), profile);
    }
    internal static AuthorizedQuery Query(HttpApiReadOperation op) => new(op.Id, RemoteOperation.DataRead, op.Parameters.Select(x => new QueryParameterDefinition(x.Name, x.Kind, x.Kind == ParameterKind.Text ? x.MaxLength : null, x.Minimum, x.Maximum)).ToArray(), 100, 65536, TimeSpan.FromSeconds(5), 2);
    private static string CatalogVersion(HttpApiReadConnector connector, List<HttpApiReadOperation> operations) => new RemoteProviderCatalogVersion(connector.ProviderId, "http-read", RemoteOperation.DataRead, "Lecturas HTTP aprobadas", operations.Select(Query), connector).Version;
    private sealed class Anonymous : IRemoteSecretResolver { public ValueTask<object> ResolveAsync(SecretReference reference, CancellationToken ct) { ct.ThrowIfCancellationRequested(); return ValueTask.FromResult<object>(new object()); } }
    private sealed record Bundle(HttpApiReadConnector Connector, RemoteDataDispatcher Dispatcher, RemoteDataProfile Profile);
    public void Dispose() { foreach (var b in _dispatchers.Values.Where(x => x.IsValueCreated)) b.Value.Connector.Dispose(); }
}

internal sealed class HttpApiCatalogStore
{
    private readonly string _root;
    internal HttpApiCatalogStore(string state) => _root = Path.Combine(Path.GetFullPath(state), "http-api-catalogs");
    private sealed record Envelope(int Version, string Sha256, HttpApiCatalogState Catalog);
    internal T Read<T>(string id, Func<HttpApiCatalogState?, T> read) => Locked(id, c => (read(c), (HttpApiCatalogState?)null));
    internal HttpApiCatalogState Update(string id, Func<HttpApiCatalogState?, HttpApiCatalogState> update) => Locked(id, c => { var next = update(c); return (next, next); });
    private T Locked<T>(string id, Func<HttpApiCatalogState?, (T Result, HttpApiCatalogState? Write)> action)
    {
        Directory.CreateDirectory(_root);
        for (var p = new DirectoryInfo(_root); p is not null; p = p.Parent) if ((p.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Ruta de estado no admitida.");
        var file = Path.Combine(_root, OpenApiReadContract.Hash(id) + ".json"); var gate = file + ".lock";
        var deadline = Environment.TickCount64 + 3000; FileStream held;
        while (true) { try { if (File.Exists(gate) && (File.GetAttributes(gate) & FileAttributes.ReparsePoint) != 0) throw new UnauthorizedAccessException(); held = new(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); break; } catch (IOException) when (Environment.TickCount64 < deadline) { Thread.Sleep(10); } }
        using (held)
        {
            HttpApiCatalogState? current = null;
            if (File.Exists(file))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 || new FileInfo(file).Length > 512 * 1024) throw new IOException("Estado HTTP no admitido.");
                var envelope = JsonSerializer.Deserialize<Envelope>(File.ReadAllBytes(file), OpenApiReadContract.Json) ?? throw new IOException("Estado HTTP inválido.");
                if (envelope.Version != 1 || envelope.Catalog.SourceId != id || envelope.Catalog.Revision < 1 || envelope.Catalog.Operations.Count is < 1 or > 32 || OpenApiReadContract.Hash(envelope.Catalog) != envelope.Sha256) throw new IOException("Estado HTTP alterado.");
                current = envelope.Catalog;
            }
            var (result, write) = action(current);
            if (write is not null && !ReferenceEquals(write, current))
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new Envelope(1, OpenApiReadContract.Hash(write), write), OpenApiReadContract.Json);
                if (bytes.Length > 512 * 1024) throw new IOException("Límite de catálogo HTTP.");
                var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { stream.Write(bytes); stream.Flush(true); } File.Move(temporary, file, true); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return result;
        }
    }
}
