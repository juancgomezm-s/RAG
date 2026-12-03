using Rag.Core;

namespace Rag.Web;

// F7-H1/H2: la cara de producto del banco local. La persona no elige modos ni parámetros: el servidor usa el mejor modo
// disponible, y el alta de documentos (registrar, incorporar, publicar y dar visibilidad) se revisa y confirma una sola vez.
internal sealed record ProductDocumentsPlanInput(string? PlanId, bool? Visible);

internal sealed partial class LocalWorkbench
{
    private const string ProductSourceTitle = "Documentos";
    private const int ProductSyncRounds = 16;
    public int LibraryCapacity => _library is null ? Workspace.LibraryDocumentLimit : _workspace.DocumentLibraryCapacity(_library);
    public void UseExternalIndexStorage()
    {
        Wire.Require(ProductManageable, "El almacenamiento externo requiere una biblioteca nueva gestionada y una carpeta explícita.");
        _workspace.CreateExternalIndexDocumentLibrary(_library!, _librarySource!);
    }

    public bool HasGeneration => _generator is not null;

    /// <summary>
    /// Modo de consulta para la persona: síntesis con citas si hay generación, híbrida si hay embeddings y por palabras si
    /// no hay ninguno. El expediente de páginas en modo léxico manda sobre todo lo demás.
    /// </summary>
    public string AutoMode()
    {
        var searchable = _library is not null || _index is not null;
        if (_sourcePages?.LexicalOnly == true) return "lexical";
        if (searchable && _generator is not null && _embeddings is not null) return "synthesis";
        if (searchable && _embeddings is not null) return "hybrid";
        return "lexical";
    }

    public string ResolveMode(string? mode) => mode is null or "auto" ? AutoMode() : mode;

    /// <summary>
    /// Consulta de producto: el mejor modo disponible. Si la síntesis no encuentra respaldo suficiente, devuelve los pasajes
    /// más cercanos marcados como «sin respuesta», en lugar de dejar a la persona sin nada que revisar.
    /// </summary>
    public async Task<SearchResult> ProductSearchAsync(string question, CancellationToken token, bool web = false)
    {
        var result = await ProductDocumentSearchAsync(question, token);
        // F8-W: la web solo entra cuando los documentos no tienen coincidencias o no sostienen una respuesta, o si la persona la pide.
        if (_web is null) return result;
        var trigger = web ? "requested" : NeedsWeb(result) ? "fallback" : null;
        if (trigger is not null && !WebSearchAllowed)
            return result with { Web = new(_web.Configuration.Provider, _web.Configuration.Label, "", "blocked",
                "La búsqueda web no está permitida para esta biblioteca. Solo se consultaron tus documentos.", DateTimeOffset.UtcNow, trigger, []) };
        return trigger is null ? result : result with { Web = await _web.SearchAsync(question, trigger, token) };
    }

    private async Task<SearchResult> ProductDocumentSearchAsync(string question, CancellationToken token)
    {
        if (Rag.RemoteData.Admin.PointsNameQuestion.Parse(question) is not null)
            throw new InvalidOperationException("La consulta de fidelización usa su fuente de datos en Preguntar; no se envía a inferencia documental.");
        var mode = AutoMode();
        var result = await SearchWithSourcePagesAsync(new SearchInput(question, mode, null), token);
        if (mode != "synthesis" || !string.IsNullOrWhiteSpace(result.Answer)) return result;
        var passages = await SearchWithSourcePagesAsync(new SearchInput(question, "hybrid", null), token);
        return passages with { Status = passages.Citations.Count > 0 ? ProductAnswer.NoAnswerStatus : passages.Status, Message = result.Message };
    }

    /// <summary>
    /// Sin respuesta redactada y, además, sin pasajes, con pasajes que no bastan para responder, o con pasajes que solo son
    /// «parecidos»: la búsqueda semántica siempre devuelve lo más cercano, así que sin ninguna coincidencia por palabras no hay
    /// coincidencia real en los documentos.
    /// </summary>
    internal static bool NeedsWeb(SearchResult result) =>
        string.IsNullOrWhiteSpace(result.Answer) && (result.Citations.Count == 0 || result.Status == ProductAnswer.NoAnswerStatus
            || result.RetrievalTrace?.Hybrid is { LexicalMatches: 0 });

    private WebSearchClient? _web;
    public void UseWebSearch(WebSearchClient client) => _web = client;
    public WebSearchConfiguration? WebSearch => _web?.Configuration;
    public bool WebSearchAllowed => _web is not null && _web.Configuration.AllowsLibrary(_library);
    /// <summary>F8-W: prueba del proveedor desde Mantenimientos; no toca los documentos ni las conversaciones.</summary>
    public Task<WebSearchOutcome> TestWebSearchAsync(string question, CancellationToken token) =>
        WebSearchAllowed ? _web!.SearchAsync(question, "requested", token)
            : throw new InvalidOperationException("La búsqueda web no está permitida para esta biblioteca.");

    /// <summary>Documentos publicados que la persona de esta petición puede leer.</summary>
    public List<object> ProductReadableDocuments()
    {
        if (_library is null) return [];
        var admin = _workspace.GetDocumentLibraryAdministration(_library);
        return admin?.Documents.Where(d => d.Allowed && DocumentReaderScope.Allows(d.Audiences))
            .Select(d => (object)new { path = d.Document.Path, bytes = d.Document.Bytes }).ToList() ?? [];
    }

    public object ProductLibrary()
    {
        if (_library is null) return new { configured = false };
        var admin = _workspace.GetDocumentLibraryAdministration(_library);
        var status = admin?.Library;
        return new
        {
            configured = true,
            id = _library,
            published = status?.PublishedId is not null,
            documents = status?.AccessibleDocuments ?? 0,
            publishedUtc = status?.PublishedUtc,
            manageable = ManagesLibrary && _snapshotFixtures is null && _librarySource is not null
        };
    }

    private bool ProductManageable => ManagesLibrary && _library is not null && _snapshotFixtures is null && _librarySource is not null;

    /// <summary>Documentos publicados, archivos pendientes en la carpeta y límites, para la pantalla Documentos.</summary>
    // F7-H6: an indexed library admits tens of thousands of documents; the legacy storage keeps eight.

    private const int ProductDocumentsPageDefault = 200;
    private const int ProductDocumentsPageMaximum = 1000;

    public object ProductDocuments(CancellationToken token, int offset = 0, int limit = ProductDocumentsPageDefault, string? filter = null)
    {
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, ProductDocumentsPageMaximum);
        var limits = new
        {
            maxDocuments = LibraryCapacity,
            maxUploadDocuments = Workspace.LibraryDocumentLimit,
            maxFileBytes = Workspace.LibraryFileByteLimit,
            extensions = Workspace.LibraryFileExtensions.Where(e => e != ".pdf" || _extractPdf is not null).ToArray()
        };
        if (!ProductManageable)
            return new { manageable = false, limits, notice = "Esta instalación no administra una carpeta de documentos." };
        var maintenance = _workspace.DocumentMaintenance(_library!, _librarySource);
        var admin = _workspace.GetDocumentLibraryAdministration(_library!);
        // F7-H6: an indexed library can list tens of thousands of documents, so the screen pages and filters them.
        var matching = (admin?.Documents ?? []).Where(d => string.IsNullOrWhiteSpace(filter)
                || d.Document.Path.Contains(filter.Trim(), StringComparison.OrdinalIgnoreCase))
            .OrderBy(d => d.Document.Path, StringComparer.Ordinal).ToList();
        var published = admin is null ? null : matching.Skip(offset).Take(limit).Select(d => new
        {
            resourceId = d.Document.ResourceId, path = d.Document.Path, bytes = d.Document.Bytes,
            visible = d.Allowed, hiddenReason = d.Allowed ? null : d.Exclusion == "Revoked" ? "Oculto a los lectores" : "Fuera de la audiencia"
        }).ToList();
        string? problem = null;
        List<string> inFolder = [];
        try { inFolder = _workspace.PreviewDocumentSource(_library!, _librarySource, token).Select(d => d.Path).ToList(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException) { problem = ex.Message; }
        var plan = problem is null ? TryPlan(token, out problem) : null;
        return new
        {
            manageable = true, limits,
            registered = maintenance.Maintenance is not null,
            active = maintenance.Maintenance?.Active ?? true,
            published = published ?? [],
            page = new { offset, limit, total = matching.Count, all = admin?.Documents.Count ?? 0, filter },
            publishing = PublishJobView(),
            folderFiles = inFolder.Count,
            remaining = Math.Max(0, LibraryCapacity - inFolder.Count),
            plan,
            problem
        };
    }

    private sealed record ProductPlan(string PlanId, List<string> Add, List<string> Update, List<string> Remove, bool Register);

    private ProductPlan? TryPlan(CancellationToken token, out string? problem)
    {
        problem = null;
        try { return Plan(token); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException) { problem = ex.Message; return null; }
    }

    /// <summary>
    /// Lo que hará «Publicar»: registrar la fuente si hace falta, incorporar los archivos nuevos y publicar los cambios de
    /// contenido o retiradas. El identificador cambia si cambia la carpeta, el mantenimiento o la publicación.
    /// </summary>
    private ProductPlan Plan(CancellationToken token)
    {
        Wire.Require(ProductManageable, "Esta instalación no administra una carpeta de documentos.");
        var maintenance = _workspace.DocumentMaintenance(_library!, _librarySource);
        var files = _workspace.PreviewDocumentSource(_library!, _librarySource, token);
        Wire.Require(maintenance.Maintenance?.Active != false, "La fuente está desactivada. Actívala en Herramientas avanzadas › Mantenimientos.");
        var capacity = LibraryCapacity;
        Wire.Require(files.Count <= capacity,
            $"La carpeta tiene {files.Count} archivos y la biblioteca admite {capacity}. Quita archivos antes de publicar.");
        List<string> add, update = [], remove = [];
        string refreshId = "";
        if (maintenance.Maintenance is null)
        {
            var published = _workspace.GetDocumentLibraryAdministration(_library!)?.Documents.Select(d => d.Document.Path).ToHashSet(StringComparer.Ordinal) ?? [];
            add = files.Select(f => f.Path).Where(p => !published.Contains(p)).ToList();
        }
        else
        {
            var refresh = _workspace.PreviewLibraryRefresh(_library!, token);
            refreshId = refresh.Id;
            add = refresh.Unregistered.ToList();
            update = refresh.Changes.Where(c => c.Kind != "Añadida" && c.Kind != "Retirada de la publicación").Select(c => c.Path).ToList();
            remove = refresh.Changes.Where(c => c.Kind == "Retirada de la publicación").Select(c => c.Path).ToList();
            // Un archivo registrado pero aún no publicado también se publica.
            var addedPaths = add.ToHashSet(StringComparer.Ordinal);
            foreach (var path in refresh.Changes.Where(c => c.Kind == "Añadida").Select(c => c.Path))
                if (addedPaths.Add(path)) add.Add(path);
        }
        add.Sort(StringComparer.Ordinal); update.Sort(StringComparer.Ordinal); remove.Sort(StringComparer.Ordinal);
        var id = Wire.Id("product-documents-plan/1", _library!, (maintenance.Maintenance?.Revision ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            refreshId, Wire.Encode(files.Select(f => new[] { f.Path, f.Sha256 })), Wire.Encode(add), Wire.Encode(update), Wire.Encode(remove));
        return new(id, add, update, remove, maintenance.Maintenance is null);
    }

    /// <summary>Registra la fuente si aún no lo está, para poder recibir archivos.</summary>
    public void EnsureProductSourceRegistered(CancellationToken token)
    {
        Wire.Require(ProductManageable, "Esta instalación no administra una carpeta de documentos.");
        var view = _workspace.DocumentMaintenance(_library!, _librarySource);
        if (view.Maintenance is not null)
        {
            Wire.Require(view.Maintenance.Active, "La fuente está desactivada. Actívala en Herramientas avanzadas › Mantenimientos.");
            return;
        }
        ApplyMaintenance(new LibraryMaintenanceChange(LibraryMaintenanceAction.Register, 0, Guid.NewGuid(), Title: ProductSourceTitle), token);
    }

    private LibraryMaintenanceView ApplyMaintenance(LibraryMaintenanceChange change, CancellationToken token)
    {
        var preview = _workspace.PreviewDocumentMaintenance(_library!, _librarySource, change, token);
        return _workspace.ApplyDocumentMaintenance(_library!, _librarySource, change, preview.Id, token);
    }

    public object ProductPlanView(CancellationToken token)
    {
        var plan = Plan(token);
        return new
        {
            planId = plan.PlanId, add = plan.Add, update = plan.Update, remove = plan.Remove,
            nothing = plan.Add.Count + plan.Update.Count + plan.Remove.Count == 0,
            summary = Summary(plan)
        };
    }

    private static string Summary(ProductPlan plan)
    {
        var parts = new List<string>();
        if (plan.Add.Count > 0) parts.Add(plan.Add.Count == 1 ? "se incorpora 1 documento nuevo" : $"se incorporan {plan.Add.Count} documentos nuevos");
        if (plan.Update.Count > 0) parts.Add(plan.Update.Count == 1 ? "se actualiza 1 documento" : $"se actualizan {plan.Update.Count} documentos");
        if (plan.Remove.Count > 0) parts.Add(plan.Remove.Count == 1 ? "se retira 1 documento que ya no está en la carpeta" : $"se retiran {plan.Remove.Count} documentos que ya no están en la carpeta");
        return parts.Count == 0 ? "No hay cambios que publicar: la biblioteca coincide con la carpeta." : char.ToUpperInvariant(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
    }

    /// <summary>
    /// Ejecuta el plan revisado: registra, incorpora, publica por lotes y, si la persona lo pidió, deja visibles para los
    /// lectores los documentos nuevos. Si la carpeta cambió desde la vista previa, no hace nada y pide revisar otra vez.
    /// </summary>
    public async Task<object> ProductPublishAsync(ProductDocumentsPlanInput input, CancellationToken token)
    {
        Wire.Require(input.PlanId is { Length: 64 } && input.Visible.HasValue, "Revisa la vista previa antes de publicar.");
        var plan = Plan(token);
        Wire.Require(plan.PlanId == input.PlanId, "La carpeta o la biblioteca cambió desde la vista previa. Revísala de nuevo.");
        if (plan.Register) EnsureProductSourceRegistered(token);
        if (_workspace.IsIndexedDocumentLibrary(_library!)) return StartIndexedPublish(plan, input.Visible == true, token);
        var added = new List<string>();
        foreach (var path in plan.Add)
        {
            var view = _workspace.DocumentMaintenance(_library!, _librarySource);
            if (view.Maintenance!.Documents.Values.Any(d => d.Path == path)) { added.Add(path); continue; }
            ApplyMaintenance(new LibraryMaintenanceChange(LibraryMaintenanceAction.Add, view.Maintenance.Revision, Guid.NewGuid(), Path: path), token);
            added.Add(path);
        }
        return await FinishProductPublishAsync(plan, added, input.Visible == true, ProductSyncRounds, token);
    }

    private async Task<object> FinishProductPublishAsync(ProductPlan plan, List<string> added, bool makeVisible, int rounds,
        CancellationToken token, Action<int>? publicationReady = null)
    {
        var indexed = _workspace.IsIndexedDocumentLibrary(_library!);
        DocumentLibrarySyncReport? report = null;
        for (var round = 0; round < rounds; round++)
        {
            var refresh = _workspace.PreviewLibraryRefresh(_library!, token);
            report = await SyncAsync(new LibrarySyncInput(indexed ? LibraryCapacity : Workspace.LibraryDocumentLimit, refresh.Id), token);
            if (report.Outcome is not LibrarySyncOutcome.Pending) break;
        }
        Wire.Require(report is not null && report.Outcome is LibrarySyncOutcome.Published or LibrarySyncOutcome.Unchanged,
            report?.Library.Blocked is { } blocked ? "La publicación quedó bloqueada: " + blocked : "La publicación no terminó. Vuelve a intentarlo.");
        // Sealing clears Pending. Retain the actual published count before visual preparation finishes.
        publicationReady?.Invoke(report!.Library.PublishedDocuments);
        var shown = new List<string>();
        if (makeVisible && report!.Library.PublishedId is { } publication)
        {
            var admin = _workspace.GetDocumentLibraryAdministration(_library!)!;
            var addedSet = added.ToHashSet(StringComparer.Ordinal);
            var hiddenNew = admin.Documents.Where(d => addedSet.Contains(d.Document.Path) && !d.Allowed && d.Exclusion == "Revoked").ToList();
            if (indexed && hiddenNew.Count > 0)
            {
                // One state change for the whole batch instead of one per document.
                _workspace.SetPublishedDocumentLibraryAccessBatch(_library!, publication, hiddenNew.Select(d => d.Document.ResourceId).ToList(), true);
                shown.AddRange(hiddenNew.Select(d => d.Document.Path));
            }
            else foreach (var doc in hiddenNew)
            {
                _workspace.SetPublishedDocumentLibraryAccess(_library!, publication, doc.Document.ResourceId, false, true);
                shown.Add(doc.Document.Path);
            }
        }
        // Reuse the existing SHA-bound extractor after visibility is applied; never regenerate on query.
        var figures = _figurePython is not null && _figureWorker is not null
            ? await PrepareCurrentPdfCardsAsync(report!, token) : [];
        var final = _workspace.GetDocumentLibraryAdministration(_library!)!.Library;
        return new
        {
            outcome = report!.Outcome.ToString(),
            added, updated = plan.Update, removed = plan.Remove, visible = shown, pdfPreparation = figures,
            hidden = added.Except(shown, StringComparer.Ordinal).ToList(),
            library = new { documents = final.PublishedDocuments, accessible = final.AccessibleDocuments, publishedUtc = final.PublishedUtc },
            message = makeVisible || added.Count == 0
                ? "Publicado. Los documentos ya se pueden consultar."
                : "Publicado. Los documentos nuevos quedan ocultos a los lectores hasta que los hagas visibles."
        };
    }

    // ---- F7-H6: publicación en segundo plano de bibliotecas indexadas.

    private sealed class ProductPublishJob
    {
        public required string Id { get; init; }
        public required DateTimeOffset StartedUtc { get; init; }
        public required int Planned { get; init; }
        public volatile int PublishedDocuments = -1;
        public volatile string State = "Running";
        public object? Result;
        public string? Error;
        public DateTimeOffset? FinishedUtc;
    }

    private readonly object _publishJobGate = new();
    private ProductPublishJob? _publishJob;

    /// <summary>
    /// Registra los archivos nuevos por lotes y publica en segundo plano: con decenas de miles de documentos la ingesta
    /// dura más que una solicitud. La sincronización guarda su avance, así que un reinicio la retoma al volver a publicar.
    /// Las consultas siguen usando la publicación anterior hasta que la nueva queda completa.
    /// </summary>
    private object StartIndexedPublish(ProductPlan plan, bool makeVisible, CancellationToken token)
    {
        lock (_publishJobGate)
            Wire.Require(_publishJob?.State != "Running", "Ya hay una publicación en curso. Espera a que termine.");
        var added = new List<string>();
        var pending = new List<string>();
        var maintained = _workspace.DocumentMaintenance(_library!, _librarySource).Maintenance!.Documents.Values
            .Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var path in plan.Add)
            (maintained.Contains(path) ? added : pending).Add(path);
        foreach (var chunk in pending.Chunk(Workspace.MaintenanceBatchMaximumDocuments))
        {
            var revision = _workspace.DocumentMaintenance(_library!, _librarySource).Maintenance!.Revision;
            _workspace.AddDocumentMaintenanceBatch(_library!, _librarySource, revision, Guid.NewGuid(), chunk, token);
            added.AddRange(chunk);
        }
        var job = new ProductPublishJob { Id = Guid.NewGuid().ToString("N"), StartedUtc = DateTimeOffset.UtcNow, Planned = plan.Add.Count + plan.Update.Count };
        lock (_publishJobGate)
        {
            Wire.Require(_publishJob?.State != "Running", "Ya hay una publicación en curso. Espera a que termine.");
            _publishJob = job;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                // Not tied to the request: closing the page must not stop the ingestion. Rounds continue while it advances.
                job.Result = await FinishProductPublishAsync(plan, added, makeVisible, int.MaxValue, CancellationToken.None,
                    count => job.PublishedDocuments = count);
                job.State = "Done";
            }
            catch (Exception ex)
            {
                job.Error = ex is InvalidOperationException or ArgumentException or IOException
                    ? ex.Message : "La publicación se detuvo por un error inesperado. Vuelve a publicar para retomarla.";
                job.State = "Failed";
            }
            finally { job.FinishedUtc = DateTimeOffset.UtcNow; }
        });
        return new
        {
            background = true, job = job.Id, added, updated = plan.Update, removed = plan.Remove,
            message = "Publicando en segundo plano. Puedes seguir consultando la publicación anterior mientras tanto."
        };
    }

    /// <summary>Avance de la publicación en segundo plano, o null si no hubo ninguna desde que arrancó la Web.</summary>
    public object? PublishJobView()
    {
        ProductPublishJob? job;
        lock (_publishJobGate) job = _publishJob;
        if (job is null || _library is null) return null;
        var status = _workspace.DocumentLibraries().SingleOrDefault(l => l.Id == _library);
        var publishedDocuments = job.PublishedDocuments;
        return new
        {
            job = job.Id, state = job.State, startedUtc = job.StartedUtc, finishedUtc = job.FinishedUtc, planned = job.Planned,
            completed = publishedDocuments >= 0 ? publishedDocuments : status?.Completed ?? 0,
            remaining = publishedDocuments >= 0 ? 0 : status?.Remaining ?? 0, blocked = status?.Blocked,
            error = job.Error, result = job.State == "Done" ? job.Result : null
        };
    }

    /// <summary>Cambia la visibilidad de un documento publicado para los lectores, con el estado esperado.</summary>
    public object ProductVisibility(string resourceId, bool visible)
    {
        Wire.Require(ProductManageable, "Esta instalación no administra una carpeta de documentos.");
        var admin = _workspace.GetDocumentLibraryAdministration(_library!) ?? throw new InvalidOperationException("La biblioteca aún no tiene publicación.");
        var doc = admin.Documents.SingleOrDefault(d => d.Document.ResourceId == resourceId) ?? throw new KeyNotFoundException();
        Wire.Require(admin.Library.PublishedId is not null, "La biblioteca aún no tiene publicación.");
        if (doc.Allowed != visible)
            _workspace.SetPublishedDocumentLibraryAccess(_library!, admin.Library.PublishedId!, resourceId, doc.Allowed, visible);
        return new { resourceId, visible };
    }
}
