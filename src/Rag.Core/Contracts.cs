using System.Security.Cryptography;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

public static class Wire
{
    public static readonly JsonSerializerOptions Json = Create();
    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        return options;
    }
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    public static T Decode<T>(string json) => JsonSerializer.Deserialize<T>(json, Json)
        ?? throw new InvalidDataException("El documento JSON está vacío.");
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    public static string Id(params string[] parts) => Hash(Encode(parts));
    public static void Require([DoesNotReturnIf(false)] bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    public static string Text(string value, string name)
    {
        Require(!string.IsNullOrWhiteSpace(value), $"Falta {name}.");
        Require(value.Length <= 8192, $"{name} excede el límite de longitud.");
        return value;
    }
}

public sealed record AnalysisProfile
{
    public string Name { get; init; } = "sin-confirmar";
    public string? LanguageVersion { get; init; }
    public string? EncodingName { get; init; }
    public string? SchemaVersion { get; init; }
    public List<string>? ProPath { get; init; }
    public SortedDictionary<string, string>? Defines { get; init; }
    // Explicit analysis policy, never inferred from the machine running RAG.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IncludePathComparison { get; init; }
    [JsonIgnore]
    public string Fingerprint
    {
        get
        {
            AblIncludePathPolicy.Validate(IncludePathComparison);
            var defines = Defines?.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => new[] { x.Key, x.Value }).ToArray();
            // Keep every existing profile/snapshot identity byte-exact when absent.
            return IncludePathComparison is null
                ? Wire.Hash(Wire.Encode(new { Name, LanguageVersion, EncodingName, SchemaVersion, ProPath, Defines = defines }))
                : Wire.Hash(Wire.Encode(new { Name, LanguageVersion, EncodingName, SchemaVersion, ProPath, Defines = defines, IncludePathComparison }));
        }
    }
    public List<string> Unknowns() => new[]
    {
        string.IsNullOrWhiteSpace(LanguageVersion) ? "versión de lenguaje" : null,
        string.IsNullOrWhiteSpace(EncodingName) ? "codificación" : null,
        string.IsNullOrWhiteSpace(SchemaVersion) ? "esquema" : null,
        ProPath is null ? "PROPATH" : null,
        Defines is null ? "defines" : null
    }.OfType<string>().ToList();
}

public enum EntryState { Incluida, Excluida, Inaccesible, Inestable }
public enum WorkState { Pendiente, EnCurso, Resuelta, Parcial, Bloqueada, Fallida, Cancelada, Obsoleta }
public enum Support { Extraido, Inferido, Observado, Validado }

public sealed record InventoryEntry(string Path, bool IsDirectory, long? Bytes, string? Sha256,
    EntryState State, string? Reason, DateTimeOffset? LastWriteUtc);
public sealed record InventoryIssue(string Path, string Reason);

public sealed record Snapshot
{
    public int FormatVersion { get; init; } = 1;
    public string Id { get; init; } = "";
    public string SourceId { get; init; } = "";
    public string Root { get; init; } = "";
    // Runtime-only read location. Never participates in snapshot/profile identity or serialization.
    [JsonIgnore]
    public string ReadRoot { get => _readRoot ?? Root; init => _readRoot = value; }
    private readonly string? _readRoot;
    public AnalysisProfile Profile { get; init; } = new();
    public List<string> Extensions { get; init; } = [];
    public DateTimeOffset CapturedUtc { get; init; }
    public List<InventoryEntry> Entries { get; init; } = [];
    public List<InventoryIssue> Issues { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositorySourceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositorySnapshotId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RepositorySourceRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RepositoryProfileRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositoryProfileId { get; init; }
    [JsonIgnore]
    public bool IsPartial => Issues.Count != 0 || Entries.Any(x => x.State is EntryState.Inaccesible or EntryState.Inestable);
    [JsonIgnore]
    public bool RepositoryContextValid => RepositorySourceId is null && RepositorySnapshotId is null
            && RepositorySourceRevision is null && RepositoryProfileRevision is null && RepositoryProfileId is null
        || RepositorySourceId is { Length: >= 1 and <= 48 } && RepositorySourceId.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_')
            && RepositorySnapshotId is { Length: 64 } && RepositorySnapshotId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            && RepositorySourceRevision is >= 1 && RepositoryProfileRevision is >= 1
            && RepositoryProfileId is { Length: 64 } && RepositoryProfileId.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
            && RepositoryProfileId == Profile.Fingerprint;
    public string CalculateId()
    {
        var content = Wire.Hash(Wire.Encode(new
        {
            FormatVersion, SourceId, Root, Profile = Profile.Fingerprint,
            Extensions = Extensions.Order(StringComparer.Ordinal),
            Entries = Entries.OrderBy(x => x.Path, StringComparer.Ordinal).Select(x => new
            { x.Path, x.IsDirectory, x.Bytes, x.Sha256, x.State, x.Reason }),
            Issues = Issues.OrderBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Reason, StringComparer.Ordinal)
        }));
        if (RepositorySourceId is null && RepositorySnapshotId is null && RepositorySourceRevision is null
            && RepositoryProfileRevision is null && RepositoryProfileId is null) return content;
        return Wire.Id("repository-code-snapshot/1", content, RepositorySourceId ?? "", RepositorySnapshotId ?? "",
            RepositorySourceRevision?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            RepositoryProfileRevision?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
            RepositoryProfileId ?? "");
    }
}

public sealed record UnitChange(string Path, string Kind);
public sealed record SnapshotDiff(string? PreviousId, string CurrentId, bool ProfileChanged, List<UnitChange> Changes);
public sealed record WorkEvent(DateTimeOffset AtUtc, string Action, string Detail);

public sealed class WorkItem
{
    public string Id { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string SnapshotId { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public long Generation { get; set; }
    public string? UnitPath { get; set; }
    public string Kind { get; set; } = "";
    public string Key { get; set; } = "";
    public string Reason { get; set; } = "";
    public int Priority { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public WorkState State { get; set; } = WorkState.Pendiente;
    public List<string> DependsOn { get; set; } = [];
    public string? IntrinsicBlocker { get; set; }
    public string? Owner { get; set; }
    public string? ClaimToken { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public string? Result { get; set; }
    public List<string> EvidenceIds { get; set; } = [];
    public DateTimeOffset CreatedUtc { get; set; }
    public List<WorkEvent> History { get; set; } = [];
}

public sealed record EvidenceLocation(long ByteOffset, long ByteLength, string? Symbol)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PdfPage { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentDocxLocator? Docx { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DocumentCsvLocator? Csv { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentXlsxLocator? Xlsx { get; init; }
}
public sealed record EvidenceRecord(string Id, string SourceId, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, EvidenceLocation Location, Support Support,
    string Claim, string Origin, DateTimeOffset CreatedUtc, string? ProducerTaskId,
    int? ProducerAttempt, string? ProducerDependenciesFingerprint, bool Obsolete);

public sealed record CodeSourceRevision(Guid OperationId, string RequestSha256, int Number, DateTimeOffset AtUtc,
    string Title, bool Active, AnalysisProfile Profile)
{
    // Upload-source profile maintenance is versioned independently from content revisions.
    // Null keeps the wire representation of pre-existing managed/repository histories unchanged.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ConfigurationRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AnalysisProfileExplicit { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositorySourceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositorySnapshotId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RepositorySourceRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RepositoryProfileRevision { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RepositoryProfileId { get; init; }
}
public sealed record RegisteredCodeSource(string Id, string Folder, List<CodeSourceRevision> History);

public sealed class WorkspaceState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, CodeBuildJob>? CodeBuildJobs { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, DocumentLibraryState>? DocumentLibraries { get; set; }
    /// <summary>Bloque 2: libraries whose rows live in workspace-catalog.sqlite. Older strict readers reject the state.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, LibraryCatalogPointer>? DocumentCatalog { get; set; }
    // Runtime only: the entries this state was completed from, and whether its libraries are complete.
    internal Dictionary<string, WorkspaceCatalog.Entry>? CatalogEntries { get; set; }
    internal HashSet<string>? LoadedIndexedLibraries { get; set; }
    internal bool CatalogHydrated { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, RegisteredCodeSource>? RegisteredCodeSources { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, RepositorySourceState>? RepositorySources { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, RegisteredRepositorySource>? RegisteredRepositorySources { get; set; }
    public int FormatVersion { get; set; } = 1;
    public long Revision { get; set; }
    public Dictionary<string, Snapshot> Snapshots { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Latest { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, long> SourceGenerations { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, WorkItem> Tasks { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvidenceRecord> Evidence { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblUnitResult> AblUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblGraphResult> AblGraphs { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblStructureResult> StructureUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblStructureMap> StructureMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblCallResult> CallContracts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblContractMap> ContractMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblValueResult> Values { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblValueMap> ValueMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblControlResult> Controls { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblControlMap> ControlMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblSchemaResult> Schemas { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblSchemaMap> SchemaMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblModuleResult> ModuleUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblModuleMap> ModuleMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblIncludeResult> IncludeUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblIncludeMap> IncludeMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblDynamicResult> DynamicUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblDynamicMap> DynamicMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblDataResult> DataUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblDataMap> DataMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblMemberAssignmentResult> MemberAssignmentUnits { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblMemberAssignmentMap> MemberAssignmentMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblExplorePlan> ExplorePlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblExploreGraph> ExploreGraphs { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblExploreResult> ExploreResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblExploreObjectRelations> ExploreObjectRelations { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, AblExploreBufferFieldMap> ExploreBufferFieldMaps { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, HypothesisPlan> HypothesisPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, HypothesisPackage> HypothesisPackages { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, HypothesisContrastPlan> HypothesisContrastPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, HypothesisContrast> HypothesisContrasts { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationProtocol> EvaluationProtocols { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationRun> EvaluationRuns { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationPlan> EvaluationPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationResult> EvaluationResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationReferenceRevision> EvaluationReferences { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationReferencePlan> ReferenceEvaluationPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationReferenceResult> ReferenceEvaluationResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvaluationCampaign> EvaluationCampaigns { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, CampaignIncident> CampaignIncidents { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, CampaignSharedFileDecision> CampaignSharedFileDecisions { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, CampaignAssessmentPlan> CampaignAssessmentPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, CampaignAssessmentResult> CampaignAssessmentResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DiscoveryPlan> DiscoveryPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DiscoveryCheckpoint> DiscoveryCheckpoints { get; set; } = new(StringComparer.Ordinal);
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, RuleIngestionDossier>? RuleIngestionDossiers { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, ObservedRuleAdmission>? ObservedRuleAdmissions { get; set; }
    public Dictionary<string, EvidenceAuditPlan> EvidenceAuditPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, EvidenceAuditResult> EvidenceAuditResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PackageComparisonPlan> PackageComparisonPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, PackageComparisonResult> PackageComparisonResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, SchemaTypePlan> SchemaTypePlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, SchemaTypeResult> SchemaTypeResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DataLineagePlan> DataLineagePlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DataLineageResult> DataLineageResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentCorpusPlan> DocumentCorpusPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentCorpusResult> DocumentCorpusResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentContextPlan> DocumentContextPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentContextResult> DocumentContextResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, TechnicalProvenanceRecord> TechnicalProvenance { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentProposalPlan> DocumentProposalPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentProposalResult> DocumentProposalResults { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentEvaluationProtocol> DocumentEvaluationProtocols { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentEvaluationRun> DocumentEvaluationRuns { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentEvaluationPlan> DocumentEvaluationPlans { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, DocumentEvaluationResult> DocumentEvaluationResults { get; set; } = new(StringComparer.Ordinal);
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, CodeDiscoveryDecisionLog>? CodeDiscoveryDecisions { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, AblCodeSynthesisPlan>? AblCodeSynthesisPlans { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, AblCodeSynthesisReport>? AblCodeSynthesisReports { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, AblCodeSynthesisPartitionManifest>? AblCodeSynthesisPartitionManifests { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AblProfileIncludeState? IncludeProfilePreprocessing { get; set; }
}

public sealed record TaskView(WorkItem Task, WorkState EffectiveState, List<string> Blockers);
public sealed record ScanCommit(Snapshot Snapshot, SnapshotDiff Diff, int TasksAdded, int TasksInvalidated, bool AlreadyKnown);
public sealed record WorkspaceReport(long Revision, int Snapshots, List<object> Sources,
    Dictionary<WorkState, int> TasksByState, List<List<string>> Cycles,
    int CurrentEvidence, int ObsoleteEvidence, bool KnownTasksClosed, string ScopeStatement);
