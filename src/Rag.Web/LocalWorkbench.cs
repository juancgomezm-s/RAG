using System.Security.Cryptography;
using Rag.Core;

namespace Rag.Web;

internal sealed record SearchInput(string? Query, string? Mode, string? ResultId, Guid? ReviewId = null, bool ExpandDocxTableRows = false, int DocxRowMaxSegments = 3, int DocxRowMaxUtf8Bytes = 6500, int MaxQueryTerms = 16,
    int? TopK = null, int? LexicalWindow = null, int? VectorWindow = null, double? MinCosine = null, int? NeighborRadius = null, int? MaxResources = null,
    ResourceEligibilityRule? Prefilter = null, bool IncludeResourceFields = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool ProductSupport { get; init; }
}
internal sealed record LibraryPdfPreviewTokenInput(string? ResourceId, string? Token);
internal sealed record LibrarySyncInput(int? MaxDocuments, string? PreviewId = null, bool StructuredPdf = false,
    List<LibraryPdfPreviewTokenInput>? PdfPreviewTokens = null, bool PrepareProductCards = false);
internal sealed record LibraryMaintenanceInput(LibraryMaintenanceChange? Change, string? PreviewId = null);
internal sealed record LibraryIngestionBudgetPreviewInput(LibraryIngestionBudgetChange? Change);
internal sealed record LibraryIngestionBudgetApplyInput(LibraryIngestionBudgetChange? Change, string? PreviewId);
internal sealed record LibraryAccessInput(string? PublicationId, string? ResourceId, bool? ExpectedAllowed, bool? Allowed);
internal sealed record LibraryReadAudiencesInput(string? PublicationId, string? ResourceId, List<string>? ExpectedAudiences, List<string>? Audiences);
internal sealed record CitationView(string ResultId, string Id, string SourceId, string UnitPath, string SnapshotId,
    int? Page, long? ByteOffset, long? ByteLength, string Text, string? Link)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueryCodeEvidence? Code { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? QueryWordMatch { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WikipediaOrigin? Wikipedia { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentCsvLocator? Csv { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentXlsxLocator? Xlsx { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentDocxLocator? Docx { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceSha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Walkthrough { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SourcePageOrigin? SourcePage { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<ResourceFieldView>? ResourceFields { get; init; }
}
internal sealed record AnswerDetails(bool RankingLimited, bool PartialCorpus, int ContextOmissions, int PromptOmissions,
    int PromptUtf8Bytes, int MaxPromptUtf8Bytes);
internal sealed record AnswerClaimEvidenceView(string EvidenceId, string Quote);
internal sealed record AnswerClaimView(string Text, string EvidenceId, string Quote)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AnswerClaimEvidenceView>? Evidence { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EvidenceVersion { get; init; }
}
internal sealed record SearchResult(string Mode, string Status, string Message, string? IndexSha256, List<CitationView> Citations,
    AnswerDetails? Details = null, string? Answer = null, List<AnswerClaimView>? Claims = null,
    string? Reason = null, Guid? ReviewId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    RetrievalTraceView? RetrievalTrace = null)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public QueryCodeEvidence? CodeContext {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RetrievalConfigurationView? RetrievalConfiguration { get; init; }

    /// <summary>What was asked about, when no document says it with that word.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AbsentSubject { get; init; }
    /// <summary>The product or thing named in the question, when only its passages were looked at for that.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AbsentFrom { get; init; }
    /// <summary>The unit whose price was asked for, when the cited passages give a price but not for that unit.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? UnpricedUnit { get; init; }

    // Request-local selection captured before SearchLibraryAsync disposes its
    // scope. PDF enrichment must use the same resources, without a new preview.
    [System.Text.Json.Serialization.JsonIgnore]
    public DocumentQueryPrefilter? QueryPrefilter { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ReviewCapture? Capture { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentSynthesisTrace? SynthesisTrace { get; init; }
    /// <summary>F8-W: resultados web de respaldo, separados de las citas documentales.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public WebSearchOutcome? Web { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SourcePageAnswer? SourcePage { get; init; }
}

internal sealed partial class LocalWorkbench
{
    private static readonly string LegacyPdfExtractor = LocalDoclingWorker.StructuredExtractor[..
        LocalDoclingWorker.StructuredExtractor.LastIndexOf("/structured.", StringComparison.Ordinal)];
    private readonly Workspace _workspace;

    /// <summary>
    /// F6-H2 (SEG-022): documentos que hoy se pueden mostrar. Una ruta revocada, fuera de la audiencia o que ya no está en la
    /// publicación vigente no es visible. Sin biblioteca (índice fijo), las citas guardadas siguen visibles.
    /// </summary>
    public Func<string, bool> CitationVisibility()
    {
        if (_library is null) return _ => true;
        var admin = _workspace.GetDocumentLibraryAdministration(_library);
        if (admin is null) return _ => true;
        var allowed = admin.Documents.Where(d => d.Allowed && DocumentReaderScope.Allows(d.Audiences)).Select(d => d.Document.Path).ToHashSet(StringComparer.Ordinal);
        return path => allowed.Contains(path);
    }
    private readonly WorkspaceStore _store;
    private readonly DocumentHybridIndex? _index;
    private DocumentEmbeddingConfiguration? _embeddings; // replaceable from Mantenimientos → Inferencia
    private DocumentGenerationConfiguration? _generator; // replaceable from Mantenimientos → Inferencia
    private readonly string? _library;
    private readonly string? _librarySource;
    private readonly Func<string, CancellationToken, Task<DocumentPdfReport>>? _extractPdf;
    private readonly Func<string, string, CancellationToken, Task<DocumentPdfReport>>? _extractPdfByExtractor;
    private readonly LibraryPdfBytesExtractor? _extractPdfFromBytes;
    private readonly DocumentPdfWindowExtractor? _extractPdfWindows;
    private readonly SnapshotFixtureOperations? _snapshotFixtures;
    public bool ManagesLibrary { get; }

    public LocalWorkbench(string state, string? index, string? provider, string? generator, string? library,
        bool manageLibrary, string? source, string? python, string? worker, SnapshotFixtureOperations? snapshotFixtures = null,
        DocumentInferenceProviders? providers = null)
    {
        var directory = Paths.Full(state);
        var exists = File.Exists(Path.Combine(directory, "workspace.json"));
        Wire.Require(exists || manageLibrary && source is not null, "Indique un estado existente o una carpeta explícita para la biblioteca nueva.");
        Wire.Require(index is null || library is null, "Elija --index o --library.");
        Wire.Require(library is null || provider is not null, "Indique --provider para la biblioteca publicada.");
        Wire.Require(!manageLibrary || library is { Length: >= 1 and <= 64 }
            && library.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'), "La gestión requiere --library con un identificador válido.");
        Wire.Require(manageLibrary || source is null && python is null && worker is null,
            "La carpeta y Docling requieren --manage-library true.");
        Wire.Require((python is null) == (worker is null), "Configure juntos --python y --worker.");
        Wire.Require(index is not null || library is not null || provider is null && generator is null,
            "Indique --index o --library para configurar modelos.");
        Wire.Require(generator is null || provider is not null, "Indique --provider junto con --generator.");
        _workspace = new Workspace(directory);
        _store = new WorkspaceStore(directory);
        _reviews = new ReviewStore(Path.Combine(directory, "answer-reviews"));
        _snapshotFixtures = snapshotFixtures;
        _library = snapshotFixtures?.LibraryId ?? library;
        ManagesLibrary = manageLibrary;
        providers ??= DocumentInferenceProviders.Default;
        if (source is not null)
        {
            _librarySource = Paths.Full(source);
            Paths.Separate(_librarySource, directory);
            Paths.NoLinks(_librarySource);
        }
        if (python is not null)
        {
            var interpreter = ConfiguredFile(python);
            var script = ConfiguredFile(worker!);
            var figuresScript=Path.Combine(Path.GetDirectoryName(script)!,"figures.py");
            if(File.Exists(figuresScript)){_figurePython=interpreter;_figureWorker=ConfiguredFile(figuresScript);}
            _extractPdf = (path, token) => LocalDoclingWorker.ExtractPdfAsync(interpreter, script, path, token);
            _extractPdfByExtractor = (path, expectedExtractor, token) =>
            {
                var structured = expectedExtractor == LocalDoclingWorker.StructuredExtractor;
                Wire.Require(structured || expectedExtractor == LegacyPdfExtractor,
                    "El worker Docling local no admite la versión de extractor PDF solicitada.");
                return LocalDoclingWorker.ExtractPdfAsync(interpreter, script, path, token, structured);
            };
            _extractPdfWindows = (path, expectedExtractor, fromPage, token) =>
            {
                var structured = expectedExtractor == LocalDoclingWorker.StructuredExtractor;
                Wire.Require(structured || expectedExtractor == LegacyPdfExtractor,
                    "El worker Docling local no admite la versión de extractor PDF solicitada.");
                return LocalDoclingWorker.ExtractPdfWindowsAsync(interpreter, script, path, fromPage, structured, token);
            };
            _extractPdfFromBytes = (document, verifiedBytes, expectedExtractor, token) =>
            {
                var structured = expectedExtractor == LocalDoclingWorker.StructuredExtractor;
                Wire.Require(structured || expectedExtractor == LegacyPdfExtractor,
                    "El worker Docling local no admite la versión de extractor PDF solicitada.");
                var tempPath = Path.Combine(Path.GetTempPath(), $"rag-pdf-preview-{Guid.NewGuid():N}.pdf");
                Wire.Require(!Paths.Within(tempPath, _store.DirectoryPath),
                    "El temporal de extracción debe estar fuera del estado local.");
                return LocalDoclingWorker.ExtractPdfBytesAsync(interpreter, script, verifiedBytes,
                    document.Sha256, token, structured);
            };
        }
        if (index is not null) _index = Load<DocumentHybridIndex>(index, 16 * 1024 * 1024);
        if (provider is not null) _embeddings = providers.ReadEmbeddings(LoadJson(provider, 8192));
        if (generator is not null) _generator = providers.ReadGeneration(LoadJson(generator, 8192));
        if (!exists) _workspace.Initialize();
        if (_library is not null && snapshotFixtures is null)
            Wire.Require(_workspace.GetDocumentLibraryAdministration(_library) is not null || _librarySource is not null,
                "Indique una biblioteca registrada o configure --source para la primera sincronización.");
    }

    private static string ConfiguredFile(string path)
    {
        var full = Paths.Full(path);
        Paths.NoLinks(Path.GetDirectoryName(full)!);
        Wire.Require(File.Exists(full) && !File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint),
            "El intérprete y el worker Docling deben ser archivos locales configurados al iniciar.");
        return full;
    }

    public object Overview()
    {
        var inference = new { embeddings = _embeddings?.Status, generation = _generator?.Status };
        if (_library is not null)
        {
            var admin = _workspace.GetDocumentLibraryAdministration(_library);
            var status = admin?.Library ?? new DocumentLibraryStatus(_library, null, null, 0, 0, null, 0, 0, null);
            object? management = _snapshotFixtures is not null
                ? new { documents = admin?.Documents ?? [], maintained = false, canUpload = false, canUploadPdf = false,
                    canUploadDocx = false, canUploadCsv = false, canStructuredPdf = false, snapshotFixture = true }
                : ManagesLibrary ? new { documents = admin?.Documents ?? [], maintained = admin?.Maintained == true,
                    canUpload = _librarySource is not null, canUploadPdf = _extractPdf is not null,
                    canUploadDocx = _librarySource is not null, canUploadCsv = _librarySource is not null,
                    canStructuredPdf = _extractPdfByExtractor is not null, canPdfFigures = _figureWorker is not null, canWalkthroughCaptures = true, canConfigureIngestionBudget = admin is not null,
                    ingestionBudget = admin is null ? null : _workspace.DocumentLibraryIngestionBudget(_library!) } : null;
            return new
            {
                library = status, documents = admin?.Documents.Where(x => x.Allowed).Select(x => x.Document).ToList() ?? [],
                sourcePageQueryMode = _sourcePages?.LexicalOnly == true ? "lexical" : null,
                management, inference,
                index = new
                {
                    sha256 = status.PublishedId,
                    model = _embeddings?.Space.Model ?? _snapshotFixtures?.EmbeddingsProfile.Model,
                    generator = _generator?.Status.Model,
                    current = status.PublishedId is not null,
                    embeddingsCompatible = Compatibility(admin?.PublishedSpace)
                }
            };
        }
        var current = _workspace.Report();
        var plans = _workspace.DocumentPlans().ToDictionary(row => row.Result.Id, row => row.Result, StringComparer.Ordinal);
        var sources = _store.Read(state => state.Latest.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
        {
            var snapshot = state.Snapshots[pair.Value];
            return new
            {
                sourceId = pair.Key, snapshotId = snapshot.Id, snapshot.CapturedUtc,
                generation = state.SourceGenerations[pair.Key], partial = snapshot.IsPartial,
                files = snapshot.Entries.Count(entry => !entry.IsDirectory && entry.State == EntryState.Incluida),
                issues = snapshot.Issues.Count + snapshot.Entries.Count(entry => entry.State is EntryState.Inaccesible or EntryState.Inestable)
            };
        }).ToList());
        var sourceBySnapshot = sources.ToDictionary(source => source.snapshotId, source => source.sourceId, StringComparer.Ordinal);
        var corpora = _workspace.DocumentResults().Select(row => row.Result)
            .Where(result => plans.TryGetValue(result.PlanId, out var plan) && sourceBySnapshot.ContainsKey(plan.SnapshotId))
            .Select(result =>
            {
                var plan = plans[result.PlanId];
                return new
                {
                    result.Id, sourceId = sourceBySnapshot[plan.SnapshotId], plan.SnapshotId, plan.Generation, result.Attempt,
                    result.Complete, documents = result.Resources.Select(resource => new
                    {
                        resource.UnitPath, resource.TextState, resource.DiagnosticCode, fragments = resource.Segments.Count,
                        pages = resource.Pdf?.PageCount
                    }).ToList()
                };
            }).ToList();
        var jobs = _workspace.Tasks();
        var activity = jobs.OrderByDescending(row => row.Task.History.LastOrDefault()?.AtUtc ?? row.Task.CreatedUtc)
            .Take(200).Select(row => new
            {
                row.Task.Id, row.Task.SourceId, row.Task.UnitPath, row.Task.Kind, state = row.EffectiveState,
                row.Task.Attempts, row.Task.MaxAttempts,
                lastChange = row.Task.History.LastOrDefault()?.AtUtc ?? row.Task.CreatedUtc,
                note = row.Blockers.FirstOrDefault() ?? row.Task.Result
            }).ToList();
        var index = _index is null ? null : new
        {
            _index.Sha256, model = _embeddings?.Space.Model, generator = _generator?.Status.Model, _index.Spec.CorpusResultIds,
            embeddingsCompatible = Compatibility(_index.Spec.Space),
            current = _index.Spec.CorpusResultIds.All(id => corpora.Any(corpus => corpus.Id == id && corpus.Complete))
        };
        return new { current.Revision, sources, corpora, current.TasksByState, jobCount = jobs.Count, activity, index, inference };
    }

    private bool? Compatibility(DocumentVectorSpace? indexed) =>
        indexed is null || _embeddings is null || _embeddings.ResolvesExecutionAtUse ? null : indexed == _embeddings.Space;

    public async Task<DocumentLibrarySyncReport> SyncAsync(LibrarySyncInput input, CancellationToken cancellation)
    {
        Wire.Require(ManagesLibrary && _library is not null && _embeddings is not null, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(!input.StructuredPdf || _extractPdfByExtractor is not null,
            "Configure el worker Docling antes de solicitar extracción PDF estructurada.");

        // Validate the active maintenance preview before initializing embeddings. The core
        // repeats the scan during sync, so it still detects source changes and races.
        if (_workspace.DocumentMaintenance(_library, _librarySource).Maintenance is { Active: true })
        {
            var preview = _workspace.PreviewLibraryRefresh(_library, cancellation, input.StructuredPdf);
            var budgetRequiresReingestion = _workspace.DocumentLibraryIngestionBudget(_library!).RequiresReingestion;
            if (preview.Changes.Count > 0 || budgetRequiresReingestion)
                Wire.Require(input.PreviewId == preview.Id,
                    "La vista previa de publicación cambió o no está indicada. Revisa las diferencias antes de publicar.");
        }

        var pdfPreviewLease = PreflightPdfPreviewTokens(input, cancellation);
        var limit = input.MaxDocuments ?? 2;
        using var embeddings = _embeddings.Create();
        if (_extractPdfByExtractor is { } extractPdfByExtractor)
            return _librarySource is null
                ? await _workspace.SyncRegisteredDocumentLibraryWithExtractionAsync(_library, embeddings,
                    extractPdfByExtractor, limit, cancellation, input.PreviewId, input.StructuredPdf,
                    pdfPreviewLease.Extract ?? _extractPdfFromBytes,
                    pdfPreviewLease.HasTokens ? pdfPreviewLease.ExpectationsByResourceId : null, _extractPdfWindows)
                : await _workspace.SyncDocumentLibraryWithExtractionAsync(_library, _librarySource, embeddings,
                    extractPdfByExtractor, limit, cancellation, input.PreviewId, input.StructuredPdf,
                    pdfPreviewLease.Extract ?? _extractPdfFromBytes,
                    pdfPreviewLease.HasTokens ? pdfPreviewLease.ExpectationsByResourceId : null, _extractPdfWindows);

        return _librarySource is null
            ? await _workspace.SyncRegisteredDocumentLibraryAsync(_library, embeddings, _extractPdf, limit, cancellation, input.PreviewId)
            : await _workspace.SyncDocumentLibraryAsync(_library, _librarySource, embeddings, _extractPdf, limit, cancellation, input.PreviewId);
    }

    public LibraryMaintenanceView Maintenance() => _workspace.DocumentMaintenance(_library!, _librarySource);
    public LibraryIngestionBudgetView IngestionBudget()
    {
        Wire.Require(ManagesLibrary && _library is not null && _snapshotFixtures is null,
            "La configuración del presupuesto está disponible solo para bibliotecas administradas.");
        return _workspace.DocumentLibraryIngestionBudget(_library!);
    }

    public LibraryIngestionBudgetPreview PreviewIngestionBudget(LibraryIngestionBudgetChange? change)
    {
        Wire.Require(ManagesLibrary && _library is not null && _snapshotFixtures is null,
            "La configuración del presupuesto está disponible solo para bibliotecas administradas.");
        Wire.Require(change is not null, "Falta el cambio de presupuesto.");
        return _workspace.PreviewDocumentLibraryIngestionBudget(_library!, change!);
    }

    public LibraryIngestionBudgetApplyResult ApplyIngestionBudget(LibraryIngestionBudgetChange? change, string? previewId)
    {
        Wire.Require(ManagesLibrary && _library is not null && _snapshotFixtures is null,
            "La configuración del presupuesto está disponible solo para bibliotecas administradas.");
        Wire.Require(change is not null && !string.IsNullOrWhiteSpace(previewId),
            "Falta el cambio o la vista previa de presupuesto.");
        return _workspace.ApplyDocumentLibraryIngestionBudget(_library!, change!, previewId!);
    }

    public List<LibraryDocument> MaintenanceFiles(CancellationToken token) => _workspace.PreviewDocumentSource(_library!, _librarySource, token);
    public LibraryRefreshPreview PreviewRefresh(CancellationToken token, bool structuredPdf = false)
    {
        Wire.Require(!structuredPdf || _extractPdfByExtractor is not null,
            "Configure el worker Docling antes de solicitar extracción PDF estructurada.");
        return _workspace.PreviewLibraryRefresh(_library!, token, structuredPdf);
    }

    public object Maintain(LibraryMaintenanceInput input, bool apply, CancellationToken token)
    {
        Wire.Require(input.Change is not null, "Falta el cambio de mantenimiento.");
        return apply ? _workspace.ApplyDocumentMaintenance(_library!, _librarySource, input.Change, input.PreviewId ?? "", token)
            : _workspace.PreviewDocumentMaintenance(_library!, _librarySource, input.Change, token);
    }

    public List<LibraryUploadReceipt> Upload(Guid batch, List<LibraryUploadFile> files, CancellationToken token)
    {
        Wire.Require(_librarySource is not null, "La carga requiere una carpeta de incorporación autorizada con --source.");
        return _workspace.UploadDocumentBatch(_library!, _librarySource, batch, files, _extractPdf is not null, token);
    }

    public DocumentArchivePreviewReport PreviewArchive(byte[] bytes, CancellationToken token)
    {
        Wire.Require(_librarySource is not null, "La vista previa requiere una carpeta de incorporación autorizada.");
        return DocumentArchivePreview.Inspect(bytes, _extractPdf is not null, token);
    }

    public List<LibraryArchiveImportReceipt> ImportArchive(Guid batch, int expectedRevision, byte[] bytes,
        string archiveSha256, IReadOnlyList<string> paths, string language, CancellationToken token)
    {
        Wire.Require(_librarySource is not null, "La incorporación requiere una carpeta documental autorizada.");
        return _workspace.ImportDocumentArchive(_library!, _librarySource, batch, expectedRevision,
            bytes, archiveSha256, paths, language, _extractPdf is not null, token);
    }

    public DocumentLibraryStatus ChangeAccess(LibraryAccessInput input)
    {
        if (_snapshotFixtures is not null) return _snapshotFixtures.ChangeAccess(input);
        Wire.Require(ManagesLibrary && _library is not null, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.PublicationId is not null && input.ResourceId is not null && input.ExpectedAllowed.HasValue && input.Allowed.HasValue,
            "La solicitud debe indicar la publicación, el documento y el estado del acceso.");
        return _workspace.SetPublishedDocumentLibraryAccess(_library, input.PublicationId, input.ResourceId,
            input.ExpectedAllowed.Value, input.Allowed.Value);
    }

    public DocumentLibraryStatus ChangeReadAudiences(LibraryReadAudiencesInput input)
    {
        Wire.Require(ManagesLibrary && _library is not null, "La gestión de la biblioteca está deshabilitada.");
        Wire.Require(input.PublicationId is not null && input.ResourceId is not null && input.ExpectedAudiences is not null && input.Audiences is not null,
            "La solicitud debe indicar la publicación, el documento y las audiencias actuales y nuevas.");
        return _workspace.SetPublishedDocumentReadAudiences(_library, input.PublicationId, input.ResourceId, input.ExpectedAudiences, input.Audiences);
    }

    private async Task<SearchResult> SearchCoreAsync(SearchInput input, CancellationToken cancellation)
    {
        var query = input.Query?.Trim();
        Wire.Require(query is { Length: > 0 and <= 2048 }, "Escribe una pregunta de entre 1 y 2048 caracteres.");
        Wire.Require(!input.ExpandDocxTableRows || _library is not null && string.IsNullOrEmpty(input.ResultId),
            "El contexto por fila requiere la biblioteca publicada configurada, sin corpus alternativo.");
        Wire.Require(!HasRetrievalOptions(input) || _library is not null && input.Mode is "lexical" or "hybrid" && !input.ExpandDocxTableRows,
            "Las opciones de recuperación se aplican a la búsqueda léxica o híbrida de la biblioteca publicada, sin contexto por fila.");
        if (_library is not null) return await SearchLibraryAsync(_library, query, input.Mode, cancellation, input.ExpandDocxTableRows, input.DocxRowMaxSegments, input.DocxRowMaxUtf8Bytes, input.MaxQueryTerms, input);
        if (input.Mode == "lexical" && !string.IsNullOrWhiteSpace(input.ResultId))
        {
            ValidateId(input.ResultId);
            var result = _workspace.SearchDocuments(input.ResultId, query, match: "any", maxHits: 10, cancellation: cancellation);
            var hits = result.Hits.Select(hit => Citation(input.ResultId, hit.Citation, hit.Segment.Text)).ToList();
            return Ranked("lexical", null, hits, LexicalSearchTrace(result, hits));
        }

        Wire.Require(_index is not null, "Selecciona un corpus documental completo para la búsqueda por palabras.");
        Wire.Require(input.Mode is "lexical" or "hybrid" or "answer" or "synthesis", "Selecciona un modo de consulta válido.");
        if (input.Mode == "lexical")
        {
            var ranked = _workspace.SearchDocumentHybrid(_index, new(query, DocumentHybridMode.Lexical, Match: "any"), cancellation);
            var hits = ranked.Hits.Select(hit => Citation(hit.CorpusResultId, hit.Citation, hit.Segment.Text)).ToList();
            return Ranked("lexical", _index.Sha256, hits, HybridSearchTrace(ranked, hits));
        }

        Wire.Require(_embeddings is not null, "La consulta híbrida necesita un perfil local de embeddings.");
        using var embeddings = _embeddings.Create();
        // A written answer reads the bounded authorized candidates, without the passages about something else when some name
        // what was asked. That is only which passages it reads, never a proof that they are enough.
        var context = Context(query, DocumentHybridMode.Hybrid, input.ProductSupport && input.Mode == "hybrid",
            focus: input.ProductSupport || input.Mode != "hybrid", written: input.Mode != "hybrid");
        if (input.Mode == "hybrid")
        {
            var found = await _workspace.BuildDocumentEmbeddingContextAsync(_index, context, embeddings, cancellation);
            var hits = found.Search.Hits.Select(hit => Citation(hit.CorpusResultId, hit.Citation, hit.Segment.Text)).ToList();
            return Ranked("hybrid", _index.Sha256, hits, HybridContextTrace(found, hits));
        }

        Wire.Require(_generator is not null, "La respuesta con citas necesita un perfil local de generación.");
        using var generator = CreateGenerator(input.Mode);
        var answer = await _workspace.AnswerDocumentsAsync(_index, context, embeddings, generator, cancellation);
        var citations = answer.Citations.Select(item => Citation(item.Fragment.CorpusResultId, item.Evidence, item.Fragment.Segment.Text)).ToList();
        return Answered(input.Mode, answer, citations);
    }

    private async Task<SearchResult> SearchLibraryAsync(string library, string query, string? mode, CancellationToken cancellation, bool expandDocxTableRows = false, int docxRowMaxSegments = 3, int docxRowMaxUtf8Bytes = 6500, int maxQueryTerms = 16, SearchInput? options = null)
    {
        if (options is not null && HasRetrievalOptions(options))
        {
            var configured = WithRetrievalOptions(Context(query, mode == "lexical" ? DocumentHybridMode.Lexical : DocumentHybridMode.Hybrid), options);
            configured = configured with { Search = configured.Search with { MaxQueryTerms = maxQueryTerms == 16 ? null : maxQueryTerms } };
            var prefilter = EnterPrefilter(library, options, out var prefilterScope);
            using (prefilterScope)
            {
                using var optionEmbeddings = _embeddings!.Create();
                var found = await _workspace.SearchDocumentLibraryAsync(library, configured, optionEmbeddings, cancellation);
                var found_citations = found.Context?.Search.Hits.Select(hit =>
                    LibraryCitation(found.Generation, hit.Citation, hit.Segment.Text, cancellation, library)).ToList() ?? [];
                if (options.IncludeResourceFields) found_citations = WithResourceFields(library, found_citations);
                var optionTrace = found.Context is { } optionContext
                    ? HybridContextTrace(optionContext, found_citations, found.Generation, includeCorpusIds: false) : null;
                return Ranked(mode!, found.Context?.Search.IndexSha256, found_citations, optionTrace) with
                {
                    RetrievalConfiguration = Configuration(configured, prefilter),
                    QueryPrefilter = DocumentQueryPrefilter.Current
                };
            }
        }
        Wire.Require(mode is "lexical" or "hybrid" or "answer" or "synthesis", "Selecciona un modo de consulta válido.");
        if (_snapshotFixtures is not null && _workspace.GetDocumentLibraryAdministration(library)?.Library.PublishedId is null)
            return Ranked(mode, null, []);
        using var embeddings = _snapshotFixtures is null ? _embeddings!.Create() : _snapshotFixtures.CreateEmbeddings();
        var context = Context(query, mode == "lexical" ? DocumentHybridMode.Lexical : DocumentHybridMode.Hybrid,
            options?.ProductSupport == true && mode is ("lexical" or "hybrid"), focus: options?.ProductSupport == true || mode is "answer" or "synthesis",
            written: mode is "answer" or "synthesis")
            with { ExpandDocxTableRows = expandDocxTableRows, MaxSegments = expandDocxTableRows || mode is not ("answer" or "synthesis") ? docxRowMaxSegments : WrittenPassages, MaxUtf8Bytes = docxRowMaxUtf8Bytes };
        context = context with { Search = context.Search with { MaxQueryTerms = maxQueryTerms == 16 ? null : maxQueryTerms } };
        DocumentLibraryQuery result;
        if (mode is "answer" or "synthesis")
        {
            Wire.Require(_generator is not null, "La respuesta con citas necesita un perfil local de generación.");
            using var generator = CreateGenerator(mode);
            result = await _workspace.AnswerDocumentLibraryAsync(library, context, embeddings, generator, cancellation);
            var reply = result.Answer is { } answer
                ? Answered(mode, answer, answer.Citations.Select(item =>
                    LibraryCitation(result.Generation, item.Evidence, item.Fragment.Segment.Text, cancellation, library)).ToList())
                : new SearchResult(mode, "InsufficientEvidence", "No hay pasajes accesibles que presentar al modelo.", null, [],
                    Reason: nameof(DocumentAnswerReason.NoRetrievedEvidence));
            var answerSummary = result.Answer is { } traceAnswer ? AnswerSummary(traceAnswer) : null;
            var trace = result.Context is { } answerContextReport
                ? HybridContextTrace(answerContextReport, reply.Citations, result.Generation, includeCorpusIds: false, answerSummary: answerSummary)
                : result.Answer is { } answerOnly ? AnswerSummaryTrace(answerOnly, result.Generation) : null;
            return reply with
            {
                RetrievalTrace = trace,
                Capture = new(result.ReviewScope!, new(context with { Search = context.Search with { Query = "" } },
                    result.EmbeddingSpace ?? embeddings.Space, _embeddings?.TimeoutSeconds ?? _snapshotFixtures!.EmbeddingsProfile.TimeoutSeconds, generator.Identity),
                    result.Answer?.Version, result.Answer?.ContextRequestSha256, result.Answer?.Generation)
            };
        }
        else result = await _workspace.SearchDocumentLibraryAsync(library, context, embeddings, cancellation);
        var citations = expandDocxTableRows
            ? result.Context?.Citations.Select(item =>
                LibraryCitation(result.Generation, item.Evidence, item.Fragment.Segment.Text, cancellation, library)).ToList() ?? []
            : result.Context?.Search.Hits.Select(hit =>
                LibraryCitation(result.Generation, hit.Citation, hit.Segment.Text, cancellation, library)).ToList() ?? [];
        var retrievalTrace = result.Context is { } searchContextReport
            ? HybridContextTrace(searchContextReport, citations, result.Generation, includeCorpusIds: false) : null;
        return Ranked(mode, result.Context?.Search.IndexSha256, citations, retrievalTrace);
    }

    /// <summary>Passages a written answer can read. A page can be much shorter than the largest passage; the text limit does not change.</summary>
    private const int WrittenPassages = 6;

    private static DocumentHybridContextSpec Context(string query, DocumentHybridMode mode, bool productSupport = false, bool focus = false, bool written = false) =>
        new(new(query, mode, Match: "any", TopK: written ? WrittenPassages : 3)
        {
            PreferredLexicalTerm = productSupport ? DocumentQuerySupport.SingleContentTerm(query) : null,
            TermRanking = InformativeRanking.Version, FocusTerms = focus
        }, NeighborRadius: 0, MaxResources: 3, MaxSegments: written ? WrittenPassages : 3, MaxUtf8Bytes: 6500);

    private DocumentGeneration CreateGenerator(string mode) =>
        _generator!.Create(mode == "synthesis" ? DocumentAnswerStyle.Synthesis : DocumentAnswerStyle.Extractive);

    private static SearchResult Answered(string mode, DocumentAnswerReport answer, List<CitationView> citations)
    {
        var message = answer.Reason switch
        {
            DocumentAnswerReason.NoRetrievedEvidence => "La búsqueda no recuperó pasajes que presentar al modelo.",
            DocumentAnswerReason.ModelAbstained => "El modelo consideró insuficiente la evidencia disponible.",
            DocumentAnswerReason.ModelPartial when mode == "synthesis" => "Los pasajes verificados solo cubren parte de la pregunta.",
            DocumentAnswerReason.ModelPartial => "El modelo seleccionó evidencia para una parte de la pregunta.",
            DocumentAnswerReason.LimitedContext => "La respuesta usa los pasajes disponibles. Parte de la evidencia quedó fuera.",
            DocumentAnswerReason.ContextBudgetExhausted => "Se encontraron pasajes, pero quedaron fuera de los límites del contexto.",
            DocumentAnswerReason.PromptBudgetExhausted => "Los pasajes recuperados superaron el límite de entrada del modelo.",
            DocumentAnswerReason.UnverifiedSynthesis => "La síntesis no superó la revisión de respaldo documental.",
            _ when mode == "synthesis" => "Síntesis con citas a los pasajes de respaldo.",
            _ => "Respuesta compuesta a partir de los pasajes seleccionados por el modelo."
        };
        var scope = answer.Scope;
        var evidenceIds = answer.Citations.ToDictionary(c => c.Fragment.CitationId, c => c.Evidence.Id, StringComparer.Ordinal);
        var claims = answer.Claims?.Select(claim => new AnswerClaimView(claim.Text, evidenceIds[claim.Citation], claim.Quote) { EvidenceVersion = claim.Evidence is null ? null : "document-claim-evidence/2", Evidence = claim.Evidence?.Select(e => new AnswerClaimEvidenceView(evidenceIds[e.Citation], e.Quote)).ToList() }).ToList();
        return new(mode, answer.Status.ToString(), message, answer.IndexSha256, citations,
            scope is null ? null : new(scope.RankingLimited, scope.PartialCorpus, scope.ContextOmissions, scope.PromptOmissions,
                scope.PromptUtf8Bytes, scope.MaxPromptUtf8Bytes),
            answer.Status == DocumentAnswerStatus.InsufficientEvidence ? null : answer.Answer, claims, answer.Reason.ToString(),
            RetrievalTrace: AnswerSummaryTrace(answer)) { SynthesisTrace = answer.SynthesisTrace, AbsentSubject = answer.AbsentSubject, AbsentFrom = answer.AbsentFrom, UnpricedUnit = answer.UnpricedUnit };
    }

    /// <summary>The citation and, for an original up to 1 MiB, its bytes. <see cref="EvidenceOriginal"/> serves any size.</summary>
    public (CitationView View, byte[]? Original) Evidence(string resultId, string evidenceId, CancellationToken cancellation, bool includeOriginal = false)
    {
        var (view, original) = EvidenceOriginal(resultId, evidenceId, cancellation, includeOriginal);
        return (view, original?.Bytes);
    }

    public (CitationView View, CitedOriginal? Original) EvidenceOriginal(string resultId, string evidenceId, CancellationToken cancellation, bool includeOriginal = true)
    {
        ValidateId(resultId);
        ValidateId(evidenceId);
        if (_library is not null)
        {
            var resolved = _workspace.ResolveDocumentLibraryCitation(_library, evidenceId, cancellation, publicationId: resultId);
            var location = resolved.Segment.Location;
            Wire.Require(resolved.Document.DocxExtractor is null || location.Docx is not null,
                "La cita DOCX no conserva un localizador derivado verificable.");
            Wire.Require((resolved.Document.XlsxExtractor is not null) == (location.Xlsx is not null)
                && (location.Xlsx is null || resolved.XlsxOrigin is not null), "La cita XLSX no conserva un origen revalidado.");
            Wire.Require(resolved.Document.CsvExtractor is null || location.Csv is not null,
                "La cita CSV no conserva un localizador derivado verificable.");
            Wire.Require(Path.GetExtension(resolved.Document.Path).Equals(".csv", StringComparison.OrdinalIgnoreCase)
                == (location.Csv is not null), "La cita CSV no coincide con el archivo original resuelto.");
            Wire.Require(location.Csv is null || resolved.CsvOrigin is not null,
                "La cita CSV no conserva un origen revalidado.");
            var view = new CitationView(resultId, evidenceId, _library, resolved.Document.Path, resolved.Document.VersionId,
                location.Csv is null && location.Xlsx is null ? location.PdfPage : null, location.Csv is null && location.Xlsx is null ? location.ByteOffset : null,
                location.Csv is null && location.Xlsx is null ? location.ByteLength : null, resolved.Segment.Text,
                OriginalLink(resultId, evidenceId, location.PdfPage, location.Docx is not null, location.Csv is not null, location.Xlsx is not null))
            {
                Csv = location.Csv,
                Xlsx = location.Xlsx,
                Docx = location.Docx,
                SourceSha256 = resolved.Document.Sha256,
                Wikipedia = _workspace.ResolveWikipediaOrigin(_library, resultId, evidenceId, cancellation)
            };
            var original = includeOriginal
                ? location.Xlsx is not null ? resolved.XlsxBytes
                    : location.Csv is not null ? resolved.CsvBytes
                    : location.Docx is not null ? resolved.DocxBytes
                    : location.PdfPage.HasValue ? resolved.PdfBytes : resolved.TextBytes
                : null;
            return (view, CitedOriginal.From(original, includeOriginal ? resolved.OriginalPath : null));
        }
        var evidence = _workspace.Evidence().SingleOrDefault(item => item.Id == evidenceId);
        Wire.Require(evidence is not null, "La cita ya no está vigente o no pertenece al espacio.");
        var segment = _workspace.DocumentSegments(resultId, evidence.UnitPath).SingleOrDefault(item => item.EvidenceId == evidenceId);
        Wire.Require(segment is not null, "La cita no pertenece a la revisión documental seleccionada.");
        var snapshot = _workspace.GetSnapshot(evidence.SnapshotId);
        var entry = snapshot.Entries.Single(item => item.Path == evidence.UnitPath);
        var page = evidence.Location.PdfPage;
        if (page.HasValue) _ = _workspace.ResolvePdfCitation(resultId, evidenceId, cancellation);
        if (evidence.Location.Docx is not null)
        {
            var resolved = _workspace.ResolveDocxCitation(resultId, evidenceId, cancellation);
            Wire.Require(resolved.SourceSha256 == evidence.SourceSha256 && resolved.Text == segment.Text
                && resolved.Locator == evidence.Location.Docx, "El localizador DOCX ya no corresponde a la cita.");
            var view = Citation(resultId, evidence, resolved.Text) with
            {
                Docx = resolved.Locator,
                SourceSha256 = resolved.SourceSha256
            };
            return (view, CitedOriginal.From(includeOriginal ? resolved.OriginalBytes : null, null));
        }
        if (evidence.Location.Xlsx is not null)
        {
            var resolved = _workspace.ResolveXlsxCitation(resultId, evidenceId, cancellation);
            Wire.Require(resolved.SourceSha256 == evidence.SourceSha256 && resolved.Text == segment.Text
                && resolved.Locator == evidence.Location.Xlsx, "El localizador XLSX ya no corresponde a la cita.");
            var view = Citation(resultId, evidence, resolved.Text) with
            {
                Xlsx = resolved.Locator,
                SourceSha256 = resolved.SourceSha256
            };
            return (view, CitedOriginal.From(includeOriginal ? resolved.OriginalBytes : null, null));
        }
        if (evidence.Location.Csv is not null)
        {
            var resolved = _workspace.ResolveCsvCitation(resultId, evidenceId, cancellation);
            Wire.Require(resolved.SourceSha256 == evidence.SourceSha256 && resolved.Text == segment.Text
                && resolved.Locator == evidence.Location.Csv, "El localizador CSV ya no corresponde a la cita.");
            var view = Citation(resultId, evidence, resolved.Text) with
            {
                Csv = resolved.Locator,
                SourceSha256 = resolved.SourceSha256
            };
            return (view, CitedOriginal.From(includeOriginal ? resolved.OriginalBytes : null, null));
        }
        Wire.Require(!Path.GetExtension(evidence.UnitPath).Equals(".docx", StringComparison.OrdinalIgnoreCase)
            && !Path.GetExtension(evidence.UnitPath).Equals(".csv", StringComparison.OrdinalIgnoreCase)
            && !Path.GetExtension(evidence.UnitPath).Equals(".xlsx", StringComparison.OrdinalIgnoreCase),
            "Un documento estructurado sin localizador derivado no puede servirse como texto plano.");
        var bytes = VerifiedBytes(snapshot.Root, entry, evidence.SourceSha256, cancellation);
        if (!page.HasValue)
        {
            var location = evidence.Location;
            Wire.Require(location.ByteOffset >= 0 && location.ByteLength > 0
                && location.ByteOffset <= bytes.LongLength - location.ByteLength, "La cita sale del documento original.");
            var range = bytes.AsSpan(checked((int)location.ByteOffset), checked((int)location.ByteLength));
            Wire.Require(Convert.ToHexStringLower(SHA256.HashData(range)) == segment.Sha256, "El rango de la cita cambió.");
        }
        else
            Wire.Require(bytes.AsSpan().StartsWith("%PDF-"u8), "El original no contiene una cabecera PDF.");
        Wire.Require(_workspace.DocumentSegments(resultId, evidence.UnitPath).Any(item => item.EvidenceId == evidenceId),
            "La cita dejó de estar vigente durante la lectura.");
        return (Citation(resultId, evidence, segment.Text), CitedOriginal.From(includeOriginal ? bytes : null, null));
    }

    private static SearchResult Ranked(string mode, string? index, List<CitationView> hits, RetrievalTraceView? retrievalTrace = null) =>
        new(mode, hits.Count == 0 ? "NoResults" : "Results",
            hits.Count == 0 ? "No se encontraron pasajes para esta consulta." : "Pasajes recuperados en orden de relevancia.", index, hits,
            RetrievalTrace: retrievalTrace);

    private static CitationView Citation(string resultId, EvidenceRecord evidence, string text)
    {
        var location = evidence.Location;
        return new CitationView(resultId, evidence.Id, evidence.SourceId, evidence.UnitPath, evidence.SnapshotId,
            location.Csv is null && location.Xlsx is null ? location.PdfPage : null, location.Csv is null && location.Xlsx is null ? location.ByteOffset : null,
            location.Csv is null && location.Xlsx is null ? location.ByteLength : null, text,
            OriginalLink(resultId, evidence.Id, location.PdfPage, location.Docx is not null, location.Csv is not null, location.Xlsx is not null))
        {
            Csv = location.Csv,
                Xlsx = location.Xlsx,
            Docx = location.Docx,
            SourceSha256 = evidence.SourceSha256
        };
    }

    private CitationView LibraryCitation(string publicationId, EvidenceRecord evidence, string text,
        CancellationToken cancellation, string library)
    {
        // Extractors may retain a basename UnitPath. Resolve by evidence identity
        // in the selected publication to preserve the library's published path (including ZIP folders).
        var resolved = Evidence(publicationId, evidence.Id, cancellation).View;
        Wire.Require(resolved.Xlsx == evidence.Location.Xlsx && resolved.Csv == evidence.Location.Csv && resolved.Docx == evidence.Location.Docx
            && resolved.Page == evidence.Location.PdfPage
            && resolved.Text == text && resolved.SourceId == library,
            "La cita no coincide con la publicación y el localizador seleccionados.");
        return resolved;
    }

    private static string OriginalLink(string resultId, string evidenceId, int? page, bool docx = false, bool csv = false, bool xlsx = false) => xlsx
        ? FormattableString.Invariant($"/api/evidence/{resultId}/{evidenceId}/xlsx")
        : csv
        ? FormattableString.Invariant($"/api/evidence/{resultId}/{evidenceId}/csv")
        : docx
        ? FormattableString.Invariant($"/api/evidence/{resultId}/{evidenceId}/docx")
        : page.HasValue
            ? FormattableString.Invariant($"/api/evidence/{resultId}/{evidenceId}/pdf#page={page}")
            : FormattableString.Invariant($"/api/evidence/{resultId}/{evidenceId}/text");

    private static void ValidateId(string id) =>
        Wire.Require(id.Length == 64 && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f'), "Identificador de revisión o cita inválido.");

    private static byte[] VerifiedBytes(string root, InventoryEntry entry, string digest, CancellationToken cancellation)
    {
        Wire.Require(Paths.SafeRelative(entry.Path) && entry.Bytes is >= 0 and <= 1048576 && !entry.IsDirectory,
            "El original no se puede leer con el presupuesto de vista previa.");
        var path = Paths.Full(Path.Combine(root, entry.Path));
        Wire.Require(Paths.Within(path, root), "Ruta de evidencia fuera de la fuente.");
        void CheckPath()
        {
            Paths.NoLinks(Path.GetDirectoryName(path)!);
            Wire.Require((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0,
                "El original ya no es un archivo regular.");
        }
        CheckPath();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        Wire.Require(stream.Length == entry.Bytes, "El original cambió desde la ingesta.");
        var bytes = new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        cancellation.ThrowIfCancellationRequested();
        CheckPath();
        Wire.Require(stream.Length == bytes.Length && Convert.ToHexStringLower(SHA256.HashData(bytes)) == digest,
            "El original cambió desde la ingesta.");
        return bytes;
    }

    private static T Load<T>(string path, int limit) => Wire.Decode<T>(LoadJson(path, limit));

    private static string LoadJson(string path, int limit)
    {
        var file = new FileInfo(path);
        Wire.Require(file.Exists && file.Length <= limit && (file.Attributes & FileAttributes.ReparsePoint) == 0,
            "El archivo local de configuración no existe, es un enlace o supera el límite.");
        return File.ReadAllText(file.FullName);
    }
}
