using System.Text;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record AblCodeSynthesisLimits(int MaxCandidates = 24, int MaxEvidenceReferences = 256,
    int MaxContextUtf8Bytes = 32768, int MaxOutputUtf8Bytes = 4096)
{
    public void Validate() => Wire.Require(MaxCandidates is >= 1 and <= 128
        && MaxEvidenceReferences is >= 1 and <= 10000
        && MaxContextUtf8Bytes is >= 1024 and <= 65536
        && MaxOutputUtf8Bytes is >= 512 and <= 4096,
        "El presupuesto de síntesis ABL está fuera de rango.");
}

public sealed record AblCodeSynthesisGeneratorIdentity(string Provider, string Model, string ModelSha256,
    string ModelRevision, string Precision, string Backend, string? Device, string BundleSha256,
    string? RuntimeManifestSha256, string SystemVersion, string PromptVersion, string PromptSha256,
    string SchemaVersion, string SchemaSha256, int MaxOutputTokens, int MaxPromptUtf8Bytes,
    int TimeoutSeconds, string ConfigurationSha256)
{
    public string ModelFingerprint { get; init; } = "";
}

public sealed record AblCodeSynthesisCitation(string EvidenceId, string UnitPath, string SourceSha256,
    long ByteOffset, long ByteLength, string RangeSha256, string Text);

/// <summary>Typed provenance available for one generated aspect; it is not semantic proof.</summary>
public sealed record AblCodeSynthesisAspectSupport(string Kind, string Source, string State, string? Summary,
    List<string> EvidenceIds, List<AblCodeSynthesisGuardLink> GuardLinks)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SupportId { get; init; }
}

/// <summary>Candidate-local evidence completeness, separate from global inventory coverage and budgets.</summary>
public sealed record AblCodeSynthesisLocalEvidenceCompleteness(string Status, List<string> Reasons)
{
    public const string VerifiedCompleteStatus = "VerifiedComplete";
    public const string IncompleteStatus = "Incomplete";
    public const string UnknownStatus = "Unknown";
}

/// <summary>Structural ControlMap association between a guard predicate and a candidate statement.</summary>
public sealed record AblCodeSynthesisGuardLink(string IfNodeId, string Branch,
    string GuardEvidenceId, string ActionEvidenceId);

public sealed record AblCodeSynthesisBasis(string CandidateKey, string UnitPath, string State,
    string? Concept, string? Summary, List<string> EvidenceIds, List<string> Warnings)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AblCodeSynthesisAspectSupport>? AspectSupports { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AblCodeSynthesisLocalEvidenceCompleteness? LocalEvidenceCompleteness { get; init; }
}

public sealed record AblCodeSynthesisContext(string ExploreResultId, string RuleCandidateReportId,
    string DataMapId, string ControlMapId, string? MemberAssignmentMapId, string SnapshotId,
    string ProfileId, long Generation, string InputSha256, int ContextUtf8Bytes,
    AblCodeSynthesisLimits Limits, List<AblCodeSynthesisBasis> Candidates,
    List<AblCodeSynthesisCitation> Citations, List<string> Warnings,
    AblCodeSynthesisGeneratorIdentity? Generator = null, bool Complete = true);

public sealed record AblCodeSynthesisPlan(string Id, string Version, string ExploreResultId,
    string RuleCandidateReportId, string DataMapId, string ControlMapId, string? MemberAssignmentMapId,
    string SnapshotId, string ProfileId, long Generation, string ProtocolId, string VariantKey,
    string InputSha256, AblCodeSynthesisGeneratorIdentity Generator, AblCodeSynthesisLimits Limits,
    string TaskId, DateTimeOffset CreatedUtc, long CreatedRevision)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? DispatchStartedUtc { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionManifestId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionCandidateKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PartitionCandidateContextComplete { get; init; }
}

public sealed record AblCodeSynthesisReport(string Id, string Version, string PlanId, string ExploreResultId,
    string RuleCandidateReportId, string DataMapId, string ControlMapId, string? MemberAssignmentMapId,
    string SnapshotId, string ProfileId, long Generation, string ProtocolId, string VariantKey,
    string State, bool Complete, bool ContextComplete, string InputSha256, string? OutputSha256,
    AblCodeSynthesisGeneratorIdentity Generator, AblCodeSynthesisLimits Limits,
    HypothesisSpec? Spec, List<AblCodeSynthesisBasis> Candidates,
    List<AblCodeSynthesisCitation> Citations, List<string> Warnings, List<string> StopReasons,
    string TaskId, int Attempt, DateTimeOffset CreatedUtc)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AblCodeSynthesisValidationDiagnostic? ValidationDiagnostic { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionManifestId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionCandidateKey { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PartitionCandidateContextComplete { get; init; }
}

/// <summary>Bounded, non-sensitive context for a rejected support-kind choice.</summary>
public sealed record AblCodeSynthesisValidationDiagnostic(string Code, string AspectKind, string SupportId,
    string SupportKind, string CandidateKey);

public sealed record AblCodeSynthesisCandidatePartition(string CandidateKey, string Status, string PartitionId,
    string? CandidateInputSha256, int? ContextUtf8Bytes, int? PromptUtf8Bytes, bool CandidateContextComplete,
    List<string> SupportIds, List<string> EvidenceIds, List<string> BlockedReasons);

/// <summary>
/// Read-only, deterministic candidate-atomic partition preview. InventoryComplete means the inventory of the
/// RuleCandidateReport is complete and has no unlinked declarations; it does not establish corpus completeness,
/// semantic quality, model coverage, or business acceptance.
/// </summary>
public sealed record AblCodeSynthesisPartitionManifest(string Id, string Version, string ExploreResultId,
    string RuleCandidateReportId, string DataMapId, string ControlMapId, string? MemberAssignmentMapId,
    string SnapshotId, string ProfileId, long Generation, string CandidateInventorySha256, string InputSha256,
    AblCodeSynthesisGeneratorIdentity Generator, AblCodeSynthesisLimits Limits, bool SourceReportComplete,
    bool InventoryComplete, bool AllPartitionsReady, List<string> CoverageGaps,
    List<AblCodeSynthesisCandidatePartition> Candidates)
{
    public const string CurrentVersion = "abl-code-synthesis-partition-manifest/1";
    public const string ReadyStatus = "Ready";
    public const string BlockedStatus = "Blocked";
    public const string PartitionPlanVersion = "abl-code-synthesis-partition-plan/1";
    public const string PartitionReportVersion = "abl-code-synthesis-partition-report/1";
    public const string PartitionGeneratedByVersion = "abl-code-synthesis-partition-generated-by/1";

    internal string CalculateInputSha256() => Wire.Hash(Wire.Encode(this with { Id = "", InputSha256 = "" }));
}

public sealed record AblCodeSynthesisStoredPartitionManifest(AblCodeSynthesisPartitionManifest Manifest,
    bool Current);

public sealed record AblCodeSynthesisStoredPlan(AblCodeSynthesisPlan Plan, bool Current, bool DispatchStarted);
public sealed record AblCodeSynthesisStoredReport(AblCodeSynthesisReport Report, bool Current);

public sealed record AblCodeSynthesisRunReport(string PlanId, int Processed, string TaskState,
    string? ResultId, bool Cancelled);

public sealed record HypothesisGeneratedBy(string Version, string ReportId, string PlanId,
    string ProtocolId, string VariantKey, string GeneratorFingerprint, string ReportSha256,
    List<string> SelectedKeys)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MemberAssignmentMapId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionManifestId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PartitionCandidateKey { get; init; }
}

public sealed record AblCodeSynthesisModelResponse(string State, List<HypothesisProposal> Candidates);

/// <summary>A safe, stable diagnosis for a rejected provider response. Never carries raw model text.</summary>
public sealed class AblCodeSynthesisOutputException : InvalidOperationException
{
    private static readonly HashSet<string> AllowedCodes = new(StringComparer.Ordinal)
    {
        "INCOMPLETE_MODEL_OUTPUT", "INVALID_MODEL_RESPONSE", "OUTPUT_BUDGET_EXCEEDED",
        "MODEL_OUTPUT_BOUND_CANDIDATE_MISMATCH"
    };

    internal AblCodeSynthesisOutputException(string code, string? outputSha256 = null)
        : base("La respuesta del generador local fue rechazada.")
    {
        Wire.Require(AllowedCodes.Contains(code), "Código de diagnóstico de síntesis inválido.");
        Wire.Require(outputSha256 is null || outputSha256.Length == 64 && outputSha256.All(Uri.IsHexDigit),
            "Huella de salida rechazada inválida.");
        Code = code;
        OutputSha256 = outputSha256?.ToLowerInvariant();
    }

    public string Code { get; }
    public string? OutputSha256 { get; }
}

/// <summary>A fixed, non-sensitive validation diagnosis for rejected synthesis output.</summary>
internal sealed class AblCodeSynthesisValidationException : InvalidOperationException
{
    private static readonly HashSet<string> AllowedCodes = new(StringComparer.Ordinal)
    {
        "MODEL_OUTPUT_EVIDENCE_TEXT_MISMATCH", "MODEL_OUTPUT_INVALID_JSON", "MODEL_OUTPUT_DUPLICATE_PROPERTY", "MODEL_OUTPUT_INVALID_SHAPE",
        "MODEL_OUTPUT_CANDIDATE_COUNT", "MODEL_OUTPUT_ASPECT_COUNT", "MODEL_OUTPUT_INVALID_ASPECT_KIND",
        "MODEL_OUTPUT_DUPLICATE_ASPECT_KIND", "MODEL_OUTPUT_KEY_INVALID", "MODEL_OUTPUT_CONCEPT_INVALID",
        "MODEL_OUTPUT_CONCEPT_LIMIT", "MODEL_OUTPUT_ALIASES_INVALID", "MODEL_OUTPUT_ALIASES_LIMIT",
        "MODEL_OUTPUT_DUPLICATE_ALIAS_NAME", "MODEL_OUTPUT_SUMMARY_INVALID", "MODEL_OUTPUT_SUMMARY_LIMIT",
        "MODEL_OUTPUT_DEPENDENCY_INVALID", "MODEL_OUTPUT_DEPENDENCY_LIMIT", "MODEL_OUTPUT_DEPENDENCY_NOT_ALLOWED",
        "MODEL_OUTPUT_ASPECT_KEY_INVALID",
        "MODEL_OUTPUT_DUPLICATE_ASPECT_KEY", "MODEL_OUTPUT_ASPECT_PROPOSAL_INVALID",
        "MODEL_OUTPUT_ASPECT_PROPOSAL_LIMIT", "MODEL_OUTPUT_ASPECT_EVIDENCE_LIMIT",
        "MODEL_OUTPUT_UNKNOWN_ALIAS",
        "MODEL_OUTPUT_DUPLICATE_ALIAS", "MODEL_OUTPUT_FACT_WITHOUT_CITATION", "MODEL_OUTPUT_UNKNOWN_WITH_CITATION",
        "MODEL_OUTPUT_NO_CITATIONS", "MODEL_OUTPUT_INVALID_HYPOTHESIS_SPEC",
        "MODEL_OUTPUT_ASPECT_UNSUPPORTED", "MODEL_OUTPUT_ASPECT_EVIDENCE_UNSUPPORTED",
        "MODEL_OUTPUT_GUARD_EVIDENCE_INCOMPLETE", "MODEL_OUTPUT_CANDIDATE_UNSUPPORTED",
        "MODEL_OUTPUT_UNKNOWN_SUPPORT_ID", "MODEL_OUTPUT_SUPPORT_CANDIDATE_MISMATCH",
        "MODEL_OUTPUT_SUPPORT_KIND_MISMATCH", "MODEL_OUTPUT_SUPPORT_FOR_UNKNOWN_ASPECT",
        "MODEL_OUTPUT_CONCEPT_EMPTY", "MODEL_OUTPUT_CONCEPT_BLANK", "MODEL_OUTPUT_CONCEPT_CONTROL",
        "MODEL_OUTPUT_ALIAS_IS_TRANSPORT_ID",
        "MODEL_OUTPUT_SUMMARY_EMPTY", "MODEL_OUTPUT_SUMMARY_BLANK", "MODEL_OUTPUT_SUMMARY_CONTROL",
        "MODEL_OUTPUT_ASPECT_PROPOSAL_EMPTY", "MODEL_OUTPUT_ASPECT_PROPOSAL_BLANK",
        "MODEL_OUTPUT_ASPECT_PROPOSAL_CONTROL",
        "MODEL_OUTPUT_UNCLOSED_DELIMITER", "MODEL_OUTPUT_EXCEPTION_FINALLY_CAPTURE_CLAIM",
        "MODEL_OUTPUT_SUMMARY_EXECUTION_CLAIM", "MODEL_OUTPUT_TRANSPORT_LABEL_IN_PROSE",
        "MODEL_OUTPUT_PROSE_EXECUTION_CLAIM"
    };

    internal AblCodeSynthesisValidationException(string code, AblCodeSynthesisValidationDiagnostic? diagnostic = null)
        : base("La respuesta generativa no cumplió la validación de propuesta ABL.")
    {
        Wire.Require(AllowedCodes.Contains(code), "Código de validación de propuesta desconocido.");
        Wire.Require(diagnostic is null || code == "MODEL_OUTPUT_SUPPORT_KIND_MISMATCH"
            && diagnostic.Code == code && IsDiagnosticKind(diagnostic.AspectKind)
            && IsDiagnosticKind(diagnostic.SupportKind) && diagnostic.SupportKind != diagnostic.AspectKind
            && IsDiagnosticSupportId(diagnostic.SupportId)
            && diagnostic.CandidateKey.Length is >= 1 and <= 40
            && diagnostic.CandidateKey.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-'),
            "Contexto de diagnóstico de soporte inválido.");
        Code = code;
        Diagnostic = diagnostic;
    }

    internal string Code { get; }
    internal AblCodeSynthesisValidationDiagnostic? Diagnostic { get; }
    private static bool IsDiagnosticKind(string kind) => kind is "Condition" or "Effect" or "Exception" or "Scope" or "Validity";
    private static bool IsDiagnosticSupportId(string id) => id.Length is >= 2 and <= 6 && id[0] == 'S'
        && uint.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is >= 1 and <= 10000;
    internal static bool IsAllowedCode(string? code) => code is not null && AllowedCodes.Contains(code);
    internal static bool IsAspectSupportCode(string? code) => code is
        "MODEL_OUTPUT_ASPECT_UNSUPPORTED" or "MODEL_OUTPUT_ASPECT_EVIDENCE_UNSUPPORTED"
        or "MODEL_OUTPUT_GUARD_EVIDENCE_INCOMPLETE" or "MODEL_OUTPUT_CANDIDATE_UNSUPPORTED";
    internal static bool IsAspectChoiceCode(string? code) => code is
        "MODEL_OUTPUT_UNKNOWN_SUPPORT_ID" or "MODEL_OUTPUT_SUPPORT_CANDIDATE_MISMATCH"
        or "MODEL_OUTPUT_SUPPORT_KIND_MISMATCH" or "MODEL_OUTPUT_SUPPORT_FOR_UNKNOWN_ASPECT";
    internal static bool IsTextContractCode(string? code) => code is
        "MODEL_OUTPUT_CONCEPT_EMPTY" or "MODEL_OUTPUT_CONCEPT_BLANK" or "MODEL_OUTPUT_CONCEPT_CONTROL"
        or "MODEL_OUTPUT_SUMMARY_EMPTY" or "MODEL_OUTPUT_SUMMARY_BLANK" or "MODEL_OUTPUT_SUMMARY_CONTROL"
        or "MODEL_OUTPUT_ASPECT_PROPOSAL_EMPTY" or "MODEL_OUTPUT_ASPECT_PROPOSAL_BLANK"
        or "MODEL_OUTPUT_ASPECT_PROPOSAL_CONTROL";
    internal static bool IsQualityContractCode(string? code) => code is "MODEL_OUTPUT_ALIAS_IS_TRANSPORT_ID";
}

public sealed class AblCodeSynthesisConfiguration
{
    private readonly Func<AblCodeSynthesisGenerator> _create;
    private readonly Func<DocumentInferenceStatus> _status;

    internal AblCodeSynthesisConfiguration(AblCodeSynthesisGeneratorIdentity identity,
        Func<AblCodeSynthesisGenerator> create, Func<DocumentInferenceStatus> status)
    {
        Identity = identity;
        _create = create;
        _status = status;
    }

    public AblCodeSynthesisGeneratorIdentity Identity { get; }
    public DocumentInferenceStatus Status => _status();
    public AblCodeSynthesisGenerator Create() => _create();
}

public sealed partial class AblCodeSynthesisGenerator : IDisposable
{
    private readonly IDocumentChatTransport _transport;
    private readonly JsonElement _format;
    private readonly string _instructions;
    private bool _disposed;

    internal AblCodeSynthesisGenerator(AblCodeSynthesisGeneratorIdentity identity,
        IDocumentChatTransport transport, JsonElement format, string instructions)
    {
        Identity = identity;
        _transport = transport;
        _format = format;
        _instructions = instructions;
    }

    public AblCodeSynthesisGeneratorIdentity Identity { get; }

    internal async Task<string> GenerateAsync(string input, CancellationToken cancellation, int maxOutputUtf8Bytes = 4096)
    {
        Wire.Require(!_disposed, "El generador de síntesis ya está cerrado.");
        Wire.Require(maxOutputUtf8Bytes is >= 512 and <= 4096, "MaxOutputUtf8Bytes fuera del límite transportable 512..4096.");
        Wire.Require(Encoding.UTF8.GetByteCount(input) <= Identity.MaxPromptUtf8Bytes,
            "El contexto supera el presupuesto de prompt del perfil de síntesis.");
        var format = CandidateBoundFormat(input, out var boundKey);
        if (Identity.SystemVersion == AblEvidenceBound.Version)
            Wire.Require((long)Encoding.UTF8.GetByteCount(input) + Encoding.UTF8.GetByteCount(_instructions)
                + Encoding.UTF8.GetByteCount(format.GetRawText()) <= Identity.MaxPromptUtf8Bytes,
                "Evidence-bound input, instructions and schema exceed prompt budget.");
        var output = await _transport.RunAsync((chat, token) =>
            chat(_instructions, input, format, token), cancellation).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(output) > maxOutputUtf8Bytes)
            throw new AblCodeSynthesisOutputException("OUTPUT_BUDGET_EXCEEDED", Wire.Hash(output));
        RequireBoundCandidateOutput(output, boundKey);
        return output;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transport.Dispose();
    }
}
