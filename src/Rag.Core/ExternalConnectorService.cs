using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Rag.Core;

/// <summary>Host capabilities injected by the Web or a test: secrets, transports and the embeddings provider.</summary>
public sealed record ExternalConnectorHost(bool FixtureMode, Func<string, string?> ResolveVariable,
    Func<ExternalConnectorKind, HttpMessageHandler?>? Transport = null, Func<IDocumentEmbeddings?>? Embeddings = null,
    Func<TimeSpan, CancellationToken, Task>? Delay = null);

/// <summary>
/// Orchestrates external connectors: configuration with revisions, connection tests, discovery and syncs with one
/// active run per source, cancellation and per-run history. A sync reads the whole origin first, reconciles it
/// against the source ledger, writes the copy to a mirror folder outside the state and publishes that folder with
/// the regular document library pipeline (extraction, segmentation, embeddings, index, publication).
///
/// Reconciliation rules:
/// - New or changed item: written to the mirror; unchanged items are not rewritten (idempotent).
/// - Item missing from a complete enumeration: Keep (default) leaves the copy published and marks it
///   DeletedAtOrigin; Retire removes the copy so the next publication retires it.
/// - Item that becomes restricted/excluded: its copy is always removed (no residual exposure).
/// - Item that failed to download: previous copy untouched; the run ends Partial.
/// - Failure before writing the mirror: nothing changes. Failure while publishing: the mirror is kept and the source
///   is marked pending; the next run publishes again.
/// </summary>
public sealed class ExternalConnectorService
{
    public const int LibraryDocumentLimit = 8;
    private static readonly Regex SourceId = new("^[a-z0-9][a-z0-9-]{2,39}$", RegexOptions.CultureInvariant);
    private static readonly Regex VariableName = new("^[A-Z_][A-Z0-9_]{0,63}$", RegexOptions.CultureInvariant);
    private readonly ExternalConnectorStore _store;
    private readonly string _stateDirectory;
    private readonly string _mirrorBase;
    private readonly ExternalConnectorHost _host;
    private readonly ConcurrentDictionary<string, (string RunId, CancellationTokenSource Cancellation, Task Task)> _active = new(StringComparer.Ordinal);

    public ExternalConnectorService(string stateDirectory, ExternalConnectorHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _stateDirectory = Paths.Full(stateDirectory);
        _store = new ExternalConnectorStore(_stateDirectory);
        _host = host;
        var parent = Path.GetDirectoryName(_stateDirectory)!;
        _mirrorBase = Path.Combine(parent, Path.GetFileName(_stateDirectory) + ".external-connectors");
        Paths.Separate(_mirrorBase, _stateDirectory);
        // Runs left Running by a previous process cannot continue: close them explicitly.
        _store.Update(state =>
        {
            for (var i = 0; i < state.Runs.Count; i++)
                if (state.Runs[i].Status == ExternalRunStatus.Running)
                    state.Runs[i] = state.Runs[i] with
                    {
                        Status = ExternalRunStatus.Failed, FinishedUtc = DateTimeOffset.UtcNow, Phase = "Interrumpida",
                        Error = "La ejecución se interrumpió al reiniciar el servicio; la copia local conserva el último estado aplicado."
                    };
            return 0;
        });
    }

    public bool FixtureMode => _host.FixtureMode;
    public bool PublicationAvailable => _host.Embeddings is not null;

    public string MirrorRoot(string sourceId) => Path.Combine(_mirrorBase, sourceId, "espejo");

    // ---------- configuration ----------

    public List<ExternalConnectorSourceView> List() =>
        _store.Read(state => state.Sources.OrderBy(s => s.Title, StringComparer.CurrentCulture).Select(s => View(state, s)).ToList());

    public ExternalConnectorSourceView Get(string id) => _store.Read(state => View(state, Require(state, id)));

    public ExternalConnectorSourceView Create(ExternalConnectorInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Wire.Require(input.Kind is not null, "Elige el tipo de conector.");
        var id = (input.Id ?? Slug(input.Title ?? "")).Trim();
        Wire.Require(SourceId.IsMatch(id), "El identificador debe tener 3 a 40 caracteres: minúsculas, dígitos y guiones.");
        var now = DateTimeOffset.UtcNow;
        var source = Normalize(new ExternalConnectorSource(id, input.Kind!.Value, input.Title ?? "", true,
            input.Settings ?? new(), input.Credentials ?? new(), input.DeletionPolicy ?? ExternalConnectorDeletionPolicy.Keep,
            "conector-" + id, 1, now, now, [new(1, now, "Alta de la fuente.")]));
        return _store.Update(state =>
        {
            Wire.Require(state.Sources.All(s => s.Id != id), "Ya existe una fuente con ese identificador.");
            Wire.Require(state.Sources.Count < 32, "Se admiten hasta 32 fuentes de conectores.");
            state.Sources.Add(source);
            state.Items[id] = [];
            return View(state, source);
        });
    }

    public ExternalConnectorSourceView Update(string id, ExternalConnectorInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Wire.Require(input.ExpectedRevision is not null, "Indica la revisión que estás editando.");
        Wire.Require(input.Kind is null || input.Id is null || input.Id == id, "El identificador y el tipo no se pueden cambiar.");
        return _store.Update(state =>
        {
            var current = Require(state, id);
            Wire.Require(current.Revision == input.ExpectedRevision, "La fuente cambió desde que la abriste. Actualiza e inténtalo de nuevo.");
            Wire.Require(input.Kind is null || input.Kind == current.Kind, "El tipo de conector no se puede cambiar; crea otra fuente.");
            Wire.Require(!_active.ContainsKey(id), "Espera a que termine la ejecución en curso antes de editar.");
            var now = DateTimeOffset.UtcNow;
            var next = Normalize(current with
            {
                Title = input.Title ?? current.Title, Settings = input.Settings ?? current.Settings,
                Credentials = input.Credentials ?? current.Credentials, DeletionPolicy = input.DeletionPolicy ?? current.DeletionPolicy,
                Revision = current.Revision + 1, UpdatedUtc = now
            });
            var summary = Describe(current, next);
            next = next with { History = [.. current.History.TakeLast(49), new(next.Revision, now, summary)] };
            state.Sources[state.Sources.IndexOf(current)] = next;
            return View(state, next);
        });
    }

    public ExternalConnectorSourceView SetEnabled(string id, bool enabled, long expectedRevision) => _store.Update(state =>
    {
        var current = Require(state, id);
        Wire.Require(current.Revision == expectedRevision, "La fuente cambió desde que la abriste. Actualiza e inténtalo de nuevo.");
        var now = DateTimeOffset.UtcNow;
        var next = current with
        {
            Enabled = enabled, Revision = current.Revision + 1, UpdatedUtc = now,
            History = [.. current.History.TakeLast(49), new(current.Revision + 1, now, enabled ? "Fuente activada." : "Fuente pausada.")]
        };
        state.Sources[state.Sources.IndexOf(current)] = next;
        return View(state, next);
    });

    private ExternalConnectorSource Normalize(ExternalConnectorSource source)
    {
        var title = Regex.Replace(source.Title ?? "", @"\s+", " ").Trim();
        Wire.Require(title.Length is >= 1 and <= 120 && !title.Any(char.IsControl), "El nombre debe tener entre 1 y 120 caracteres.");
        var s = source.Settings;
        Wire.Require(s.MaxDocuments is >= 1 and <= LibraryDocumentLimit,
            $"El máximo de documentos debe estar entre 1 y {LibraryDocumentLimit} (límite de una biblioteca).");
        Wire.Require(s.PageSize is >= 1 and <= 250, "El tamaño de página debe estar entre 1 y 250.");
        Wire.Require(Enum.IsDefined(source.DeletionPolicy), "Política de eliminación no válida.");
        var credentials = source.Credentials;
        switch (source.Kind)
        {
            case ExternalConnectorKind.ConfluenceCloud:
                ConfluenceCloudSnapshotConnector.ValidateSite(s.SiteUrl);
                var host = new Uri(s.SiteUrl!.TrimEnd('/')).Host;
                Wire.Require(_host.FixtureMode == host.StartsWith("fixture-", StringComparison.OrdinalIgnoreCase),
                    _host.FixtureMode ? "El modo de ensayo solo admite sitios fixture-*.atlassian.net." : "Los sitios fixture-* solo se admiten en el modo de ensayo.");
                Wire.Require(s.SpaceKey is { Length: >= 1 and <= 255 } && s.SpaceKey.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '~'),
                    "La clave de espacio de Confluence no es válida.");
                Wire.Require(Variable(credentials.EmailVariable) && Variable(credentials.TokenVariable),
                    "Indica los NOMBRES de las variables de entorno con el correo y el token (A-Z, 0-9, _). Nunca el valor.");
                s = s with { SitemapUrl = null, PathPrefixes = null };
                break;
            case ExternalConnectorKind.Sitemap:
                SitemapSourceConnector.ValidateSitemapUrl(s.SitemapUrl, _host.FixtureMode);
                Wire.Require(_host.FixtureMode || s.MinDelayMilliseconds >= 200, "Un sitio real requiere al menos 200 ms entre solicitudes.");
                Wire.Require(s.MinDelayMilliseconds is >= 0 and <= 10000, "La pausa entre solicitudes debe estar entre 0 y 10000 ms.");
                Wire.Require(credentials.EmailVariable is null && credentials.TokenVariable is null,
                    "El conector de sitio web solo lee contenido público y no usa credenciales.");
                s = s with { SiteUrl = null, SpaceKey = null, PathPrefixes = (s.PathPrefixes ?? []).Select(p => p.Trim()).Where(p => p.Length > 0).Distinct().ToList() };
                using (new SitemapSourceConnector(s, null, _host.FixtureMode)) { } // validates prefixes and delay
                break;
            default:
                throw new InvalidOperationException("Tipo de conector no admitido.");
        }
        return source with { Title = title, Settings = s };
    }

    private static bool Variable(string? name) => name is not null && VariableName.IsMatch(name) && name.Length <= 64;

    private static string Describe(ExternalConnectorSource before, ExternalConnectorSource after)
    {
        var changes = new List<string>();
        if (before.Title != after.Title) changes.Add("nombre");
        if (Wire.Encode(before.Settings) != Wire.Encode(after.Settings)) changes.Add("alcance");
        if (before.Credentials != after.Credentials) changes.Add("referencias de credencial");
        if (before.DeletionPolicy != after.DeletionPolicy) changes.Add("política de eliminación");
        return changes.Count == 0 ? "Sin cambios." : "Cambió " + string.Join(", ", changes) + ".";
    }

    private static string Slug(string title)
    {
        var normalized = title.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder();
        foreach (var c in normalized)
        {
            if (char.IsAsciiLetterOrDigit(c)) builder.Append(char.ToLowerInvariant(c));
            else if ((c == ' ' || c == '-' || c == '_') && builder.Length > 0 && builder[^1] != '-') builder.Append('-');
        }
        var slug = builder.ToString().Trim('-');
        return slug.Length > 40 ? slug[..40].Trim('-') : slug;
    }

    // ---------- views ----------

    private ExternalConnectorSourceView View(ExternalConnectorState state, ExternalConnectorSource source)
    {
        var items = state.Items.GetValueOrDefault(source.Id) ?? [];
        var missing = new List<string>();
        foreach (var name in new[] { source.Credentials.EmailVariable, source.Credentials.TokenVariable })
            if (name is not null && string.IsNullOrEmpty(_host.ResolveVariable(name))) missing.Add(name);
        var runs = state.Runs.Where(r => r.SourceId == source.Id).OrderByDescending(r => r.StartedUtc).ToList();
        DocumentLibraryStatus? library = null;
        try { library = Workspace.OpenReadOnly(_stateDirectory).DocumentLibraries().FirstOrDefault(l => l.Id == source.LibraryId); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }
        return new(source, missing.Count == 0, missing,
            items.Count(i => i.State == ExternalItemState.Active), items.Count(i => i.State == ExternalItemState.DeletedAtOrigin),
            items.Count(i => i.State == ExternalItemState.Excluded), items.Count(i => i.State == ExternalItemState.Retired),
            runs.FirstOrDefault(r => r.Status != ExternalRunStatus.Running), runs.FirstOrDefault(r => r.Status == ExternalRunStatus.Running),
            library, state.PendingPublication.GetValueOrDefault(source.Id), MirrorRoot(source.Id));
    }

    public List<ExternalConnectorRun> Runs(string id, int limit = 20) => _store.Read(state =>
    {
        Require(state, id);
        return state.Runs.Where(r => r.SourceId == id).OrderByDescending(r => r.StartedUtc).Take(Math.Clamp(limit, 1, 40)).ToList();
    });

    public ExternalConnectorRun GetRun(string runId) => _store.Read(state =>
        state.Runs.SingleOrDefault(r => r.Id == runId) ?? throw new KeyNotFoundException("La ejecución no existe."));

    public List<ExternalConnectorDocumentView> Documents(string id)
    {
        var (source, items) = _store.Read(state => (Require(state, id), (state.Items.GetValueOrDefault(id) ?? []).ToList()));
        DocumentLibraryAdministration? admin = null;
        try { admin = Workspace.OpenReadOnly(_stateDirectory).GetDocumentLibraryAdministration(source.LibraryId); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException) { }
        var byPath = (admin?.Documents ?? []).ToDictionary(d => d.Document.Path, StringComparer.Ordinal);
        return items.OrderBy(i => i.State).ThenBy(i => i.Title, StringComparer.CurrentCulture).Select(item =>
        {
            byPath.TryGetValue(item.FileName, out var published);
            return new ExternalConnectorDocumentView(item, published?.Document.ResourceId, published is not null, published?.Allowed);
        }).ToList();
    }

    // ---------- content administration ----------

    /// <summary>Hides or shows a published copy without touching the origin or the mirror (library access control).</summary>
    public ExternalConnectorDocumentView SetDocumentAccess(string id, string externalId, bool allowed)
    {
        var source = Get(id).Source;
        var workspace = new Workspace(_stateDirectory);
        var admin = workspace.GetDocumentLibraryAdministration(source.LibraryId) ?? throw new InvalidOperationException("La fuente aún no tiene publicación.");
        var item = Documents(id).SingleOrDefault(d => d.Item.ExternalId == externalId) ?? throw new KeyNotFoundException("El documento no existe en esta fuente.");
        Wire.Require(item.ResourceId is not null && item.Allowed is not null, "El documento no está en la publicación vigente.");
        workspace.SetPublishedDocumentLibraryAccess(source.LibraryId, admin.Library.PublishedId!, item.ResourceId!, item.Allowed!.Value, allowed);
        return Documents(id).Single(d => d.Item.ExternalId == externalId);
    }

    /// <summary>Marks a copy as retired by the administrator (kept out of future publications) or restores it.</summary>
    public ExternalConnectorRun SetRetired(string id, string externalId, bool retired)
    {
        _store.Update(state =>
        {
            Require(state, id);
            var items = state.Items[id];
            var index = items.FindIndex(i => i.ExternalId == externalId);
            Wire.Require(index >= 0, "El documento no existe en esta fuente.");
            items[index] = items[index] with { RetiredByUser = retired, UpdatedUtc = DateTimeOffset.UtcNow };
            return 0;
        });
        return StartSync(id, full: false, reason: retired ? "Retiro manual de un documento." : "Reincorporación manual de un documento.");
    }

    public async Task<DocumentLibraryQuery> SearchAsync(string id, string query, CancellationToken cancellation)
    {
        var view = Get(id);
        var source = view.Source;
        Wire.Require(query is { Length: >= 2 and <= 300 }, "Escribe entre 2 y 300 caracteres.");
        Wire.Require(view.Library?.PublishedId is not null, "La fuente aún no tiene publicación; sincronízala primero.");
        using var embeddings = _host.Embeddings?.Invoke() ?? throw new InvalidOperationException("No hay proveedor de embeddings configurado.");
        return await new Workspace(_stateDirectory).SearchDocumentLibraryAsync(source.LibraryId,
            new DocumentHybridContextSpec(new DocumentHybridSearchSpec(query, DocumentHybridMode.Hybrid, TopK: 5, MinCosine: 0.2), NeighborRadius: 0),
            embeddings, cancellation).ConfigureAwait(false);
    }

    // ---------- runs ----------

    public ExternalConnectorRun StartTest(string id) => Start(id, ExternalRunKind.Test, false, null);
    public ExternalConnectorRun StartDiscover(string id) => Start(id, ExternalRunKind.Discover, false, null);
    public ExternalConnectorRun StartSync(string id, bool full, string? reason = null) => Start(id, ExternalRunKind.Sync, full, reason);

    public Task WaitAsync(string runId)
    {
        foreach (var entry in _active.Values) if (entry.RunId == runId) return entry.Task;
        return Task.CompletedTask;
    }

    public bool Cancel(string runId)
    {
        foreach (var entry in _active.Values)
            if (entry.RunId == runId) { entry.Cancellation.Cancel(); return true; }
        return false;
    }

    private ExternalConnectorRun Start(string id, ExternalRunKind kind, bool full, string? reason)
    {
        var runId = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff") + "-" + Guid.NewGuid().ToString("N")[..8];
        var cancellation = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = Task.Run(async () => { await gate.Task.ConfigureAwait(false); await ExecuteAsync(id, runId, kind, full, cancellation.Token).ConfigureAwait(false); });
        if (!_active.TryAdd(id, (runId, cancellation, task)))
        {
            gate.SetCanceled();
            cancellation.Dispose();
            throw new InvalidOperationException("Ya hay una ejecución en curso para esta fuente; espera a que termine o cancélala.");
        }
        ExternalConnectorRun run;
        try
        {
            run = _store.Update(state =>
            {
                var source = Require(state, id);
                Wire.Require(kind != ExternalRunKind.Sync || source.Enabled, "La fuente está pausada; actívala para sincronizar.");
                var created = new ExternalConnectorRun(runId, id, kind, full, ExternalRunStatus.Running, DateTimeOffset.UtcNow, null,
                    "En cola", 0, new(), reason is null ? [] : [new("info", null, null, reason)], null, null, null, null, null, source.Revision);
                state.Runs.Add(created);
                return created;
            });
        }
        catch
        {
            _active.TryRemove(id, out _);
            gate.SetCanceled();
            cancellation.Dispose();
            throw;
        }
        _ = task.ContinueWith(_ => { _active.TryRemove(id, out var entry); entry.Cancellation?.Dispose(); }, TaskScheduler.Default);
        gate.SetResult();
        return run;
    }

    private void Save(ExternalConnectorRun run) => _store.Update(state =>
    {
        var index = state.Runs.FindIndex(r => r.Id == run.Id);
        if (index >= 0) state.Runs[index] = run;
        else state.Runs.Add(run);
        return 0;
    });

    private IExternalSourceConnector CreateConnector(ExternalConnectorSource source)
    {
        var transport = _host.Transport?.Invoke(source.Kind);
        return source.Kind switch
        {
            ExternalConnectorKind.ConfluenceCloud => new ConfluenceCloudSourceConnector(source.Settings, new ConfluenceCloudCredential(
                Secret(source.Credentials.EmailVariable), Secret(source.Credentials.TokenVariable)), transport, _host.FixtureMode),
            ExternalConnectorKind.Sitemap => new SitemapSourceConnector(source.Settings, transport, _host.FixtureMode, _host.Delay),
            _ => throw new InvalidOperationException("Tipo de conector no admitido.")
        };
    }

    private string Secret(string? variable)
    {
        Wire.Require(Variable(variable), "Falta la referencia de credencial.");
        var value = _host.ResolveVariable(variable!);
        Wire.Require(!string.IsNullOrWhiteSpace(value), $"La variable de entorno {variable} no está definida en el proceso del servicio.");
        return value!;
    }

    private async Task ExecuteAsync(string id, string runId, ExternalRunKind kind, bool full, CancellationToken cancellation)
    {
        var run = GetRun(runId);
        var events = new List<ExternalRunEvent>(run.Events);
        void Event(string level, string? externalId, string? origin, string message)
        {
            if (events.Count < 200) events.Add(new(level, externalId, origin, message));
            else if (events.Count == 200) events.Add(new("warning", null, null, "Se omitieron eventos adicionales."));
        }
        var lastProgress = DateTimeOffset.MinValue;
        void Progress(string phase)
        {
            run = run with { Phase = phase };
            if (DateTimeOffset.UtcNow - lastProgress > TimeSpan.FromMilliseconds(400)) { Save(run with { Events = [.. events] }); lastProgress = DateTimeOffset.UtcNow; }
        }
        IExternalSourceConnector? connector = null;
        var applied = new AppliedFlag();
        try
        {
            var source = Get(id).Source;
            Progress("Preparando");
            connector = CreateConnector(source);
            switch (kind)
            {
                case ExternalRunKind.Test:
                    Progress("Probando la conexión");
                    var checks = await connector.TestAsync(cancellation).ConfigureAwait(false);
                    run = run with { Checks = checks, Status = checks.All(c => c.Passed) ? ExternalRunStatus.Succeeded : ExternalRunStatus.Failed,
                        Error = checks.FirstOrDefault(c => !c.Passed)?.Detail };
                    break;
                case ExternalRunKind.Discover:
                    Progress("Descubriendo contenedores");
                    var containers = await connector.DiscoverAsync(cancellation).ConfigureAwait(false);
                    run = run with { Containers = containers, Status = ExternalRunStatus.Succeeded };
                    break;
                default:
                    run = await SyncAsync(source, run, connector, full, Event, Progress, applied, cancellation).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested && !applied.Value)
        {
            run = run with { Status = ExternalRunStatus.Cancelled, Error = "Cancelada antes de modificar la copia local; no hubo cambios." };
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException
            or KeyNotFoundException or ArgumentException or HttpRequestException or OperationCanceledException)
        {
            run = run with
            {
                Counters = applied.Counters ?? run.Counters, PublicationBefore = applied.PublicationBefore ?? run.PublicationBefore,
                Status = applied.Value ? ExternalRunStatus.Partial : ExternalRunStatus.Failed,
                Error = (applied.Value ? "La copia local se actualizó, pero falló un paso posterior: " : "") + ex.Message
            };
        }
        finally
        {
            run = run with
            {
                Requests = connector?.Requests ?? run.Requests, FinishedUtc = DateTimeOffset.UtcNow, Events = [.. events],
                Phase = run.Status switch
                {
                    ExternalRunStatus.Succeeded => "Terminada", ExternalRunStatus.Partial => "Terminada con incidencias",
                    ExternalRunStatus.Cancelled => "Cancelada", _ => "Fallida"
                }
            };
            if (run.Status == ExternalRunStatus.Running) run = run with { Status = ExternalRunStatus.Failed, Phase = "Fallida" };
            Save(run);
            connector?.Dispose();
        }
    }

    private sealed record Plan(string FileName, byte[]? Write, bool Delete);
    private sealed class AppliedFlag { public bool Value; public ExternalRunCounters? Counters; public string? PublicationBefore; }

    private async Task<ExternalConnectorRun> SyncAsync(ExternalConnectorSource source, ExternalConnectorRun run,
        IExternalSourceConnector connector, bool full, Action<string, string?, string?, string> log, Action<string> progress,
        AppliedFlag applied, CancellationToken cancellation)
    {
        var mirror = MirrorRoot(source.Id);
        Directory.CreateDirectory(mirror);
        Paths.NoLinks(mirror);
        var (ledger, pending) = _store.Read(state => ((state.Items.GetValueOrDefault(source.Id) ?? []).ToDictionary(i => i.ExternalId, StringComparer.Ordinal),
            state.PendingPublication.GetValueOrDefault(source.Id)));
        var known = ledger.Values.ToDictionary(i => i.ExternalId,
            i => new ExternalConnectorKnownItem(i.ExternalId, i.Version, i.ETag, i.LastModified, i.ContentSha256,
                File.Exists(Path.Combine(mirror, i.FileName)) ? i.State : ExternalItemState.Retired), StringComparer.Ordinal);

        progress("Leyendo el origen");
        var collection = await connector.CollectAsync(known, full, progress, cancellation).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();

        // Reconcile without touching the mirror.
        progress("Reconciliando");
        var now = DateTimeOffset.UtcNow;
        var next = new Dictionary<string, ExternalConnectorItem>(ledger, StringComparer.Ordinal);
        var plans = new List<Plan>();
        var counters = new ExternalRunCounters(Seen: collection.Documents.Count + collection.Excluded.Count + collection.Errors.Count);
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in collection.Documents)
        {
            observed.Add(document.ExternalId);
            ledger.TryGetValue(document.ExternalId, out var previous);
            var fileName = previous?.FileName ?? FileNameFor(document.ExternalId);
            var title = document.Title.Length > 0 ? document.Title : previous?.Title ?? document.ExternalId;
            var hadCopy = previous is not null && File.Exists(Path.Combine(mirror, fileName));
            if (previous?.RetiredByUser == true)
            {
                if (hadCopy) plans.Add(new(fileName, null, true));
                next[document.ExternalId] = previous with { Title = title, OriginUrl = document.OriginUrl, Version = document.Version,
                    State = ExternalItemState.Retired, Reason = "Retirado por un administrador.", UpdatedUtc = now, LastRunId = run.Id };
                counters = counters with { Retired = counters.Retired + 1 };
                continue;
            }
            if (document.Markdown is null)
            {
                if (!hadCopy)
                {
                    counters = counters with { Errors = counters.Errors + 1 };
                    log("error", document.ExternalId, document.OriginUrl, "Falta la copia local de un elemento sin cambios; ejecuta una sincronización completa.");
                    continue;
                }
                next[document.ExternalId] = previous! with { Title = title, OriginUrl = document.OriginUrl, Version = document.Version,
                    ETag = document.ETag ?? previous!.ETag, LastModified = document.LastModified ?? previous!.LastModified,
                    State = ExternalItemState.Active, Reason = null, UpdatedUtc = previous!.State == ExternalItemState.Active ? previous.UpdatedUtc : now,
                    LastRunId = run.Id };
                if (previous!.State != ExternalItemState.Active) log("info", document.ExternalId, document.OriginUrl, "Volvió a aparecer en el origen.");
                counters = counters with { Unchanged = counters.Unchanged + 1 };
                continue;
            }
            var sha = Convert.ToHexStringLower(SHA256.HashData(document.Markdown));
            var same = hadCopy && previous!.ContentSha256 == sha;
            if (!same) plans.Add(new(fileName, document.Markdown, false));
            next[document.ExternalId] = new(document.ExternalId, title, document.OriginUrl, document.Version, document.ETag,
                document.LastModified, sha, fileName, ExternalItemState.Active, document.Simplified ? "Conversión simplificada a texto visible." : null,
                previous?.FirstSeenUtc ?? now, same ? previous!.UpdatedUtc : now, run.Id);
            if (same) counters = counters with { Unchanged = counters.Unchanged + 1 };
            else if (hadCopy)
            {
                counters = counters with { Updated = counters.Updated + 1 };
                log("info", document.ExternalId, document.OriginUrl, $"Actualizado a {document.Version}.");
            }
            else
            {
                counters = counters with { Added = counters.Added + 1 };
                log("info", document.ExternalId, document.OriginUrl, "Incorporado.");
            }
        }
        foreach (var exclusion in collection.Excluded)
        {
            observed.Add(exclusion.ExternalId);
            ledger.TryGetValue(exclusion.ExternalId, out var previous);
            var fileName = previous?.FileName ?? FileNameFor(exclusion.ExternalId);
            if (previous is not null && File.Exists(Path.Combine(mirror, fileName))) plans.Add(new(fileName, null, true));
            next[exclusion.ExternalId] = new(exclusion.ExternalId, exclusion.Title, exclusion.OriginUrl, previous?.Version, null, null, null,
                fileName, ExternalItemState.Excluded, exclusion.Reason, previous?.FirstSeenUtc ?? now, now, run.Id, previous?.RetiredByUser == true);
            counters = counters with { Excluded = counters.Excluded + 1 };
            log("warning", exclusion.ExternalId, exclusion.OriginUrl, exclusion.Reason);
        }
        foreach (var error in collection.Errors)
        {
            observed.Add(error.ExternalId);
            counters = counters with { Errors = counters.Errors + 1 };
            log("error", error.ExternalId, error.OriginUrl, error.Message + " Se conserva la copia anterior, si existe.");
        }
        if (collection.CompleteEnumeration)
        {
            foreach (var previous in ledger.Values.Where(i => !observed.Contains(i.ExternalId)))
            {
                if (previous.State is not (ExternalItemState.Active or ExternalItemState.DeletedAtOrigin)) continue;
                var hadCopy = File.Exists(Path.Combine(mirror, previous.FileName));
                if (source.DeletionPolicy == ExternalConnectorDeletionPolicy.Retire || previous.RetiredByUser)
                {
                    if (hadCopy) plans.Add(new(previous.FileName, null, true));
                    next[previous.ExternalId] = previous with { State = ExternalItemState.Retired, Reason = "Eliminado en el origen; retirado por la política de la fuente.",
                        UpdatedUtc = now, LastRunId = run.Id };
                    counters = counters with { Retired = counters.Retired + 1 };
                    log("info", previous.ExternalId, previous.OriginUrl, "Eliminado en el origen; se retira la copia.");
                }
                else
                {
                    if (previous.State == ExternalItemState.Active)
                        log("warning", previous.ExternalId, previous.OriginUrl, "Eliminado en el origen; se conserva la copia publicada (política Conservar).");
                    next[previous.ExternalId] = previous with { State = ExternalItemState.DeletedAtOrigin,
                        Reason = "Eliminado en el origen; se conserva la copia hasta que un administrador la retire.",
                        UpdatedUtc = previous.State == ExternalItemState.DeletedAtOrigin ? previous.UpdatedUtc : now, LastRunId = run.Id };
                    counters = counters with { DeletedAtOrigin = counters.DeletedAtOrigin + 1 };
                }
            }
        }
        else log("warning", null, null, "La enumeración no fue completa; no se marcan eliminaciones en esta ejecución.");

        var deletions = plans.Where(p => p.Delete).Select(p => p.FileName).ToHashSet(StringComparer.Ordinal);
        var resultingCopies = next.Values.Count(i => i.State is ExternalItemState.Active or ExternalItemState.DeletedAtOrigin
            && !deletions.Contains(i.FileName));
        var budget = Math.Min(source.Settings.MaxDocuments, LibraryDocumentLimit);
        if (resultingCopies > budget)
            throw new InvalidOperationException($"El alcance tiene {resultingCopies} documentos y esta fuente admite {budget} (una biblioteca publica hasta {LibraryDocumentLimit}). "
                + "Acota el alcance o retira documentos; no se modificó la copia local.");
        cancellation.ThrowIfCancellationRequested();

        // Apply to the mirror: atomic replace per file; from here on the run is not cancellable.
        progress("Actualizando la copia local");
        applied.Value = true;
        var changed = plans.Count > 0;
        foreach (var plan in plans)
        {
            var path = Path.Combine(mirror, plan.FileName);
            Wire.Require(Paths.Within(path, mirror), "Ruta de copia fuera de la carpeta espejo.");
            if (plan.Delete) { if (File.Exists(path)) File.Delete(path); continue; }
            var temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            await File.WriteAllBytesAsync(temp, plan.Write!, CancellationToken.None).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        applied.Counters = counters;
        _store.Update(state =>
        {
            state.Items[source.Id] = next.Values.OrderBy(i => i.ExternalId, StringComparer.Ordinal).ToList();
            if (changed) state.PendingPublication[source.Id] = true;
            return 0;
        });
        run = run with { Counters = counters };

        // Publish through the regular library pipeline.
        var workspace = new Workspace(_stateDirectory);
        var before = workspace.DocumentLibraries().FirstOrDefault(l => l.Id == source.LibraryId);
        run = run with { PublicationBefore = before?.PublishedId };
        applied.PublicationBefore = before?.PublishedId;
        var copies = Directory.EnumerateFiles(mirror, "*.md").Count();
        // If the embeddings provider changed (Mantenimientos → Inferencia), the copy must be re-indexed even without origin changes.
        var publishedSpace = before?.PublishedId is null ? null : workspace.GetDocumentLibraryAdministration(source.LibraryId)?.PublishedSpace;
        DocumentVectorSpace? providerSpace = null;
        if (publishedSpace is not null && _host.Embeddings is not null)
            using (var current = _host.Embeddings()) providerSpace = current?.Space;
        var spaceChanged = publishedSpace is not null && providerSpace is not null && publishedSpace != providerSpace;
        if (spaceChanged) log("info", null, null, "Cambió el proveedor de embeddings; se reindexa la copia con el nuevo espacio vectorial.");
        if (!changed && !pending && !spaceChanged && (before?.PublishedId is not null || copies == 0))
        {
            log("info", null, null, "Sin cambios en el origen; la publicación vigente sigue igual.");
            return run with { PublicationAfter = before?.PublishedId, Status = counters.Errors > 0 ? ExternalRunStatus.Partial : ExternalRunStatus.Succeeded };
        }
        if (copies == 0 && before is null)
        {
            _store.Update(state => { state.PendingPublication[source.Id] = false; return 0; });
            log("info", null, null, "No hay documentos legibles que publicar.");
            return run with { Status = counters.Errors > 0 ? ExternalRunStatus.Partial : ExternalRunStatus.Succeeded };
        }
        if (_host.Embeddings is null)
        {
            log("warning", null, null, "No hay proveedor de embeddings en este proceso; la copia local quedó lista y se publicará en la próxima ejecución con proveedor.");
            return run with { Status = ExternalRunStatus.Partial, Error = "Publicación pendiente: falta proveedor de embeddings." };
        }
        progress("Indexando y publicando");
        using var embeddings = _host.Embeddings() ?? throw new InvalidOperationException("El proveedor de embeddings no está disponible.");
        DocumentLibrarySyncReport report;
        var rounds = 0;
        do
        {
            report = await workspace.SyncDocumentLibraryAsync(source.LibraryId, mirror, embeddings, null, LibraryDocumentLimit, CancellationToken.None)
                .ConfigureAwait(false);
        } while (report.Outcome == LibrarySyncOutcome.Pending && ++rounds < 8);
        if (report.Outcome is LibrarySyncOutcome.Blocked or LibrarySyncOutcome.Pending)
            throw new InvalidOperationException("La biblioteca no pudo publicar: " + (report.Library.Blocked ?? "quedó pendiente."));
        _store.Update(state => { state.PendingPublication[source.Id] = false; return 0; });
        log("info", null, null, report.Outcome == LibrarySyncOutcome.Unchanged ? "La publicación ya estaba al día."
            : $"Publicado: {report.Library.PublishedDocuments} documento(s), {report.Library.AccessibleDocuments} accesible(s).");
        return run with { PublicationAfter = report.Library.PublishedId, Status = counters.Errors > 0 ? ExternalRunStatus.Partial : ExternalRunStatus.Succeeded };
    }

    /// <summary>Stable, path-safe mirror file name for an origin item.</summary>
    public static string FileNameFor(string externalId)
    {
        var confluence = Regex.Match(externalId, "^confluence:[^:]+:([A-Za-z0-9_~]+):page:([0-9]+)$", RegexOptions.CultureInvariant);
        if (confluence.Success) return $"confluence-{confluence.Groups[1].Value.Replace('~', '_').ToLowerInvariant()}-{confluence.Groups[2].Value}.md";
        var prefix = externalId.StartsWith("web:", StringComparison.Ordinal) ? "web" : "item";
        return prefix + "-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(externalId)))[..16] + ".md";
    }

    private static ExternalConnectorSource Require(ExternalConnectorState state, string id) =>
        state.Sources.SingleOrDefault(s => s.Id == id) ?? throw new KeyNotFoundException("La fuente no existe.");
}
