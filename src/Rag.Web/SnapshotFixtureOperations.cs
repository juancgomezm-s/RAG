using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;

namespace Rag.Web;

/// <summary>Durable, local-only browser coordinator for the two hardcoded fictional snapshot fixtures.</summary>
internal sealed class SnapshotFixtureOperations : IDisposable
{
    private const string MarkerName = "snapshot-fixture-mode.json";
    private const string StateFileName = "snapshot-fixture-journal.json";
    private const string Model = "vectores-snapshot-ficticios:1";
    private const string Digest = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
    private const int Dimensions = 3;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly object _gate = new();
    private readonly string _state;
    private readonly string _fixture;
    private readonly string _library;
    private readonly int? _providerPort;
    private readonly string _markerPath;
    private readonly string _journalPath;
    private readonly Workspace _workspace;
    private Journal _journal;
    private CancellationTokenSource? _activeCancellation;
    private FileStream? _stateLease;

    public SnapshotFixtureOperations(string state, string fixture, int? simulatedProviderPort = null)
    {
        Wire.Require(fixture is "bd" or "tercero", "El fixture debe ser exactamente bd o tercero.");
        Wire.Require(simulatedProviderPort is null or >= 5100 and <= 5199,
            "El puerto del proveedor simulado debe estar entre 5100 y 5199.");
        _state = Paths.Full(state);
        _fixture = fixture;
        _library = fixture == "bd" ? "snapshot-fixture-bd" : "snapshot-fixture-tercero";
        _providerPort = simulatedProviderPort;
        Paths.NoLinks(_state);
        Directory.CreateDirectory(_state);
        Paths.NoLinks(_state);
        _markerPath = Path.Combine(_state, MarkerName);
        _journalPath = Path.Combine(_state, StateFileName);
        ValidateOrInitializeState();
        ValidateStateFile(_markerPath);
        var leasePath = Path.Combine(_state, "snapshot-fixture.lock");
        ValidateStateFile(leasePath);
        _stateLease = new FileStream(leasePath, FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        try
        {
            _workspace = new Workspace(_state);
            if (!File.Exists(Path.Combine(_state, "workspace.json"))) _workspace.Initialize();
            _journal = LoadJournal();
            RequireFixtureWorkspace();
            ReconcileAfterRestart();
        }
        catch
        {
            _stateLease.Dispose();
            throw;
        }
    }

    public static SnapshotFixtureOperations Open(string state, string fixture, int? simulatedProviderPort = null) =>
        new(state, fixture, simulatedProviderPort);

    public string LibraryId => _library;
    public DocumentEmbeddingProfile EmbeddingsProfile => EmbeddingProfile();

    public object GetOperation(string id)
    {
        lock (_gate) return ToView(RequireOperation(id));
    }

    public object Overview()
    {
        lock (_gate)
        {
            var source = Source();
            return new
            {
                enabled = true,
                source = new { id = source.SourceId, label = _fixture == "bd" ? "Base de datos ficticia" : "Tercero ficticio" },
                publicationId = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId,
                operations = _journal.Operations.OrderByDescending(x => x.UpdatedUtc).Select(ToView).ToList()
            };
        }
    }

    public object Preview(string revision, string requestId)
    {
        lock (_gate)
        {
            Wire.Require(revision is "g1" or "g2", "La revisión debe ser exactamente g1 o g2.");
            Wire.Require(Guid.TryParseExact(requestId, "D", out var requestGuid), "requestId debe ser un GUID.");
            Wire.Require(!_journal.Operations.Any(x => x.Status is "Collecting" or "Ready" or "Running" or "Cancelling"),
                "Ya hay un borrador activo para esta biblioteca.");
            var existing = _journal.Operations.SingleOrDefault(x => x.RequestId == requestGuid.ToString("D"));
            if (existing is not null)
                throw new InvalidOperationException(existing.Revision == revision
                    ? "requestId ya se utilizó; prepara una solicitud nueva."
                    : "requestId ya se utilizó para otra revisión.");

            var source = Source();
            var checkpoint = DocumentSnapshotCoordinator.Begin(source, revision);
            checkpoint = DocumentSnapshotCoordinator.Append(checkpoint, source, Page(source, revision, 1));
            var baseline = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId;
            var op = new Entry(Guid.NewGuid().ToString("D"), requestGuid.ToString("D"), revision,
                "Collecting", checkpoint, baseline, PreviewSha256: null, PublishedId: null, Message: null,
                ProcessedPages: 1, TotalPages: 2, Changes: [], AccessSha256: null, TargetPublicationId: null,
                ConfirmationId: null, UpdatedUtc: DateTimeOffset.UtcNow);
            Wire.Require(_journal.Operations.Count < 1000, "El journal alcanzó su límite de operaciones.");
            SaveJournal(_journal with { Operations = [.. _journal.Operations, op] });
            return ToView(op);
        }
    }

    public object Advance(string id)
    {
        lock (_gate)
        {
            var op = RequireOperation(id);
            Wire.Require(op.Status == "Collecting", "La operación ya no admite avance.");
            var source = Source();
            var checkpoint = DocumentSnapshotCoordinator.Append(op.Checkpoint, source, Page(source, op.Revision, 2));
            var preview = _workspace.PreviewDocumentSnapshotFixture(checkpoint, source, _library, Authorization(), EmbeddingSpace());
            var opWithNonce = op with { ConfirmationId = Guid.NewGuid().ToString("D") };
            var sha = PreviewSha(opWithNonce, preview);
            op = opWithNonce with { Status = "Ready", Checkpoint = checkpoint, ProcessedPages = 2,
                BasePublicationId = preview.BasePublicationId,
                PreviewSha256 = sha, AccessSha256 = preview.AccessSha256,
                TargetPublicationId = preview.TargetPublicationId, Changes = preview.Changes, UpdatedUtc = DateTimeOffset.UtcNow };
            ReplaceAndSave(op);
            return ToView(op);
        }
    }

    public object Confirm(string id, string previewSha256)
    {
        lock (_gate)
        {
            var op = RequireOperation(id);
            Wire.Require(op.Status == "Ready" && IsSha(previewSha256) && op.PreviewSha256 == previewSha256,
                "La vista previa cambió o la confirmación está obsoleta.");
            var currentPublication = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId;
            var preview = _workspace.PreviewDocumentSnapshotFixture(op.Checkpoint, Source(), _library, Authorization(), EmbeddingSpace());
            if (currentPublication != op.BasePublicationId || preview.BasePublicationId != op.BasePublicationId
                || preview.AccessSha256 != op.AccessSha256 || preview.TargetPublicationId != op.TargetPublicationId)
            {
                ReplaceAndSave(op with { Status = "Stale", UpdatedUtc = DateTimeOffset.UtcNow });
                throw new InvalidOperationException("La publicación o el acceso cambió desde la vista previa; prepara una confirmación nueva.");
            }
            Wire.Require(PreviewSha(op, preview) == previewSha256,
                "La confirmación no corresponde a esta vista previa.");
            Wire.Require(!_journal.Operations.Any(x => x.Id != op.Id && x.Status is "Running" or "Cancelling"),
                "Ya hay una operación de importación activa para esta biblioteca.");
            // The durable Running state is written before work is launched, so a restart can reconcile it.
            op = op with { Status = "Running", UpdatedUtc = DateTimeOffset.UtcNow };
            ReplaceAndSave(op);
            var cancellation = new CancellationTokenSource();
            _activeCancellation = cancellation;
            var token = cancellation.Token;
            _ = Task.Run(() => ImportInBackground(op, token));
            return ToView(op);
        }
    }

    public object Cancel(string id)
    {
        lock (_gate)
        {
            var op = RequireOperation(id);
            if (op.Status == "Collecting")
            {
                op = op with { Status = "Cancelled", UpdatedUtc = DateTimeOffset.UtcNow };
                ReplaceAndSave(op);
            }
            else if (op.Status == "Ready")
            {
                op = op with { Status = "Cancelled", UpdatedUtc = DateTimeOffset.UtcNow };
                ReplaceAndSave(op);
            }
            else if (op.Status == "Running")
            {
                op = op with { Status = "Cancelling", UpdatedUtc = DateTimeOffset.UtcNow };
                ReplaceAndSave(op);
                _activeCancellation?.Cancel();
            }
            else Wire.Require(op.Status == "Cancelling" || op.Status == "Cancelled",
                "Solo se puede cancelar una colección o importación activa.");
            return ToView(op);
        }
    }

    public object Resume(string id)
    {
        lock (_gate)
        {
            var op = RequireOperation(id);
            Wire.Require(op.Status is "Collecting" or "Cancelled" or "Failed" or "Stale",
                "La operación no tiene una colección reanudable.");
            var source = Source();
            var currentPublication = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId;
            if (op.Checkpoint.Complete && !op.Checkpoint.Cancelled)
            {
                Wire.Require(currentPublication == op.BasePublicationId,
                    "La publicación cambió; vuelve a preparar la revisión desde su base actual.");
                var preview = _workspace.PreviewDocumentSnapshotFixture(op.Checkpoint, source, _library, Authorization(), EmbeddingSpace());
                op = op with { Status = "Ready", BasePublicationId = currentPublication,
                    ConfirmationId = Guid.NewGuid().ToString("D"), AccessSha256 = preview.AccessSha256,
                    TargetPublicationId = preview.TargetPublicationId,
                    Changes = preview.Changes, PublishedId = null, Message = null, UpdatedUtc = DateTimeOffset.UtcNow };
                op = op with { PreviewSha256 = PreviewSha(op, preview) };
                ReplaceAndSave(op);
                return ToView(op);
            }
            var checkpoint = DocumentSnapshotCoordinator.Append(DocumentSnapshotCoordinator.Begin(source, op.Revision),
                source, Page(source, op.Revision, 1));
            // Resume replays the deterministic first page; the next Advance persists the final page.
            op = op with { Status = "Collecting", Checkpoint = checkpoint, ProcessedPages = checkpoint.Pages,
                BasePublicationId = currentPublication,
                PreviewSha256 = null, ConfirmationId = null, AccessSha256 = null, Changes = [], PublishedId = null, Message = null,
                UpdatedUtc = DateTimeOffset.UtcNow };
            ReplaceAndSave(op);
            return ToView(op);
        }
    }

    public DocumentLibraryStatus ChangeAccess(LibraryAccessInput input)
    {
        lock (_gate)
        {
            Wire.Require(!_journal.Operations.Any(x => x.Status is "Running" or "Cancelling"),
                "No se cambia el acceso durante una importación activa.");
            Wire.Require(input.PublicationId is not null && input.ResourceId is not null
                && input.ExpectedAllowed.HasValue && input.Allowed.HasValue,
                "La solicitud debe indicar publicación, recurso y ambos estados de acceso.");
            return _workspace.SetPublishedDocumentLibraryAccess(_library, input.PublicationId,
                input.ResourceId, input.ExpectedAllowed.Value, input.Allowed.Value);
        }
    }

    private async Task ImportInBackground(Entry operation, CancellationToken cancellation)
    {
        try
        {
            Wire.Require(IsSha(operation.TargetPublicationId), "La operación no conservó el destino esperado.");
            using var embeddings = CreateEmbeddings();
            var proposal = DocumentSnapshotCoordinator.Propose(operation.Checkpoint, Source());
            var report = await _workspace.ImportDocumentSnapshotFixtureAsync(operation.Checkpoint, Source(), _library,
                Authorization(), embeddings, operation.BasePublicationId, cancellation: cancellation,
                expectedPreviewAccessSha256: operation.AccessSha256).ConfigureAwait(false);
            lock (_gate)
            {
                var current = RequireOperation(operation.Id);
                var state = report.Library.PublishedId == operation.TargetPublicationId
                    && _workspace.IsDocumentSnapshotFixturePublished(Source().SourceId, _library,
                        proposal.Id, operation.TargetPublicationId!) ? "Published"
                    : cancellation.IsCancellationRequested ? "Cancelled" : "Failed";
                ReplaceAndSave(current with { Status = state, PublishedId = report.Library.PublishedId,
                    Message = state == "Failed" ? "La publicación no coincide con la propuesta confirmada." : null,
                    UpdatedUtc = DateTimeOffset.UtcNow });
                _activeCancellation?.Dispose();
                _activeCancellation = null;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                var current = RequireOperation(operation.Id);
                ReplaceAndSave(current with { Status = WasPublished(current) ? "Published" : "Cancelled",
                    PublishedId = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId,
                    UpdatedUtc = DateTimeOffset.UtcNow });
                _activeCancellation?.Dispose(); _activeCancellation = null;
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                var current = RequireOperation(operation.Id);
                var published = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId;
                ReplaceAndSave(current with { Status = WasPublished(current) ? "Published" : "Failed",
                    PublishedId = published, Message = WasPublished(current) ? null : ex.Message, UpdatedUtc = DateTimeOffset.UtcNow });
                _activeCancellation?.Dispose(); _activeCancellation = null;
            }
        }
    }

    private void ReconcileAfterRestart()
    {
        lock (_gate)
        {
            var changed = false;
            var items = _journal.Operations.Select(op =>
            {
                if (op.Status is not ("Running" or "Cancelling")) return op;
                var published = _workspace.GetDocumentLibraryAdministration(_library)?.Library.PublishedId;
                if (!op.Checkpoint.Complete)
                { changed = true; return op with { Status = "Collecting", UpdatedUtc = DateTimeOffset.UtcNow }; }
                Wire.Require(IsSha(op.TargetPublicationId), "La operación activa no conservó el destino esperado.");
                var proposal = DocumentSnapshotCoordinator.Propose(op.Checkpoint, Source());
                if (_workspace.IsDocumentSnapshotFixturePublished(Source().SourceId, _library, proposal.Id, op.TargetPublicationId!))
                { changed = true; return op with { Status = "Published", PublishedId = published, UpdatedUtc = DateTimeOffset.UtcNow }; }
                changed = true;
                var preview = _workspace.PreviewDocumentSnapshotFixture(op.Checkpoint, Source(), _library, Authorization(), EmbeddingSpace());
                var ready = op with { Status = "Ready", ConfirmationId = Guid.NewGuid().ToString("D"),
                    AccessSha256 = preview.AccessSha256, TargetPublicationId = preview.TargetPublicationId,
                    Changes = preview.Changes,
                    Message = "La operación se interrumpió; requiere una confirmación nueva.", UpdatedUtc = DateTimeOffset.UtcNow };
                return ready with { PreviewSha256 = PreviewSha(ready, preview) };
            }).ToList();
            if (changed) SaveJournal(_journal with { Operations = items });
        }
    }

    private bool WasPublished(Entry op)
    {
        var proposal = DocumentSnapshotCoordinator.Propose(op.Checkpoint, Source());
        Wire.Require(IsSha(op.TargetPublicationId), "La operación no conservó el destino esperado.");
        return _workspace.IsDocumentSnapshotFixturePublished(Source().SourceId, _library, proposal.Id, op.TargetPublicationId!);
    }

    private static string PreviewSha(Entry op, DocumentSnapshotFixturePreview preview) => Hash(JsonSerializer.Serialize(new
    {
        op.Id, op.Revision, op.ConfirmationId, preview.BasePublicationId, preview.AccessSha256, preview.TargetPublicationId, preview.Changes
    }, JsonOptions));

    private DocumentSnapshotSourceSpec Source() => new(
        _fixture == "bd" ? "snapshot-fixture-bd" : "snapshot-fixture-tercero",
        _fixture == "bd" ? SnapshotConnectorKind.ApprovedDatabaseView : SnapshotConnectorKind.TypedThirdParty,
        "fixture-v1", "snapshot-fixture-1", "utf8-v1", new(MaxPages: 2, MaxItems: 8, MaxPayloadBytes: 65536,
            MaxPageItems: 8, MaxItemBytes: 4096, MaxItemMetadataBytes: 8192, MaxMetadataBytes: 32768),
        ApprovedViewId: _fixture == "bd" ? "fixture-view-v1" : null,
        Parameters: [new("fixture", SnapshotParameterType.String, _fixture)]);

    private static SnapshotFixtureImportAuthorization Authorization() =>
        new("snapshot-fixture-policy-v1", "snapshot-fixture-dataset-v1", true, ["fixture-reader"]);

    public OllamaDocumentEmbeddings CreateEmbeddings() => new(EmbeddingProfile(), _providerPort is null
        ? new FictionalEmbeddingHandler() : null);

    private DocumentEmbeddingProfile EmbeddingProfile() => new(
        _providerPort is { } port ? $"http://127.0.0.1:{port}/" : "http://127.0.0.1:5100/",
        Model, Digest, Dimensions, BatchSize: 16, TimeoutSeconds: 30);

    private DocumentVectorSpace EmbeddingSpace()
    {
        var profile = EmbeddingProfile();
        return new(profile.Model, profile.Digest, profile.Dimensions);
    }

    private DocumentSnapshotPage Page(DocumentSnapshotSourceSpec source, string revision, int page)
    {
        var isFinal = page == 2;
        var items = new List<DocumentSnapshotItem>();
        var tombstones = new List<DocumentSnapshotTombstone>();
        if (page == 1)
            items.Add(Item("regla", "Regla ALFA", revision == "g1"
                ? "FICTICIO Regla ALFA requiere autorización escrita."
                : "FICTICIO Regla ALFA requiere revisión documentada.", true));
        if (page == 2)
        {
            if (revision == "g1") items.Add(Item("inventario", "Inventario BETA", "FICTICIO Inventario BETA se actualiza cada lunes.", true));
            else tombstones.Add(new("inventario", "g2-retirada", DateTimeOffset.UnixEpoch));
            items.Add(Item("oculto", "Secreto GAMMA", "FICTICIO SECRETOGAMMA inaccesible.", false));
        }
        return new(source.SourceId, source.ConfigRevision, revision, page == 1 ? null : "cursor-1",
            isFinal ? null : "cursor-1", isFinal, items, tombstones, source.ConnectorVersion, source.NormalizationVersion);
    }

    private static DocumentSnapshotItem Item(string id, string label, string text, bool aclKnown)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return new(id, label, "content-" + id + "-" + (text.Contains("revisión documentada", StringComparison.Ordinal) ? "g2" : "g1"),
            Convert.ToHexStringLower(SHA256.HashData(bytes)), "text/plain", bytes,
            aclKnown ? new(SnapshotAclState.Present, [new("fixture-reader", ["read"])])
                : new(SnapshotAclState.Unknown, []), DateTimeOffset.UnixEpoch, "fictional/" + id);
    }

    private Entry RequireOperation(string id)
    {
        Wire.Require(Guid.TryParseExact(id, "D", out var guid), "Identificador de operación inválido.");
        return _journal.Operations.SingleOrDefault(x => x.Id == guid.ToString("D"))
            ?? throw new InvalidOperationException("La operación no existe.");
    }

    private void ReplaceAndSave(Entry entry)
    {
        SaveJournal(_journal with { Operations = _journal.Operations.Select(x => x.Id == entry.Id ? entry : x).ToList() });
    }

    private object ToView(Entry op) => new
    {
        id = op.Id, revision = op.Revision, status = op.Status, processedPages = op.ProcessedPages,
        totalPages = op.TotalPages, basePublicationId = op.BasePublicationId, previewSha256 = op.PreviewSha256,
        changes = op.Changes, publishedId = op.PublishedId, message = op.Message
    };

    private void ValidateOrInitializeState()
    {
        if (File.Exists(_markerPath))
        {
            ValidateStateFile(_markerPath);
            Wire.Require(File.ReadAllText(_markerPath, Encoding.UTF8) == MarkerValue,
                "El marcador del estado no corresponde al modo de snapshots ficticios.");
            return;
        }
        var files = Directory.EnumerateFileSystemEntries(_state).ToList();
        Wire.Require(files.Count == 0, "Solo se permite un estado nuevo/vacío o marcado previamente para snapshots ficticios.");
        File.WriteAllText(_markerPath, MarkerValue, new UTF8Encoding(false));
    }

    private string MarkerValue => $"{MarkerName}|v1|{_fixture}|{_library}";

    private void RequireFixtureWorkspace()
    {
        var current = new WorkspaceStore(_state).Read(state =>
        {
            var libraries = state.DocumentLibraries;
            Wire.Require(state.Snapshots.Count == 0 && (state.RegisteredCodeSources?.Count ?? 0) == 0
                && (libraries is null || libraries.Keys.All(id => id == _library)),
                "El estado marcado contiene fuentes o bibliotecas ajenas al ensayo.");
            return libraries?.GetValueOrDefault(_library);
        });
        if (current is null)
        {
            Wire.Require(!_journal.Operations.Any(op => op.Status == "Published"),
                "El estado marcado perdió la publicación ficticia guardada.");
            return;
        }
        var published = current.Published?.Manifest.Id;
        Wire.Require(IsSha(published) && current.Pending is null && current.Maintenance is null,
            "La biblioteca marcada no contiene una publicación ficticia confirmada.");
        var source = Source();
        var confirmed = _journal.Operations.FirstOrDefault(op =>
            (op.Status is "Published" or "Running" or "Cancelling") && op.TargetPublicationId == published
            && op.Checkpoint.Complete && _workspace.IsDocumentSnapshotFixturePublished(source.SourceId, _library,
                DocumentSnapshotCoordinator.Propose(op.Checkpoint, source).Id, published!));
        Wire.Require(confirmed is not null, "La publicación del estado marcado no coincide con el catálogo ficticio confirmado.");
        Wire.Require(_workspace.PreviewDocumentSnapshotFixture(confirmed.Checkpoint, source, _library, Authorization(), EmbeddingSpace())
            .TargetPublicationId == published, "Los documentos publicados no coinciden con el contenido ficticio.");
    }

    private Journal LoadJournal()
    {
        if (!File.Exists(_journalPath)) return new(1, _fixture, _library, []);
        ValidateStateFile(_journalPath);
        var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(_journalPath, Encoding.UTF8), JsonOptions)
            ?? throw new InvalidDataException("Journal de snapshots ficticios inválido.");
        Wire.Require(journal.Version == 1 && journal.Fixture == _fixture && journal.Library == _library
            && journal.Operations is not null && journal.Operations.Count <= 1000,
            "El journal pertenece a otro modo o está fuera de límites.");
        Wire.Require(journal.Operations.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == journal.Operations.Count
            && journal.Operations.Select(x => x.RequestId).Distinct(StringComparer.Ordinal).Count() == journal.Operations.Count,
            "El journal contiene identificadores duplicados.");
        foreach (var op in journal.Operations) ValidateEntry(op);
        return journal;
    }

    private void SaveJournal(Journal candidate)
    {
        var temp = _journalPath + ".tmp";
        ValidateStateFile(_journalPath);
        ValidateStateFile(temp);
        Paths.NoLinks(_state);
        File.WriteAllText(temp, JsonSerializer.Serialize(candidate, JsonOptions), new UTF8Encoding(false));
        using (var stream = new FileStream(temp, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) stream.Flush(true);
        File.Move(temp, _journalPath, true);
        _journal = candidate;
    }

    private void ValidateEntry(Entry op)
    {
        Wire.Require(Guid.TryParseExact(op.Id, "D", out _) && Guid.TryParseExact(op.RequestId, "D", out _)
            && op.Revision is "g1" or "g2" && op.Status is "Collecting" or "Ready" or "Running" or "Cancelling"
                or "Cancelled" or "Failed" or "Published" or "Stale"
            && op.Checkpoint is not null && op.ProcessedPages == op.Checkpoint.Pages && op.TotalPages == 2
            && op.Checkpoint.Pages is >= 0 and <= 2
            && (op.Status is not ("Ready" or "Running" or "Cancelling" or "Published")
                || IsSha(op.PreviewSha256) && IsSha(op.AccessSha256) && IsSha(op.TargetPublicationId)),
            "Una operación del journal es inválida.");
        var source = Source();
        var expected = DocumentSnapshotCoordinator.Begin(source, op.Revision);
        if (op.Checkpoint.Pages >= 1) expected = DocumentSnapshotCoordinator.Append(expected, source, Page(source, op.Revision, 1));
        if (op.Checkpoint.Pages >= 2) expected = DocumentSnapshotCoordinator.Append(expected, source, Page(source, op.Revision, 2));
        Wire.Require(Wire.Encode(expected) == Wire.Encode(op.Checkpoint), "El checkpoint no coincide con las páginas fijas del fixture.");
    }

    private void ValidateStateFile(string path)
    {
        if (File.Exists(path))
            Wire.Require(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint),
                "No se permiten enlaces en los archivos del estado de snapshots ficticios.");
    }

    public void Dispose()
    {
        _activeCancellation?.Cancel();
        _activeCancellation?.Dispose();
        _stateLease?.Dispose();
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static bool IsSha(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private sealed record Journal(int Version, string Fixture, string Library, List<Entry> Operations);
    private sealed record Entry(string Id, string RequestId, string Revision, string Status,
        DocumentSnapshotCheckpoint Checkpoint, string? BasePublicationId, string? PreviewSha256,
        string? PublishedId, string? Message, int ProcessedPages, int TotalPages,
        List<SnapshotFixtureChange> Changes, string? AccessSha256, string? TargetPublicationId,
        string? ConfirmationId, DateTimeOffset UpdatedUtc);

    private sealed class FictionalEmbeddingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/api/tags")
                return Json(new { models = new[] { new { model = Model, digest = Digest, remote_model = (string?)null, remote_host = (string?)null } } });
            if (request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/api/embed")
            {
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult());
                var inputs = body.RootElement.GetProperty("input").EnumerateArray().Select(x => x.GetString() ?? "").ToList();
                var vectors = inputs.Select(text =>
                {
                    var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
                    return Enumerable.Range(0, Dimensions).Select(i => (hash[i] / 255.0) + 0.01).ToArray();
                }).ToArray();
                return Json(new { model = Model, embeddings = vectors });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private static Task<HttpResponseMessage> Json(object value) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(JsonSerializer.Serialize(value, JsonOptions), Encoding.UTF8, "application/json") });
    }
}
