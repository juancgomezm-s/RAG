using System.Text;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed partial class Workspace
{
    public const string AblCodeSynthesisVersion = "abl-code-synthesis/1";
    public const string AblCodeSynthesisPlanKind = "abl.code-synthesis-plan.v1";
    private const string AblCodeSynthesisWireVersion = "abl-code-synthesis-wire/1";
    private const string AblCodeSynthesisWireVersionV2 = "abl-code-synthesis-wire/2";
    private const string AblCodeSynthesisWireVersionV3 = "abl-code-synthesis-wire/3";
    private const string AblCodeSynthesisWireVersionV4 = "abl-code-synthesis-wire/4";
    private const string AblCodeSynthesisWireVersionV5 = "abl-code-synthesis-wire/5";
    private const string AblCodeSynthesisWireVersionV6 = "abl-code-synthesis-wire/6";
    private const string AblCodeSynthesisWireVersionV7 = "abl-code-synthesis-wire/7";
    private const string AblCodeSynthesisReadableSystemVersionV8 = "abl-code-synthesis/8";
    private const string AblCodeSynthesisReadablePromptVersionV8 = "abl-code-synthesis-prompt/8";
    private const string AblCodeSynthesisReadableSystemVersionV9 = "abl-code-synthesis/9";
    private const string AblCodeSynthesisReadablePromptVersionV9 = "abl-code-synthesis-prompt/9";
    private const string AblCodeSynthesisReadableSystemVersionV10 = "abl-code-synthesis/10";
    private const string AblCodeSynthesisReadablePromptVersionV10 = "abl-code-synthesis-prompt/10";
    private const string AblCodeSynthesisReadableSystemVersionV11 = "abl-code-synthesis/11";
    private const string AblCodeSynthesisReadablePromptVersionV11 = "abl-code-synthesis-prompt/11";
    private const string AblCodeSynthesisReadableSystemVersionV12 = "abl-code-synthesis/12";
    private const string AblCodeSynthesisReadablePromptVersionV12 = "abl-code-synthesis-prompt/12";
    private const string AblCodeSynthesisReadableSystemVersionV13 = "abl-code-synthesis/13";
    private const string AblCodeSynthesisReadablePromptVersionV13 = "abl-code-synthesis-prompt/13";
    private const string AblCodeSynthesisReadableSystemVersionV14 = "abl-code-synthesis/14";
    private const string AblCodeSynthesisReadablePromptVersionV14 = "abl-code-synthesis-prompt/14";
    private const string AblCodeSynthesisReadableSystemVersionV15 = "abl-code-synthesis/15";
    private const string AblCodeSynthesisWireSchemaV2 = "abl-code-synthesis-json/2";
    private const string AblCodeSynthesisWireSchemaV3 = "abl-code-synthesis-json/3";
    private const string AblCodeSynthesisWireSchemaV4 = "abl-code-synthesis-json/4";
    private const string AblCodeSynthesisWireSchemaV5 = "abl-code-synthesis-json/5";
    private const string AblCodeSynthesisWireSchemaV6 = "abl-code-synthesis-json/6";
    private const string AblCodeSynthesisWireSchemaV7 = "abl-code-synthesis-json/7";
    private const string AblCodeSynthesisWireSchemaV8 = "abl-code-synthesis-json/8";

    private static bool IsAblCodeSynthesisWireSchema(string? version)
        => version is AblCodeSynthesisWireSchemaV2 or AblCodeSynthesisWireSchemaV3 or AblCodeSynthesisWireSchemaV4
            or AblCodeSynthesisWireSchemaV5 or AblCodeSynthesisWireSchemaV6 or AblCodeSynthesisWireSchemaV7
            or AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisAspectSupport(string? version)
        => version is AblCodeSynthesisWireSchemaV4 or AblCodeSynthesisWireSchemaV5 or AblCodeSynthesisWireSchemaV6
            or AblCodeSynthesisWireSchemaV7 or AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisSupportChoice(string? version)
        => version is AblCodeSynthesisWireSchemaV5 or AblCodeSynthesisWireSchemaV6 or AblCodeSynthesisWireSchemaV7
            or AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisTextContract(string? version)
        => version is AblCodeSynthesisWireSchemaV6 or AblCodeSynthesisWireSchemaV7 or AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisQualityContract(string? version)
        => version == AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisRoleSemantics(AblCodeSynthesisGeneratorIdentity? identity)
        => identity?.SystemVersion == AblCodeSynthesisReadableSystemVersionV13
            && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV13
            && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisScopeCompleteness(AblCodeSynthesisGeneratorIdentity? identity)
        => identity is not null && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8
            && ((identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV14
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV14)
                || (identity.SystemVersion is AblCodeSynthesisReadableSystemVersionV15 or "abl-code-synthesis/16" or AblEvidenceBound.Version
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV14));
    private static bool UsesAblCodeSynthesisRoleAwareWire(AblCodeSynthesisGeneratorIdentity? identity)
        => UsesAblCodeSynthesisRoleSemantics(identity) || UsesAblCodeSynthesisScopeCompleteness(identity);
    private static bool UsesAblCodeSynthesisGuardChain(AblCodeSynthesisGeneratorIdentity? identity)
        => UsesAblCodeSynthesisRoleAwareWire(identity)
            || (identity?.SystemVersion == AblCodeSynthesisReadableSystemVersionV12
                && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV12
                && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8);
    private static bool UsesAblCodeSynthesisLocalGuardSingle(AblCodeSynthesisGeneratorIdentity? identity)
        => identity?.SystemVersion == AblCodeSynthesisReadableSystemVersionV11
            && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV11
            && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8;
    private static bool UsesAblCodeSynthesisSupportKindDiagnostic(AblCodeSynthesisGeneratorIdentity? identity)
        => UsesAblCodeSynthesisLocalGuardSingle(identity) || UsesAblCodeSynthesisGuardChain(identity);
    private static bool UsesAblCodeSynthesisReadableWire(AblCodeSynthesisGeneratorIdentity? identity)
        => identity is not null
            && ((identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV8
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV8
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV6)
                || (identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV9
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV9
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV7)
                || (identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV10
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV10
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8)
                || (identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV11
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV11
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8)
                || (identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV12
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV12
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8)
                || (identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV13
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV13
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8)
                || (identity.SystemVersion == AblCodeSynthesisReadableSystemVersionV14
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV14
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8)
                || (identity.SystemVersion is AblCodeSynthesisReadableSystemVersionV15 or "abl-code-synthesis/16" or AblEvidenceBound.Version
                    && identity.PromptVersion == AblCodeSynthesisReadablePromptVersionV14
                    && identity.SchemaVersion == AblCodeSynthesisWireSchemaV8));

    private sealed record AblCodeSynthesisWireCandidate(string Key, string UnitPath, string State, string? Concept,
        string? Summary, List<string> EvidenceAliases, List<string> Warnings)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AblCodeSynthesisWireAspectSupport>? AspectSupports { get; init; }
    }
    private sealed record AblCodeSynthesisWireAspectSupport(string Kind, string Source, string State, string? Summary,
        List<string> EvidenceAliases, List<AblCodeSynthesisWireGuardLink> GuardLinks)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? SupportId { get; init; }
    }
    private sealed record AblCodeSynthesisWireGuardLink(string IfNodeId, string Branch,
        string GuardAlias, string ActionAlias);
    private sealed record AblCodeSynthesisWireEvidence(string Alias, string UnitPath, string Text);
    private sealed record AblCodeSynthesisWireInput(string WireVersion, string InputSha256,
        bool ContextComplete, List<string> Warnings, List<AblCodeSynthesisWireCandidate> Candidates,
        List<AblCodeSynthesisWireEvidence> Evidence);
    private sealed record AblCodeSynthesisReadableWireCandidate(string Key, string UnitPath, string State,
        List<string> Warnings, List<string> EvidenceAliases, List<AblCodeSynthesisReadableWireSupport> Supports)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public AblCodeSynthesisLocalEvidenceCompleteness? LocalEvidenceCompleteness { get; init; }
    }
    private sealed record AblCodeSynthesisReadableWireSupport(string SupportId, string Kind, string Basis, string State)
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Branch { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PredicateAlias { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LiteralStatementAlias { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? LiteralStatementAliases { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<string>? SourceFragmentAliases { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<AblCodeSynthesisReadableWireGuardLink>? GuardChain { get; init; }
    }
    private sealed record AblCodeSynthesisReadableWireGuardLink(string Branch, string PredicateAlias,
        string LiteralStatementAlias);
    private sealed record AblCodeSynthesisReadableWireInput(string WireVersion, string InputSha256,
        bool ContextComplete, List<string> Warnings, List<AblCodeSynthesisReadableWireCandidate> Candidates,
        List<AblCodeSynthesisWireEvidence> Evidence);
    private sealed record AblCodeSynthesisWireBuild(object Input,
        Dictionary<string, string> AliasToPhysical,
        Dictionary<string, (string CandidateKey, AblCodeSynthesisAspectSupport Support)> SupportChoices);

    internal static bool IsAblSynthesisFinallyEvidence(WorkspaceState state, string controlMapId, string evidenceId)
        => state.ControlMaps.TryGetValue(controlMapId, out var controlMap)
            && controlMap.Nodes.Any(node => node.Node.Kind == "Finally"
                && string.Equals(node.EvidenceId, evidenceId, StringComparison.Ordinal));
    private sealed record AblCodeSynthesisSupportChoiceResponse(string State,
        List<AblCodeSynthesisSupportChoiceCandidate> Candidates);
    private sealed record AblCodeSynthesisSupportChoiceCandidate(string Key, string Concept,
        List<string> Aliases, string Summary, List<AblCodeSynthesisSupportChoiceAspect> Aspects,
        List<string> DependsOn);
    private sealed record AblCodeSynthesisSupportChoiceAspect(string Key, string Kind,
        string? Proposal, string? SupportId);

    private static bool CurrentAblCodeSynthesisPlan(WorkspaceState state, AblCodeSynthesisPlan plan)
    {
        if (!state.Tasks.TryGetValue(plan.TaskId, out var task)
            || state.Latest.GetValueOrDefault(task.SourceId) != plan.SnapshotId
            || state.SourceGenerations.GetValueOrDefault(task.SourceId) != plan.Generation
            || task.SnapshotId != plan.SnapshotId || task.ProfileId != plan.ProfileId || task.Generation != plan.Generation)
            return false;
        if (!state.ExploreResults.TryGetValue(plan.ExploreResultId, out var explore)
            || !state.ExploreGraphs.TryGetValue(explore.GraphId, out var graph)
            || !state.DataMaps.TryGetValue(plan.DataMapId, out var data)
            || !state.ControlMaps.TryGetValue(plan.ControlMapId, out var control)) return false;
        if (!state.EvaluationProtocols.TryGetValue(plan.ProtocolId, out var protocol)
            || !CurrentEvaluationProtocol(state, protocol)
            || protocol.SnapshotId != plan.SnapshotId || protocol.ProfileId != plan.ProfileId || protocol.Generation != plan.Generation)
            return false;
        var variant = protocol.Spec.Variants.SingleOrDefault(item => item.Key == plan.VariantKey);
        if (variant is null || variant.SystemVersion != plan.Generator.SystemVersion
            || variant.InstructionsSha256 != plan.Generator.PromptSha256 || variant.ModelVersion != plan.Generator.ModelFingerprint)
            return false;
        return CurrentAbl(state, explore.TaskId, explore.Attempt)
            && CurrentAbl(state, graph.TaskId, graph.Attempt)
            && CurrentDataMap(state, data) && CurrentControlMap(state, control)
            && graph.SnapshotId == plan.SnapshotId && graph.ProfileId == plan.ProfileId && graph.Generation == plan.Generation
            && data.Id == plan.DataMapId && data.ControlMapId == control.Id
            && (plan.MemberAssignmentMapId is null || state.MemberAssignmentMaps.TryGetValue(plan.MemberAssignmentMapId, out var memberMap)
                && CurrentMemberAssignmentMap(state, plan.MemberAssignmentMapId) && memberMap.ControlMapId == control.Id)
            && CurrentAblCodeSynthesisPartitionBinding(state, plan);
    }

    private static bool CurrentAblCodeSynthesisPartitionBinding(WorkspaceState state, AblCodeSynthesisPlan plan)
    {
        if (plan.PartitionManifestId is null && plan.PartitionId is null && plan.PartitionCandidateKey is null
            && plan.PartitionCandidateContextComplete is null)
            return plan.Version == AblCodeSynthesisVersion;
        if (plan.Version != AblCodeSynthesisPartitionManifest.PartitionPlanVersion
            || plan.PartitionManifestId is null || plan.PartitionId is null || plan.PartitionCandidateKey is null
            || plan.PartitionCandidateContextComplete != true
            || state.AblCodeSynthesisPartitionManifests is null
            || !state.AblCodeSynthesisPartitionManifests.TryGetValue(plan.PartitionManifestId, out var manifest))
            return false;
        if (manifest.Version != AblCodeSynthesisPartitionManifest.CurrentVersion
            || manifest.InputSha256 != manifest.CalculateInputSha256()
            || manifest.Id != Wire.Id(AblCodeSynthesisPartitionManifest.CurrentVersion, manifest.InputSha256)
            || manifest.ExploreResultId != plan.ExploreResultId || manifest.RuleCandidateReportId != plan.RuleCandidateReportId
            || manifest.DataMapId != plan.DataMapId || manifest.ControlMapId != plan.ControlMapId
            || manifest.MemberAssignmentMapId != plan.MemberAssignmentMapId
            || manifest.SnapshotId != plan.SnapshotId || manifest.ProfileId != plan.ProfileId
            || manifest.Generation != plan.Generation
            || Wire.Encode(manifest.Generator) != Wire.Encode(plan.Generator)
            || Wire.Encode(manifest.Limits) != Wire.Encode(plan.Limits)) return false;
        var entry = manifest.Candidates.SingleOrDefault(item => item.PartitionId == plan.PartitionId);
        return entry is not null && entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus
            && entry.CandidateContextComplete && entry.CandidateKey == plan.PartitionCandidateKey
            && entry.CandidateInputSha256 == plan.InputSha256;
    }

    private static void RequireCompatibleSynthesisProtocol(WorkspaceState state, AblCodeSynthesisContext context,
        string protocolId, string variantKey, AblCodeSynthesisGeneratorIdentity identity)
    {
        Wire.Require(state.EvaluationProtocols.TryGetValue(protocolId, out var protocol)
            && CurrentEvaluationProtocol(state, protocol), "El protocolo no existe o está obsoleto.");
        Wire.Require(protocol!.SnapshotId == context.SnapshotId && protocol.ProfileId == context.ProfileId
            && protocol.Generation == context.Generation, "El protocolo no pertenece a la activación seleccionada.");
        var variant = protocol.Spec.Variants.SingleOrDefault(v => v.Key == variantKey);
        Wire.Require(variant is not null && variant.SystemVersion == identity.SystemVersion
            && variant.InstructionsSha256.Equals(identity.PromptSha256, StringComparison.OrdinalIgnoreCase)
            && variant.ModelVersion == identity.ModelFingerprint,
            "La variante preregistrada no coincide exactamente con el sistema, prompt y modelo configurados.");
    }

    public AblCodeSynthesisContext BuildAblCodeSynthesisContext(string exploreResultId, string ruleCandidateReportId,
        AblCodeSynthesisConfiguration configuration, AblCodeSynthesisLimits? limits = null,
        CancellationToken cancellation = default, string? memberAssignmentMapId = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return BuildAblCodeSynthesisContextCore(exploreResultId, ruleCandidateReportId, configuration.Identity,
            limits, cancellation, memberAssignmentMapId);
    }

    private AblCodeSynthesisContext BuildAblCodeSynthesisContextCore(string exploreResultId, string ruleCandidateReportId,
        AblCodeSynthesisGeneratorIdentity identity, AblCodeSynthesisLimits? limits = null,
        CancellationToken cancellation = default, string? memberAssignmentMapId = null,
        string? onlyCandidateKey = null, bool preserveOversizedCandidate = false,
        RuleCandidateReport? knownCandidateReport = null)
    {
        limits ??= new(); limits.Validate(); cancellation.ThrowIfCancellationRequested();
        var report = knownCandidateReport ?? SuggestRuleCandidates(exploreResultId, cancellation: cancellation, memberAssignmentMapId: memberAssignmentMapId);
        Wire.Require(report.Id == ruleCandidateReportId && report.ExploreResultId == exploreResultId,
            "El ID del reporte de candidatos no coincide con la selección exacta.");

        var scoped = _store.Read(state =>
        {
            var explore = HypothesisInput(state, exploreResultId);
            var graph = state.ExploreGraphs[explore.GraphId];
            var data = state.DataMaps[graph.DataMapId];
            var control = state.ControlMaps[data.ControlMapId];
            Wire.Require(CurrentExploreResult(state, explore) && CurrentDataMap(state, data) && CurrentControlMap(state, control),
                "El recorrido o sus mapas no son actuales.");
            Wire.Require(report.SnapshotId == graph.SnapshotId && report.ProfileId == graph.ProfileId
                && report.Generation == graph.Generation && report.DataMapId == data.Id && report.ControlMapId == control.Id
                && report.MemberAssignmentMapId == memberAssignmentMapId,
                "El reporte no comparte los mapas/activación exactos del recorrido.");
            if (memberAssignmentMapId is not null)
                Wire.Require(CurrentMemberAssignmentMap(state, memberAssignmentMapId)
                    && state.MemberAssignmentMaps[memberAssignmentMapId].ControlMapId == control.Id,
                    "El mapa de asignaciones no es actual o no corresponde al control seleccionado.");
            return (State: state, Explore: explore, Graph: graph, Data: data, Control: control,
                Snapshot: state.Snapshots[graph.SnapshotId], SourceId: state.Tasks[explore.TaskId].SourceId);
        });

        var candidatePool = report.Candidates.OrderBy(candidate => candidate.Key, StringComparer.Ordinal).ToList();
        var selectedCandidates = onlyCandidateKey is null
            ? candidatePool.Take(limits.MaxCandidates).ToList()
            : candidatePool.Where(candidate => candidate.Key == onlyCandidateKey).Take(2).ToList();
        if (onlyCandidateKey is not null)
            Wire.Require(selectedCandidates.Count == 1, "La partición refiere una CandidateKey ausente o ambigua.");
        var warnings = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var warning in report.Warnings) warnings.Add(warning);
        foreach (var reason in report.StopReasons) warnings.Add("RULE_CANDIDATE_STOP:" + reason);
        if (!report.Complete) warnings.Add("RULE_CANDIDATE_REPORT_PARTIAL");
        if (onlyCandidateKey is not null) warnings.Add("CANDIDATE_PARTITION_INPUT_ONLY_NOT_GLOBAL_COVERAGE");
        if (onlyCandidateKey is not null && candidatePool.Count > selectedCandidates.Count)
            warnings.Add("CANDIDATES_OUTSIDE_THIS_PARTITION:" + (candidatePool.Count - selectedCandidates.Count).ToString(System.Globalization.CultureInfo.InvariantCulture));
        else if (candidatePool.Count > selectedCandidates.Count)
            warnings.Add("MAX_CANDIDATES_OMITTED:" + (candidatePool.Count - selectedCandidates.Count).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (report.Declarations.Any(declaration => declaration.CandidateKey is null))
            warnings.Add("UNLINKED_SCHEMA_DECLARATIONS_OMITTED");

        List<RuleCandidateCitation> SelectCitations() => selectedCandidates.SelectMany(candidate => CandidateCitations(candidate)
                .Concat(report.Declarations.Where(declaration => declaration.CandidateKey == candidate.Key)
                    .Select(declaration => new RuleCandidateCitation(declaration.EvidenceId, declaration.UnitPath,
                        declaration.SourceSha256, declaration.ByteOffset, declaration.ByteLength, declaration.RangeSha256, declaration.Text))))
            .GroupBy(citation => citation.EvidenceId, StringComparer.Ordinal).Select(group => group.First())
            .OrderBy(citation => citation.UnitPath, StringComparer.Ordinal).ThenBy(citation => citation.ByteOffset)
            .ThenBy(citation => citation.EvidenceId, StringComparer.Ordinal).ToList();

        var allCitations = SelectCitations();
        var physicalDeclarationEvidenceIds = UsesAblCodeSynthesisSupportKindDiagnostic(identity)
            ? report.Declarations.Where(declaration => selectedCandidates.Any(candidate => candidate.Key == declaration.CandidateKey))
                .Select(declaration => declaration.EvidenceId)
                .Except(selectedCandidates.SelectMany(CandidateCitations).Select(citation => citation.EvidenceId), StringComparer.Ordinal)
                .ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        if (preserveOversizedCandidate && onlyCandidateKey is not null && allCitations.Count > limits.MaxEvidenceReferences)
            warnings.Add("CANDIDATE_PARTITION_MAX_EVIDENCE_REFERENCES:" + onlyCandidateKey);
        if (preserveOversizedCandidate && onlyCandidateKey is not null && allCitations.Count > 10000)
            warnings.Add("CANDIDATE_PARTITION_EVIDENCE_HARD_LIMIT:" + onlyCandidateKey);
        while (onlyCandidateKey is null && allCitations.Count > limits.MaxEvidenceReferences && selectedCandidates.Count > 0)
        {
            var omitted = selectedCandidates[^1]; selectedCandidates.RemoveAt(selectedCandidates.Count - 1);
            warnings.Add("MAX_EVIDENCE_REFERENCES_OMITTED_CANDIDATE:" + omitted.Key);
            allCitations = SelectCitations();
        }
        if (onlyCandidateKey is null && (allCitations.Count > limits.MaxEvidenceReferences || allCitations.Count > 10000))
            throw new InvalidOperationException("Una sola cita excede MaxEvidenceReferences; amplíe el presupuesto o reduzca el candidato.");
        var fresh = allCitations.Where(citation => citation.Text is not null && citation.ByteLength > 0 && citation.ByteOffset >= 0
                && IsSha256(citation.SourceSha256) && IsSha256(citation.RangeSha256))
            .Select(citation => citation.EvidenceId).Distinct(StringComparer.Ordinal).ToList();
        IReadOnlyList<AblEvidenceExcerpt> excerpts = fresh.Count == 0 || (preserveOversizedCandidate && allCitations.Count > 10000)
            ? Array.Empty<AblEvidenceExcerpt>()
            : ReadAblEvidenceBatch(scoped.SourceId, scoped.Snapshot.Root, scoped.Graph.SnapshotId, fresh, cancellation);
        var excerptById = excerpts.ToDictionary(excerpt => excerpt.Evidence.Id, StringComparer.Ordinal);
        var physicallyCited = new List<AblCodeSynthesisCitation>();
        foreach (var citation in allCitations)
        {
            cancellation.ThrowIfCancellationRequested();
            if (citation.Text is null || citation.ByteLength <= 0 || citation.ByteOffset < 0
                || !IsSha256(citation.SourceSha256) || !IsSha256(citation.RangeSha256)) continue;
            if (!excerptById.TryGetValue(citation.EvidenceId, out var excerpt)) continue;
            var evidence = excerpt.Evidence;
            if (evidence is null || excerpt.Text is null || evidence.Obsolete || evidence.SnapshotId != report.SnapshotId
                || evidence.ProfileId != report.ProfileId || evidence.Generation != report.Generation
                || evidence.UnitPath != citation.UnitPath || evidence.SourceSha256 != citation.SourceSha256
                || evidence.Location.ByteOffset != citation.ByteOffset || evidence.Location.ByteLength != citation.ByteLength
                || evidence.Location.Xlsx is not null || evidence.Location.Docx is not null || evidence.Location.Csv is not null || evidence.Location.PdfPage is not null
                || (!physicalDeclarationEvidenceIds.Contains(citation.EvidenceId) && excerpt.Text != citation.Text)
                || !excerpt.RangeSha256.Equals(citation.RangeSha256, StringComparison.OrdinalIgnoreCase))
                continue;
            // Declaration.Text is the parsed semantic literal; its physical span covers the
            // VALEXP/VALMSG keyword and quotes. /11 uses the verified excerpt for citation text.
            var citedText = physicalDeclarationEvidenceIds.Contains(citation.EvidenceId) ? excerpt.Text : citation.Text;
            physicallyCited.Add(new(citation.EvidenceId, citation.UnitPath, citation.SourceSha256,
                citation.ByteOffset, citation.ByteLength, citation.RangeSha256, citedText));
        }
        if (preserveOversizedCandidate && onlyCandidateKey is not null
            && physicallyCited.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal)
                .SetEquals(allCitations.Select(citation => citation.EvidenceId)) == false)
            warnings.Add("CANDIDATE_PARTITION_CITATIONS_INCOMPLETE:" + onlyCandidateKey);
        if (!(preserveOversizedCandidate && onlyCandidateKey is not null))
            Wire.Require(physicallyCited.Count <= limits.MaxEvidenceReferences,
                "El contexto excede MaxEvidenceReferences; reduzca el alcance de candidatos.");

        var citationsById = physicallyCited.ToDictionary(citation => citation.EvidenceId, StringComparer.Ordinal);
        var bindingsById = scoped.Data.Graph.Bindings.ToDictionary(binding => binding.Id, StringComparer.Ordinal);
        var bases = new List<AblCodeSynthesisBasis>();
        foreach (var candidate in selectedCandidates)
        {
            var ids = CandidateCitations(candidate).Concat(report.Declarations.Where(declaration => declaration.CandidateKey == candidate.Key)
                    .Select(declaration => new RuleCandidateCitation(declaration.EvidenceId, declaration.UnitPath,
                        declaration.SourceSha256, declaration.ByteOffset, declaration.ByteLength, declaration.RangeSha256, declaration.Text)))
                .Select(citation => citation.EvidenceId)
                .Where(citationsById.ContainsKey).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            if (ids.Count == 0) { warnings.Add("CANDIDATE_WITHHELD_WITHOUT_PHYSICAL_CITATION:" + candidate.Key); continue; }
            var basisWarnings = candidate.Warnings.ToList();
            List<AblCodeSynthesisAspectSupport>? aspectSupports = null;
            if (UsesAblCodeSynthesisAspectSupport(identity.SchemaVersion))
            {
                var statementEvidenceIds = candidate.MemberAssignment is { } memberAssignment
                    ? new[] { memberAssignment.Statement.EvidenceId }
                    : candidate.DataBindingId is { } bindingId && bindingsById.TryGetValue(bindingId, out var binding)
                        ? new[] { binding.StatementEvidenceId }
                        : candidate.DataBindingId is null && candidate.Action.Citations.Count == 1
                            ? candidate.Action.Citations.Select(citation => citation.EvidenceId).ToArray()
                            : Array.Empty<string>();
                var physicalIds = citationsById.Keys.ToHashSet(StringComparer.Ordinal);
                var useGuardChain = UsesAblCodeSynthesisGuardChain(identity);
                var localGuardLinks = (UsesAblCodeSynthesisSupportKindDiagnostic(identity) || useGuardChain)
                    ? statementEvidenceIds.SelectMany(statementEvidenceId => LocalGuardLinksInState(scoped.State,
                        scoped.Control.Id, candidate.UnitPath, statementEvidenceId,
                        useGuardChain ? null : candidate.Condition.Citations.Select(citation => citation.EvidenceId)
                            .Distinct(StringComparer.Ordinal).ToList(),
                        requireCurrent: true))
                        .Where(link => statementEvidenceIds.Contains(link.StatementEvidenceId, StringComparer.Ordinal)
                            && (useGuardChain || (physicalIds.Contains(link.GuardEvidenceId)
                                && physicalIds.Contains(link.StatementEvidenceId))))
                        .Distinct().OrderBy(link => physicalIds.Contains(link.GuardEvidenceId)
                            ? citationsById[link.GuardEvidenceId].ByteOffset : long.MaxValue)
                        .ThenBy(link => link.GuardEvidenceId, StringComparer.Ordinal)
                        .ThenBy(link => link.StatementEvidenceId, StringComparer.Ordinal)
                        .Select(link => new AblCodeSynthesisGuardLink(link.IfNodeId, link.Branch,
                            link.GuardEvidenceId, link.StatementEvidenceId)).ToList()
                    : [];
                var finallyExceptionEvidenceIds = UsesAblCodeSynthesisRoleAwareWire(identity)
                    && candidate.Finalizations is null
                    ? candidate.Exceptions.SelectMany(fact => fact.Citations).Select(citation => citation.EvidenceId)
                        .Where(evidenceId => IsAblSynthesisFinallyEvidence(scoped.State, scoped.Control.Id, evidenceId))
                        .ToHashSet(StringComparer.Ordinal)
                    : null;
                aspectSupports = BuildAblCodeSynthesisAspectSupports(candidate,
                    statementEvidenceIds, physicalIds, UsesAblCodeSynthesisSupportChoice(identity.SchemaVersion),
                    localGuardLinks, UsesAblCodeSynthesisLocalGuardSingle(identity),
                    UsesAblCodeSynthesisGuardChain(identity), out var supportWarnings, finallyExceptionEvidenceIds);
                basisWarnings.AddRange(supportWarnings);
                basisWarnings = basisWarnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            }
            var basis = new AblCodeSynthesisBasis(candidate.Key, candidate.UnitPath, candidate.State,
                candidate.Action.Summary ?? candidate.Condition.Summary, candidate.Scope.Summary, ids, basisWarnings)
            {
                AspectSupports = aspectSupports
            };
            if (UsesAblCodeSynthesisScopeCompleteness(identity))
                basis = basis with
                {
                    LocalEvidenceCompleteness = AssessAblCodeSynthesisLocalEvidenceCompleteness(
                        report.Candidates.SingleOrDefault(item => item.Key == candidate.Key), basis, report, physicallyCited)
                };
            bases.Add(basis);
        }
        if (UsesAblCodeSynthesisSupportChoice(identity.SchemaVersion))
            AssignAblCodeSynthesisSupportIds(bases);
        if (physicallyCited.Count == 0) warnings.Add("NO_PHYSICAL_CITATIONS_AVAILABLE");
        if (UsesAblCodeSynthesisAspectSupport(identity.SchemaVersion))
            warnings.Add("ASPECT_SUPPORT_IS_STRUCTURAL_PROVENANCE_NOT_SEMANTIC_VALIDATION");
        if (UsesAblCodeSynthesisQualityContract(identity.SchemaVersion))
            warnings.Add("CONCEPT_TITLE_STYLE_NOT_SEMANTICALLY_VERIFIED");
        var basisEvidenceIds = bases.SelectMany(basis => basis.EvidenceIds).ToHashSet(StringComparer.Ordinal);
        physicallyCited = physicallyCited.Where(citation => basisEvidenceIds.Contains(citation.EvidenceId)).ToList();

        object MakeBody() => new
        {
            Version = AblCodeSynthesisVersion, ExploreResultId = exploreResultId, RuleCandidateReportId = report.Id,
            DataMapId = scoped.Data.Id, ControlMapId = scoped.Control.Id, MemberAssignmentMapId = memberAssignmentMapId,
            SnapshotId = scoped.Graph.SnapshotId, ProfileId = scoped.Graph.ProfileId, Generation = scoped.Graph.Generation,
            Generator = identity, Limits = limits, Complete = IsContextComplete(), Candidates = bases,
            Citations = physicallyCited,
            Warnings = warnings.ToList()
        };
        var canonical = Wire.Encode(MakeBody()); var contextBytes = Encoding.UTF8.GetByteCount(canonical);
        while (!preserveOversizedCandidate && contextBytes > limits.MaxContextUtf8Bytes && bases.Count > 0)
        {
            var omitted = bases[^1]; bases.RemoveAt(bases.Count - 1);
            if (UsesAblCodeSynthesisSupportChoice(identity.SchemaVersion))
                AssignAblCodeSynthesisSupportIds(bases);
            warnings.Add("MAX_CONTEXT_UTF8_OMITTED_CANDIDATE:" + omitted.CandidateKey);
            var retainedIds = bases.SelectMany(basis => basis.EvidenceIds).ToHashSet(StringComparer.Ordinal);
            physicallyCited = physicallyCited.Where(citation => retainedIds.Contains(citation.EvidenceId)).ToList();
            canonical = Wire.Encode(MakeBody()); contextBytes = Encoding.UTF8.GetByteCount(canonical);
        }
        if (!preserveOversizedCandidate)
            Wire.Require(contextBytes <= limits.MaxContextUtf8Bytes,
                "Warnings/context metadata exceden MaxContextUtf8Bytes; no se envía prompt parcial.");
        var contextComplete = IsContextComplete();
        return new(exploreResultId, report.Id, scoped.Data.Id, scoped.Control.Id, memberAssignmentMapId,
            scoped.Graph.SnapshotId, scoped.Graph.ProfileId, scoped.Graph.Generation, Wire.Hash(canonical),
            contextBytes, limits, bases, physicallyCited, warnings.ToList(), identity, contextComplete);

        bool IsContextComplete() => report.Complete && candidatePool.Count == selectedCandidates.Count
            && bases.Count == selectedCandidates.Count
            && !warnings.Any(warning => warning.StartsWith("MAX_", StringComparison.Ordinal)
                || warning.StartsWith("CANDIDATE_WITHHELD", StringComparison.Ordinal)
                || warning == "UNLINKED_SCHEMA_DECLARATIONS_OMITTED"
                || warning == "NO_PHYSICAL_CITATIONS_AVAILABLE");
    }

    public AblCodeSynthesisPartitionManifest BuildAblCodeSynthesisPartitionManifest(string exploreResultId,
        string ruleCandidateReportId, AblCodeSynthesisConfiguration configuration, AblCodeSynthesisLimits? limits = null,
        CancellationToken cancellation = default, string? memberAssignmentMapId = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return BuildAblCodeSynthesisPartitionManifestCore(exploreResultId, ruleCandidateReportId,
            configuration.Identity, limits, cancellation, memberAssignmentMapId);
    }

    private AblCodeSynthesisPartitionManifest BuildAblCodeSynthesisPartitionManifestCore(string exploreResultId,
        string ruleCandidateReportId, AblCodeSynthesisGeneratorIdentity identity, AblCodeSynthesisLimits? limits = null,
        CancellationToken cancellation = default, string? memberAssignmentMapId = null)
    {
        limits ??= new(); limits.Validate(); cancellation.ThrowIfCancellationRequested();
        var report = SuggestRuleCandidates(exploreResultId, cancellation: cancellation, memberAssignmentMapId: memberAssignmentMapId);
        Wire.Require(report.Id == ruleCandidateReportId && report.ExploreResultId == exploreResultId,
            "El manifiesto no corresponde al reporte de candidatos solicitado.");
        var ordered = report.Candidates.OrderBy(candidate => candidate.Key, StringComparer.Ordinal).ToList();
        Wire.Require(ordered.Select(candidate => candidate.Key).Distinct(StringComparer.Ordinal).Count() == ordered.Count,
            "El inventario del reporte contiene CandidateKey duplicadas.");
        var candidateInventorySha256 = CalculateAblCodeSynthesisCandidateInventorySha256(report);
        var entries = new List<AblCodeSynthesisCandidatePartition>(ordered.Count);
        foreach (var candidate in ordered)
        {
            cancellation.ThrowIfCancellationRequested();
            var partitionId = CalculateAblCodeSynthesisPartitionId(exploreResultId, report.Id, candidateInventorySha256,
                identity, limits, memberAssignmentMapId, candidate.Key);
            var context = BuildAblCodeSynthesisContextCore(exploreResultId, ruleCandidateReportId,
                identity, limits, cancellation, memberAssignmentMapId, candidate.Key,
                preserveOversizedCandidate: true, knownCandidateReport: report);
            var promptBytes = Encoding.UTF8.GetByteCount(SerializeAblCodeSynthesisInput(context));
            var basis = context.Candidates.SingleOrDefault(item => item.CandidateKey == candidate.Key);
            var supports = (basis?.AspectSupports ?? []).Where(support => support.SupportId is not null)
                .Select(support => support.SupportId!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            // The manifest records the candidate's full declared evidence inventory, not merely
            // the subset that passed physical verification in this preview. A mismatch blocks
            // the partition below; it must never make the inventory look smaller by omission.
            var evidenceIds = CandidateCitations(candidate)
                .Concat(report.Declarations.Where(declaration => declaration.CandidateKey == candidate.Key)
                    .Select(declaration => new RuleCandidateCitation(declaration.EvidenceId, declaration.UnitPath,
                        declaration.SourceSha256, declaration.ByteOffset, declaration.ByteLength,
                        declaration.RangeSha256, declaration.Text)))
                .Select(citation => citation.EvidenceId).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToList();
            var physicallyVerifiedEvidenceIds = context.Citations.Select(citation => citation.EvidenceId)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var blocked = new SortedSet<string>(StringComparer.Ordinal);
            if (UsesAblCodeSynthesisScopeCompleteness(identity)
                && basis?.LocalEvidenceCompleteness?.Status != AblCodeSynthesisLocalEvidenceCompleteness.VerifiedCompleteStatus)
            {
                if (basis?.LocalEvidenceCompleteness?.Reasons is { Count: > 0 } localReasons)
                    foreach (var reason in localReasons) blocked.Add(reason);
                else
                    blocked.Add("LOCAL_EVIDENCE_NOT_VERIFIABLE");
            }
            if (basis is null || context.Candidates.Count != 1)
                blocked.Add("CANDIDATE_SUPPORT_INCOMPLETE");
            if (context.Citations.Count == 0 || basis?.EvidenceIds.Count == 0)
                blocked.Add("CANDIDATE_WITHOUT_PHYSICAL_CITATIONS");
            if (evidenceIds.Count > limits.MaxEvidenceReferences
                || context.Citations.Count > limits.MaxEvidenceReferences
                || context.Warnings.Contains("CANDIDATE_PARTITION_MAX_EVIDENCE_REFERENCES:" + candidate.Key, StringComparer.Ordinal))
                blocked.Add("MAX_EVIDENCE_REFERENCES");
            if (context.Warnings.Any(warning => warning == "CANDIDATE_PARTITION_EVIDENCE_HARD_LIMIT:" + candidate.Key
                || warning == "CANDIDATE_PARTITION_CITATIONS_INCOMPLETE:" + candidate.Key
                || warning == "CANDIDATE_WITHHELD_WITHOUT_PHYSICAL_CITATION:" + candidate.Key))
                blocked.Add("CANDIDATE_SUPPORT_INCOMPLETE");
            if (!physicallyVerifiedEvidenceIds.SequenceEqual(evidenceIds, StringComparer.Ordinal))
                blocked.Add("CANDIDATE_SUPPORT_INCOMPLETE");
            if (context.ContextUtf8Bytes > limits.MaxContextUtf8Bytes)
                blocked.Add("MAX_CONTEXT_UTF8_BYTES");
            if (promptBytes > identity.MaxPromptUtf8Bytes)
                blocked.Add("MAX_PROMPT_UTF8_BYTES");
            var candidateContextComplete = blocked.Count == 0;
            entries.Add(new(candidate.Key,
                candidateContextComplete ? AblCodeSynthesisPartitionManifest.ReadyStatus : AblCodeSynthesisPartitionManifest.BlockedStatus,
                partitionId, context.InputSha256, context.ContextUtf8Bytes, promptBytes, candidateContextComplete,
                supports, evidenceIds, blocked.ToList()));
        }

        var unlinkedDeclarations = report.Declarations.Count(declaration => declaration.CandidateKey is null);
        var coverageGaps = new SortedSet<string>(StringComparer.Ordinal);
        if (!report.Complete) coverageGaps.Add("RULE_CANDIDATE_REPORT_PARTIAL");
        foreach (var reason in report.StopReasons) coverageGaps.Add("RULE_CANDIDATE_STOP:" + reason);
        if (report.OpenQuestionIds.Count > 0) coverageGaps.Add("RULE_CANDIDATE_OPEN_QUESTIONS:" + report.OpenQuestionIds.Count.ToString(CultureInfo.InvariantCulture));
        if (unlinkedDeclarations > 0)
            coverageGaps.Add("UNLINKED_SCHEMA_DECLARATIONS:" + unlinkedDeclarations.ToString(CultureInfo.InvariantCulture));
        foreach (var entry in entries.Where(item => item.Status == AblCodeSynthesisPartitionManifest.BlockedStatus))
            foreach (var reason in entry.BlockedReasons) coverageGaps.Add("CANDIDATE_BLOCKED:" + entry.CandidateKey + ":" + reason);

        var provisional = new AblCodeSynthesisPartitionManifest("", AblCodeSynthesisPartitionManifest.CurrentVersion,
            exploreResultId, report.Id, report.DataMapId, report.ControlMapId, memberAssignmentMapId,
            report.SnapshotId, report.ProfileId, report.Generation, candidateInventorySha256, "",
            identity, limits, report.Complete, report.Complete && unlinkedDeclarations == 0,
            entries.Count > 0 && entries.All(entry => entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus),
            coverageGaps.ToList(), entries);
        var inputSha256 = provisional.CalculateInputSha256();
        return provisional with { Id = Wire.Id(AblCodeSynthesisPartitionManifest.CurrentVersion, inputSha256), InputSha256 = inputSha256 };
    }

    public AblCodeSynthesisContext BuildAblCodeSynthesisPartitionContext(AblCodeSynthesisPartitionManifest manifest,
        string partitionId, AblCodeSynthesisConfiguration configuration, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(manifest); ArgumentNullException.ThrowIfNull(configuration);
        return BuildAblCodeSynthesisPartitionContextCore(manifest, partitionId, configuration.Identity, cancellation);
    }

    private AblCodeSynthesisContext BuildAblCodeSynthesisPartitionContextCore(AblCodeSynthesisPartitionManifest manifest,
        string partitionId, AblCodeSynthesisGeneratorIdentity identity, CancellationToken cancellation,
        RuleCandidateReport? knownReport = null)
    {
        manifest.Limits.Validate(); cancellation.ThrowIfCancellationRequested();
        var report = knownReport ?? SuggestRuleCandidates(manifest.ExploreResultId, cancellation: cancellation,
            memberAssignmentMapId: manifest.MemberAssignmentMapId);
        ValidateAblCodeSynthesisPartitionManifestSource(manifest, report, identity, manifest.Limits);
        var entry = manifest.Candidates.SingleOrDefault(item => item.PartitionId == partitionId);
        Wire.Require(entry is not null && entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus
            && entry.CandidateContextComplete && entry.CandidateInputSha256 is not null,
            "La partición no está lista; consulte sus causas de bloqueo.");
        var context = BuildAblCodeSynthesisContextCore(manifest.ExploreResultId, manifest.RuleCandidateReportId,
            identity, manifest.Limits, cancellation, manifest.MemberAssignmentMapId,
            entry.CandidateKey, preserveOversizedCandidate: true, knownCandidateReport: report);
        var promptBytes = Encoding.UTF8.GetByteCount(SerializeAblCodeSynthesisInput(context));
        var basis = context.Candidates.SingleOrDefault();
        var supports = (basis?.AspectSupports ?? []).Where(support => support.SupportId is not null)
            .Select(support => support.SupportId!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var evidenceIds = context.Citations.Select(citation => citation.EvidenceId)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        Wire.Require(context.InputSha256 == entry.CandidateInputSha256
            && context.ContextUtf8Bytes == entry.ContextUtf8Bytes && promptBytes == entry.PromptUtf8Bytes
            && context.Candidates.Count == 1 && context.Candidates[0].CandidateKey == entry.CandidateKey
            && supports.SequenceEqual(entry.SupportIds, StringComparer.Ordinal)
            && evidenceIds.SequenceEqual(entry.EvidenceIds, StringComparer.Ordinal)
            && promptBytes <= identity.MaxPromptUtf8Bytes
            && context.Warnings.Contains("CANDIDATE_PARTITION_INPUT_ONLY_NOT_GLOBAL_COVERAGE", StringComparer.Ordinal),
            "El contexto de partición ya no coincide con su preview exacto.");
        return context;
    }

    private static string CalculateAblCodeSynthesisCandidateInventorySha256(RuleCandidateReport report) =>
        Wire.Hash(Wire.Encode(new
        {
            Version = AblCodeSynthesisPartitionManifest.CurrentVersion,
            ReportId = report.Id,
            Candidates = report.Candidates.OrderBy(candidate => candidate.Key, StringComparer.Ordinal).ToList(),
            Declarations = report.Declarations.OrderBy(declaration => declaration.UnitPath, StringComparer.Ordinal)
                .ThenBy(declaration => declaration.ByteOffset).ThenBy(declaration => declaration.Kind, StringComparer.Ordinal).ToList()
        }));

    private static string CalculateAblCodeSynthesisPartitionId(string exploreResultId, string reportId,
        string candidateInventorySha256, AblCodeSynthesisGeneratorIdentity identity, AblCodeSynthesisLimits limits,
        string? memberAssignmentMapId, string candidateKey) =>
        Wire.Id("abl-code-synthesis-candidate-partition/1", exploreResultId, reportId, candidateInventorySha256,
            Wire.Hash(Wire.Encode(identity)), Wire.Hash(Wire.Encode(limits)), memberAssignmentMapId ?? "", candidateKey);

    private static void ValidateAblCodeSynthesisPartitionManifestSource(AblCodeSynthesisPartitionManifest manifest,
        RuleCandidateReport report, AblCodeSynthesisGeneratorIdentity identity, AblCodeSynthesisLimits limits)
    {
        Wire.Require(manifest.Version == AblCodeSynthesisPartitionManifest.CurrentVersion
            && manifest.InputSha256 == manifest.CalculateInputSha256()
            && manifest.Id == Wire.Id(AblCodeSynthesisPartitionManifest.CurrentVersion, manifest.InputSha256)
            && Wire.Encode(manifest.Generator) == Wire.Encode(identity)
            && Wire.Encode(manifest.Limits) == Wire.Encode(limits)
            && report.Id == manifest.RuleCandidateReportId && report.ExploreResultId == manifest.ExploreResultId
            && report.DataMapId == manifest.DataMapId && report.ControlMapId == manifest.ControlMapId
            && report.MemberAssignmentMapId == manifest.MemberAssignmentMapId
            && report.SnapshotId == manifest.SnapshotId && report.ProfileId == manifest.ProfileId
            && report.Generation == manifest.Generation
            && CalculateAblCodeSynthesisCandidateInventorySha256(report) == manifest.CandidateInventorySha256,
            "El manifiesto no corresponde al inventario, perfil, revisión o configuración actuales.");
        var expectedKeys = report.Candidates.Select(candidate => candidate.Key).Order(StringComparer.Ordinal).ToList();
        var unlinkedDeclarations = report.Declarations.Count(declaration => declaration.CandidateKey is null);
        Wire.Require(manifest.Candidates.Select(entry => entry.CandidateKey).Order(StringComparer.Ordinal)
                .SequenceEqual(expectedKeys, StringComparer.Ordinal)
            && manifest.Candidates.Select(entry => entry.CandidateKey).Distinct(StringComparer.Ordinal).Count() == expectedKeys.Count,
            "El manifiesto omite o duplica claves del inventario reportado.");
        Wire.Require(manifest.SourceReportComplete == report.Complete
            && manifest.InventoryComplete == (report.Complete && unlinkedDeclarations == 0)
            && manifest.AllPartitionsReady == (manifest.Candidates.Count > 0
                && manifest.Candidates.All(entry => entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus)),
            "Los indicadores de integridad del manifiesto no corresponden al reporte/particiones.");
        foreach (var entry in manifest.Candidates)
        {
            Wire.Require(entry.PartitionId == CalculateAblCodeSynthesisPartitionId(manifest.ExploreResultId,
                manifest.RuleCandidateReportId, manifest.CandidateInventorySha256, manifest.Generator,
                manifest.Limits, manifest.MemberAssignmentMapId, entry.CandidateKey),
                "Identidad de partición no corresponde a su candidatura/inventario.");
        }
    }

    public List<AblResultView<AblCodeSynthesisPartitionManifest>> AblCodeSynthesisPartitionManifests(
        string exploreResultId, bool all = false)
    {
        var stored = _store.Read(state => (state.AblCodeSynthesisPartitionManifests is null
                ? Enumerable.Empty<AblCodeSynthesisPartitionManifest>() : state.AblCodeSynthesisPartitionManifests.Values)
            .Where(manifest => manifest.ExploreResultId == exploreResultId)
            .OrderBy(manifest => manifest.InputSha256, StringComparer.Ordinal).ToList());
        var views = stored.Select(manifest => new AblResultView<AblCodeSynthesisPartitionManifest>(manifest,
            IsAblCodeSynthesisPartitionManifestCurrent(manifest))).ToList();
        return all ? views : views.Where(view => view.Current).ToList();
    }

    public AblResultView<AblCodeSynthesisPartitionManifest> AblCodeSynthesisPartitionManifestView(
        string id, bool historical = false)
    {
        var manifest = _store.Read(state =>
        {
            if (state.AblCodeSynthesisPartitionManifests is not null
                && state.AblCodeSynthesisPartitionManifests.TryGetValue(id, out var value)) return value;
            throw new InvalidOperationException("Manifiesto de particiones desconocido.");
        });
        var current = IsAblCodeSynthesisPartitionManifestCurrent(manifest);
        Wire.Require(historical || current, "El manifiesto de particiones quedó obsoleto.");
        return new AblResultView<AblCodeSynthesisPartitionManifest>(manifest, current);
    }

    private bool IsAblCodeSynthesisPartitionManifestCurrent(AblCodeSynthesisPartitionManifest manifest)
    {
        try
        {
            var rebuilt = BuildAblCodeSynthesisPartitionManifestCore(manifest.ExploreResultId,
                manifest.RuleCandidateReportId, manifest.Generator, manifest.Limits, CancellationToken.None,
                manifest.MemberAssignmentMapId);
            return Wire.Encode(rebuilt) == Wire.Encode(manifest);
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException
            or UnauthorizedAccessException or ArgumentException or KeyNotFoundException)
        {
            return false;
        }
    }

    private static IEnumerable<RuleCandidateCitation> CandidateCitations(RuleCandidate candidate)
    {
        foreach (var citation in candidate.Condition.Citations.Concat(candidate.Action.Citations)
                     .Concat(candidate.Scope.Citations).Concat(candidate.Validity.Citations)
                     .Concat(candidate.Alternatives.SelectMany(fact => fact.Citations))
                     .Concat(candidate.Exceptions.SelectMany(fact => fact.Citations))) yield return citation;
        if (candidate.Finalizations is { } finalizations)
            foreach (var citation in finalizations.SelectMany(fact => fact.Citations)) yield return citation;
        if (candidate.NominalSchemaCandidates is not null)
            foreach (var item in candidate.NominalSchemaCandidates) yield return item.Citation;
        if (candidate.MemberAssignment is { } member)
        {
            yield return member.Statement; yield return member.Lhs; yield return member.Operator; yield return member.Rhs;
        }
    }

    internal static List<AblCodeSynthesisAspectSupport> BuildAblCodeSynthesisAspectSupports(
        RuleCandidate candidate, IReadOnlyList<string> statementEvidenceIds,
        HashSet<string> physicallyCitedIds, bool oneSupportPerChoice, List<AblCodeSynthesisGuardLink> localGuardLinks,
        bool allowLocalUnknownCondition, bool allowLocalGuardChain, out List<string> warnings,
        HashSet<string>? finallyExceptionEvidenceIds = null)
    {
        if (candidate.ControlAssessment is { GlobalContextUnknown: true })
            candidate = candidate with { Condition = candidate.Condition with { State = "Desconocido" } };
        var supportWarnings = new List<string>();
        warnings = supportWarnings;
        var supports = new List<AblCodeSynthesisAspectSupport>();
        var conditionIds = candidate.Condition.Citations.Select(citation => citation.EvidenceId)
            .Where(physicallyCitedIds.Contains).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var actionIds = statementEvidenceIds.Where(physicallyCitedIds.Contains)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        var localChainActionIds = allowLocalGuardChain
            ? localGuardLinks.Select(link => link.ActionEvidenceId).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var guardLinks = candidate.Condition.State == "Extraido"
            ? candidate.Guards.Where(guard => (guard.Branch is "Then" or "Else")
                    && guard.EvidenceId is not null && conditionIds.Contains(guard.EvidenceId, StringComparer.Ordinal)
                    && !string.IsNullOrWhiteSpace(guard.IfNodeId))
                .SelectMany(guard => actionIds.Where(actionId => !localChainActionIds.Contains(actionId))
                    .Select(actionId => new AblCodeSynthesisGuardLink(
                        guard.IfNodeId, guard.Branch, guard.EvidenceId!, actionId)))
                .Distinct().OrderBy(link => link.IfNodeId, StringComparer.Ordinal)
                .ThenBy(link => link.Branch, StringComparer.Ordinal).ThenBy(link => link.GuardEvidenceId, StringComparer.Ordinal)
                .ThenBy(link => link.ActionEvidenceId, StringComparer.Ordinal).ToList()
            : [];
        if (guardLinks.Count > 0 && oneSupportPerChoice)
        {
            foreach (var link in guardLinks)
            {
                var evidenceIds = new[] { link.GuardEvidenceId, link.ActionEvidenceId }
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                supports.Add(new("Condition", "CONTROL_GUARD_TO_STATEMENT", candidate.Condition.State,
                    candidate.Condition.Summary, evidenceIds, [link]));
            }
        }
        else if (guardLinks.Count > 0)
        {
            var evidenceIds = guardLinks.SelectMany(link => new[] { link.GuardEvidenceId, link.ActionEvidenceId })
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            supports.Add(new("Condition", "CONTROL_GUARD_TO_STATEMENT", candidate.Condition.State,
                candidate.Condition.Summary, evidenceIds, guardLinks));
        }
        else if (candidate.Condition.State == "Extraido" && conditionIds.Count > 0)
            supportWarnings.Add("ASPECT_SUPPORT_OMITTED_GUARD_TO_STATEMENT_ASSOCIATION:Condition");

        // /12 represents every locally verified guard for one action as a single chain.
        // If any guard or statement citation is unavailable, withhold the whole chain.
        if (allowLocalGuardChain && localGuardLinks.Count > 0)
        {
            foreach (var group in localGuardLinks.GroupBy(link => link.ActionEvidenceId, StringComparer.Ordinal)
                         .OrderBy(group => group.Key, StringComparer.Ordinal))
            {
                var links = group.Distinct().ToList();
                var evidenceIds = links.SelectMany(link => new[] { link.GuardEvidenceId, link.ActionEvidenceId })
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                if (links.Count is > 0 and <= 128 && evidenceIds.All(physicallyCitedIds.Contains)
                    && evidenceIds.Count == links.Select(link => link.GuardEvidenceId)
                        .Distinct(StringComparer.Ordinal).Count() + 1)
                    supports.Add(new("Condition", "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN", "Desconocido",
                        candidate.Condition.Summary, evidenceIds, links));
                else
                    supportWarnings.Add("ASPECT_SUPPORT_OMITTED_INCOMPLETE_GUARD_CHAIN:Condition");
            }
        }
        // /11 adds exact local lexical IF-branch-to-statement links. Structural provenance is
        // not runtime execution, so these supports remain explicitly Desconocido.
        if (allowLocalUnknownCondition && candidate.Condition.State != "Extraido" && localGuardLinks.Count > 0)
        {
            foreach (var link in localGuardLinks.Where(link => conditionIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                         && actionIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal)))
            {
                var evidenceIds = new[] { link.GuardEvidenceId, link.ActionEvidenceId }
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                if (evidenceIds.Count == 2)
                    supports.Add(new("Condition", "CONTROL_LOCAL_LEXICAL_GUARD_TO_STATEMENT", "Desconocido",
                        candidate.Condition.Summary, evidenceIds, [link]));
            }
        }
        if (actionIds.Count is > 0 and <= 3)
            supports.Add(new("Effect", "TEXTUAL_ACTION", candidate.Action.State, candidate.Action.Summary,
                actionIds, []));
        else if (actionIds.Count > 3)
            supportWarnings.Add("ASPECT_SUPPORT_OMITTED_REFERENCE_CAP:Effect");
        else if (actionIds.Count == 0 && candidate.Action.Citations.Count > 0)
            supportWarnings.Add("ASPECT_SUPPORT_OMITTED_STATEMENT_EVIDENCE:Effect");

        static List<string> PhysicalFactIds(RuleCandidateFact fact, HashSet<string> physicalIds)
            => fact.Citations.Select(citation => citation.EvidenceId).Where(physicalIds.Contains)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        void AddExtractedFact(string kind, RuleCandidateFact fact)
        {
            var evidenceIds = PhysicalFactIds(fact, physicallyCitedIds);
            if (kind == "Exception" && finallyExceptionEvidenceIds is not null
                && fact.Citations.Any(citation => finallyExceptionEvidenceIds.Contains(citation.EvidenceId)))
            {
                supportWarnings.Add("ASPECT_SUPPORT_OMITTED_FINALLY_EXCEPTION:Exception");
                return;
            }
            if (fact.State == "Extraido" && evidenceIds.Count is > 0 and <= 3)
                supports.Add(new(kind, "EXTRACTED_FACT", fact.State, fact.Summary, evidenceIds, []));
            else if (fact.State == "Extraido" && evidenceIds.Count > 3)
                supportWarnings.Add("ASPECT_SUPPORT_OMITTED_REFERENCE_CAP:" + kind);
        }

        foreach (var fact in candidate.Exceptions) AddExtractedFact("Exception", fact);
        AddExtractedFact("Scope", candidate.Scope);
        if (candidate.Finalizations is { } finalizations)
            foreach (var fact in finalizations) AddExtractedFact("Scope", fact);
        AddExtractedFact("Validity", candidate.Validity);
        return supports.OrderBy(support => support.Kind, StringComparer.Ordinal)
            .ThenBy(support => support.Source, StringComparer.Ordinal)
            .ThenBy(support => string.Join("\0", support.EvidenceIds), StringComparer.Ordinal).ToList();
    }

    internal static AblCodeSynthesisLocalEvidenceCompleteness AssessAblCodeSynthesisLocalEvidenceCompleteness(
        RuleCandidate? candidate, AblCodeSynthesisBasis basis, RuleCandidateReport report,
        IReadOnlyCollection<AblCodeSynthesisCitation> physicallyCited)
    {
        if (candidate is null)
            return new(AblCodeSynthesisLocalEvidenceCompleteness.UnknownStatus, ["LOCAL_EVIDENCE_NOT_VERIFIABLE"]);

        var reasons = new SortedSet<string>(StringComparer.Ordinal);
        var expectedIds = CandidateCitations(candidate)
            .Concat(report.Declarations.Where(declaration => declaration.CandidateKey == candidate.Key)
                .Select(declaration => new RuleCandidateCitation(declaration.EvidenceId, declaration.UnitPath,
                    declaration.SourceSha256, declaration.ByteOffset, declaration.ByteLength,
                    declaration.RangeSha256, declaration.Text)))
            .Select(citation => citation.EvidenceId).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        if (expectedIds.Count == 0)
            reasons.Add("CANDIDATE_WITHOUT_DECLARED_EVIDENCE");

        var expectedSet = expectedIds.ToHashSet(StringComparer.Ordinal);
        var verifiedIds = physicallyCited.Where(citation => expectedSet.Contains(citation.EvidenceId))
            .Select(citation => citation.EvidenceId).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal).ToList();
        if (!expectedIds.SequenceEqual(verifiedIds, StringComparer.Ordinal)
            || !expectedIds.SequenceEqual(basis.EvidenceIds.Order(StringComparer.Ordinal), StringComparer.Ordinal))
            reasons.Add("CANDIDATE_EVIDENCE_INVENTORY_INCOMPLETE");

        var supportEvidence = basis.AspectSupports;
        var hasCompleteLocalGuardChain = supportEvidence?.Any(support =>
            support.Kind == "Condition"
            && support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN"
            && support.State == "Desconocido"
            && support.EvidenceIds is { Count: > 0 }
            && support.GuardLinks is { Count: > 0 }
            && support.GuardLinks.All(link => link is not null
                && support.EvidenceIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                && support.EvidenceIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal))) == true;
        if (supportEvidence is null || supportEvidence.Count == 0)
            reasons.Add("CANDIDATE_SUPPORTS_UNAVAILABLE");
        else
        {
            var basisIds = basis.EvidenceIds.ToHashSet(StringComparer.Ordinal);
            foreach (var support in supportEvidence)
            {
                if (support.EvidenceIds is null || support.GuardLinks is null
                    || support.EvidenceIds.Count == 0
                    || support.EvidenceIds.Distinct(StringComparer.Ordinal).Count() != support.EvidenceIds.Count
                    || support.EvidenceIds.Any(id => !basisIds.Contains(id)))
                {
                    reasons.Add("CANDIDATE_SUPPORT_REFERENCE_INCOMPLETE");
                    break;
                }
                if (support.GuardLinks.Any(link => link is null
                    || !support.EvidenceIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                    || !support.EvidenceIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal)))
                {
                    reasons.Add("CANDIDATE_SUPPORT_REFERENCE_INCOMPLETE");
                    break;
                }
            }
        }

        // A support may be intentionally withheld even when all its source IDs are
        // physically present (for example, an oversized guard chain). Do not call
        // that candidate locally complete merely because the remaining supports
        // still reference valid citations. FINALLY is the one deliberate omission:
        // it is filtered by typed control-node identity, not evidence loss.
        if (basis.Warnings.Any(warning => warning.StartsWith("ASPECT_SUPPORT_OMITTED_", StringComparison.Ordinal)
            && !StringComparer.Ordinal.Equals(warning, "ASPECT_SUPPORT_OMITTED_FINALLY_EXCEPTION:Exception")
            && !(hasCompleteLocalGuardChain && StringComparer.Ordinal.Equals(warning,
                "ASPECT_SUPPORT_OMITTED_GUARD_TO_STATEMENT_ASSOCIATION:Condition"))))
            reasons.Add("CANDIDATE_SUPPORTS_INCOMPLETE");

        return reasons.Count == 0
            ? new(AblCodeSynthesisLocalEvidenceCompleteness.VerifiedCompleteStatus, [])
            : new(AblCodeSynthesisLocalEvidenceCompleteness.IncompleteStatus, reasons.ToList());
    }

    private static void AssignAblCodeSynthesisSupportIds(List<AblCodeSynthesisBasis> bases)
    {
        var nextSupportId = 1;
        foreach (var basisIndex in bases.Select((basis, index) => (basis, index))
            .OrderBy(item => item.basis.CandidateKey, StringComparer.Ordinal).Select(item => item.index))
        {
            var basis = bases[basisIndex];
            var supports = basis.AspectSupports ?? [];
            var assignedIds = new string[supports.Count];
            foreach (var supportIndex in supports.Select((support, index) => (support, index))
                .OrderBy(item => item.support.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.support.Source, StringComparer.Ordinal)
                .ThenBy(item => string.Join("\0", item.support.EvidenceIds), StringComparer.Ordinal)
                .Select(item => item.index))
            {
                Wire.Require(nextSupportId <= 10000,
                    "El contexto excede el tope de soportes de síntesis.");
                assignedIds[supportIndex] = "S" + nextSupportId.ToString(CultureInfo.InvariantCulture);
                nextSupportId++;
            }
            bases[basisIndex] = basis with
            {
                AspectSupports = supports.Select((support, index) => support with { SupportId = assignedIds[index] }).ToList()
            };
        }
    }

    private static bool IsSha256(string value) => value.Length == 64 && value.All(Uri.IsHexDigit);

    private static IEnumerable<string> ReadableSupportEvidenceAliases(AblCodeSynthesisReadableWireSupport support)
    {
        if (support.PredicateAlias is not null) yield return support.PredicateAlias;
        if (support.LiteralStatementAlias is not null) yield return support.LiteralStatementAlias;
        if (support.LiteralStatementAliases is not null)
            foreach (var alias in support.LiteralStatementAliases) yield return alias;
        if (support.SourceFragmentAliases is not null)
            foreach (var alias in support.SourceFragmentAliases) yield return alias;
        if (support.GuardChain is not null)
            foreach (var link in support.GuardChain)
            {
                yield return link.PredicateAlias;
                yield return link.LiteralStatementAlias;
            }
    }

    private static AblCodeSynthesisWireBuild BuildAblCodeSynthesisWireInput(AblCodeSynthesisContext context)
    {
        var citations = context.Citations.OrderBy(citation => citation.UnitPath, StringComparer.Ordinal)
            .ThenBy(citation => citation.ByteOffset).ThenBy(citation => citation.EvidenceId, StringComparer.Ordinal).ToList();
        Wire.Require(citations.Count <= 10000
            && citations.Select(citation => citation.EvidenceId).Distinct(StringComparer.Ordinal).Count() == citations.Count,
            "El contexto contiene IDs de evidencia duplicados o excede el presupuesto de alias.");
        var physicalIds = citations.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var physicalToAlias = new Dictionary<string, string>(StringComparer.Ordinal);
        var aliasToPhysical = new Dictionary<string, string>(StringComparer.Ordinal);
        var physicalOrder = new Dictionary<string, int>(StringComparer.Ordinal);
        var aliases = new List<AblCodeSynthesisWireEvidence>(citations.Count);
        for (var index = 0; index < citations.Count; index++)
        {
            var alias = "E" + (index + 1).ToString(CultureInfo.InvariantCulture);
            var citation = citations[index];
            Wire.Require(!physicalIds.Contains(alias) && !string.IsNullOrWhiteSpace(citation.EvidenceId) && citation.Text is not null
                && physicalToAlias.TryAdd(citation.EvidenceId, alias),
                "Una cita del contexto no tiene identidad física única.");
            aliasToPhysical.Add(alias, citation.EvidenceId);
            physicalOrder.Add(citation.EvidenceId, index);
            aliases.Add(new(alias, citation.UnitPath, citation.Text));
        }

        var candidates = new List<AblCodeSynthesisWireCandidate>(context.Candidates.Count);
        var readableCandidates = new List<AblCodeSynthesisReadableWireCandidate>(context.Candidates.Count);
        var supportChoices = new Dictionary<string, (string CandidateKey, AblCodeSynthesisAspectSupport Support)>(StringComparer.Ordinal);
        foreach (var candidate in context.Candidates)
        {
            Wire.Require(candidate.EvidenceIds is not null && candidate.Warnings is not null
                && candidate.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == candidate.EvidenceIds.Count,
                "Un candidato del contexto contiene referencias de evidencia duplicadas.");
            Wire.Require(!UsesAblCodeSynthesisAspectSupport(context.Generator?.SchemaVersion)
                || candidate.AspectSupports is not null,
                "El contexto de síntesis carece de bases tipadas por aspecto requeridas por su versión.");
            var candidateAliases = new List<string>(candidate.EvidenceIds.Count);
            foreach (var evidenceId in candidate.EvidenceIds)
            {
                Wire.Require(physicalToAlias.TryGetValue(evidenceId, out var alias),
                    "Un candidato refiere evidencia ausente del contexto físico.");
                candidateAliases.Add(alias!);
            }
            var readableEvidenceAliases = candidate.EvidenceIds.OrderBy(id => physicalOrder.GetValueOrDefault(id, int.MaxValue))
                .Select(id => physicalToAlias.TryGetValue(id, out var alias)
                    ? alias : throw new InvalidOperationException("El candidato refiere evidencia ausente del cat�logo f�sico."))
                .ToList();
            var readableSupports = new List<AblCodeSynthesisReadableWireSupport>();
            var wireCandidate = new AblCodeSynthesisWireCandidate(candidate.CandidateKey, candidate.UnitPath,
                candidate.State, candidate.Concept, candidate.Summary, candidateAliases, candidate.Warnings.ToList());
            if (UsesAblCodeSynthesisAspectSupport(context.Generator?.SchemaVersion))
            {
                var supportIds = new HashSet<string>(StringComparer.Ordinal);
                var wireSupports = new List<AblCodeSynthesisWireAspectSupport>();
                foreach (var support in candidate.AspectSupports!)
                {
                    Wire.Require(support.EvidenceIds is not null && support.GuardLinks is not null
                        && support.EvidenceIds.Count > 0
                        && support.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == support.EvidenceIds.Count
                        && support.EvidenceIds.All(candidate.EvidenceIds.Contains),
                        "El soporte de aspecto refiere evidencia no asignada al candidato.");
                    var evidenceAliases = new List<string>(support.EvidenceIds.Count);
                    foreach (var id in support.EvidenceIds)
                    {
                        Wire.Require(physicalToAlias.TryGetValue(id, out var alias),
                            "El soporte de aspecto refiere evidencia física ausente.");
                        evidenceAliases.Add(alias!);
                        supportIds.Add(id);
                    }
                    var guardLinks = new List<AblCodeSynthesisWireGuardLink>(support.GuardLinks.Count);
                    foreach (var link in support.GuardLinks)
                    {
                        Wire.Require(link is not null && support.Kind == "Condition"
                            && (support.Source == "CONTROL_GUARD_TO_STATEMENT"
                                || (UsesAblCodeSynthesisLocalGuardSingle(context.Generator)
                                    && support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_TO_STATEMENT"
                                    && support.State == "Desconocido")
                                || (UsesAblCodeSynthesisGuardChain(context.Generator)
                                    && support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN"
                                    && support.State == "Desconocido"))
                            && support.EvidenceIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                            && support.EvidenceIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal)
                            && physicalToAlias.ContainsKey(link.GuardEvidenceId)
                            && physicalToAlias.ContainsKey(link.ActionEvidenceId),
                            "El vínculo de guarda no tiene ambas citas físicas del soporte.");
                        guardLinks.Add(new(link.IfNodeId, link.Branch,
                            physicalToAlias[link.GuardEvidenceId], physicalToAlias[link.ActionEvidenceId]));
                    }
                    // Summaries are generated metadata; preserve their relationships using the
                    // same aliases as typed references, never leak long physical IDs to the wire.
                    var wireSummary = support.Summary;
                    if (wireSummary is not null)
                        foreach (var reference in physicalToAlias)
                            wireSummary = wireSummary.Replace(reference.Key, reference.Value, StringComparison.Ordinal);
                    var wireSupport = new AblCodeSynthesisWireAspectSupport(support.Kind, support.Source, support.State,
                        wireSummary, evidenceAliases, guardLinks)
                    {
                        SupportId = UsesAblCodeSynthesisSupportChoice(context.Generator?.SchemaVersion)
                            ? support.SupportId : null
                    };
                    if (UsesAblCodeSynthesisSupportChoice(context.Generator?.SchemaVersion))
                    {
                        Wire.Require(IsAblCodeSynthesisSupportId(support.SupportId)
                            && supportChoices.TryAdd(support.SupportId!, (candidate.CandidateKey, support)),
                            "ID de soporte ausente, inválido o duplicado en el contexto schema/5.");
                    }
                    else
                        Wire.Require(support.SupportId is null,
                            "Un contexto anterior a schema/5 no puede incluir IDs de elección.");
                    wireSupports.Add(wireSupport);
                    if (UsesAblCodeSynthesisReadableWire(context.Generator))
                    {
                        var orderedAliases = support.EvidenceIds.OrderBy(id => physicalOrder[id])
                            .Select(id => physicalToAlias[id]).ToList();
                        if (support.Kind == "Condition")
                        {
                            if (UsesAblCodeSynthesisGuardChain(context.Generator) && support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN")
                            {
                                Wire.Require(support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN"
                                    && support.State == "Desconocido" && support.GuardLinks.Count is >= 1 and <= 128,
                                    "Una cadena readable-wire requiere soporte local completo y desconocido.");
                                var chain = support.GuardLinks.Select(link =>
                                {
                                    Wire.Require(support.EvidenceIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                                        && support.EvidenceIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal)
                                        && physicalToAlias.ContainsKey(link.GuardEvidenceId)
                                        && physicalToAlias.ContainsKey(link.ActionEvidenceId)
                                        && link.Branch is "Then" or "Else",
                                        "La cadena guard/action no conserva ambos extremos físicos.");
                                    return new AblCodeSynthesisReadableWireGuardLink(link.Branch,
                                        physicalToAlias[link.GuardEvidenceId], physicalToAlias[link.ActionEvidenceId]);
                                }).ToList();
                                readableSupports.Add(new(support.SupportId!, support.Kind, support.Source, support.State)
                                {
                                    GuardChain = chain
                                });
                            }
                            else
                            {
                                Wire.Require((support.Source == "CONTROL_GUARD_TO_STATEMENT"
                                    || (UsesAblCodeSynthesisLocalGuardSingle(context.Generator)
                                        && support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_TO_STATEMENT"
                                        && support.State == "Desconocido"))
                                    && support.GuardLinks.Count == 1,
                                    "Un soporte de condición readable-wire debe enlazar una guarda y una sentencia exactas.");
                                var link = support.GuardLinks[0];
                                Wire.Require(support.EvidenceIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                                    && support.EvidenceIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal)
                                    && physicalToAlias.ContainsKey(link.GuardEvidenceId)
                                    && physicalToAlias.ContainsKey(link.ActionEvidenceId),
                                    "El soporte de condición no contiene ambos fragmentos físicos del enlace.");
                                readableSupports.Add(new(support.SupportId!, support.Kind, support.Source, support.State)
                                {
                                    Branch = link.Branch,
                                    PredicateAlias = physicalToAlias[link.GuardEvidenceId],
                                    LiteralStatementAlias = physicalToAlias[link.ActionEvidenceId]
                                });
                            }
                        }
                        else if (support.Kind == "Effect")
                        {
                            Wire.Require(support.Source == "TEXTUAL_ACTION" && support.GuardLinks.Count == 0
                                && orderedAliases.Count is >= 1 and <= 3,
                                "Un soporte de efecto readable-wire requiere sentencias citadas completas.");
                            readableSupports.Add(new(support.SupportId!, support.Kind, support.Source, support.State)
                            {
                                LiteralStatementAliases = orderedAliases
                            });
                        }
                        else
                        {
                            Wire.Require(support.Kind is "Exception" or "Scope" or "Validity"
                                && support.Source == "EXTRACTED_FACT" && support.GuardLinks.Count == 0
                                && orderedAliases.Count is >= 1 and <= 3,
                                "Un soporte factual readable-wire requiere citas físicas de su propio aspecto.");
                            readableSupports.Add(new(support.SupportId!, support.Kind, support.Source, support.State)
                            {
                                SourceFragmentAliases = orderedAliases
                            });
                        }
                    }
                }
                Wire.Require(supportIds.All(candidate.EvidenceIds.Contains),
                    "El soporte de aspecto excede las citas seleccionadas del candidato.");
                wireCandidate = wireCandidate with { AspectSupports = wireSupports };
            }
            else
                Wire.Require(candidate.AspectSupports is null,
                    "Un contexto histórico no puede ganar bases tipadas de una versión futura.");
            if (UsesAblCodeSynthesisReadableWire(context.Generator))
                readableCandidates.Add(new(candidate.CandidateKey, candidate.UnitPath, candidate.State,
                    candidate.Warnings.ToList(), readableEvidenceAliases, readableSupports));
            else
                candidates.Add(wireCandidate);
        }

        if (UsesAblCodeSynthesisSupportChoice(context.Generator?.SchemaVersion))
        {
            var expectedId = 1;
            foreach (var candidate in context.Candidates.OrderBy(item => item.CandidateKey, StringComparer.Ordinal))
            foreach (var support in candidate.AspectSupports!.OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Source, StringComparer.Ordinal)
                .ThenBy(item => string.Join("\0", item.EvidenceIds), StringComparer.Ordinal))
            {
                Wire.Require(expectedId <= 10000
                    && support.SupportId == "S" + expectedId.ToString(CultureInfo.InvariantCulture),
                    "Los IDs de soporte no corresponden al contexto global canónico.");
                expectedId++;
            }
        }

        if (UsesAblCodeSynthesisReadableWire(context.Generator))
        {
            if (UsesAblCodeSynthesisRoleAwareWire(context.Generator))
            {
                var aliasOrder = aliases.Select((evidence, index) => (Alias: evidence.Alias, Index: index))
                    .ToDictionary(item => item.Alias, item => item.Index, StringComparer.Ordinal);
                var filteredCandidates = readableCandidates.Select(candidate => candidate with
                {
                    EvidenceAliases = candidate.Supports.SelectMany(ReadableSupportEvidenceAliases)
                        .Distinct(StringComparer.Ordinal).OrderBy(alias => aliasOrder[alias]).ToList()
                }).ToList();
                var usedAliases = filteredCandidates.SelectMany(candidate => candidate.EvidenceAliases)
                    .ToHashSet(StringComparer.Ordinal);
                var filteredEvidence = aliases.Where(evidence => usedAliases.Contains(evidence.Alias)).ToList();
                var filteredAliasToPhysical = aliasToPhysical.Where(pair => usedAliases.Contains(pair.Key))
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                var roleAwareWireVersion = UsesAblCodeSynthesisScopeCompleteness(context.Generator)
                    ? AblCodeSynthesisWireVersionV7 : AblCodeSynthesisWireVersionV6;
                if (UsesAblCodeSynthesisScopeCompleteness(context.Generator))
                {
                    filteredCandidates = filteredCandidates.Select(candidate =>
                    {
                        var sourceCandidate = context.Candidates.SingleOrDefault(item => item.CandidateKey == candidate.Key);
                        Wire.Require(sourceCandidate?.LocalEvidenceCompleteness is not null,
                            "Wire/7 requiere integridad local de evidencia verificada por candidato.");
                        return candidate with { LocalEvidenceCompleteness = sourceCandidate!.LocalEvidenceCompleteness };
                    }).ToList();
                }
                return new(new AblCodeSynthesisReadableWireInput(roleAwareWireVersion,
                    context.InputSha256, context.Complete, context.Warnings.ToList(), filteredCandidates, filteredEvidence),
                    filteredAliasToPhysical, supportChoices);
            }
            return new(new AblCodeSynthesisReadableWireInput(UsesAblCodeSynthesisGuardChain(context.Generator)
                    ? AblCodeSynthesisWireVersionV5 : AblCodeSynthesisWireVersionV4,
                context.InputSha256, context.Complete, context.Warnings.ToList(), readableCandidates, aliases),
                aliasToPhysical, supportChoices);
        }

        var wireVersion = UsesAblCodeSynthesisSupportChoice(context.Generator?.SchemaVersion)
            ? AblCodeSynthesisWireVersionV3
            : UsesAblCodeSynthesisAspectSupport(context.Generator?.SchemaVersion)
                ? AblCodeSynthesisWireVersionV2 : AblCodeSynthesisWireVersion;
        return new(new AblCodeSynthesisWireInput(wireVersion, context.InputSha256, context.Complete,
            context.Warnings.ToList(), candidates, aliases), aliasToPhysical, supportChoices);
    }

    private static string SerializeAblCodeSynthesisWireInput(AblCodeSynthesisContext context)
    {
        var input = BuildAblCodeSynthesisWireInput(context).Input;
        return UsesAblCodeSynthesisReadableWire(context.Generator)
            ? Wire.Encode((AblCodeSynthesisReadableWireInput)input)
            : Wire.Encode((AblCodeSynthesisWireInput)input);
    }

    internal static string SerializeAblCodeSynthesisInput(AblCodeSynthesisContext context)
        => UsesAblCodeSynthesisReadableWire(context.Generator)
            ? SerializeAblCodeSynthesisWireInput(context)
            : IsAblCodeSynthesisWireSchema(context.Generator?.SchemaVersion)
            ? SerializeAblCodeSynthesisWireInput(context)
            : Wire.Encode(new { InputSha256 = context.InputSha256, Context = context });

    private static bool IsAblCodeSynthesisKey(string? key)
        => key is { Length: >= 1 and <= 40 }
            && key.All(character => character is >= 'A' and <= 'Z' or >= 'a' and <= 'z'
                or >= '0' and <= '9' or '_' or '-');

    private static bool IsAblCodeSynthesisSupportId(string? id)
        => id is { Length: >= 2 and <= 6 } && id[0] == 'S'
            && int.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            && value is >= 1 and <= 10000 && id == "S" + value.ToString(CultureInfo.InvariantCulture);

    private static bool IsAblCodeSynthesisText(string? value)
        => !string.IsNullOrWhiteSpace(value)
            && !value.Any(character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));

    private static JsonDocument ParseAblCodeSynthesisOutput(string rawOutput)
    {
        try { return JsonDocument.Parse(rawOutput); }
        catch (JsonException) { throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_JSON"); }
    }

    private static string RestoreAblCodeSynthesisSupportChoices(string rawOutput, AblCodeSynthesisContext context)
    {
        using var document = ParseAblCodeSynthesisOutput(rawOutput);
        try { EnsureNoDuplicateProperties(document.RootElement); }
        catch (InvalidOperationException) { throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_PROPERTY"); }
        if (!HasExactJsonProperties(document.RootElement, "state", "candidates"))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE");
        AblCodeSynthesisSupportChoiceResponse response;
        try { response = Wire.Decode<AblCodeSynthesisSupportChoiceResponse>(rawOutput); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        { throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE"); }
        if (response.State is not ("complete" or "abstain") || response.Candidates is null)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE");
        if (response.State == "abstain")
        {
            if (response.Candidates.Count != 0)
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CANDIDATE_COUNT");
            return rawOutput;
        }
        if (response.Candidates.Count != 1)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CANDIDATE_COUNT");

        var proposal = response.Candidates[0];
        var candidateElement = document.RootElement.GetProperty("candidates")[0];
        if (!HasExactJsonProperties(candidateElement, "key", "concept", "aliases", "summary", "aspects", "dependsOn")
            || candidateElement.GetProperty("aspects").ValueKind != JsonValueKind.Array
            || candidateElement.GetProperty("aspects").EnumerateArray().Any(aspect =>
                !HasExactJsonProperties(aspect, "key", "kind", "proposal", "supportId")))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE");
        if (proposal is null || proposal.Key is null || proposal.Concept is null
            || proposal.Aliases is null || proposal.Aliases.Any(alias => alias is null)
            || proposal.Summary is null || proposal.DependsOn is null || proposal.DependsOn.Any(key => key is null)
            || proposal.Aspects is null || proposal.Aspects.Any(aspect => aspect is null
                || aspect.Key is null || aspect.Kind is null))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE");
        RejectAblCodeSynthesisDependenciesForSingleCandidate(proposal.DependsOn,
            context.Generator?.SchemaVersion);
        if (proposal.Aspects.Count != 5)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_COUNT");
        var schemaVersion = context.Generator?.SchemaVersion;
        ValidateAblCodeSynthesisSupportChoiceFields(proposal,
            UsesAblCodeSynthesisTextContract(schemaVersion), 80);
        if (UsesAblCodeSynthesisQualityContract(schemaVersion))
        {
            var transportAliases = BuildAblCodeSynthesisWireInput(context).AliasToPhysical.Keys
                .ToHashSet(StringComparer.Ordinal);
            foreach (var basis in context.Candidates)
            {
                transportAliases.Add(basis.CandidateKey);
                foreach (var support in basis.AspectSupports ?? [])
                    if (support.SupportId is not null) transportAliases.Add(support.SupportId);
            }
            if (proposal.Aliases.Any(alias => transportAliases.Contains(alias)))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ALIAS_IS_TRANSPORT_ID");
        }
        var candidate = context.Candidates.SingleOrDefault(item => item.CandidateKey == proposal.Key);
        if (candidate is null || candidate.AspectSupports is null)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CANDIDATE_UNSUPPORTED");

        var supportChoices = BuildAblCodeSynthesisWireInput(context).SupportChoices;
        var resolvedAspects = new List<HypothesisAspect>(proposal.Aspects.Count);
        foreach (var aspect in proposal.Aspects)
        {
            List<string> evidenceIds;
            if (aspect.SupportId is null)
            {
                if (aspect.Proposal is not null)
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_UNSUPPORTED");
                evidenceIds = [];
            }
            else
            {
                if (aspect.Proposal is null)
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUPPORT_FOR_UNKNOWN_ASPECT");
                if (!IsAblCodeSynthesisSupportId(aspect.SupportId)
                    || !supportChoices.TryGetValue(aspect.SupportId, out var choice))
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_UNKNOWN_SUPPORT_ID");
                if (choice.CandidateKey != proposal.Key)
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUPPORT_CANDIDATE_MISMATCH");
                if (choice.Support.Kind != aspect.Kind)
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUPPORT_KIND_MISMATCH",
                        UsesAblCodeSynthesisSupportKindDiagnostic(context.Generator)
                            ? new AblCodeSynthesisValidationDiagnostic("MODEL_OUTPUT_SUPPORT_KIND_MISMATCH",
                                aspect.Kind, aspect.SupportId, choice.Support.Kind, proposal.Key)
                            : null);
                evidenceIds = choice.Support.EvidenceIds.ToList();
            }
            resolvedAspects.Add(new(aspect.Key, aspect.Kind, aspect.Proposal, evidenceIds));
        }

        var restored = new HypothesisProposal(proposal.Key, proposal.Concept, proposal.Aliases,
            proposal.Summary, resolvedAspects, proposal.DependsOn);
        return Wire.Encode(new AblCodeSynthesisModelResponse(response.State, [restored]));
    }

    private static void ValidateAblCodeSynthesisSupportChoiceFields(AblCodeSynthesisSupportChoiceCandidate proposal,
        bool strictTextContract, int maxConceptLength)
    {
        if (!IsAblCodeSynthesisKey(proposal.Key))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_KEY_INVALID");
        if (strictTextContract)
            ValidateAblCodeSynthesisTextContract(proposal.Concept, "CONCEPT");
        else if (!IsAblCodeSynthesisText(proposal.Concept))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CONCEPT_INVALID");
        if (proposal.Concept.Length > maxConceptLength)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CONCEPT_LIMIT");
        if (proposal.Aliases.Count > 4 || proposal.Aliases.Any(alias => alias.Length > 64))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ALIASES_LIMIT");
        if (proposal.Aliases.Distinct(StringComparer.Ordinal).Count() != proposal.Aliases.Count)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ALIAS_NAME");
        if (proposal.Aliases.Any(alias => !IsAblCodeSynthesisText(alias)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ALIASES_INVALID");
        if (strictTextContract)
            ValidateAblCodeSynthesisTextContract(proposal.Summary, "SUMMARY");
        else if (!IsAblCodeSynthesisText(proposal.Summary))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUMMARY_INVALID");
        if (proposal.Summary.Length > 240)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUMMARY_LIMIT");
        if (proposal.DependsOn.Count > 4)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DEPENDENCY_LIMIT");
        if (proposal.DependsOn.Any(key => !IsAblCodeSynthesisKey(key))
            || proposal.DependsOn.Distinct(StringComparer.Ordinal).Count() != proposal.DependsOn.Count
            || proposal.DependsOn.Any(key => key != proposal.Key))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DEPENDENCY_INVALID");
        if (!strictTextContract)
        {
            if (proposal.Aspects.Any(aspect => aspect.Proposal is { Length: > 180 }))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_PROPOSAL_LIMIT");
            if (proposal.Aspects.Any(aspect => aspect.Proposal is not null && !IsAblCodeSynthesisText(aspect.Proposal)))
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_PROPOSAL_INVALID");
        }
        else
        {
            foreach (var aspect in proposal.Aspects)
            {
                if (aspect.Proposal is null) continue;
                ValidateAblCodeSynthesisTextContract(aspect.Proposal, "ASPECT_PROPOSAL");
                if (aspect.Proposal.Length > 180)
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_PROPOSAL_LIMIT");
            }
        }
        if (proposal.Aspects.Any(aspect => !IsAblCodeSynthesisKey(aspect.Key)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_KEY_INVALID");
        if (proposal.Aspects.Select(aspect => aspect.Key).Distinct(StringComparer.Ordinal).Count() != proposal.Aspects.Count)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ASPECT_KEY");
        var expectedKinds = new HashSet<string>(["Condition", "Effect", "Exception", "Scope", "Validity"],
            StringComparer.Ordinal);
        if (proposal.Aspects.Any(aspect => !expectedKinds.Contains(aspect.Kind)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_ASPECT_KIND");
        if (proposal.Aspects.Select(aspect => aspect.Kind).Distinct(StringComparer.Ordinal).Count() != 5)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ASPECT_KIND");
    }

    private static void ValidateAblCodeSynthesisTextContract(string? value, string field)
    {
        if (string.IsNullOrEmpty(value))
            throw new AblCodeSynthesisValidationException($"MODEL_OUTPUT_{field}_EMPTY");
        if (value.Any(char.IsControl))
            throw new AblCodeSynthesisValidationException($"MODEL_OUTPUT_{field}_CONTROL");
        if (string.IsNullOrWhiteSpace(value))
            throw new AblCodeSynthesisValidationException($"MODEL_OUTPUT_{field}_BLANK");
    }

    private static void RejectAblCodeSynthesisDependenciesForSingleCandidate(List<string> dependsOn,
        string? schemaVersion)
    {
        if ((schemaVersion is AblCodeSynthesisWireSchemaV7 or AblCodeSynthesisWireSchemaV8) && dependsOn.Count != 0)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DEPENDENCY_NOT_ALLOWED");
    }

    private static bool HasExactJsonProperties(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var properties = element.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
        return properties.Count == names.Length && names.All(properties.Contains);
    }

    private static string RestoreAblCodeSynthesisEvidenceAliases(string rawOutput, AblCodeSynthesisContext context)
    {
        using var document = ParseAblCodeSynthesisOutput(rawOutput);
        try { EnsureNoDuplicateProperties(document.RootElement); }
        catch (InvalidOperationException) { throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_PROPERTY"); }
        AblCodeSynthesisModelResponse response;
        try { response = Wire.Decode<AblCodeSynthesisModelResponse>(rawOutput); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        { throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE"); }
        if (response.State is not ("complete" or "abstain") || response.Candidates is null)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE");
        if (response.State == "abstain")
        {
            if (response.Candidates.Count != 0)
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CANDIDATE_COUNT");
            return rawOutput;
        }

        if (response.Candidates.Count != 1)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CANDIDATE_COUNT");
        var proposal = response.Candidates[0];
        if (proposal is null || proposal.Aliases is null
            || proposal.Aliases.Any(alias => alias is null)
            || proposal.DependsOn is null || proposal.Aspects is null
            || proposal.Aspects.Any(aspect => aspect is null || aspect.EvidenceIds is null
                || aspect.EvidenceIds.Any(alias => alias is null)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_SHAPE");
        if (proposal.Aspects.Count != 5)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_COUNT");
        if (!IsAblCodeSynthesisKey(proposal.Key))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_KEY_INVALID");
        if (!IsAblCodeSynthesisText(proposal.Concept))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CONCEPT_INVALID");
        if (proposal.Concept!.Length > 80)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CONCEPT_LIMIT");
        if (proposal.Aliases.Count > 4 || proposal.Aliases.Any(alias => alias.Length > 64))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ALIASES_LIMIT");
        if (proposal.Aliases.Distinct(StringComparer.Ordinal).Count() != proposal.Aliases.Count)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ALIAS_NAME");
        if (proposal.Aliases.Any(alias => !IsAblCodeSynthesisText(alias)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ALIASES_INVALID");
        if (!IsAblCodeSynthesisText(proposal.Summary))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUMMARY_INVALID");
        if (proposal.Summary!.Length > 240)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_SUMMARY_LIMIT");
        if (proposal.DependsOn.Count > 4)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DEPENDENCY_LIMIT");
        if (proposal.DependsOn.Any(key => !IsAblCodeSynthesisKey(key))
            || proposal.DependsOn.Distinct(StringComparer.Ordinal).Count() != proposal.DependsOn.Count
            || proposal.DependsOn.Any(key => key != proposal.Key))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DEPENDENCY_INVALID");
        if (proposal.Aspects.Any(aspect => aspect.Proposal is { Length: > 180 }))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_PROPOSAL_LIMIT");
        if (proposal.Aspects.Any(aspect => aspect.Proposal is not null && !IsAblCodeSynthesisText(aspect.Proposal)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_PROPOSAL_INVALID");
        if (proposal.Aspects.Any(aspect => aspect.EvidenceIds.Count > 3 || aspect.EvidenceIds.Any(alias => alias.Length > 8)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_EVIDENCE_LIMIT");
        if (proposal.Aspects.Any(aspect => !IsAblCodeSynthesisKey(aspect.Key)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_KEY_INVALID");
        if (proposal.Aspects.Select(aspect => aspect.Key).Distinct(StringComparer.Ordinal).Count() != proposal.Aspects.Count)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ASPECT_KEY");
        var expectedKinds = new HashSet<string>(["Condition", "Effect", "Exception", "Scope", "Validity"],
            StringComparer.Ordinal);
        if (proposal.Aspects.Any(aspect => !expectedKinds.Contains(aspect.Kind)))
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_ASPECT_KIND");
        if (proposal.Aspects.Select(aspect => aspect.Kind).Distinct(StringComparer.Ordinal).Count() != 5)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ASPECT_KIND");

        var requireAspectSupport = UsesAblCodeSynthesisAspectSupport(context.Generator?.SchemaVersion);
        var supportedCandidate = requireAspectSupport
            ? context.Candidates.SingleOrDefault(candidate => candidate.CandidateKey == proposal.Key)
            : null;
        if (requireAspectSupport && supportedCandidate?.AspectSupports is null)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_CANDIDATE_UNSUPPORTED");
        var supportsByKind = new Dictionary<string, List<AblCodeSynthesisAspectSupport>>(StringComparer.Ordinal);
        Dictionary<string, string>? physicalToAlias = null;
        var aliasToPhysical = BuildAblCodeSynthesisWireInput(context).AliasToPhysical;
        if (requireAspectSupport)
        {
            foreach (var support in supportedCandidate!.AspectSupports!)
            {
                if (!supportsByKind.TryGetValue(support.Kind, out var values))
                    supportsByKind.Add(support.Kind, values = []);
                values.Add(support);
            }
            physicalToAlias = aliasToPhysical.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
        }
        var normalizedAspects = new List<HypothesisAspect>(proposal.Aspects.Count);
        foreach (var aspect in proposal.Aspects)
        {
            if (aspect.EvidenceIds.Distinct(StringComparer.Ordinal).Count() != aspect.EvidenceIds.Count)
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_DUPLICATE_ALIAS");
            if (requireAspectSupport && aspect.Proposal is not null)
            {
                if (aspect.EvidenceIds.Any(alias => !aliasToPhysical.ContainsKey(alias)))
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_UNKNOWN_ALIAS");
                if (!supportsByKind.TryGetValue(aspect.Kind, out var kindSupports) || kindSupports.Count == 0)
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_UNSUPPORTED");
                var permittedAliases = kindSupports.SelectMany(support => support.EvidenceIds)
                    .Select(evidenceId => physicalToAlias!.GetValueOrDefault(evidenceId))
                    .Where(alias => alias is not null).ToHashSet(StringComparer.Ordinal);
                if (aspect.EvidenceIds.Any(alias => !permittedAliases.Contains(alias)))
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_EVIDENCE_UNSUPPORTED");
                if (aspect.Kind == "Condition")
                {
                    var links = kindSupports.SelectMany(support => support.GuardLinks).ToList();
                    var completeLink = links.Any(link =>
                    {
                        if (!physicalToAlias!.TryGetValue(link.GuardEvidenceId, out var guardAlias)
                            || !physicalToAlias.TryGetValue(link.ActionEvidenceId, out var actionAlias)) return false;
                        var pair = new HashSet<string>([guardAlias, actionAlias], StringComparer.Ordinal);
                        return pair.SetEquals(aspect.EvidenceIds);
                    });
                    if (!completeLink)
                        throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_GUARD_EVIDENCE_INCOMPLETE");
                }
                else
                {
                    var exactFact = kindSupports.Any(support =>
                    {
                        var factAliases = support.EvidenceIds.Select(id => physicalToAlias!.GetValueOrDefault(id))
                            .Where(alias => alias is not null).ToHashSet(StringComparer.Ordinal);
                        return factAliases.SetEquals(aspect.EvidenceIds);
                    });
                    if (!exactFact)
                        throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_ASPECT_EVIDENCE_UNSUPPORTED");
                }
            }
            var physicalIds = new List<string>(aspect.EvidenceIds.Count);
            foreach (var alias in aspect.EvidenceIds)
            {
                if (!aliasToPhysical.TryGetValue(alias, out var evidenceId))
                    throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_UNKNOWN_ALIAS");
                physicalIds.Add(evidenceId!);
            }
            normalizedAspects.Add(aspect with { EvidenceIds = physicalIds });
        }
        var normalizedProposal = proposal with { Aspects = normalizedAspects };
        foreach (var aspect in normalizedAspects)
        {
            if (aspect.Proposal is not null && aspect.EvidenceIds.Count == 0)
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_FACT_WITHOUT_CITATION");
            if (aspect.Proposal is null && aspect.EvidenceIds.Count > 0)
                throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_UNKNOWN_WITH_CITATION");
        }
        var normalizedEvidence = normalizedAspects.SelectMany(aspect => aspect.EvidenceIds)
            .Distinct(StringComparer.Ordinal).ToList();
        if (normalizedEvidence.Count == 0)
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_NO_CITATIONS");
        try
        {
            HypothesisProjection.ValidateSpec(new HypothesisSpec([normalizedProposal]),
                context.Citations.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            throw new AblCodeSynthesisValidationException("MODEL_OUTPUT_INVALID_HYPOTHESIS_SPEC");
        }
        return Wire.Encode(response with { Candidates = [normalizedProposal] });
    }

    public AblCodeSynthesisPlan PrepareAblCodeSynthesis(string exploreResultId, string ruleCandidateReportId,
        string protocolId, string variantKey, AblCodeSynthesisConfiguration configuration,
        AblCodeSynthesisLimits? limits = null, string? memberAssignmentMapId = null,
        string? expectedInputSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        limits ??= new(); limits.Validate();
        var context = BuildAblCodeSynthesisContext(exploreResultId, ruleCandidateReportId, configuration,
            limits, CancellationToken.None, memberAssignmentMapId);
        Wire.Require(context.Generator is not null && context.Citations.Count > 0,
            "No hay citas físicas verificadas suficientes para preparar una síntesis.");
        var promptBytes = Encoding.UTF8.GetByteCount(SerializeAblCodeSynthesisInput(context));
        Wire.Require(promptBytes <= configuration.Identity.MaxPromptUtf8Bytes,
            "El contexto y su sobre superan MaxPromptUtf8Bytes del perfil; reduzca el presupuesto de contexto.");
        Wire.Require(expectedInputSha256 is null || expectedInputSha256.Equals(context.InputSha256, StringComparison.OrdinalIgnoreCase),
            "El contexto cambió respecto de la vista confirmada; actualice antes de preparar.");
        return _store.Update(state =>
        {
            var result = HypothesisInput(state, exploreResultId);
            Wire.Require(CurrentExploreResult(state, result), "El recorrido quedó obsoleto.");
            var graph = state.ExploreGraphs[result.GraphId]; var data = state.DataMaps[graph.DataMapId];
            var control = state.ControlMaps[data.ControlMapId];
            Wire.Require(CurrentDataMap(state, data) && CurrentControlMap(state, control)
                && data.Id == context.DataMapId && control.Id == context.ControlMapId
                && graph.SnapshotId == context.SnapshotId && graph.ProfileId == context.ProfileId
                && graph.Generation == context.Generation,
                "Los mapas cambiaron mientras se preparaba el plan.");
            if (memberAssignmentMapId is not null)
                Wire.Require(CurrentMemberAssignmentMap(state, memberAssignmentMapId)
                    && state.MemberAssignmentMaps[memberAssignmentMapId].ControlMapId == control.Id,
                    "El mapa de asignaciones cambió durante la preparación.");
            RequireCompatibleSynthesisProtocol(state, context, protocolId, variantKey, configuration.Identity);
            var dependencies = new List<string> { result.TaskId, graph.TaskId, data.TaskId, control.TaskId };
            if (memberAssignmentMapId is not null) dependencies.Add(state.MemberAssignmentMaps[memberAssignmentMapId].TaskId);
            dependencies = dependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var id = Wire.Id("abl-code-synthesis-plan/1", context.ExploreResultId, context.RuleCandidateReportId,
                context.InputSha256, protocolId, variantKey, Wire.Encode(configuration.Identity), Wire.Encode(limits));
            if (state.AblCodeSynthesisPlans?.TryGetValue(id, out var existing) == true) return existing;
            var snapshot = state.Snapshots[graph.SnapshotId];
            var task = Add(state, snapshot, AblCodeSynthesisPlanKind, id,
                "Preparar propuesta generativa ABL versionada; sin ejecución automática ni aceptación", result.RootPath,
                dependencies, 2, null);
            task.MaxAttempts = 1;
            var plan = new AblCodeSynthesisPlan(id, AblCodeSynthesisVersion, result.Id, context.RuleCandidateReportId,
                data.Id, control.Id, memberAssignmentMapId, graph.SnapshotId, graph.ProfileId, graph.Generation,
                protocolId, variantKey, context.InputSha256, configuration.Identity, limits, task.Id, Now, state.Revision + 1);
            state.AblCodeSynthesisPlans ??= new(StringComparer.Ordinal);
            state.AblCodeSynthesisPlans.Add(id, plan);
            return plan;
        });
    }

    public AblCodeSynthesisPlan PrepareAblCodeSynthesisPartition(AblCodeSynthesisPartitionManifest manifest,
        string partitionId, string protocolId, string variantKey, AblCodeSynthesisConfiguration configuration,
        AblCodeSynthesisLimits? limits = null, string? expectedInputSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(manifest); ArgumentNullException.ThrowIfNull(configuration);
        limits ??= manifest.Limits; limits.Validate();
        Wire.Require(Wire.Encode(limits) == Wire.Encode(manifest.Limits),
            "Los límites de Prepare deben coincidir con el preview; no se cambian presupuestos.");
        var report = SuggestRuleCandidates(manifest.ExploreResultId, cancellation: CancellationToken.None,
            memberAssignmentMapId: manifest.MemberAssignmentMapId);
        ValidateAblCodeSynthesisPartitionManifestSource(manifest, report, configuration.Identity, limits);
        var entry = manifest.Candidates.SingleOrDefault(item => item.PartitionId == partitionId);
        Wire.Require(entry is not null && entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus
            && entry.CandidateContextComplete && entry.CandidateInputSha256 is not null,
            "La partición no está lista; no se prepara ni se sustituye por otra.");
        Wire.Require(expectedInputSha256 is null || expectedInputSha256.Equals(entry.CandidateInputSha256,
                StringComparison.OrdinalIgnoreCase),
            "La huella de input de la partición no coincide con el preview confirmado.");

        var context = BuildAblCodeSynthesisContextCore(manifest.ExploreResultId, manifest.RuleCandidateReportId,
            configuration.Identity, limits, CancellationToken.None, manifest.MemberAssignmentMapId,
            entry.CandidateKey, preserveOversizedCandidate: true, knownCandidateReport: report);
        ValidateAblCodeSynthesisPartitionContext(entry, context, configuration.Identity);
        Wire.Require(context.Citations.Count > 0,
            "La partición carece de citas físicas verificadas.");

        var existingManifest = _store.Read(state => state.AblCodeSynthesisPartitionManifests is not null
            && state.AblCodeSynthesisPartitionManifests.TryGetValue(manifest.Id, out var stored) ? stored : null);
        if (existingManifest is not null)
            Wire.Require(Wire.Encode(existingManifest) == Wire.Encode(manifest),
                "El manifiesto persistido con esa identidad difiere del preview.");
        else
        {
            var rebuilt = BuildAblCodeSynthesisPartitionManifestCore(manifest.ExploreResultId,
                manifest.RuleCandidateReportId, configuration.Identity, limits, CancellationToken.None,
                manifest.MemberAssignmentMapId);
            Wire.Require(Wire.Encode(rebuilt) == Wire.Encode(manifest),
                "El preview completo cambió; no se persiste ni prepara una partición obsoleta.");
        }

        return _store.Update(state =>
        {
            var result = HypothesisInput(state, manifest.ExploreResultId);
            var graph = state.ExploreGraphs[result.GraphId]; var data = state.DataMaps[graph.DataMapId];
            var control = state.ControlMaps[data.ControlMapId];
            Wire.Require(CurrentExploreResult(state, result) && CurrentDataMap(state, data) && CurrentControlMap(state, control)
                && data.Id == manifest.DataMapId && control.Id == manifest.ControlMapId
                && graph.SnapshotId == manifest.SnapshotId && graph.ProfileId == manifest.ProfileId
                && graph.Generation == manifest.Generation,
                "El origen/mapas del preview cambiaron antes de Prepare.");
            if (manifest.MemberAssignmentMapId is not null)
                Wire.Require(CurrentMemberAssignmentMap(state, manifest.MemberAssignmentMapId)
                    && state.MemberAssignmentMaps[manifest.MemberAssignmentMapId].ControlMapId == control.Id,
                    "El mapa de asignaciones del preview cambió antes de Prepare.");
            RequireCompatibleSynthesisProtocol(state, context, protocolId, variantKey, configuration.Identity);

            state.AblCodeSynthesisPartitionManifests ??= new(StringComparer.Ordinal);
            if (state.AblCodeSynthesisPartitionManifests.TryGetValue(manifest.Id, out var storedManifest))
                Wire.Require(Wire.Encode(storedManifest) == Wire.Encode(manifest),
                    "El manifiesto ya persistido con esa identidad difiere del preview.");
            else state.AblCodeSynthesisPartitionManifests.Add(manifest.Id, manifest);

            var dependencies = new List<string> { result.TaskId, graph.TaskId, data.TaskId, control.TaskId };
            if (manifest.MemberAssignmentMapId is not null)
                dependencies.Add(state.MemberAssignmentMaps[manifest.MemberAssignmentMapId].TaskId);
            dependencies = dependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var id = Wire.Id(AblCodeSynthesisPartitionManifest.PartitionPlanVersion, context.ExploreResultId,
                context.RuleCandidateReportId, context.InputSha256, protocolId, variantKey,
                Wire.Encode(configuration.Identity), Wire.Encode(limits), manifest.Id, entry.PartitionId, entry.CandidateKey);
            if (state.AblCodeSynthesisPlans?.TryGetValue(id, out var existing) == true) return existing;
            var snapshot = state.Snapshots[graph.SnapshotId];
            var task = Add(state, snapshot, AblCodeSynthesisPlanKind, id,
                "Preparar partición candidata de síntesis ABL; una propuesta por despacho, sin aceptación global",
                result.RootPath, dependencies, 2, null);
            task.MaxAttempts = 1;
            var plan = new AblCodeSynthesisPlan(id, AblCodeSynthesisPartitionManifest.PartitionPlanVersion,
                result.Id, context.RuleCandidateReportId, data.Id, control.Id, manifest.MemberAssignmentMapId,
                graph.SnapshotId, graph.ProfileId, graph.Generation, protocolId, variantKey, context.InputSha256,
                configuration.Identity, limits, task.Id, Now, state.Revision + 1)
            {
                PartitionManifestId = manifest.Id,
                PartitionId = partitionId,
                PartitionCandidateKey = entry.CandidateKey,
                PartitionCandidateContextComplete = entry.CandidateContextComplete
            };
            state.AblCodeSynthesisPlans ??= new(StringComparer.Ordinal);
            state.AblCodeSynthesisPlans.Add(id, plan);
            return plan;
        });
    }

    private static void ValidateAblCodeSynthesisPartitionContext(AblCodeSynthesisCandidatePartition entry,
        AblCodeSynthesisContext context, AblCodeSynthesisGeneratorIdentity identity)
    {
        var basis = context.Candidates.SingleOrDefault();
        var supportIds = (basis?.AspectSupports ?? []).Where(support => support.SupportId is not null)
            .Select(support => support.SupportId!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var evidenceIds = context.Citations.Select(citation => citation.EvidenceId)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var promptBytes = Encoding.UTF8.GetByteCount(SerializeAblCodeSynthesisInput(context));
        Wire.Require(entry.Status == AblCodeSynthesisPartitionManifest.ReadyStatus && entry.CandidateContextComplete
            && basis is not null && basis.CandidateKey == entry.CandidateKey && context.Candidates.Count == 1
            && context.Citations.Count > 0 && context.ContextUtf8Bytes <= context.Limits.MaxContextUtf8Bytes
            && context.Citations.Count <= context.Limits.MaxEvidenceReferences
            && promptBytes <= identity.MaxPromptUtf8Bytes
            && context.InputSha256 == entry.CandidateInputSha256 && context.ContextUtf8Bytes == entry.ContextUtf8Bytes
            && promptBytes == entry.PromptUtf8Bytes
            && supportIds.SequenceEqual(entry.SupportIds, StringComparer.Ordinal)
            && evidenceIds.SequenceEqual(entry.EvidenceIds, StringComparer.Ordinal)
            && context.Warnings.Contains("CANDIDATE_PARTITION_INPUT_ONLY_NOT_GLOBAL_COVERAGE", StringComparer.Ordinal),
            "El contexto físico de la partición ya no coincide con su preview exacto.");
    }

    public async Task<AblCodeSynthesisRunReport> RunAblCodeSynthesisAsync(string planId,
        AblCodeSynthesisGenerator generator, string owner = "abl-code-synthesis-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(generator);
        var initial = _store.Read(state =>
        {
            Wire.Require(state.AblCodeSynthesisPlans?.TryGetValue(planId, out var plan) == true,
                "Plan de síntesis desconocido.");
            var selected = state.AblCodeSynthesisPlans![planId];
            Wire.Require(CurrentAblCodeSynthesisPlan(state, selected), "El plan de síntesis está obsoleto.");
            Wire.Require(Wire.Encode(generator.Identity) == Wire.Encode(selected.Generator),
                "El generador recibido no coincide con el modelo/configuración comprometidos al plan.");
            var existing = state.AblCodeSynthesisReports?.Values.FirstOrDefault(report => report.PlanId == planId);
            if (existing is not null) return (Plan: selected, SourceId: state.Tasks[selected.TaskId].SourceId,
                Existing: existing, Started: true);
            Wire.Require(selected.DispatchStartedUtc is null,
                "RUN_ALREADY_DISPATCHED: resultado incierto; no se repite la llamada generativa.");
            return (Plan: selected, SourceId: state.Tasks[selected.TaskId].SourceId, Existing: (AblCodeSynthesisReport?)null,
                Started: false);
        });
        if (initial.Existing is not null)
        {
            var task = _store.Read(state => state.Tasks[initial.Plan.TaskId]);
            return new(planId, 0, task.State.ToString(), initial.Existing.Id, initial.Existing.State == "Cancelled");
        }

        AblCodeSynthesisPartitionManifest? partitionManifest = null;
        AblCodeSynthesisContext context;
        if (initial.Plan.PartitionManifestId is { } manifestId && initial.Plan.PartitionId is { } partitionId)
        {
            partitionManifest = _store.Read(state => state.AblCodeSynthesisPartitionManifests is not null
                && state.AblCodeSynthesisPartitionManifests.TryGetValue(manifestId, out var found) ? found : null);
            Wire.Require(partitionManifest is not null && partitionManifest.Id == manifestId
                && initial.Plan.PartitionCandidateKey is not null,
                "Falta el manifiesto/alcance persistido de la partición.");
            context = BuildAblCodeSynthesisPartitionContextCore(partitionManifest!, partitionId,
                generator.Identity, cancellation);
            Wire.Require(context.Candidates.Count == 1
                && context.Candidates[0].CandidateKey == initial.Plan.PartitionCandidateKey,
                "El plan no conserva una sola candidatura exacta.");
        }
        else context = BuildAblCodeSynthesisContextCore(initial.Plan.ExploreResultId, initial.Plan.RuleCandidateReportId,
            generator.Identity, initial.Plan.Limits, cancellation, initial.Plan.MemberAssignmentMapId);
        Wire.Require(context.InputSha256 == initial.Plan.InputSha256,
            "El contexto físico/configuración cambió después de preparar el plan; no se ejecuta.");
        RequireCompatibleSynthesisProtocolReadOnly(initial.Plan, cancellation);

        var claim = Claim(owner, leaseSeconds, AblCodeSynthesisPlanKind, initial.SourceId, initial.Plan.TaskId);
        if (claim is null)
        {
            var task = _store.Read(state => state.Tasks[initial.Plan.TaskId]);
            return new(planId, 0, task.State.ToString(), null, cancellation.IsCancellationRequested);
        }
        var token = claim.ClaimToken!;
        if (cancellation.IsCancellationRequested)
            return PersistSynthesisReport(initial.Plan, token, context, null, null, "Cancelled", "CANCELLED");
        _store.Update(state =>
        {
            var task = RequireAblClaim(state, claim.Id, token, AblCodeSynthesisPlanKind);
            var plan = state.AblCodeSynthesisPlans![planId];
            Wire.Require(plan.DispatchStartedUtc is null, "El plan ya inició su despacho; no se repite.");
            state.AblCodeSynthesisPlans[planId] = plan with { DispatchStartedUtc = Now };
            task.History.Add(new(Now, "generacion-despachada", "El request de propuesta local pudo ser expuesto; no se reintenta automáticamente."));
            return true;
        });

        string? rawOutput = null;
        string? outputHash = null;
        var reportState = "Failed";
        string? stopReason = null;
        HypothesisSpec? spec = null;
        AblCodeSynthesisValidationDiagnostic? validationDiagnostic = null;
        try
        {
            var modelInput = SerializeAblCodeSynthesisInput(context);
            rawOutput = await generator.GenerateAsync(modelInput, cancellation, context.Limits.MaxOutputUtf8Bytes).ConfigureAwait(false);
            outputHash = Wire.Hash(rawOutput);
        }
        catch (OperationCanceledException)
        {
            reportState = "Cancelled"; stopReason = "CANCELLED"; spec = null;
        }
        catch (AblCodeSynthesisOutputException ex)
        {
            reportState = "Failed";
            stopReason = ex.Code;
            outputHash ??= ex.OutputSha256;
            spec = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or InvalidDataException
            or IOException or UnauthorizedAccessException or ArgumentException or TimeoutException or HttpRequestException)
        {
            reportState = "Failed"; stopReason = "GENERATION_FAILED";
        }
        if (rawOutput is not null)
        {
            AblCodeSynthesisContext? refreshed = null;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                refreshed = partitionManifest is not null && initial.Plan.PartitionId is { } expectedPartitionId
                    ? BuildAblCodeSynthesisPartitionContextCore(partitionManifest!, expectedPartitionId,
                        generator.Identity, cancellation)
                    : BuildAblCodeSynthesisContextCore(initial.Plan.ExploreResultId, initial.Plan.RuleCandidateReportId,
                        generator.Identity, initial.Plan.Limits, cancellation, initial.Plan.MemberAssignmentMapId);
            }
            catch (OperationCanceledException)
            {
                reportState = "Cancelled"; stopReason = "CANCELLED"; spec = null;
            }
            catch (Exception ex) when (ex is InvalidOperationException or JsonException or InvalidDataException
                or IOException or UnauthorizedAccessException or ArgumentException)
            {
                reportState = "StaleInput"; stopReason = "STALE_INPUT"; spec = null;
            }
            if (reportState is not "Cancelled" and not "StaleInput")
            {
                if (refreshed is null || refreshed.InputSha256 != initial.Plan.InputSha256)
                {
                    reportState = "StaleInput"; stopReason = "STALE_INPUT"; spec = null;
                }
                else
                {
                    try
                    {
                        if (initial.Plan.Generator.SystemVersion == AblEvidenceBound.Version)
                            AblEvidenceBound.Validate(rawOutput, SerializeAblCodeSynthesisInput(context));
                        var normalizedOutput = UsesAblCodeSynthesisSupportChoice(initial.Plan.Generator.SchemaVersion)
                            ? RestoreAblCodeSynthesisSupportChoices(rawOutput, context)
                            : IsAblCodeSynthesisWireSchema(initial.Plan.Generator.SchemaVersion)
                                ? RestoreAblCodeSynthesisEvidenceAliases(rawOutput, context) : rawOutput;
                        spec = ValidateSynthesisOutput(normalizedOutput, context);
                        if (spec is not null && UsesAblCodeSynthesisGuardChain(initial.Plan.Generator))
                            ValidateAblSynthesisGrounding(initial.Plan.Generator, context, spec, newGeneration: true);
                        reportState = spec is null ? "Abstained" : "Complete";
                        stopReason = spec is null ? "ABSTAINED" : null;
                    }
                    catch (OperationCanceledException)
                    {
                        reportState = "Cancelled"; stopReason = "CANCELLED"; spec = null; validationDiagnostic = null;
                    }
                    catch (AblCodeSynthesisValidationException ex)
                    {
                        reportState = "Failed"; stopReason = ex.Code; spec = null;
                        validationDiagnostic = ex.Diagnostic;
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or JsonException
                        or InvalidDataException or ArgumentException or FormatException or NotSupportedException)
                    {
                        reportState = "Failed"; stopReason = "INVALID_MODEL_OUTPUT"; spec = null;
                        validationDiagnostic = null;
                    }
                }
            }
        }
        return PersistSynthesisReport(initial.Plan, token, context, spec, outputHash, reportState, stopReason,
            validationDiagnostic);
    }

    private void RequireCompatibleSynthesisProtocolReadOnly(AblCodeSynthesisPlan plan, CancellationToken cancellation)
        => _store.Read(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            var context = new AblCodeSynthesisContext(plan.ExploreResultId, plan.RuleCandidateReportId,
                plan.DataMapId, plan.ControlMapId, plan.MemberAssignmentMapId, plan.SnapshotId, plan.ProfileId,
                plan.Generation, plan.InputSha256, 0, plan.Limits, [], [], [], plan.Generator);
            RequireCompatibleSynthesisProtocol(state, context, plan.ProtocolId, plan.VariantKey, plan.Generator);
            return true;
        });

    private HypothesisSpec? ValidateSynthesisOutput(string json, AblCodeSynthesisContext context)
    {
        using var document = JsonDocument.Parse(json);
        EnsureNoDuplicateProperties(document.RootElement);
        var response = Wire.Decode<AblCodeSynthesisModelResponse>(json);
        Wire.Require(response.State is "complete" or "abstain" && response.Candidates is not null,
            "Estado de respuesta generativa inválido.");
        if (response.State == "abstain")
        {
            Wire.Require(response.Candidates.Count == 0, "La abstención no puede incluir propuestas.");
            return null;
        }
        Wire.Require(response.Candidates.Count is >= 1 && response.Candidates.Count <= context.Limits.MaxCandidates,
            "La respuesta de síntesis está vacía o excede MaxCandidates.");
        Wire.Require(response.Candidates.All(proposal => proposal is not null && proposal.Aspects is not null
            && proposal.Aliases is not null && proposal.DependsOn is not null
            && proposal.Aspects.All(aspect => aspect is not null && aspect.EvidenceIds is not null)),
            "La respuesta contiene candidatos, aspectos o listas nulos.");
        var allowed = context.Citations.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal);
        foreach (var proposal in response.Candidates)
        {
            RejectAblCodeSynthesisDependenciesForSingleCandidate(proposal.DependsOn,
                context.Generator?.SchemaVersion);
            var evidence = proposal.Aspects.SelectMany(aspect => aspect.EvidenceIds)
                .Distinct(StringComparer.Ordinal).ToList();
            Wire.Require(evidence.Count > 0, "Concepto/resumen factual sin cita física del contexto.");
            foreach (var aspect in proposal.Aspects)
            {
                Wire.Require(aspect.Kind is "Condition" or "Effect" or "Exception" or "Scope" or "Validity",
                    "Aspecto generativo fuera del subconjunto permitido.");
                if (aspect.Proposal is not null)
                    Wire.Require(aspect.EvidenceIds is { Count: > 0 } && aspect.EvidenceIds.All(allowed.Contains),
                        "Una propuesta factual requiere citas físicas del contexto exacto.");
                else Wire.Require(aspect.EvidenceIds is { Count: 0 }, "Un campo Unknown no puede atribuir soporte semántico.");
            }
            Wire.Require(evidence.All(allowed.Contains), "La respuesta menciona una evidencia ajena al contexto.");
        }
        var spec = new HypothesisSpec(response.Candidates);
        HypothesisProjection.ValidateSpec(spec, allowed);
        return spec;
    }

    private static void EnsureNoDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                Wire.Require(names.Add(property.Name), "JSON generativo con propiedad duplicada.");
                EnsureNoDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) EnsureNoDuplicateProperties(item);
    }

    private AblCodeSynthesisRunReport PersistSynthesisReport(AblCodeSynthesisPlan plan, string claimToken,
        AblCodeSynthesisContext context, HypothesisSpec? spec, string? outputSha256, string state, string? stopReason,
        AblCodeSynthesisValidationDiagnostic? validationDiagnostic = null)
        => _store.Update(workspace =>
        {
            var task = TaskById(workspace, plan.TaskId);
            var current = CurrentAblCodeSynthesisPlan(workspace, plan);
            var validClaim = task.State == WorkState.EnCurso && task.ClaimToken == claimToken && task.LeaseUntilUtc > Now;
            var dispatchStarted = workspace.AblCodeSynthesisPlans?.TryGetValue(plan.Id, out var storedPlan) == true
                && storedPlan.DispatchStartedUtc is not null;
            var lateSingleAttempt = task.State == WorkState.Fallida && task.Attempts == 1 && dispatchStarted;
            Wire.Require(validClaim || task.State == WorkState.Obsoleta || lateSingleAttempt,
                "El claim de síntesis venció; el resultado no se publica ni se repite.");
            if (!current) { state = "StaleInput"; stopReason = "STALE_INPUT"; spec = null; validationDiagnostic = null; }
            else if (!validClaim && lateSingleAttempt) { state = "Failed"; stopReason = "GENERATION_FAILED"; spec = null; validationDiagnostic = null; }
            var warnings = context.Warnings.ToList();
            if (IsAblCodeSynthesisWireSchema(plan.Generator.SchemaVersion))
                warnings.Add("SINGLE_PRIORITY_PROPOSAL_PER_DISPATCH_NOT_EXHAUSTIVE");
            if (plan.Generator.SchemaVersion is AblCodeSynthesisWireSchemaV7 or AblCodeSynthesisWireSchemaV8)
                warnings.Add("NO_PROPOSAL_DEPENDENCIES_IN_SINGLE_CANDIDATE_CONTRACT");
            if (plan.PartitionManifestId is not null)
            {
                warnings.Add("CANDIDATE_PARTITION_OUTPUT_NOT_GLOBAL_COVERAGE");
                var inventoryIncomplete = workspace.AblCodeSynthesisPartitionManifests is null
                    || !workspace.AblCodeSynthesisPartitionManifests.TryGetValue(plan.PartitionManifestId, out var partitionManifest)
                    || !partitionManifest.InventoryComplete;
                if (inventoryIncomplete)
                    warnings.Add("CANDIDATE_PARTITION_SOURCE_INVENTORY_INCOMPLETE");
            }
            var stopReasons = stopReason is null ? [] : new List<string> { stopReason };
            var id = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), plan.Id,
                plan.InputSha256, outputSha256 ?? "", state);
            var report = new AblCodeSynthesisReport(id,
                plan.PartitionManifestId is null ? AblCodeSynthesisVersion : AblCodeSynthesisPartitionManifest.PartitionReportVersion,
                plan.Id, plan.ExploreResultId,
                plan.RuleCandidateReportId, plan.DataMapId, plan.ControlMapId, plan.MemberAssignmentMapId,
                plan.SnapshotId, plan.ProfileId, plan.Generation, plan.ProtocolId, plan.VariantKey, state,
                state == "Complete" && spec is not null, context.Complete, plan.InputSha256, outputSha256, plan.Generator, plan.Limits,
                spec, context.Candidates, context.Citations, warnings, stopReasons, task.Id, task.Attempts, Now)
            {
                PartitionManifestId = plan.PartitionManifestId,
                PartitionId = plan.PartitionId,
                PartitionCandidateKey = plan.PartitionCandidateKey,
                PartitionCandidateContextComplete = plan.PartitionCandidateContextComplete,
                ValidationDiagnostic = state == "Failed" && validationDiagnostic?.Code == stopReason
                    ? validationDiagnostic : null
            };
            workspace.AblCodeSynthesisReports ??= new(StringComparer.Ordinal);
            workspace.AblCodeSynthesisReports.Add(report.Id, report);
            if (validClaim)
            {
                var outcome = state == "Complete" ? WorkState.Resuelta
                    : state is "Abstained" or "Cancelled" or "StaleInput" ? WorkState.Parcial : WorkState.Fallida;
                SetAblOutcome(task, outcome, $"Síntesis ABL {state}; salida versionada {report.Id}; sin validación semántica ni aprobación.", []);
            }
            return new AblCodeSynthesisRunReport(plan.Id, 1, task.State.ToString(), report.Id, state == "Cancelled");
        });

    private static bool CurrentAblCodeSynthesisReport(WorkspaceState state, AblCodeSynthesisReport report)
        => state.AblCodeSynthesisPlans?.TryGetValue(report.PlanId, out var plan) == true
            && CurrentAblCodeSynthesisPlan(state, plan) && plan.InputSha256 == report.InputSha256
            && report.PartitionManifestId == plan.PartitionManifestId && report.PartitionId == plan.PartitionId
            && report.PartitionCandidateKey == plan.PartitionCandidateKey
            && report.PartitionCandidateContextComplete == plan.PartitionCandidateContextComplete
            && state.Tasks.TryGetValue(report.TaskId, out var task) && task.Attempts == report.Attempt;

    public List<AblResultView<AblCodeSynthesisPlan>> AblCodeSynthesisPlans(bool all = false) => _store.Read(state =>
        (state.AblCodeSynthesisPlans is null ? Enumerable.Empty<AblCodeSynthesisPlan>() : state.AblCodeSynthesisPlans.Values)
            .OrderBy(plan => plan.CreatedUtc).ThenBy(plan => plan.Id, StringComparer.Ordinal)
            .Select(plan => new AblResultView<AblCodeSynthesisPlan>(plan, CurrentAblCodeSynthesisPlan(state, plan)))
            .Where(view => all || view.Current).ToList());

    public AblResultView<AblCodeSynthesisPlan> AblCodeSynthesisPlanView(string id, bool historical = false) => _store.Read(state =>
    {
        Wire.Require(state.AblCodeSynthesisPlans is not null && state.AblCodeSynthesisPlans.ContainsKey(id), "Plan de síntesis desconocido.");
        var plan = state.AblCodeSynthesisPlans![id];
        var current = CurrentAblCodeSynthesisPlan(state, plan);
        Wire.Require(historical || current, "El plan de síntesis está obsoleto.");
        return new AblResultView<AblCodeSynthesisPlan>(plan, current);
    });

    public List<AblResultView<AblCodeSynthesisReport>> AblCodeSynthesisReports(string planId, bool all = false) => _store.Read(state =>
    {
        Wire.Require(state.AblCodeSynthesisPlans?.ContainsKey(planId) == true, "Plan de síntesis desconocido.");
        return (state.AblCodeSynthesisReports is null ? Enumerable.Empty<AblCodeSynthesisReport>() : state.AblCodeSynthesisReports.Values)
            .Where(report => report.PlanId == planId)
            .OrderBy(report => report.CreatedUtc).ThenBy(report => report.Id, StringComparer.Ordinal)
            .Select(report => new AblResultView<AblCodeSynthesisReport>(report, CurrentAblCodeSynthesisReport(state, report)))
            .Where(view => all || view.Current).ToList();
    });

    public AblResultView<AblCodeSynthesisReport> AblCodeSynthesisReportView(string id, bool historical = false) => _store.Read(state =>
    {
        Wire.Require(state.AblCodeSynthesisReports is not null && state.AblCodeSynthesisReports.ContainsKey(id), "Reporte de síntesis desconocido.");
        var report = state.AblCodeSynthesisReports![id];
        var current = CurrentAblCodeSynthesisReport(state, report);
        Wire.Require(historical || current, "El reporte de síntesis está obsoleto.");
        return new AblResultView<AblCodeSynthesisReport>(report, current);
    });

    public HypothesisPlan PrepareGeneratedHypothesis(string reportId, IEnumerable<string>? selectedKeys = null,
        string? expectedReportId = null, string? supersedes = null)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId) && expectedReportId == reportId,
            "Prepare requiere confirmar el ID exacto del reporte mostrado.");
        Wire.Require(selectedKeys is not null, "Seleccione explícitamente candidatos generados.");
        var report = AblCodeSynthesisReportView(reportId).Result;
        Wire.Require(report.State == "Complete" && report.Complete && report.Spec is not null,
            "Solo un reporte completo permite seleccionar propuestas.");
        var plan = _store.Read(state => state.AblCodeSynthesisPlans![report.PlanId]);
        AblCodeSynthesisPartitionManifest? partitionManifest = null;
        AblCodeSynthesisContext refreshed;
        if (plan.PartitionManifestId is { } manifestId && plan.PartitionId is { } partitionId
            && plan.PartitionCandidateKey is { } partitionCandidateKey)
        {
            partitionManifest = _store.Read(state => state.AblCodeSynthesisPartitionManifests is not null
                && state.AblCodeSynthesisPartitionManifests.TryGetValue(manifestId, out var found) ? found : null);
            Wire.Require(partitionManifest is not null && partitionManifest.Id == manifestId
                && IsAblCodeSynthesisPartitionManifestCurrent(partitionManifest),
                "El manifiesto de cobertura/partición quedó obsoleto antes de seleccionar.");
            refreshed = BuildAblCodeSynthesisPartitionContextCore(partitionManifest!, partitionId,
                plan.Generator, CancellationToken.None);
            Wire.Require(refreshed.Candidates.Count == 1 && refreshed.Candidates[0].CandidateKey == partitionCandidateKey
                && report.PartitionManifestId == manifestId && report.PartitionId == partitionId
                && report.PartitionCandidateKey == partitionCandidateKey
                && report.PartitionCandidateContextComplete == true,
                "El reporte no pertenece a la candidata/partición actual seleccionada.");
        }
        else
        {
            Wire.Require(plan.PartitionManifestId is null && plan.PartitionId is null && plan.PartitionCandidateKey is null,
                "El plan contiene una referencia parcial a partición.");
            refreshed = BuildAblCodeSynthesisContextCore(plan.ExploreResultId, plan.RuleCandidateReportId,
                plan.Generator, plan.Limits, CancellationToken.None, plan.MemberAssignmentMapId);
        }
        Wire.Require(refreshed.InputSha256 == report.InputSha256, "La fuente/cita/config cambió; no se prepara hipótesis desde salida obsoleta.");
        var keys = selectedKeys!.ToList();
        Wire.Require(keys.Count is >= 1 && keys.Distinct(StringComparer.Ordinal).Count() == keys.Count
            && keys.All(key => report.Spec!.Candidates.Any(candidate => candidate.Key == key)),
            "Seleccione claves de propuesta existentes y únicas del reporte exacto.");
        if (plan.PartitionManifestId is not null)
            Wire.Require(keys.Count == 1 && keys[0] == plan.PartitionCandidateKey,
                "Una partición solo permite seleccionar la CandidateKey a la que pertenece.");
        var spec = new HypothesisSpec(report.Spec!.Candidates.Where(candidate => keys.Contains(candidate.Key, StringComparer.Ordinal))
            .OrderBy(candidate => candidate.Key, StringComparer.Ordinal).ToList());
        var allowed = refreshed.Citations.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal);
        HypothesisProjection.ValidateSpec(spec, allowed);
        var generatedBy = new HypothesisGeneratedBy(
            plan.PartitionManifestId is null ? AblCodeSynthesisVersion : AblCodeSynthesisPartitionManifest.PartitionGeneratedByVersion,
            report.Id, plan.Id, plan.ProtocolId,
            plan.VariantKey, Wire.Hash(Wire.Encode(plan.Generator)), Wire.Hash(Wire.Encode(report)),
            keys.Order(StringComparer.Ordinal).ToList())
        {
            MemberAssignmentMapId = plan.MemberAssignmentMapId,
            PartitionManifestId = plan.PartitionManifestId,
            PartitionId = plan.PartitionId,
            PartitionCandidateKey = plan.PartitionCandidateKey
        };
        return _store.Update(state =>
        {
            Wire.Require(state.AblCodeSynthesisReports is not null
                && state.AblCodeSynthesisReports.TryGetValue(report.Id, out var stored)
                && stored.InputSha256 == report.InputSha256 && CurrentAblCodeSynthesisReport(state, stored),
                "El reporte cambió o quedó obsoleto antes de preparar la hipótesis.");
            if (plan.PartitionManifestId is not null)
                Wire.Require(partitionManifest is not null
                    && state.AblCodeSynthesisPartitionManifests is not null
                    && state.AblCodeSynthesisPartitionManifests.TryGetValue(plan.PartitionManifestId, out var storedManifest)
                    && Wire.Encode(storedManifest) == Wire.Encode(partitionManifest)
                    && CurrentAblCodeSynthesisPartitionBinding(state, plan)
                    && keys.Count == 1 && keys[0] == plan.PartitionCandidateKey,
                    "El binding de la partición cambió antes de preparar la hipótesis.");
            RequireCompatibleSynthesisProtocol(state, refreshed, plan.ProtocolId, plan.VariantKey, plan.Generator);
            var result = HypothesisInput(state, plan.ExploreResultId);
            return PrepareHypothesisInState(state, result, spec, supersedes, null, generatedBy);
        });
    }
}
