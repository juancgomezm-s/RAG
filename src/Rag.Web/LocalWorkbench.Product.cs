using Rag.Core;

namespace Rag.Web;

// F7-H1/H2: la cara de producto del banco local. La persona no elige modos ni parámetros: el servidor usa el mejor modo
// disponible, y el alta de documentos (registrar, incorporar, publicar y dar visibilidad) se revisa y confirma una sola vez.
internal sealed record ProductDocumentsPlanInput(string? PlanId, bool? Visible);

internal sealed partial class LocalWorkbench
{
    private const string ProductSourceTitle = "Documentos";
    private const int ProductSyncRounds = 16;
    public int LibraryCapacity => _library is null ? Workspace.LibraryDocumentLimit
        : _workspace.DocumentLibraryCapacity(_library, indexedWhenNew: ProductManageable);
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
        if (_codeRelations?.Search(question, token) is {} relation) return relation;
        var result = NoteAbsentSubject(AnswerAmounts.Note(QualifyUnansweredPassages(await ProductDocumentSearchAsync(question, token))));
        // An inference failure is not permission to send this question to an external fallback.
        if (result.Reason == "InferenceUnavailable" && !web) return result;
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
        if (mode == "lexical") return SelectQuestionWalkthrough(question,
            await SearchWithSourcePagesAsync(new SearchInput(question, mode, null) { ProductSupport = true }, token), token);
        SearchResult result;
        try
        {
            result = await SearchWithSourcePagesAsync(new SearchInput(question, mode, null) { ProductSupport = true }, token);
            if (mode != "synthesis" || !string.IsNullOrWhiteSpace(result.Answer)) return SelectQuestionWalkthrough(question,result,token);
            var passages = await SearchWithSourcePagesAsync(new SearchInput(question, "hybrid", null) { ProductSupport = true }, token);
            result = passages with { Status = passages.Citations.Count > 0 ? ProductAnswer.NoAnswerStatus : passages.Status, Message = result.Message, Reason = result.Reason, AbsentSubject = result.AbsentSubject, AbsentFrom = result.AbsentFrom };
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException
            || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            // A fresh lexical retrieval still checks the current publication, ACL, bytes and page bindings.
            // Its errors propagate. Never turn an unverified model response into an answer.
            var passages = await SearchWithSourcePagesAsync(new SearchInput(question, "lexical", null) { ProductSupport = true }, token);
            var diagnostic = error is DocumentInferenceException failure ? failure.Code switch
            {
                "ProviderUnavailable" => "El proveedor local no responde; el administrador debe comprobar el motor configurado. ",
                "ProviderTimeout" => "El proveedor agotó su tiempo de respuesta; intenta de nuevo o pide al administrador revisar su disponibilidad. ",
                "ModelIdentityRejected" => "No se verificó el modelo y la huella configurados; el administrador debe revisar el perfil. ",
                "ProviderAccessRejected" => "El proveedor rechazó el acceso; el administrador debe revisar su autorización. ",
                "GenerationRejected" => "El modelo devolvió una respuesta incompleta o no admitida; no se presenta como respuesta. ",
                _ => "El proveedor devolvió una respuesta no válida; el administrador debe revisar su diagnóstico. "
            } : "El administrador debe revisar el diagnóstico de recuperación, contexto y proveedor. ";
            result = passages with { Status = "EvidenceOnly", Answer = null, Claims = null, Reason = "InferenceUnavailable",
                Message = passages.Citations.Count > 0 || passages.SourcePage?.Citation is not null
                    ? "No se pudo redactar una respuesta. " + diagnostic + "Se muestran los pasajes verificados, sin respuesta generada."
                    : "No se pudo redactar una respuesta y no se recuperaron pasajes verificables. " + diagnostic };
        }
        return SelectQuestionWalkthrough(question,result,token);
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

    public object ProductDocuments(CancellationToken token, int offset = 0, int limit = ProductDocumentsPageDefault, string? filter = null, bool listOnly = false, bool onlyUnreadable = false)
    {
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, ProductDocumentsPageMaximum);
        var extensions = Workspace.LibraryFileExtensions.Where(e => e != ".pdf" || _extractPdf is not null).ToArray();
        var limits = new
        {
            maxDocuments = LibraryCapacity,
            // Limits of a single /api/documents/upload request; the screen uses upload sessions and the limit of each format.
            maxUploadDocuments = Workspace.LibraryDocumentLimit,
            maxFileBytes = Workspace.LibraryFileByteLimit,
            fileBytes = extensions.ToDictionary(e => e, e => _library is null ? Workspace.LibraryFileByteLimit
                : _workspace.DocumentLibraryFileLimit(_library, "x" + e, indexedWhenNew: ProductManageable)),
            pieceBytes = Workspace.UploadChunkBytes / 2,
            declareFiles = Workspace.UploadDeclarationLimit,
            excludedFolders = Workspace.LibraryExcludedFolders,
            extensions
        };
        if (!ProductManageable)
            return new { manageable = false, limits, notice = "Esta instalación no administra una carpeta de documentos." };
        // F7-H6: an indexed library can list tens of thousands of documents, so the screen pages and filters them.
        var selected = _workspace.ListDocumentLibraryAdministrationPage(_library!, offset, limit, filter, onlyUnreadable);
        var published = selected?.Documents.Select(d => new
        {
            resourceId = d.Document.ResourceId, path = d.Document.Path, bytes = d.Document.Bytes,
            visible = d.Allowed, hiddenReason = d.Allowed ? null : d.Exclusion == "Revoked" ? "Oculto a los lectores" : "Fuera de la audiencia",
            unreadable = d.Unreadable is null ? null : Workspace.LibraryUnreadableReason(d.Unreadable)
        }).ToList();
        var page = new { offset, limit, total = selected?.Total ?? 0, all = selected?.All ?? 0, filter, unreadable = selected?.Unreadable ?? 0, onlyUnreadable };
        // Moving between pages does not look at the folder again: reading and hashing its files is what made it slow.
        if (listOnly) return new { manageable = true, published = published ?? [], page };
        string? problem = null;
        List<string> inFolder = [];
        try { inFolder = _workspace.PreviewDocumentSource(_library!, _librarySource, token, indexedWhenNew: true).Select(d => d.Path).ToList(); }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or IOException) { problem = ex.Message; }
        var plan = problem is null ? TryPlan(token, out problem) : null;
        return new
        {
            manageable = true, limits,
            registered = selected?.Maintained ?? false,
            active = selected?.Active ?? true,
            published = published ?? [],
            page,
            publishing = PublishJobView(),
            folderFiles = inFolder.Count,
            remaining = Math.Max(0, LibraryCapacity - inFolder.Count),
            plan,
            problem
        };
    }

    private sealed record ProductPlan(string PlanId, List<string> Add, List<string> Update, List<string> Remove, bool Register,
        long AccessRevision=0,string SourceSha256="")
    {
        /// <summary>De los que se actualizan, los que no cambiaron pero ahora se cortan por páginas y secciones.</summary>
        public List<string> Reread { get; init; } = [];
    }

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
        var files = _workspace.PreviewDocumentSource(_library!, _librarySource, token, indexedWhenNew: true);
        Wire.Require(maintenance.Maintenance?.Active != false, "La fuente está desactivada. Actívala en Herramientas avanzadas › Mantenimientos.");
        var capacity = LibraryCapacity;
        Wire.Require(files.Count <= capacity,
            $"La carpeta tiene {files.Count} archivos y la biblioteca admite {capacity}. Quita archivos antes de publicar.");
        List<string> add, update = [], remove = [], reread = [];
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
            reread = refresh.Changes.Where(c => c.Kind == Workspace.RereadChange).Select(c => c.Path).Order(StringComparer.Ordinal).ToList();
            // Un archivo registrado pero aún no publicado también se publica.
            var addedPaths = add.ToHashSet(StringComparer.Ordinal);
            foreach (var path in refresh.Changes.Where(c => c.Kind == "Añadida").Select(c => c.Path))
                if (addedPaths.Add(path)) add.Add(path);
        }
        add.Sort(StringComparer.Ordinal); update.Sort(StringComparer.Ordinal); remove.Sort(StringComparer.Ordinal);
        var accessRevision=_workspace.DocumentLibraryAccessRevision(_library!);
        var sourceSha256=Wire.Id(Wire.Encode(files.Select(f=>new[]{f.Path,f.Sha256})));
        var id = Wire.Id("product-documents-plan/2", _library!, accessRevision.ToString(System.Globalization.CultureInfo.InvariantCulture), (maintenance.Maintenance?.Revision ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            refreshId, Wire.Encode(files.Select(f => new[] { f.Path, f.Sha256 })), Wire.Encode(add), Wire.Encode(update), Wire.Encode(remove));
        return new(id, add, update, remove, maintenance.Maintenance is null,accessRevision,sourceSha256) { Reread = reread };
    }

    /// <summary>Registra la fuente si aún no lo está, para poder recibir archivos.</summary>
    public void EnsureProductSourceRegistered(CancellationToken token)
    {
        Wire.Require(ProductManageable, "Esta instalación no administra una carpeta de documentos.");
        var view = _workspace.DocumentMaintenance(_library!, _librarySource);
        if (view.Status is null)
            _workspace.RegisterIndexedDocumentLibrary(_library!, _librarySource!);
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
            planId = plan.PlanId, add = plan.Add, update = plan.Update.Except(plan.Reread).ToList(), remove = plan.Remove, reread = plan.Reread,
            nothing = plan.Add.Count + plan.Update.Count + plan.Remove.Count == 0,
            summary = Summary(plan)
        };
    }

    private static string Summary(ProductPlan plan)
    {
        var parts = new List<string>();
        if (plan.Add.Count > 0) parts.Add(plan.Add.Count == 1 ? "se incorpora 1 documento nuevo" : $"se incorporan {plan.Add.Count} documentos nuevos");
        var changed = plan.Update.Count - plan.Reread.Count;
        if (changed > 0) parts.Add(changed == 1 ? "se actualiza 1 documento" : $"se actualizan {changed} documentos");
        if (plan.Reread.Count > 0) parts.Add(plan.Reread.Count == 1 ? "se vuelve a leer por páginas y secciones 1 documento que no cambió"
            : $"se vuelven a leer por páginas y secciones {plan.Reread.Count} documentos que no cambiaron");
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
        using var legacyProducer = _workspace.HoldDocumentLibraryPublish(_library!);
        Wire.Require(!_workspace.IsIndexedDocumentLibrary(_library!), "El almacenamiento cambió; revisa una nueva vista previa.");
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
        Wire.Require(!indexed,"La publicación indexada requiere su trabajo durable.");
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
            foreach (var doc in hiddenNew)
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

    // Durable indexed jobs; reads never launch work. Resume is an authorized explicit action.
    private readonly object _publishJobGate=new();
    private Guid? _localPublish;
    private CancellationTokenSource? _publishCancellation;
    internal Action<string>? ProductPublishCheckpoint {get;set;}
    private string ProductPublishProfile=>Wire.Id(Wire.Encode(_embeddings!.Space));

    private object StartIndexedPublish(ProductPlan plan,bool makeVisible,CancellationToken token,IDisposable? ownedLease=null,Guid? wikipediaImport=null)
    {
        token.ThrowIfCancellationRequested();
        var lease=ownedLease??_workspace.HoldDocumentLibraryPublish(_library!);
        try {
            var job=_workspace.BeginDocumentLibraryPublish(_library!,_librarySource!,plan.PlanId,plan.SourceSha256,
                ProductPublishProfile,plan.AccessRevision,makeVisible,plan.Add,plan.Update,plan.Remove,token,wikipediaImport);
            LaunchProductPublish(job,lease);
            return new{background=true,job=job.Id.ToString("D"),added=job.Added,updated=job.Updated,removed=job.Removed,
                message="Publicando en segundo plano. Puedes seguir consultando la publicación anterior mientras tanto."};
        }catch{lease.Dispose();throw;}
    }
    public bool ProductPublishRequiresAdmin(Guid id)
    {
        Wire.Require(ProductManageable,"La publicación no está habilitada.");
        var job=_workspace.ReadDocumentLibraryPublishJob(_library!);
        Wire.Require(job?.Id==id,"Cambió el trabajo. Recarga Documentos.");return job!.MakeVisible;
    }
    public object ResumeProductPublish(Guid id,CancellationToken token)
    {
        Wire.Require(ProductManageable,"La publicación no está habilitada.");token.ThrowIfCancellationRequested();
        var lease=_workspace.HoldDocumentLibraryPublish(_library!);
        try{
            Wire.Require(_workspace.DocumentMaintenance(_library!,_librarySource).Status is not null,"La biblioteca no está disponible.");
            Wire.Require(_store.Read(s=>s.DocumentLibraries![_library!].Root)==_librarySource,"La carpeta configurada no corresponde al trabajo guardado.");
            var job=_workspace.ResumeDocumentLibraryPublish(_library!,id,ProductPublishProfile);
            LaunchProductPublish(job,lease);return new{background=true,job=id.ToString("D"),message="Reanudando el mismo trabajo y su opción original."};
        }catch(DocumentPublishConflictException){_workspace.StopDocumentLibraryPublish(_library!,id,"Conflict");lease.Dispose();throw;}
        catch{lease.Dispose();throw;}
    }
    public object CancelProductPublish(Guid id)
    {
        Wire.Require(ProductManageable,"La publicación no está habilitada.");
        _workspace.StopDocumentLibraryPublish(_library!,id,"Cancelled");
        lock(_publishJobGate)if(_localPublish==id)_publishCancellation?.Cancel();
        return new{job=id.ToString("D"),message="Trabajo cancelado. Se conserva lo que ya quedó publicado; no se reaplica visibilidad."};
    }
    private void LaunchProductPublish(LibraryProductPublishJob job,IDisposable lease)
    {
        var cancellation=new CancellationTokenSource();lock(_publishJobGate){_localPublish=job.Id;_publishCancellation=cancellation;}
        _=Task.Run(async()=>{
            try{
                using var operation=_workspace.UseDocumentLibraryPublishJob(_library!,job.Id);
                var token=cancellation.Token;
                if(job.Stage=="Registering"){
                    ProductPublishCheckpoint?.Invoke("BeforeRegistration");
                    var maintained=_workspace.DocumentMaintenance(_library!,_librarySource).Maintenance!.KnownPaths.Keys.ToHashSet(StringComparer.Ordinal);
                    foreach(var chunk in job.Registration.Where(p=>!maintained.Contains(p)).Chunk(Workspace.MaintenanceBatchMaximumDocuments)){
                        token.ThrowIfCancellationRequested();job=_workspace.ReadDocumentLibraryPublishJob(_library!)!;
                        _workspace.AddDocumentMaintenanceBatch(_library!,_librarySource,job.MaintenanceRevision,Guid.NewGuid(),chunk,token,job.Id);
                        ProductPublishCheckpoint?.Invoke("AfterRegistrationBatch");
                    }
                    job=_workspace.ReadyDocumentLibraryPublish(_library!,job.Id,token);
                }
                if(job.Stage=="Syncing"){
                    ProductPublishCheckpoint?.Invoke("BeforeSync");
                    var prior=-1;
                    while(true){
                        token.ThrowIfCancellationRequested();
                        Wire.Require(_workspace.ReadDocumentLibraryPublishJob(_library!)?.State=="Running","El trabajo fue detenido.");
                        var refresh=_workspace.PreviewLibraryRefresh(_library!,token);
                        var report=await SyncAsync(new LibrarySyncInput(LibraryCapacity,refresh.Id),token);
                        if(report.Outcome is LibrarySyncOutcome.Published or LibrarySyncOutcome.Unchanged)break;
                        if(report.Outcome!=LibrarySyncOutcome.Pending)throw new DocumentPublishConflictException("La fuente cambió; revisa el trabajo.");
                        if(report.Library.Completed<=prior)throw new IOException("No progress");prior=report.Library.Completed;
                    }
                    job=_workspace.ReadDocumentLibraryPublishJob(_library!)!;
                }
                token.ThrowIfCancellationRequested();ProductPublishCheckpoint?.Invoke("BeforeFigures");
                var status=_workspace.GetDocumentLibraryAdministration(_library!)!.Library;
                Wire.Require(job.Stage=="PreparingFigures"&&status.PublishedId==job.PublicationId,"La publicación del trabajo cambió.");
                var figures=_figurePython is not null&&_figureWorker is not null
                    ?await PrepareCurrentPdfCardsAsync(new(LibrarySyncOutcome.Published,status),token):[];
                ProductPublishCheckpoint?.Invoke("AfterFigures");
                _workspace.CompleteDocumentLibraryPublish(_library!,job.Id,figures.Select(p=>new LibraryProductPdfProgress(p.Path,p.State,p.Count,p.Reused)).ToList());
            }
            catch(OperationCanceledException){_workspace.StopDocumentLibraryPublish(_library!,job.Id,"Cancelled");}
            catch(DocumentPublishConflictException){_workspace.StopDocumentLibraryPublish(_library!,job.Id,"Conflict");}
            catch(Exception){_workspace.StopDocumentLibraryPublish(_library!,job.Id,"Failed");}
            finally{lock(_publishJobGate){if(_localPublish==job.Id){_localPublish=null;_publishCancellation=null;}}cancellation.Dispose();lease.Dispose();}
        });
    }
    public object? PublishJobView()
    {
        if(!ProductManageable)return null;
        // Read phase and producer ownership under the same state lock: a producer
        // commits Done before releasing its lease, so completion cannot look like interruption.
        var snapshot=_store.Read(s=>{var library=s.DocumentLibraries?.GetValueOrDefault(_library!);
            return (Library:library,Busy:library?.ProductPublish is not null&&_workspace.DocumentLibraryPublishIsRunning(_library!));});
        var current=snapshot.Library;var job=current?.ProductPublish;if(job is null||current is null)return null;
        var displaced=job.SealedSequence is {} sequence&&(sequence!=current.PublicationSequence||job.PublicationId!=current.Published?.Manifest.Id);
        var state=displaced?"Superseded":job.State=="Running"&&!snapshot.Busy?"Interrupted":job.State;
        var sealedJob=job.Stage is "PreparingFigures" or "Complete";
        var status=_workspace.GetDocumentLibraryAdministration(_library!)!.Library;
        var addedSet=job.Added.ToHashSet(StringComparer.Ordinal);
        var visible=sealedJob&&!displaced?_workspace.GetDocumentLibraryAdministration(_library!)!.Documents
            .Where(d=>d.Allowed&&addedSet.Contains(d.Document.Path)).Select(d=>d.Document.Path).ToList():[];
        var error=state switch{"Interrupted" when sealedJob=>"La publicación quedó sellada; reanuda su preparación pendiente. Se conservan los permisos actuales.",
            "Failed" when sealedJob=>"La publicación quedó sellada, pero falta confirmar su preparación final. Reanuda el mismo trabajo.",
            "Interrupted"=>"El proceso se interrumpió. Puedes reanudar el mismo trabajo.","Failed"=>"El trabajo falló. Revisa la fuente y reanuda el mismo trabajo.",
            "Conflict"=>"Cambió la fuente, la publicación o el acceso. Revisa una nueva publicación.","Cancelled"=>"Trabajo cancelado. No se reaplica visibilidad.",
            "Superseded"=>"Otra publicación desplazó este trabajo; no se sustituye su evidencia.",_=>null};
        return new{job=job.Id.ToString("D"),state,stage=job.Stage,startedUtc=job.StartedUtc,finishedUtc=job.FinishedUtc,planned=job.Added.Count+job.Updated.Count,
            completed=sealedJob&&!displaced?status.PublishedDocuments:status.Completed,remaining=sealedJob&&!displaced?0:status.Remaining,blocked=(string?)null,error,
            canResume=state is "Interrupted" or "Failed",requiresAdmin=job.MakeVisible,
            progress=state=="Running"?_workspace.DocumentLibraryStagingProgress(_library!):null,
            result=state=="Done"?(object)new{outcome="Published",added=job.Added,updated=job.Updated,removed=job.Removed,visible,
                hidden=job.Added.Except(visible,StringComparer.Ordinal).ToList(),pdfPreparation=job.PdfPreparation,
                library=new{documents=status.PublishedDocuments,accessible=status.AccessibleDocuments,publishedUtc=status.PublishedUtc},
                message=job.PdfPreparation.Any(p=>p.State is "Partial" or "Failed" or "AccessRevoked")
                    ?"Publicado. Hay ilustraciones incompletas o no disponibles; se conservan los permisos vigentes."
                    :"Publicado. La visibilidad actual conserva los permisos vigentes."}:null};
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
