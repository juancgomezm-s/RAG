using Rag.Core;

namespace Rag.Web;

internal sealed record CodeInventoryInput(AnalysisProfile? Profile, string? ExpectedSnapshotId, long? ExpectedGeneration, string? PreviewId = null);
internal sealed record CodeInventoryPreviewResult(string PreviewId, string AnalysisSnapshotId, string? RepositorySnapshotId,
    int? SourceRevision, int? ProfileRevision, string ProfileId, bool IsPartial, bool ProfileChanged,
    int Total, List<UnitChange> Changes, List<InventoryIssue> Issues);
internal sealed record CodeInventoryResult(string SnapshotId, string AnalysisSnapshotId, long Generation,
    string? RepositorySnapshotId, int? SourceRevision, int? ProfileRevision, string ProfileId,
    bool IsPartial, bool AlreadyKnown, int TasksAdded, int TasksInvalidated);
internal sealed record CodeRunInput(string? SnapshotId, long? Generation, int MaxTasks = 10);
internal sealed record CodeRetryInput(string? SnapshotId, long? Generation, string? TaskId, int? ExpectedAttempt, bool AddAttempt = false);
internal sealed record CodeEvidenceView(string Id, string SourceId, string SnapshotId, string UnitPath,
    long ByteOffset, long ByteLength, string? Text, string RangeSha256, string SourceSha256, bool Obsolete,
    string? ProfileId = null, string? ConfiguredProfileId = null, bool? ProfileMatchesConfigured = null,
    bool? AnalysisCurrent = null, string? StaleReason = null, bool Stale = false, bool StoredObsolete = false)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? StartLine { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? EndLine { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? QueryNativeProfileState { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? QueryNativeProfileId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public bool? DisplayRedacted { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DisplaySha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositorySourceId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositorySnapshotId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? SourceRevision { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? ProfileRevision { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositoryProfileId { get; init; }
}

internal sealed record RepositoryAnalysisContext(string SourceId, string RepositorySnapshotId,
    int SourceRevision, int ProfileRevision, string ProfileId);
internal sealed record RepositoryReadContext(RepositorySnapshot Snapshot, int ProfileRevision, string ProfileId);

internal sealed partial class CodeWorkbench
{
    private const string DefaultSourceId = "codigo-local";
    private readonly string _sourceId;
    private readonly bool _readOnlyAnalysis;
    private string SourceId => _sourceId;
    internal bool ReadOnlyAnalysis => _readOnlyAnalysis;
    private const int PageSize = 50;
    private const string ExtractKind = "abl.extract.v1", GraphKind = "abl.graph.v1";
    private const string StructureKind = "abl.structure.v1", StructureMapKind = "abl.structure-map.v1";
    private const string ContractKind = "abl.contract.v1", ContractMapKind = "abl.contract-map.v1";
    private readonly string? _root;
    /// <summary>Carpeta de código fija de la instalación (--code-root), si la hay.</summary>
    internal string? Root => _root;
    private readonly WorkspaceStore? _store;
    private readonly Workspace? _workspace;
    private readonly AnalysisProfile? _configuredProfile;
    private readonly bool _profileExplicit;
    private readonly AblCodeSynthesisConfiguration? _ablCodeSynthesisConfiguration;
    private readonly CodeSourceRevision? _repositoryConfiguration;
    private readonly RepositoryAnalysisContext? _repositoryAnalysisContext;
    private readonly RepositoryReadContext? _repositoryReadContext;

    public CodeWorkbench(string state, string? root, AnalysisProfile? configuredProfile = null, bool profileExplicit = false,
        CodeSourceRevision? repositoryConfiguration = null, RepositoryAnalysisContext? repositoryAnalysisContext = null,
        RepositoryReadContext? repositoryReadContext = null, string? analysisStateDirectory = null,
        string? sourceId = null, bool readOnlyAnalysis = false,
        AblCodeSynthesisConfiguration? ablCodeSynthesisConfiguration = null)
    {
        var recovered = root is null ? null : PortableCodeRecovery.ResolveMount(state, root);
        if (recovered is not null)
        { root = recovered.LogicalRoot; analysisStateDirectory = recovered.AnalysisState; readOnlyAnalysis = true; }
        _sourceId = sourceId ?? DefaultSourceId;
        Wire.Require(_sourceId.Length is >= 1 and <= 64 && char.IsAsciiLetterOrDigit(_sourceId[0])
            && _sourceId.All(ch => ch is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_'),
            "Identificador de espacio de análisis inválido.");
        _readOnlyAnalysis = readOnlyAnalysis;
        _ablCodeSynthesisConfiguration = readOnlyAnalysis ? null : ablCodeSynthesisConfiguration;
        Wire.Require(!readOnlyAnalysis || analysisStateDirectory is not null,
            "Un espacio de análisis montado debe declararse de solo lectura.");
        _repositoryConfiguration = repositoryConfiguration;
        _repositoryAnalysisContext = repositoryAnalysisContext;
        _repositoryReadContext = repositoryReadContext;
        _configuredProfile = configuredProfile ?? repositoryConfiguration?.Profile;
        _profileExplicit = repositoryConfiguration is null ? profileExplicit
            : !RepositorySourceCatalog.IsUnknownProfile(repositoryConfiguration.Profile);
        if (root is null) return;
        Wire.Require(Path.IsPathFullyQualified(root) && !root.StartsWith(@"\\", StringComparison.Ordinal),
            "Configure --code-root con una carpeta local absoluta.");
        _root = Paths.Full(root);
        var volume = Path.GetPathRoot(_root)!;
        Wire.Require(_root != volume && new DriveInfo(volume).DriveType != DriveType.Network,
            "Seleccione una carpeta concreta de una unidad local para --code-root.");
        Paths.Separate(_root, state);
        var directory = analysisStateDirectory is null
            ? Path.Combine(Paths.Full(state), "code-analysis", Wire.Id(_root))
            : Paths.Full(analysisStateDirectory);
        Paths.Separate(directory, _root);
        if (Directory.Exists(directory)) Paths.NoLinks(directory);
        _store = readOnlyAnalysis ? WorkspaceStore.OpenReadOnly(directory) : new WorkspaceStore(directory);
        _workspace = readOnlyAnalysis ? Workspace.OpenReadOnly(directory) : new Workspace(directory);
    }

    public object Catalog(CodeSourceRevision? configuration = null, RepositorySourceSpec? repository = null, string? commit = null)
    {
        var availability = Availability();
        var configuredProfile = _configuredProfile ?? configuration?.Profile;
        var explicitProfile = configuration?.AnalysisProfileExplicit ?? _profileExplicit;
        var repositoryProfile = configuration?.RepositorySourceId is not null;
        var unknownRepositoryProfile = repositoryProfile && configuredProfile is not null
            && RepositorySourceCatalog.IsUnknownProfile(configuredProfile);
        if (availability != "Ready" || !HasState())
            return new { availability, folder = Folder, latest = (string?)null, generation = 0L, revisions = Array.Empty<object>(),
                configuration, provider = repository?.Provider, repositoryUrl = repository?.Url, commit, analysisReadOnly = _readOnlyAnalysis,
                readLatest = (string?)null,
                profile = unknownRepositoryProfile ? null : configuredProfile,
                profileId = unknownRepositoryProfile ? null : configuredProfile?.Fingerprint,
                profileConfigured = configuredProfile is null ? (bool?)null
                    : configuration?.RepositoryProfileRevision is not null ? explicitProfile : ProfileConfigured,
                unknowns = configuredProfile is null ? null : repositoryProfile
                    ? RepositorySourceCatalog.ProfileUnknowns(configuredProfile) : configuredProfile.Unknowns(),
                sourceRevision = configuration?.RepositorySourceRevision, profileRevision = configuration?.RepositoryProfileRevision,
                repositorySnapshotId = configuration?.RepositorySnapshotId,
                profileMatchesConfigured = (bool?)null,
                analysisCurrent = configuration?.RepositorySourceId is null ? null : (bool?)false,
                staleReason = !repositoryProfile || configuredProfile is null ? null
                    : unknownRepositoryProfile ? "profile-unconfirmed" : "inventory-missing" };
        return _store!.Read<object>(state =>
        {
            var latest = state.Latest.GetValueOrDefault(SourceId);
            var scopedSnapshots = state.Snapshots.Values.Where(IsScoped)
                .Where(RepositoryReadContextMatches)
                .OrderByDescending(item => item.CapturedUtc).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
            var readLatest = configuration?.RepositorySourceId is null ? latest : scopedSnapshots.FirstOrDefault()?.Id;
            unknownRepositoryProfile = configuration?.RepositorySourceId is not null && configuredProfile is not null
                && RepositorySourceCatalog.IsUnknownProfile(configuredProfile);
            var readLatestSnapshot = readLatest is null ? null : state.Snapshots.GetValueOrDefault(readLatest);
            var latestStatus = readLatestSnapshot is null
                ? (ConfiguredProfileId: (string?)null, ProfileMatchesConfigured: (bool?)null,
                    AnalysisCurrent: configuration?.RepositorySourceId is null ? (bool?)null : false,
                    StaleReason: configuration?.RepositorySourceId is null ? null
                        : unknownRepositoryProfile ? "profile-unconfirmed" : "inventory-missing")
                : ProfileStatus(readLatestSnapshot, current: latest == readLatestSnapshot.Id, configuredProfile, explicitProfile);
            return new
            {
                availability, folder = Folder, configuration, provider = repository?.Provider, repositoryUrl = repository?.Url,
                analysisReadOnly = _readOnlyAnalysis,
                profile = unknownRepositoryProfile ? null : configuredProfile,
                profileId = unknownRepositoryProfile ? null : configuredProfile?.Fingerprint,
                profileConfigured = configuredProfile is null ? (bool?)null
                    : configuration?.RepositoryProfileRevision is not null ? explicitProfile : ProfileConfigured,
                unknowns = configuredProfile is null ? null : configuration?.RepositorySourceId is not null
                    ? RepositorySourceCatalog.ProfileUnknowns(configuredProfile) : configuredProfile.Unknowns(),
                sourceRevision = configuration?.RepositorySourceRevision,
                profileRevision = configuration?.RepositoryProfileRevision,
                repositorySnapshotId = configuration?.RepositorySnapshotId,
                readLatest,
                profileMatchesConfigured = latestStatus.ProfileMatchesConfigured,
                analysisCurrent = latestStatus.AnalysisCurrent, staleReason = latestStatus.StaleReason,
                commit, latest, generation = state.SourceGenerations.GetValueOrDefault(SourceId),
                revisions = scopedSnapshots
                    .Select(item =>
                    {
                        var status = ProfileStatus(item, latest == item.Id, configuredProfile, explicitProfile);
                        return new { item.Id, snapshotId = item.Id, item.CapturedUtc, name = item.Profile.Name, profileId = item.Profile.Fingerprint,
                            configuredProfileId = status.ConfiguredProfileId, profileMatchesConfigured = status.ProfileMatchesConfigured,
                            analysisCurrent = status.AnalysisCurrent, staleReason = status.StaleReason, item.IsPartial,
                            repositorySourceId = item.RepositorySourceId, repositorySnapshotId = item.RepositorySnapshotId,
                            sourceRevision = item.RepositorySourceRevision, profileRevision = item.RepositoryProfileRevision,
                            repositoryProfileId = item.RepositoryProfileId };
                    }).ToList()
            };
        });
    }

    public void RequireConfiguredProfile(string? snapshot, AnalysisProfile profile)
    {
        Wire.Require(snapshot is not null && Inspect(snapshot).Snapshot.Profile.Fingerprint == profile.Fingerprint,
            "El perfil configurado cambió. Previsualiza y aplica un inventario antes de analizar.");
        if (_repositoryConfiguration is { RepositorySourceId: not null } configuration)
        {
            var selected = Inspect(snapshot).Snapshot;
            Wire.Require(selected.RepositorySourceId == configuration.RepositorySourceId
                && selected.RepositorySnapshotId == configuration.RepositorySnapshotId
                && selected.RepositorySourceRevision == configuration.RepositorySourceRevision
                && selected.RepositoryProfileRevision == configuration.RepositoryProfileRevision
                && selected.RepositoryProfileId == configuration.RepositoryProfileId
                && selected.RepositoryProfileId == profile.Fingerprint,
                "El inventario pertenece a otra revisión de origen o perfil; previsualízalo otra vez.");
        }
    }

    public void RequireConfiguredProfile(string? snapshot, CodeSourceRevision configuration) =>
        RequireConfiguredProfile(snapshot, configuration.Profile);

    public CodeInventoryResult Inventory(CodeInventoryInput input, CancellationToken cancellation)
    {
        var snapshot = ScanInventory(input, cancellation);
        Wire.Require(input.PreviewId is null || input.PreviewId == snapshot.Id, "Cambió la carpeta o el perfil. Genera una nueva vista previa.");
        if (HasState())
        {
            var current = _store!.Read(state =>
            {
                var latest = state.Latest.GetValueOrDefault(SourceId);
                return latest == snapshot.Id
                    ? (Id: latest, Generation: state.SourceGenerations.GetValueOrDefault(SourceId))
                    : ((string? Id, long Generation)?)null;
            });
            if (current is { } replay)
                return new(snapshot.Id, snapshot.Id, replay.Generation, snapshot.RepositorySnapshotId,
                    snapshot.RepositorySourceRevision, snapshot.RepositoryProfileRevision, snapshot.Profile.Fingerprint,
                    snapshot.IsPartial, AlreadyKnown: true, TasksAdded: 0, TasksInvalidated: 0);
        }
        var result = _workspace!.Commit(snapshot, input.ExpectedSnapshotId, input.ExpectedGeneration);
        var generation = Inspect(result.Snapshot.Id).Generation;
        return new(result.Snapshot.Id, result.Snapshot.Id, generation, result.Snapshot.RepositorySnapshotId,
            result.Snapshot.RepositorySourceRevision, result.Snapshot.RepositoryProfileRevision,
            result.Snapshot.Profile.Fingerprint, result.Snapshot.IsPartial, result.AlreadyKnown,
            result.TasksAdded, result.TasksInvalidated);
    }

    public CodeInventoryPreviewResult PreviewInventory(CodeInventoryInput input, CancellationToken cancellation)
    {
        var snapshot = ScanInventory(input, cancellation);
        var prior = input.ExpectedSnapshotId is null ? null : Inspect(input.ExpectedSnapshotId);
        Wire.Require(prior is null ? !HasState() : prior.Current && prior.Generation == input.ExpectedGeneration,
            "Cambió la activación. Actualiza la revisión antes de previsualizar.");
        var diff = InventoryScanner.Diff(prior?.Snapshot, snapshot);
        return new(snapshot.Id, snapshot.Id, snapshot.RepositorySnapshotId,
            snapshot.RepositorySourceRevision, snapshot.RepositoryProfileRevision, snapshot.Profile.Fingerprint,
            snapshot.IsPartial, diff.ProfileChanged, diff.Changes.Count,
            diff.Changes.Take(PageSize).ToList(), snapshot.Issues.Take(PageSize).ToList());
    }

    internal void PrepareRepository(RepositorySnapshot repository, AnalysisProfile profile, CancellationToken cancellation)
    {
        RequireAvailable();
        ValidateProfile(profile);
        var extensions = repository.Files.Count == 0 ? InventoryScanner.DefaultExtensions
            : repository.Files.Select(file => Path.GetExtension(file.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var snapshot = new InventoryScanner().Scan(_root!, SourceId, profile, extensions, cancellation);
        var included = snapshot.Entries.Where(e => e.State == EntryState.Incluida).ToDictionary(e => e.Path, StringComparer.Ordinal);
        Wire.Require(!snapshot.IsPartial && included.Count == repository.Files.Count
            && repository.Files.All(file => included.TryGetValue(file.Path, out var found)
                && found.Sha256 == file.Sha256 && found.Bytes == file.Bytes),
            "El inventario no coincide con el árbol del commit. Se conserva la revisión anterior.");
        cancellation.ThrowIfCancellationRequested();
        snapshot = BindRepositoryContext(snapshot);
        _workspace!.Commit(snapshot);
        if (included.Keys.Any(AblAnalyzer.Supports))
        {
            _workspace.RunAbl(SourceId, included.Count + 1, owner: "abl-repository", cancellation: cancellation);
            cancellation.ThrowIfCancellationRequested();
        }
    }

    internal static void ValidateProfile(AnalysisProfile? profile)
    {
        Wire.Require(profile is not null && !string.IsNullOrWhiteSpace(profile.Name) && profile.Name.Length <= 120
            && profile.Name.All(ch => !char.IsControl(ch)), "Indica un nombre de perfil de hasta 120 caracteres.");
        Wire.Require(profile.ProPath is null || profile.ProPath.All(path => path == "." || path is not null
            && Paths.SafeRelative(path) && !path.Contains(':')), "PROPATH admite . o rutas relativas a la carpeta autorizada, con /.");
        Wire.Require(profile.Defines is null || profile.Defines.All(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null),
            "Los defines requieren nombre y valor explícitos.");
    }

    private Snapshot ScanInventory(CodeInventoryInput input, CancellationToken cancellation)
    {
        RequireAvailable();
        ValidateProfile(input.Profile);
        RequireActivationInput(input.ExpectedSnapshotId, input.ExpectedGeneration);
        var snapshot = new InventoryScanner().Scan(_root!, SourceId, input.Profile!, cancellation: cancellation);
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(snapshot.Issues.All(issue => issue.Path != "."), "No se pudo enumerar la carpeta de código. Se conserva la revisión anterior.");
        RequireAvailable();
        return BindRepositoryContext(snapshot);
    }

    private Snapshot BindRepositoryContext(Snapshot snapshot)
    {
        var config = _repositoryConfiguration;
        var context = _repositoryAnalysisContext;
        if (config?.RepositorySourceId is null && context is null) return snapshot;
        var sourceId = context?.SourceId ?? config!.RepositorySourceId!;
        var repositorySnapshotId = context?.RepositorySnapshotId ?? config!.RepositorySnapshotId!;
        var sourceRevision = context?.SourceRevision ?? config!.RepositorySourceRevision!.Value;
        var profileRevision = context?.ProfileRevision ?? config!.RepositoryProfileRevision!.Value;
        var profileId = context?.ProfileId ?? config!.RepositoryProfileId!;
        Wire.Require(profileId == snapshot.Profile.Fingerprint,
            "El contexto de repositorio no coincide con el perfil usado por el inventario.");
        var bound = snapshot with
        {
            RepositorySourceId = sourceId,
            RepositorySnapshotId = repositorySnapshotId,
            RepositorySourceRevision = sourceRevision,
            RepositoryProfileRevision = profileRevision,
            RepositoryProfileId = profileId
        };
        return bound with { Id = bound.CalculateId() };
    }

    public object Run(CodeRunInput input, CancellationToken cancellation)
    {
        RequireRunSnapshot(input);
        var result = _workspace!.RunAbl(SourceId, input.MaxTasks, owner: "abl-web",
            cancellation: cancellation, expectedSnapshotId: input.SnapshotId, expectedGeneration: input.Generation);
        return new { result.Processed, result.Cancelled, result.BudgetExhausted, result.RemainingUnits, result.GraphState, result.ScopeStatement };
    }

    public object RunSymbols(CodeRunInput input, CancellationToken cancellation)
    {
        RequireRunSnapshot(input);
        var result = _workspace!.RunContracts(SourceId, input.MaxTasks, owner: "abl-web-symbols",
            cancellation: cancellation, expectedSnapshotId: input.SnapshotId, expectedGeneration: input.Generation);
        return new { result.Processed, result.Cancelled, result.BudgetExhausted, result.RemainingUnits, result.MapState, result.ScopeStatement };
    }

    private void RequireRunSnapshot(CodeRunInput input)
    {
        RequireAvailable();
        RequireActivationInput(input.SnapshotId, input.Generation);
        Wire.Require(input.SnapshotId is not null && input.Generation > 0 && input.MaxTasks is >= 1 and <= 25,
            "Selecciona la revisión vigente y un lote de entre 1 y 25 tareas.");
        var snapshot = Inspect(input.SnapshotId);
        Wire.Require(snapshot.Current && snapshot.Generation == input.Generation, "Solo se analiza la activación vigente.");
        RequireRepositoryContext(snapshot.Snapshot);
        Wire.Require(snapshot.Snapshot.Entries.Any(entry => entry.State == EntryState.Incluida && AblAnalyzer.Supports(entry.Path)),
            "La revisión carece de unidades ABL textuales incluidas.");
    }

    public object Retry(CodeRetryInput input, CancellationToken cancellation)
    {
        RequireAvailable();
        RequireActivationInput(input.SnapshotId, input.Generation);
        Wire.Require(input.SnapshotId is not null && input.Generation > 0 && input.TaskId is not null && input.ExpectedAttempt >= 0,
            "Selecciona una tarea y su intento vigente.");
        ValidateId(input.TaskId);
        var snapshot = Inspect(input.SnapshotId);
        var task = snapshot.Tasks.SingleOrDefault(row => row.Task.Id == input.TaskId)?.Task;
        Wire.Require(snapshot.Current && snapshot.Generation == input.Generation && task is not null && CanRetry(task)
            && task.Attempts == input.ExpectedAttempt, "La tarea seleccionada ya no admite ese reintento.");
        cancellation.ThrowIfCancellationRequested();
        var retried = _workspace!.Retry(task.Id, "Reintento explícito desde Fuentes → Código.", input.AddAttempt ? 1 : 0,
            expectedAttempt: input.ExpectedAttempt);
        return new { retried.Id, retried.State, retried.Attempts, retried.MaxAttempts };
    }

    public object Revision(string id, int? page, string? filter)
    {
        RequireAvailable();
        var selected = Inspect(id);
        var snapshot = selected.Snapshot;
        RequireRepositoryReadable(snapshot);
        var index = Page(page);
        filter = Filter(filter);
        var entries = snapshot.Entries.Where(entry => Matches(entry.Path, filter)).ToList();
        var tasks = selected.Tasks.Where(row => row.Task.UnitPath is null || Matches(row.Task.UnitPath, filter)).ToList();
        var profileStatus = ProfileStatus(snapshot, selected.Current);
        var structureResults = _workspace!.StructureMaps(all: true)
            .Where(view => view.Result.SnapshotId == snapshot.Id && view.Result.Generation == selected.Generation).ToList();
        var structureVersions = new[] { AblStructureAnalyzer.Version, AblStructureAnalyzer.FieldLikeVersion, AblStructureAnalyzer.PreviousV8Version, AblStructureAnalyzer.PreviousV7Version, AblStructureAnalyzer.PreviousV6Version, AblStructureAnalyzer.PreviousV5Version,
            AblStructureAnalyzer.PreviousV4Version, AblStructureAnalyzer.PreviousV3Version, AblStructureAnalyzer.PreviousVersion,
            AblStructureAnalyzer.LegacyVersion };
        var structureVersion = structureVersions.FirstOrDefault(version => structureResults.Any(view => view.Result.AdapterVersion == version)
            || selected.Tasks.Any(row => row.Task.Kind == StructureMapTaskKind(version)));
        var structureMapKind = structureVersion is null ? StructureMapKind : StructureMapTaskKind(structureVersion);
        var structureKind = structureVersion is null ? StructureKind : StructureExtractTaskKind(structureVersion);
        var structureMaps = structureVersion is null ? new List<AblResultView<AblStructureMap>>()
            : structureResults.Where(view => view.Result.AdapterVersion == structureVersion).ToList();
        var structureMapIds = structureMaps.Select(view => view.Result.Id).ToHashSet(StringComparer.Ordinal);
        var structureMapTaskIds = structureMaps.Count > 0
            ? structureMaps.Select(view => view.Result.TaskId).ToHashSet(StringComparer.Ordinal)
            : selected.Tasks.Where(row => row.Task.Kind == structureMapKind).Select(row => row.Task.Id).ToHashSet(StringComparer.Ordinal);
        var contractMaps = structureMapIds.Count == 0 ? new List<AblResultView<AblContractMap>>() : _workspace!.ContractMaps(all: true)
            .Where(view => view.Result.SnapshotId == snapshot.Id && view.Result.Generation == selected.Generation
                && structureMapIds.Contains(view.Result.StructureMapId)).ToList();
        var contractMapTaskIds = contractMaps.Count > 0
            ? contractMaps.Select(view => view.Result.TaskId).ToHashSet(StringComparer.Ordinal)
            : selected.Tasks.Where(row => row.Task.Kind == ContractMapKind
                && structureMapTaskIds.Any(structureTaskId => row.Task.DependsOn.Contains(structureTaskId, StringComparer.Ordinal)))
                .Select(row => row.Task.Id).ToHashSet(StringComparer.Ordinal);
        var graphMapTaskIds = selected.Graph is { } selectedGraph
            ? new HashSet<string>([selectedGraph.Result.TaskId], StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        return new
        {
            snapshot.Id, snapshotId = snapshot.Id, snapshot.CapturedUtc, snapshot.Profile, profileId = snapshot.Profile.Fingerprint,
            configuredProfile = _repositoryConfiguration?.RepositorySourceId is not null && _configuredProfile is not null
                && RepositorySourceCatalog.IsUnknownProfile(_configuredProfile) ? null : _configuredProfile,
            profileConfigured = ProfileConfigured,
            configuredProfileId = profileStatus.ConfiguredProfileId, profileMatchesConfigured = profileStatus.ProfileMatchesConfigured,
            analysisCurrent = profileStatus.AnalysisCurrent, staleReason = profileStatus.StaleReason,
            repositorySourceId = snapshot.RepositorySourceId, repositorySnapshotId = snapshot.RepositorySnapshotId,
            sourceRevision = snapshot.RepositorySourceRevision, profileRevision = snapshot.RepositoryProfileRevision,
            repositoryProfileId = snapshot.RepositoryProfileId,
            snapshot.Extensions, unknown = RepositorySourceCatalog.ProfileUnknowns(snapshot.Profile),
            unknowns = _configuredProfile is null ? null : _repositoryConfiguration?.RepositorySourceId is not null
                ? RepositorySourceCatalog.ProfileUnknowns(_configuredProfile) : _configuredProfile.Unknowns(), snapshot.IsPartial,
            selected.Generation, selected.Current,
            entries = entries.Skip(index).Take(PageSize).Select(entry => new
            {
                entry.Path, entry.State, entry.IsDirectory, entry.Reason, entry.Bytes, entry.Sha256,
                analyzable = entry.State == EntryState.Incluida && AblAnalyzer.Supports(entry.Path)
            }).ToList(),
            totalEntries = entries.Count, issues = snapshot.Issues.Take(PageSize).ToList(), totalIssues = snapshot.Issues.Count,
            tasks = tasks.Skip(index).Take(PageSize).Select(row => new
            {
                row.Task.Id, row.Task.UnitPath, row.Task.Kind, row.Task.State, row.EffectiveState, row.Blockers, row.Task.Reason,
                row.Task.Result, row.Task.Attempts, row.Task.MaxAttempts, row.Task.LeaseUntilUtc,
                canRetry = !_readOnlyAnalysis && selected.Current && profileStatus.AnalysisCurrent != false && CanRetry(row.Task)
            }).ToList(),
            totalTasks = tasks.Count, pageSize = PageSize,
            phases = new[] { Phase("Referencias textuales", ExtractKind, GraphKind, graphMapTaskIds),
                Phase("Símbolos y relaciones", structureKind, structureMapKind, structureMapTaskIds),
                Phase("Contratos RUN locales", ContractKind, ContractMapKind, contractMapTaskIds, restrictToResultTaskIds: true) },
            canRun = !_readOnlyAnalysis && selected.Current && profileStatus.AnalysisCurrent != false
                && snapshot.Entries.Any(entry => entry.State == EntryState.Incluida && AblAnalyzer.Supports(entry.Path)),
            graph = selected.Graph is { } graph
                ? new { graph.Current, nodes = graph.Result.Nodes.Count, edges = graph.Result.Edges.Count, cycles = graph.Result.Cycles.Count } : null
        };

        object Phase(string name, string extract, string map, HashSet<string> resultTaskIds, bool restrictToResultTaskIds = false)
        {
            var rows = selected.Tasks.Where(row => row.Task.Kind == extract).ToList();
            var mapRows = resultTaskIds.Count == 1
                ? selected.Tasks.Where(row => resultTaskIds.Contains(row.Task.Id) && row.Task.Kind == map).ToList()
                : resultTaskIds.Count > 1 ? new List<TaskView>()
                    : restrictToResultTaskIds ? new List<TaskView>()
                        : selected.Tasks.Where(row => row.Task.Kind == map).ToList();
            var mapState = resultTaskIds.Count > 1 || mapRows.Count > 1
                ? "Ambiguo"
                : mapRows.Count switch
            {
                0 => resultTaskIds.Count == 1 ? "Desconocido" : null,
                1 => mapRows[0].EffectiveState.ToString(),
                _ => "Desconocido"
            };
            return new { name, total = rows.Count, states = rows.GroupBy(row => row.EffectiveState.ToString())
                .ToDictionary(group => group.Key, group => group.Count()), mapState, resultScope = "tareas de la generación seleccionada; el historial de tareas no se presenta como vigencia" };
        }

        // Cada versión "abl-local-structure/N" produce tareas "abl.structure.vN" y "abl.structure-map.vN".
        // Se deriva del número para que una nueva versión del analizador no quede asociada a tareas de otra.
        static string StructureMapTaskKind(string version) =>
            StructureVersionNumber(version) is { } n ? "abl.structure-map.v" + n : StructureMapKind;
        static string StructureExtractTaskKind(string version) =>
            StructureVersionNumber(version) is { } n ? "abl.structure.v" + n : StructureKind;
        static string? StructureVersionNumber(string version)
        {
            const string prefix = "abl-local-structure/";
            var n = version.StartsWith(prefix, StringComparison.Ordinal) ? version[prefix.Length..] : "";
            return n.Length > 0 && n.All(char.IsAsciiDigit) ? n : null;
        }
    }

    public object Diff(string before, string after, int? page)
    {
        RequireAvailable();
        var index = Page(page);
        var a = Inspect(before).Snapshot;
        var b = Inspect(after).Snapshot;
        RequireRepositoryReadable(a);
        RequireRepositoryReadable(b);
        var diff = InventoryScanner.Diff(a, b);
        return new { diff.PreviousId, diff.CurrentId, diff.ProfileChanged, aPartial = a.IsPartial, bPartial = b.IsPartial,
            total = diff.Changes.Count, pageSize = PageSize, changes = diff.Changes.Skip(index).Take(PageSize).ToList() };
    }

    public object Unit(string id, string path, int? page)
    {
        RequireAvailable();
        var index = Page(page);
        var selected = Inspect(id);
        RequireRepositoryReadable(selected.Snapshot);
        var profileStatus = ProfileStatus(selected.Snapshot, selected.Current);
        var entry = selected.Snapshot.Entries.SingleOrDefault(item => item.Path == path);
        Wire.Require(entry is { State: EntryState.Incluida, IsDirectory: false } && AblAnalyzer.Supports(entry.Path),
            "La unidad ABL no pertenece a esa revisión o está fuera de su alcance.");
        RequireReadableUnit(entry);
        var unit = selected.Units.SingleOrDefault(row => row.Result.UnitPath == path);
        var graph = selected.Graph?.Result.Edges.Where(edge => edge.From == path && edge.UnitResultId == unit?.Result.Id)
            .ToLookup(edge => edge.EvidenceId, StringComparer.Ordinal);
        var result = unit?.Result;
        var references = result?.Analysis.References ?? [];
        var diagnostics = result?.Analysis.Diagnostics ?? [];
        var evidence = result?.EvidenceIds ?? [];
        return new
        {
            snapshotId = selected.Snapshot.Id, path, selected.Generation, current = unit?.Current,
            configuredProfile = _repositoryConfiguration?.RepositorySourceId is not null && _configuredProfile is not null
                && RepositorySourceCatalog.IsUnknownProfile(_configuredProfile) ? null : _configuredProfile,
            profileConfigured = ProfileConfigured,
            unknowns = _configuredProfile is null ? null : _repositoryConfiguration?.RepositorySourceId is not null
                ? RepositorySourceCatalog.ProfileUnknowns(_configuredProfile) : _configuredProfile.Unknowns(),
            profileId = selected.Snapshot.Profile.Fingerprint, configuredProfileId = profileStatus.ConfiguredProfileId,
            profileMatchesConfigured = profileStatus.ProfileMatchesConfigured, analysisCurrent = profileStatus.AnalysisCurrent,
            repositorySourceId = selected.Snapshot.RepositorySourceId, repositorySnapshotId = selected.Snapshot.RepositorySnapshotId,
            sourceRevision = selected.Snapshot.RepositorySourceRevision, profileRevision = selected.Snapshot.RepositoryProfileRevision,
            repositoryProfileId = selected.Snapshot.RepositoryProfileId,
            staleReason = profileStatus.StaleReason,
            resultId = result?.Id, result?.Attempt,
            complete = result?.Analysis.Complete, result?.Analysis.Encoding, result?.Analysis.Tokens,
            references = references.Select((reference, i) =>
            {
                var evidenceId = evidence[i];
                var edge = graph?[evidenceId].FirstOrDefault();
                return new { reference.Kind, reference.Target, reference.Location, reference.ContextDependent, evidenceId, edge?.Binding, edge?.To };
            }).Skip(index).Take(PageSize).ToList(),
            totalReferences = references.Count, totalDiagnostics = diagnostics.Count, pageSize = PageSize,
            diagnostics = diagnostics.Skip(index).Take(PageSize).ToList()
        };
    }

    public CodeEvidenceView Evidence(string snapshot, string id, CancellationToken cancellation,
        CodeSourceRevision? configuration = null)
    {
        RequireAvailable();
        ValidateId(snapshot);
        ValidateId(id);
        Wire.Require(HasState(), "Inventaría la carpeta de código antes de abrir evidencia.");
        var selected = Inspect(snapshot);
        RequireRepositoryReadable(selected.Snapshot);
        var excerpt = _workspace!.ReadAblEvidence(SourceId, _root!, snapshot, id, cancellation);
        var record = excerpt.Evidence;
        var configuredProfile = _configuredProfile ?? configuration?.Profile;
        var profileExplicit = _configuredProfile is not null ? _profileExplicit
            : configuration is null ? false : configuration.AnalysisProfileExplicit ?? true;
        var status = ProfileStatus(selected.Snapshot, selected.Current, configuredProfile, profileExplicit);
        var stale = status.StaleReason is not null;
        return new CodeEvidenceView(record.Id, record.SourceId, record.SnapshotId, record.UnitPath,
            record.Location.ByteOffset, record.Location.ByteLength, excerpt.Text, excerpt.RangeSha256,
            record.SourceSha256, record.Obsolete || stale, record.ProfileId, status.ConfiguredProfileId,
            status.ProfileMatchesConfigured, status.AnalysisCurrent, status.StaleReason, stale, record.Obsolete)
        {
            StartLine = excerpt.StartLine,
            EndLine = excerpt.EndLine,
            RepositorySourceId = selected.Snapshot.RepositorySourceId,
            RepositorySnapshotId = selected.Snapshot.RepositorySnapshotId,
            SourceRevision = selected.Snapshot.RepositorySourceRevision,
            ProfileRevision = selected.Snapshot.RepositoryProfileRevision,
            RepositoryProfileId = selected.Snapshot.RepositoryProfileId
        };
    }

    private string PhysicalRoot => _store is null ? _root! : PortableCodeRecovery.ResolveMountFromSpace(_store.DirectoryPath, _root!);
    private string? Folder => _root is null ? null : Path.GetFileName(_root);
    private string? ConfiguredProfileId => _configuredProfile?.Fingerprint;
    private bool? ProfileConfigured => _configuredProfile is null ? null : _profileExplicit;
    private (string? ConfiguredProfileId, bool? ProfileMatchesConfigured, bool? AnalysisCurrent, string? StaleReason)
        ProfileStatus(Snapshot snapshot, bool current, AnalysisProfile? configuredProfile = null, bool? profileExplicit = null)
    {
        configuredProfile ??= _configuredProfile;
        if (configuredProfile is null) return (null, null, null, null);
        var explicitProfile = profileExplicit ?? _profileExplicit;
        var isConfigured = _repositoryConfiguration?.RepositorySourceId is null
            || !RepositorySourceCatalog.IsUnknownProfile(configuredProfile);
        var configuredProfileId = isConfigured ? configuredProfile.Fingerprint : null;
        var matches = isConfigured ? string.Equals(snapshot.Profile.Fingerprint, configuredProfileId, StringComparison.Ordinal) : (bool?)null;
        var repositoryContextMatches = RepositoryContextMatches(snapshot);
        var analysisCurrent = current && explicitProfile && matches == true && repositoryContextMatches;
        var staleReason = !explicitProfile ? "profile-unconfirmed"
            : _repositoryConfiguration?.RepositorySourceId is not null
                && snapshot.RepositorySourceRevision != _repositoryConfiguration.RepositorySourceRevision ? "source-revision-changed"
            : _repositoryConfiguration?.RepositoryProfileRevision is not null
                && snapshot.RepositoryProfileRevision != _repositoryConfiguration.RepositoryProfileRevision ? "profile-revision-changed"
            : _repositoryConfiguration?.RepositorySnapshotId is not null
                && snapshot.RepositorySnapshotId != _repositoryConfiguration.RepositorySnapshotId ? "repository-snapshot-changed"
            : !isConfigured || matches != true ? "profile-changed"
            : !repositoryContextMatches ? "repository-context-changed"
            : !current ? "historical-snapshot" : null;
        return (configuredProfileId, matches, analysisCurrent, staleReason);
    }

    private bool RepositoryContextMatches(Snapshot snapshot)
    {
        var configuration = _repositoryConfiguration;
        if (configuration?.RepositorySourceId is null) return snapshot.RepositorySourceId is null;
        return snapshot.RepositorySourceId == configuration.RepositorySourceId
            && snapshot.RepositorySnapshotId == configuration.RepositorySnapshotId
            && snapshot.RepositorySourceRevision == configuration.RepositorySourceRevision
            && snapshot.RepositoryProfileRevision == configuration.RepositoryProfileRevision
            && snapshot.RepositoryProfileId == configuration.RepositoryProfileId
            && snapshot.RepositoryProfileId == snapshot.Profile.Fingerprint;
    }

    private bool RepositoryReadContextMatches(Snapshot snapshot)
    {
        if (_repositoryConfiguration?.RepositorySourceId is not { } sourceId)
            return snapshot.RepositorySourceId is null && snapshot.RepositorySnapshotId is null
                && snapshot.RepositorySourceRevision is null && snapshot.RepositoryProfileRevision is null
                && snapshot.RepositoryProfileId is null;

        var configuration = _repositoryConfiguration;
        var context = _repositoryReadContext;
        if (context is null || !snapshot.RepositoryContextValid || !IsScoped(snapshot)
            || context.Snapshot.Id != configuration.RepositorySnapshotId
            || context.Snapshot.ConfigurationRevision != configuration.RepositorySourceRevision
            || context.ProfileRevision < 1
            || context.Snapshot.ProfileRevision is { } outerProfileRevision
                && (context.ProfileRevision != outerProfileRevision || context.ProfileId != context.Snapshot.ProfileId)
            || context.Snapshot.ProfileRevision is null && context.Snapshot.ProfileId is not null)
            return false;

        if (snapshot.RepositorySourceId is not null)
            return snapshot.RepositorySourceId == sourceId
                && snapshot.RepositorySnapshotId == context.Snapshot.Id
                && snapshot.RepositorySourceRevision == context.Snapshot.ConfigurationRevision;

        // Legacy inner inventories have no outer-snapshot binding. Accept them only when the selected
        // published outer is genuinely legacy, its original profile is revision 1, and every file stamp
        // matches that outer's immutable manifest. A coincidentally shared root is insufficient.
        return context.Snapshot.ProfileRevision is null && context.Snapshot.ProfileId is null
            && context.ProfileRevision == 1
            && context.ProfileId == snapshot.Profile.Fingerprint
            && snapshot.Entries.Count(entry => !entry.IsDirectory) == context.Snapshot.Files.Count
            && SnapshotFilesMatch(snapshot, context.Snapshot.Files.ToDictionary(file => file.Path, StringComparer.Ordinal));
    }

    private void RequireRepositoryReadable(Snapshot snapshot) =>
        Wire.Require(RepositoryReadContextMatches(snapshot),
            "La revisión de análisis no está vinculada al snapshot de repositorio seleccionado.");

    private void RequireRepositoryContext(Snapshot snapshot)
    {
        if (_repositoryConfiguration?.RepositorySourceId is null) return;
        Wire.Require(RepositoryContextMatches(snapshot),
            "El inventario no corresponde a las revisiones actuales de origen, snapshot y perfil.");
    }
    private bool IsScoped(Snapshot snapshot) => snapshot.SourceId == SourceId && snapshot.Root == _root;
    private bool HasState() => _readOnlyAnalysis || File.Exists(Path.Combine(_store!.DirectoryPath, "workspace.json"))
        || File.Exists(Path.Combine(_store.DirectoryPath, ".workspace.initialized"));

    private AblSnapshotView Inspect(string id)
    {
        ValidateId(id);
        Wire.Require(HasState(), "La carpeta de código todavía carece de inventario.");
        return _workspace!.InspectAblSnapshot(SourceId, _root!, id);
    }

    private void RequireReadableUnit(InventoryEntry entry)
    {
        Wire.Require(Paths.SafeRelative(entry.Path) && !entry.Path.Contains(':'), "La ruta de la unidad sale del alcance.");
        var path = Paths.Full(Path.Combine(PhysicalRoot, entry.Path));
        Wire.Require(Paths.Within(path, PhysicalRoot), "La ruta de la unidad sale del alcance.");
        Paths.NoLinks(Path.GetDirectoryName(path)!);
        Wire.Require((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) == 0,
            "La unidad no es un archivo regular accesible.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    private string Availability()
    {
        if (_root is null) return "NotConfigured";
        try
        {
            var physical = PhysicalRoot;
            Paths.NoLinks(physical);
            if (!File.GetAttributes(physical).HasFlag(FileAttributes.Directory)) return "Missing";
            using var probe = Directory.EnumerateFileSystemEntries(physical).GetEnumerator();
            _ = probe.MoveNext();
            return "Ready";
        }
        catch (UnauthorizedAccessException) { return "Denied"; }
        catch (Exception ex) when (ex is DirectoryNotFoundException or FileNotFoundException) { return "Missing"; }
        catch (IOException) { return "Unavailable"; }
    }

    private void RequireAvailable() => Wire.Require(Availability() == "Ready", "La carpeta de código configurada no está disponible para lectura.");
    private static bool CanRetry(WorkItem task) => task.Kind is ExtractKind or GraphKind or StructureKind or StructureMapKind or ContractKind or ContractMapKind
        && task.State is WorkState.Parcial or WorkState.Fallida or WorkState.Bloqueada or WorkState.Cancelada;
    private static bool Matches(string path, string? filter) => filter is null || path.Contains(filter, StringComparison.OrdinalIgnoreCase);
    private static string? Filter(string? filter)
    {
        Wire.Require(filter is null || filter.Length <= 120, "El filtro admite hasta 120 caracteres.");
        return filter?.Trim();
    }
    private static int Page(int? page)
    {
        Wire.Require(page is null or >= 0 and <= 100000, "Página de código fuera de rango.");
        return (page ?? 0) * PageSize;
    }
    private static void RequireActivationInput(string? id, long? generation)
    {
        Wire.Require(generation >= 0 && (id is null) == (generation == 0), "Selecciona la revisión y su activación.");
        if (id is not null) ValidateId(id);
    }
    private static void ValidateId(string id) =>
        Wire.Require(id.Length == 64 && id.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f'), "Identificador de código inválido.");
}
