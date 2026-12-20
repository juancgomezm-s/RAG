using System.Globalization;
using System.Text;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private const string AblCodeSynthesisVersion = "abl-code-synthesis/1";
    private const string AblCodeSynthesisPlanKind = "abl.code-synthesis-plan.v1";

    private static void ValidateAblCodeSynthesisState(WorkspaceState state)
    {
        ValidateAblCodeSynthesisPartitionManifests(state);
        var plans = state.AblCodeSynthesisPlans;
        var reports = state.AblCodeSynthesisReports;
        Wire.Require(plans is not null || reports is null || reports.Count == 0,
            "Hay reportes de síntesis sin colección de planes.");

        if (plans is not null)
        {
            foreach (var (id, plan) in plans)
            {
                Wire.Require(plan is not null && id == plan.Id,
                    "Plan de síntesis sin identidad persistida.");
                ValidateAblCodeSynthesisPlan(state, plan);
            }
        }

        if (reports is not null)
        {
            var attempts = new HashSet<(string TaskId, int Attempt)>();
            foreach (var (id, report) in reports)
            {
                Wire.Require(report is not null && id == report.Id,
                    "Reporte de síntesis sin identidad persistida.");
                AblCodeSynthesisPlan? plan = null;
                if (plans is not null && plans.TryGetValue(report.PlanId, out var foundPlan)) plan = foundPlan;
                Wire.Require(plan is not null,
                    "Reporte de síntesis sin plan persistido.");
                Wire.Require(attempts.Add((report.TaskId, report.Attempt)),
                    "Más de un reporte de síntesis para el mismo intento.");
                ValidateAblCodeSynthesisReport(state, plan!, report);
            }
        }

        foreach (var hypothesis in state.HypothesisPlans.Values)
        {
            if (hypothesis.GeneratedBy is null) continue;
            var generated = hypothesis.GeneratedBy;
            Wire.Require(hypothesis.SuggestedBy is null,
                "Una hipótesis no puede mezclar GeneratedBy y SuggestedBy.");
            AblCodeSynthesisPlan? plan = null;
            AblCodeSynthesisReport? report = null;
            if (plans is not null && plans.TryGetValue(generated.PlanId, out var foundPlan)) plan = foundPlan;
            if (reports is not null && reports.TryGetValue(generated.ReportId, out var foundReport)) report = foundReport;
            Wire.Require(plan is not null && report is not null,
                "GeneratedBy refiere a un plan o reporte de síntesis ausente.");
            ValidateAblCodeSynthesisGeneratedBy(hypothesis, generated, plan!, report!);
        }

        var synthesisTaskIds = plans?.Values.Select(plan => plan.TaskId).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);
        Wire.Require(state.Tasks.Values.Where(task => task.Kind == AblCodeSynthesisPlanKind)
                .All(task => synthesisTaskIds.Contains(task.Id)),
            "Tarea huérfana de síntesis sin plan persistido.");
    }

    private static void ValidateAblCodeSynthesisPlan(WorkspaceState state, AblCodeSynthesisPlan plan)
    {
        var partition = ValidatePartitionPlanBinding(state, plan);
        plan.Limits.Validate();
        ValidateAblCodeSynthesisGenerator(plan.Generator);
        Wire.Require((plan.Version == AblCodeSynthesisVersion || partition is not null) && plan.CreatedUtc != default
            && plan.CreatedRevision > 0 && plan.CreatedRevision <= state.Revision
            && plan.Generation > 0 && plan.InputSha256 is { Length: 64 } && IsAblCodeSynthesisSha256(plan.InputSha256)
            && IsAblCodeSynthesisSha256(plan.RuleCandidateReportId) && IsAblCodeSynthesisSha256(plan.ProtocolId)
            && !string.IsNullOrWhiteSpace(plan.VariantKey),
            "Plan de síntesis con versión, hash o fecha inválidos.");
        Wire.Require(plan.DispatchStartedUtc is null || plan.DispatchStartedUtc.Value >= plan.CreatedUtc,
            "La marca de dispatch precede a la creación del plan.");

        Wire.Require(state.Snapshots.TryGetValue(plan.SnapshotId, out var snapshot),
            "Plan de síntesis sin snapshot.");
        Wire.Require(state.ExploreResults.TryGetValue(plan.ExploreResultId, out var explore),
            "Plan de síntesis sin recorrido.");
        Wire.Require(state.ExploreGraphs.TryGetValue(explore!.GraphId, out var graph),
            "Plan de síntesis sin grafo de exploración.");
        Wire.Require(state.DataMaps.TryGetValue(plan.DataMapId, out var data),
            "Plan de síntesis sin mapa de datos.");
        Wire.Require(state.ControlMaps.TryGetValue(plan.ControlMapId, out var control),
            "Plan de síntesis sin mapa de control.");
        Wire.Require(state.Tasks.TryGetValue(plan.TaskId, out var task),
            "Plan de síntesis sin tarea.");

        var exploreTask = state.Tasks[explore!.TaskId];
        var expectedDependencies = new List<string> { explore.TaskId, graph!.TaskId, data!.TaskId, control!.TaskId };
        if (plan.MemberAssignmentMapId is not null)
        {
            Wire.Require(state.MemberAssignmentMaps.TryGetValue(plan.MemberAssignmentMapId, out var memberMap)
                && memberMap is not null && memberMap.ControlMapId == control.Id
                && memberMap.SnapshotId == plan.SnapshotId && memberMap.ProfileId == plan.ProfileId
                && memberMap.Generation == plan.Generation,
                "El mapa de asignaciones del plan no corresponde al mapa de control/activación.");
            expectedDependencies.Add(state.MemberAssignmentMaps[plan.MemberAssignmentMapId].TaskId);
        }
        expectedDependencies = expectedDependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

        Wire.Require(snapshot!.SourceId == task!.SourceId && snapshot.Profile.Fingerprint == plan.ProfileId
            && task.Kind == AblCodeSynthesisPlanKind && task.Key == plan.Id && task.Id == plan.TaskId && task.MaxAttempts == 1
            && task.SnapshotId == plan.SnapshotId && task.ProfileId == plan.ProfileId && task.Generation == plan.Generation
            && task.UnitPath == explore.RootPath && task.EvidenceIds.Count == 0
            && task.DependsOn.SequenceEqual(expectedDependencies)
            && plan.Generation <= state.SourceGenerations.GetValueOrDefault(snapshot.SourceId)
            && explore.Analysis.Complete && exploreTask.SnapshotId == plan.SnapshotId
            && exploreTask.ProfileId == plan.ProfileId && exploreTask.Generation == plan.Generation
            && graph.SnapshotId == plan.SnapshotId && graph.ProfileId == plan.ProfileId && graph.Generation == plan.Generation
            && graph.DataMapId == plan.DataMapId
            && data.SnapshotId == plan.SnapshotId && data.ProfileId == plan.ProfileId && data.Generation == plan.Generation
            && data.ControlMapId == control.Id
            && control.SnapshotId == plan.SnapshotId && control.ProfileId == plan.ProfileId && control.Generation == plan.Generation,
            "Plan de síntesis mezcla origen, recorrido, mapas, tarea o activación.");

        Wire.Require(state.EvaluationProtocols.TryGetValue(plan.ProtocolId, out var protocol) && protocol is not null
            && protocol.SnapshotId == plan.SnapshotId && protocol.ProfileId == plan.ProfileId
            && protocol.Generation == plan.Generation && plan.CreatedRevision > protocol.RegisteredRevision,
            "Plan de síntesis sin protocolo previo de la misma activación.");
        var variant = protocol!.Spec.Variants.SingleOrDefault(item => item.Key == plan.VariantKey);
        Wire.Require(variant is not null && variant.SystemVersion == plan.Generator.SystemVersion
            && variant.InstructionsSha256.Equals(plan.Generator.PromptSha256, StringComparison.OrdinalIgnoreCase)
            && variant.ModelVersion == plan.Generator.ModelFingerprint,
            "Variante del plan no coincide con la identidad del generador.");

        var expectedId = partition is null
            ? Wire.Id("abl-code-synthesis-plan/1", plan.ExploreResultId,
                plan.RuleCandidateReportId, plan.InputSha256, plan.ProtocolId, plan.VariantKey,
                Wire.Encode(plan.Generator), Wire.Encode(plan.Limits))
            : Wire.Id(AblCodeSynthesisPartitionManifest.PartitionPlanVersion, plan.ExploreResultId,
                plan.RuleCandidateReportId, plan.InputSha256, plan.ProtocolId, plan.VariantKey,
                Wire.Encode(plan.Generator), Wire.Encode(plan.Limits), plan.PartitionManifestId!,
                plan.PartitionId!, plan.PartitionCandidateKey!);
        Wire.Require(plan.Id == expectedId,
            "Identidad del plan de síntesis no corresponde al contexto/protocolo/presupuesto.");
    }

    private static void ValidateAblCodeSynthesisReport(WorkspaceState state,
        AblCodeSynthesisPlan plan, AblCodeSynthesisReport report)
    {
        report.Limits.Validate();
        Wire.Require(report.Version == (plan.PartitionManifestId is null ? AblCodeSynthesisVersion
                : AblCodeSynthesisPartitionManifest.PartitionReportVersion) && report.PlanId == plan.Id
            && report.ExploreResultId == plan.ExploreResultId
            && report.RuleCandidateReportId == plan.RuleCandidateReportId
            && report.DataMapId == plan.DataMapId && report.ControlMapId == plan.ControlMapId
            && report.MemberAssignmentMapId == plan.MemberAssignmentMapId
            && report.SnapshotId == plan.SnapshotId && report.ProfileId == plan.ProfileId
            && report.Generation == plan.Generation && report.ProtocolId == plan.ProtocolId
            && report.VariantKey == plan.VariantKey && report.InputSha256 == plan.InputSha256
            && report.TaskId == plan.TaskId && report.Limits == plan.Limits
            && Wire.Encode(report.Generator) == Wire.Encode(plan.Generator)
            && report.Attempt >= 1 && report.Attempt <= state.Tasks[plan.TaskId].Attempts
            && report.CreatedUtc != default && IsAblCodeSynthesisSha256(report.InputSha256),
            "Reporte de síntesis mezcla plan, entrada, generador, tarea o intento.");

        Wire.Require(report.Candidates is not null && report.Citations is not null
            && report.Warnings is not null && report.StopReasons is not null
            && report.Candidates.Count <= report.Limits.MaxCandidates
            && report.Citations.Count <= report.Limits.MaxEvidenceReferences,
            "Reporte de síntesis excede presupuesto o carece de colecciones.");

        ValidatePartitionReportBinding(state, plan, report);

        var canonicalWarnings = report.Warnings;
        if (plan.Generator.SchemaVersion is "abl-code-synthesis-json/2" or "abl-code-synthesis-json/3" or "abl-code-synthesis-json/4" or "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
        {
            const string priorityWarning = "SINGLE_PRIORITY_PROPOSAL_PER_DISPATCH_NOT_EXHAUSTIVE";
            Wire.Require(report.Warnings.Count(warning => warning == priorityWarning) == 1,
                "El reporte schema/2 a /8 debe advertir que la propuesta prioritaria no es exhaustiva.");
            canonicalWarnings = report.Warnings.Where(warning => warning != priorityWarning).ToList();
            if (plan.Generator.SchemaVersion is "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
            {
                const string dependencyScopeWarning = "NO_PROPOSAL_DEPENDENCIES_IN_SINGLE_CANDIDATE_CONTRACT";
                Wire.Require(report.Warnings.Count(warning => warning == dependencyScopeWarning) == 1,
                    "El reporte schema/7-8 debe advertir que no modela dependencias entre propuestas.");
                canonicalWarnings = canonicalWarnings.Where(warning => warning != dependencyScopeWarning).ToList();
            }
            if (plan.Generator.SchemaVersion == "abl-code-synthesis-json/8")
                Wire.Require(report.Warnings.Count(warning => warning == "CONCEPT_TITLE_STYLE_NOT_SEMANTICALLY_VERIFIED") == 1,
                    "El reporte schema/8 debe declarar que el estilo del título no se valida semánticamente.");
        }

        if (plan.PartitionManifestId is not null)
        {
            // These warnings describe the output scope and are added after generation;
            // they must be validated, but are not part of the committed input context.
            const string outputScopeWarning = "CANDIDATE_PARTITION_OUTPUT_NOT_GLOBAL_COVERAGE";
            const string incompleteInventoryWarning = "CANDIDATE_PARTITION_SOURCE_INVENTORY_INCOMPLETE";
            var manifest = state.AblCodeSynthesisPartitionManifests![plan.PartitionManifestId];
            Wire.Require(report.Warnings.Count(warning => warning == outputScopeWarning) == 1
                && report.Warnings.Count(warning => warning == incompleteInventoryWarning)
                    == (manifest.InventoryComplete ? 0 : 1),
                "El reporte particionado no declara exactamente su alcance de salida e inventario.");
            canonicalWarnings = canonicalWarnings.Where(warning => warning != outputScopeWarning
                && warning != incompleteInventoryWarning).ToList();
        }

        var canonicalInput = new
        {
            Version = AblCodeSynthesisVersion,
            ExploreResultId = report.ExploreResultId,
            RuleCandidateReportId = report.RuleCandidateReportId,
            DataMapId = report.DataMapId,
            ControlMapId = report.ControlMapId,
            MemberAssignmentMapId = report.MemberAssignmentMapId,
            SnapshotId = report.SnapshotId,
            ProfileId = report.ProfileId,
            Generation = report.Generation,
            Generator = report.Generator,
            Limits = report.Limits,
            Complete = report.ContextComplete,
            Candidates = report.Candidates,
            Citations = report.Citations,
            Warnings = canonicalWarnings
        };
        var canonicalInputJson = Wire.Encode(canonicalInput);
        Wire.Require(Wire.Hash(canonicalInputJson) == report.InputSha256
            && Encoding.UTF8.GetByteCount(canonicalInputJson) <= report.Limits.MaxContextUtf8Bytes,
            "Hash o tamaño del contexto persistido de síntesis inválido.");

        var snapshot = state.Snapshots[plan.SnapshotId];
        var citationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var citation in report.Citations)
        {
            Wire.Require(citation is not null && !string.IsNullOrWhiteSpace(citation.EvidenceId)
                && citationIds.Add(citation.EvidenceId)
                && !string.IsNullOrWhiteSpace(citation.UnitPath) && citation.Text is not null
                && citation.ByteOffset >= 0 && citation.ByteLength > 0
                && IsAblCodeSynthesisSha256(citation.SourceSha256)
                && IsAblCodeSynthesisSha256(citation.RangeSha256)
                && state.Evidence.TryGetValue(citation.EvidenceId, out var evidence)
                && evidence.SourceId == snapshot.SourceId && evidence.SnapshotId == plan.SnapshotId
                && evidence.ProfileId == plan.ProfileId && evidence.Generation == plan.Generation
                && evidence.UnitPath == citation.UnitPath && evidence.SourceSha256 == citation.SourceSha256
                && evidence.Location.ByteOffset == citation.ByteOffset && evidence.Location.ByteLength == citation.ByteLength
                && evidence.Location.Docx is null && evidence.Location.Csv is null && evidence.Location.Xlsx is null && evidence.Location.PdfPage is null,
                "Cita de síntesis sin ancla física/identidad de evidencia coherente.");
            var sourceUnit = snapshot.Entries.SingleOrDefault(entry => entry.Path == citation.UnitPath);
            Wire.Require(sourceUnit is { State: EntryState.Incluida, Bytes: not null }
                && sourceUnit.Sha256 == citation.SourceSha256 && citation.ByteOffset <= sourceUnit.Bytes.Value - citation.ByteLength,
                "Cita de síntesis fuera de los bytes inventariados.");
        }

        var basisKeys = new HashSet<string>(StringComparer.Ordinal);
        long basisReferences = 0;
        foreach (var basis in report.Candidates)
        {
            var basisUnit = basis is null ? null : snapshot.Entries.SingleOrDefault(entry => entry.Path == basis.UnitPath);
            Wire.Require(basis is not null && HypothesisProjection.Key(basis.CandidateKey)
                && basisKeys.Add(basis.CandidateKey) && !string.IsNullOrWhiteSpace(basis.UnitPath)
                && basisUnit is { State: EntryState.Incluida }
                && basis.EvidenceIds is not null && basis.Warnings is not null
                && basis.EvidenceIds.Count <= report.Limits.MaxEvidenceReferences
                && basis.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == basis.EvidenceIds.Count
                && basis.EvidenceIds.All(citationIds.Contains),
                "Base candidata de síntesis sin claves, citas o alcance coherentes.");
            if (plan.Generator.SchemaVersion is "abl-code-synthesis-json/4" or "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
                ValidateAblCodeSynthesisAspectSupports(state, report, basis, citationIds, report.Limits,
                    plan.Generator.SchemaVersion is "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8");
            else
                Wire.Require(basis.AspectSupports is null,
                    "Un reporte histórico no puede adquirir soporte por aspecto retrospectivo.");
            ValidateAblCodeSynthesisLocalEvidenceCompleteness(report.Generator, basis, citationIds);
            basisReferences += basis.EvidenceIds.Count;
        }
        Wire.Require(basisReferences <= report.Limits.MaxEvidenceReferences,
            "Las referencias de las bases superan el presupuesto de síntesis.");

        if (plan.Generator.SchemaVersion is "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
        {
            var expectedSupportId = 1;
            foreach (var basis in report.Candidates.OrderBy(item => item.CandidateKey, StringComparer.Ordinal))
            foreach (var support in basis.AspectSupports!.OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.Source, StringComparer.Ordinal)
                .ThenBy(item => string.Join("\0", item.EvidenceIds), StringComparer.Ordinal))
            {
                Wire.Require(expectedSupportId <= 10000
                    && support.SupportId == "S" + expectedSupportId.ToString(CultureInfo.InvariantCulture),
                    "Los IDs de soporte schema/5-7 no son globales y deterministas.");
                expectedSupportId++;
            }
        }

        if (report.State == "Complete")
        {
            Wire.Require(report.Complete && report.Spec is not null
                && report.OutputSha256 is { Length: 64 } && IsAblCodeSynthesisSha256(report.OutputSha256)
                && report.StopReasons.Count == 0,
                "Reporte completo sin propuesta/salida o con stop reasons.");
            ValidateAblCodeSynthesisOutput(report, citationIds);
            AblEvidenceBound.ValidatePersisted(report);
        }
        else
        {
            var stopReason = report.State switch
            {
                "Abstained" => "ABSTAINED",
                "Failed" => "GENERATION_FAILED",
                "Cancelled" => "CANCELLED",
                "StaleInput" => "STALE_INPUT",
                _ => null
            };
            Wire.Require(stopReason is not null && !report.Complete && report.Spec is null
                && (report.OutputSha256 is null || IsAblCodeSynthesisSha256(report.OutputSha256))
                && report.StopReasons.Count == 1
                && (report.StopReasons[0] == stopReason
                    || (report.State == "Failed" && report.StopReasons[0] == "INVALID_MODEL_OUTPUT"
                        && report.OutputSha256 is not null)
                    || (report.State == "Failed" && report.StopReasons[0] == "MODEL_OUTPUT_BOUND_CANDIDATE_MISMATCH"
                        && plan.Generator.SystemVersion is "abl-code-synthesis/16" or AblEvidenceBound.Version
                        && plan.Generator.PromptVersion == "abl-code-synthesis-prompt/14"
                        && plan.Generator.SchemaVersion == "abl-code-synthesis-json/8"
                        && report.OutputSha256 is not null)
                    || (report.State == "Failed" && report.StopReasons[0] is "INCOMPLETE_MODEL_OUTPUT"
                        or "INVALID_MODEL_RESPONSE" or "OUTPUT_BUDGET_EXCEEDED"
                        && (report.StopReasons[0] != "OUTPUT_BUDGET_EXCEEDED" || report.OutputSha256 is not null))
                    || (report.State == "Failed"
                        && (plan.Generator.SchemaVersion is "abl-code-synthesis-json/2" or "abl-code-synthesis-json/3" or "abl-code-synthesis-json/4" or "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
                        && AblCodeSynthesisValidationException.IsAllowedCode(report.StopReasons[0])
                        && (plan.Generator.SchemaVersion is "abl-code-synthesis-json/4" or "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8"
                            || !AblCodeSynthesisValidationException.IsAspectSupportCode(report.StopReasons[0]))
                        && (plan.Generator.SchemaVersion is "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8"
                            || !AblCodeSynthesisValidationException.IsAspectChoiceCode(report.StopReasons[0]))
                        && (plan.Generator.SchemaVersion is "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8"
                            || !AblCodeSynthesisValidationException.IsTextContractCode(report.StopReasons[0]))
                        && (plan.Generator.SchemaVersion is "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8"
                            || report.StopReasons[0] != "MODEL_OUTPUT_DEPENDENCY_NOT_ALLOWED")
                        && (plan.Generator.SchemaVersion == "abl-code-synthesis-json/8"
                            || !AblCodeSynthesisValidationException.IsQualityContractCode(report.StopReasons[0]))
                        && report.OutputSha256 is not null)),
                "Reporte de síntesis no completo tiene estado/motivo/salida incoherentes.");
        }

        ValidateAblCodeSynthesisValidationDiagnostic(plan, report);
        if (report.StopReasons.Contains("MODEL_OUTPUT_TRANSPORT_LABEL_IN_PROSE", StringComparer.Ordinal))
            Wire.Require(IsAblSynthesisRoleIdentity(plan.Generator),
                "El rechazo de etiquetas de transporte en prosa requiere identidad 13 o 14.");
        if (report.StopReasons.Any(reason => reason is "MODEL_OUTPUT_UNCLOSED_DELIMITER"
            or "MODEL_OUTPUT_EXCEPTION_FINALLY_CAPTURE_CLAIM" or "MODEL_OUTPUT_SUMMARY_EXECUTION_CLAIM"
            or "MODEL_OUTPUT_PROSE_EXECUTION_CLAIM"))
            Wire.Require(IsAblSynthesisGroundingIdentity(plan.Generator),
                "Los motivos de grounding nuevo no pueden atribuirse a identidades historicas.");

        var expectedId = Wire.Id(report.TaskId,
            report.Attempt.ToString(CultureInfo.InvariantCulture), plan.Id,
            plan.InputSha256, report.OutputSha256 ?? "", report.State);
        Wire.Require(report.Id == expectedId,
            "Identidad del reporte de síntesis no corresponde al intento/salida/estado.");
    }

    private static void ValidateAblCodeSynthesisValidationDiagnostic(AblCodeSynthesisPlan plan,
        AblCodeSynthesisReport report)
    {
        const string mismatchCode = "MODEL_OUTPUT_SUPPORT_KIND_MISMATCH";
        var typedIdentity = (plan.Generator.SystemVersion == "abl-code-synthesis/11"
                && plan.Generator.PromptVersion == "abl-code-synthesis-prompt/11"
            || IsAblSynthesisGroundingIdentity(plan.Generator))
            && plan.Generator.SchemaVersion == "abl-code-synthesis-json/8";
        var mismatch = report.State == "Failed" && report.StopReasons.Count == 1
            && report.StopReasons[0] == mismatchCode;
        var diagnostic = report.ValidationDiagnostic;
        if (diagnostic is null)
        {
            Wire.Require(!typedIdentity || !mismatch,
                "El rechazo tipado de soporte requiere diagnostico seguro exacto.");
            return;
        }

        static bool ValidKind(string? kind) => kind is "Condition" or "Effect" or "Exception" or "Scope" or "Validity";
        Wire.Require(typedIdentity && mismatch && report.OutputSha256 is not null
            && diagnostic.Code == mismatchCode && ValidKind(diagnostic.AspectKind)
            && ValidKind(diagnostic.SupportKind) && diagnostic.AspectKind != diagnostic.SupportKind
            && IsAblCodeSynthesisSupportId(diagnostic.SupportId),
            "Diagnostico de soporte fuera de version, estado, tipo o vocabulario permitido.");
        var candidate = report.Candidates.SingleOrDefault(item => item.CandidateKey == diagnostic.CandidateKey);
        Wire.Require(candidate is not null && candidate.AspectSupports is not null,
            "Diagnostico de soporte sin candidato de la entrada exacta.");
        var support = candidate!.AspectSupports!.SingleOrDefault(item => item.SupportId == diagnostic.SupportId);
        Wire.Require(support is not null && support.Kind == diagnostic.SupportKind,
            "Diagnostico de soporte no reproduce el tipo del soporte local.");
    }

    private static void ValidateAblCodeSynthesisOutput(AblCodeSynthesisReport report,
        HashSet<string> citationIds)
    {
        var spec = report.Spec!;
        HypothesisProjection.ValidateSpec(spec, citationIds);
        var requireAspectSupport = report.Generator.SchemaVersion is "abl-code-synthesis-json/4" or "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8";
        if (report.Generator.SchemaVersion is "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7")
            Wire.Require(spec.Candidates.All(candidate => IsAblCodeSynthesisTextContract(candidate.Concept)
                    && candidate.Concept.Length <= 80
                    && IsAblCodeSynthesisTextContract(candidate.Summary) && candidate.Summary.Length <= 240
                    && candidate.Aspects.All(aspect => aspect.Proposal is null
                        || IsAblCodeSynthesisTextContract(aspect.Proposal) && aspect.Proposal.Length <= 180)),
                "La salida schema/6 debe conservar texto no vacío, no blanco, sin controles y dentro de cotas.");
        if (report.Generator.SchemaVersion == "abl-code-synthesis-json/8")
            Wire.Require(spec.Candidates.All(candidate => IsAblCodeSynthesisTextContract(candidate.Concept)
                    && candidate.Concept.Length <= 80
                    && IsAblCodeSynthesisTextContract(candidate.Summary) && candidate.Summary.Length <= 240
                    && candidate.Aspects.All(aspect => aspect.Proposal is null
                        || IsAblCodeSynthesisTextContract(aspect.Proposal) && aspect.Proposal.Length <= 180)),
                "La salida schema/8 debe conservar texto no vacío, no blanco, sin controles y dentro de cotas.");
        Wire.Require(spec.Candidates.Count <= report.Limits.MaxCandidates,
            "La propuesta supera MaxCandidates.");
        if (requireAspectSupport)
            Wire.Require(spec.Candidates.Count == 1,
                "Schema/4-8 debe contener exactamente un candidato prioritario.");
        if (report.Generator.SchemaVersion is "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
            Wire.Require(spec.Candidates.All(candidate => candidate.DependsOn.Count == 0),
                "Schema/7-8 no admite dependencias entre propuestas para un candidato unico.");
        long references = 0;
        foreach (var candidate in spec.Candidates)
        {
            Wire.Require(candidate.Aspects.All(aspect => aspect.Kind is "Condition" or "Effect"
                    or "Exception" or "Scope" or "Validity") && candidate.Aspects.Count <= 20,
                "La propuesta de síntesis contiene clases de aspecto fuera del esquema.");
            Wire.Require(candidate.Aspects.Where(aspect => aspect.Proposal is not null)
                    .All(aspect => aspect.EvidenceIds.Count > 0)
                && candidate.Aspects.SelectMany(aspect => aspect.EvidenceIds).Distinct(StringComparer.Ordinal).Any(),
                "Una afirmación o concepto de síntesis carece de citas del contexto.");
            if (requireAspectSupport)
            {
                var basis = report.Candidates.SingleOrDefault(item => item.CandidateKey == candidate.Key);
                Wire.Require(basis?.AspectSupports is not null,
                    "La salida schema/4 no corresponde a una base tipada persistida.");
                if (report.Generator.SchemaVersion is "abl-code-synthesis-json/5" or "abl-code-synthesis-json/6" or "abl-code-synthesis-json/7" or "abl-code-synthesis-json/8")
                    Wire.Require(candidate.Aspects.All(aspect => aspect.Proposal is null
                        ? aspect.EvidenceIds.Count == 0 : aspect.EvidenceIds.Count > 0),
                        "La salida schema/5 debe conservar null sin soporte o una elección factual con evidencia.");
                foreach (var aspect in candidate.Aspects.Where(aspect => aspect.Proposal is not null))
                {
                    var supports = basis!.AspectSupports!.Where(support => support.Kind == aspect.Kind).ToList();
                    Wire.Require(supports.Count > 0,
                        "Una afirmación schema/4 carece de soporte estructural del mismo aspecto.");
                    if (aspect.Kind == "Condition")
                        Wire.Require(IsAblSynthesisGroundingIdentity(report.Generator)
                            ? supports.Any(support => new HashSet<string>(support.EvidenceIds, StringComparer.Ordinal)
                                .SetEquals(aspect.EvidenceIds))
                            : supports.SelectMany(support => support.GuardLinks).Any(link =>
                                new HashSet<string>([link.GuardEvidenceId, link.ActionEvidenceId], StringComparer.Ordinal)
                                    .SetEquals(aspect.EvidenceIds)),
                            "Una Condition schema/4 no cita el predicate y la sentencia del mismo vínculo de guarda.");
                    else
                        Wire.Require(supports.Any(support => new HashSet<string>(support.EvidenceIds, StringComparer.Ordinal)
                                .SetEquals(aspect.EvidenceIds)),
                            "Las citas de aspecto schema/4 deben pertenecer a un solo fact completo del mismo kind.");
                }
            }
            if (report.Generator.SchemaVersion == "abl-code-synthesis-json/8")
            {
                var transportIdentifiers = new HashSet<string>(StringComparer.Ordinal);
                var orderedCitations = report.Citations.OrderBy(citation => citation.UnitPath, StringComparer.Ordinal)
                    .ThenBy(citation => citation.ByteOffset)
                    .ThenBy(citation => citation.EvidenceId, StringComparer.Ordinal).ToList();
                for (var index = 0; index < orderedCitations.Count; index++)
                    transportIdentifiers.Add("E" + (index + 1).ToString(CultureInfo.InvariantCulture));
                foreach (var basis in report.Candidates)
                {
                    transportIdentifiers.Add(basis.CandidateKey);
                    foreach (var support in basis.AspectSupports ?? [])
                        if (support.SupportId is not null) transportIdentifiers.Add(support.SupportId);
                }
                Wire.Require(!candidate.Aliases.Any(transportIdentifiers.Contains),
                    "Los aliases semánticos schema/8 no pueden reutilizar IDs de transporte del contexto.");
            }
            references += candidate.Aspects.Sum(aspect => (long)aspect.EvidenceIds.Count);
        }
        Wire.Require(references <= report.Limits.MaxEvidenceReferences,
            "La salida supera MaxEvidenceReferences.");
        if (IsAblSynthesisGroundingIdentity(report.Generator))
            Workspace.ValidateAblSynthesisGrounding(report.Generator,
                new AblCodeSynthesisContext(report.ExploreResultId, report.RuleCandidateReportId,
                    report.DataMapId, report.ControlMapId, report.MemberAssignmentMapId, report.SnapshotId,
                    report.ProfileId, report.Generation, report.InputSha256, 0, report.Limits,
                    report.Candidates, report.Citations, report.Warnings, report.Generator, report.ContextComplete), spec);
    }

    private static void ValidateAblCodeSynthesisAspectSupports(WorkspaceState state, AblCodeSynthesisReport report,
        AblCodeSynthesisBasis basis,
        HashSet<string> citationIds, AblCodeSynthesisLimits limits, bool supportChoice)
    {
        Wire.Require(basis.AspectSupports is not null
            && basis.AspectSupports.Count <= limits.MaxEvidenceReferences,
            "La base schema/4 carece de soporte por aspecto o excede el presupuesto.");
        var knownKinds = new HashSet<string>(["Condition", "Effect", "Exception", "Scope", "Validity"], StringComparer.Ordinal);
        var conditionCount = 0; var effectCount = 0; var scopeCount = 0; var validityCount = 0;
        foreach (var support in basis.AspectSupports!)
        {
            Wire.Require(support is not null && knownKinds.Contains(support.Kind)
                && support.EvidenceIds is not null && support.GuardLinks is not null
                && support.EvidenceIds.Count > 0 && support.EvidenceIds.Count <=
                    (IsAblSynthesisGroundingIdentity(report.Generator)
                        && support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN"
                        ? limits.MaxEvidenceReferences : supportChoice ? 3 : 10000)
                && support.EvidenceIds.Distinct(StringComparer.Ordinal).Count() == support.EvidenceIds.Count
                && support.EvidenceIds.All(id => citationIds.Contains(id) && basis.EvidenceIds.Contains(id, StringComparer.Ordinal)),
                "El soporte por aspecto contiene citas ausentes o duplicadas.");
            Wire.Require(supportChoice ? IsAblCodeSynthesisSupportId(support.SupportId) : support.SupportId is null,
                "SupportId solo puede persistirse en soportes schema/5 y con forma válida.");
            switch (support.Kind)
            {
                case "Condition":
                    conditionCount++;
                    var localLexical = support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_TO_STATEMENT";
                    var localChain = support.Source == "CONTROL_LOCAL_LEXICAL_GUARD_CHAIN";
                    var typedIdentity = report.Generator.SystemVersion == "abl-code-synthesis/11"
                        && report.Generator.PromptVersion == "abl-code-synthesis-prompt/11"
                        && report.Generator.SchemaVersion == "abl-code-synthesis-json/8";
                    Wire.Require((support.Source == "CONTROL_GUARD_TO_STATEMENT" && support.State == "Extraido"
                            || localLexical && typedIdentity && support.State == "Desconocido"
                            || localChain && IsAblSynthesisGroundingIdentity(report.Generator)
                                && support.State == "Desconocido")
                        && support.GuardLinks.Count > 0
                        && (!supportChoice || localChain || support.GuardLinks.Count == 1
                            && support.GuardLinks[0] is not null
                            && new HashSet<string>([support.GuardLinks[0].GuardEvidenceId,
                                support.GuardLinks[0].ActionEvidenceId], StringComparer.Ordinal)
                                .SetEquals(support.EvidenceIds)),
                        "El soporte Condition no acredita una asociación estructural de guarda.");
                    if (localLexical || localChain)
                        foreach (var link in support.GuardLinks)
                        {
                            Wire.Require(link is not null && !string.IsNullOrWhiteSpace(link.IfNodeId)
                                && !string.IsNullOrWhiteSpace(link.GuardEvidenceId)
                                && !string.IsNullOrWhiteSpace(link.ActionEvidenceId)
                                && link.Branch is "Then" or "Else", "Relacion lexica local ausente o invalida.");
                            var verified = Workspace.LocalGuardLinksInState(state, report.ControlMapId, basis.UnitPath,
                                link!.ActionEvidenceId, [link.GuardEvidenceId], requireCurrent: false);
                            Wire.Require(verified.Any(item => item.IfNodeId == link.IfNodeId
                                && item.Branch == link.Branch && item.GuardEvidenceId == link.GuardEvidenceId
                                && item.StatementEvidenceId == link.ActionEvidenceId),
                                "La relacion lexica local no reproduce sus extremos y alcance persistidos.");
                        }
                    if (localChain)
                    {
                        var actionIds = support.GuardLinks.Select(link => link.ActionEvidenceId)
                            .Distinct(StringComparer.Ordinal).ToArray();
                        Wire.Require(actionIds.Length == 1
                            && support.GuardLinks.Count <= 128
                              && support.GuardLinks.Select(link => Wire.Encode(link))
                                  .Distinct(StringComparer.Ordinal).Count() == support.GuardLinks.Count
                            && new HashSet<string>(support.GuardLinks.SelectMany(link =>
                                new[] { link.GuardEvidenceId, link.ActionEvidenceId }), StringComparer.Ordinal)
                                .SetEquals(support.EvidenceIds),
                            "La cadena local debe reunir guardas y una sola accion sin omitir ni anadir citas.");
                        var completeLinks = Workspace.LocalGuardLinksInState(state, report.ControlMapId,
                            basis.UnitPath, actionIds[0], requireCurrent: false);
                        var expectedKeys = completeLinks.Select(link => Wire.Encode(new AblCodeSynthesisGuardLink(
                            link.IfNodeId, link.Branch, link.GuardEvidenceId, link.StatementEvidenceId)))
                            .ToHashSet(StringComparer.Ordinal);
                        Wire.Require(expectedKeys.SetEquals(support.GuardLinks.Select(link => Wire.Encode(link))),
                            "La cadena local no conserva todos los vinculos verificables de la accion.");
                        var orderedLinks = support.GuardLinks.OrderBy(link =>
                                state.Evidence[link.GuardEvidenceId].Location.ByteOffset)
                            .ThenBy(link => link.GuardEvidenceId, StringComparer.Ordinal).ToList();
                        Wire.Require(support.GuardLinks.SequenceEqual(orderedLinks),
                            "La cadena de guardas no conserva orden fisico determinista.");
                    }
                    break;
                case "Effect":
                    effectCount++;
                    Wire.Require(support.Source == "TEXTUAL_ACTION" && support.GuardLinks.Count == 0,
                        "El soporte Effect no está limitado a la acción textual.");
                    break;
                default:
                    Wire.Require(support.Source == "EXTRACTED_FACT" && support.State == "Extraido"
                        && support.GuardLinks.Count == 0,
                        "El soporte Exception/Scope/Validity no procede de su fact propio extraído.");
                    if (support.Kind == "Exception" && IsAblSynthesisRoleIdentity(report.Generator))
                        Wire.Require(!support.EvidenceIds.Any(evidenceId =>
                            Workspace.IsAblSynthesisFinallyEvidence(state, report.ControlMapId, evidenceId)),
                            "FINALLY acredita finalizacion, no un soporte de captura o manejo de excepcion.");
                    if (support.Kind == "Scope") scopeCount++;
                    if (support.Kind == "Validity") validityCount++;
                    break;
            }
            var guardKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var link in support.GuardLinks)
                Wire.Require(link is not null && support.Kind == "Condition" && !string.IsNullOrWhiteSpace(link.IfNodeId)
                    && (link.Branch is "Then" or "Else")
                    && support.EvidenceIds.Contains(link.GuardEvidenceId, StringComparer.Ordinal)
                    && support.EvidenceIds.Contains(link.ActionEvidenceId, StringComparer.Ordinal)
                    && guardKeys.Add(Wire.Encode(link)),
                    "El vínculo de guarda no corresponde al soporte Condition.");
        }
        Wire.Require((supportChoice || conditionCount <= 1) && effectCount <= 1 && scopeCount <= 1 && validityCount <= 1,
            "La base tiene soportes duplicados para un aspecto singular.");
    }

    private static void ValidateAblCodeSynthesisGeneratedBy(HypothesisPlan hypothesis,
        HypothesisGeneratedBy generated, AblCodeSynthesisPlan plan, AblCodeSynthesisReport report)
    {
        Wire.Require(generated.Version == (plan.PartitionManifestId is null ? AblCodeSynthesisVersion
                : AblCodeSynthesisPartitionManifest.PartitionGeneratedByVersion) && generated.PlanId == plan.Id
            && generated.ReportId == report.Id && report.State == "Complete" && report.Complete
            && generated.ProtocolId == plan.ProtocolId && generated.VariantKey == plan.VariantKey
            && generated.MemberAssignmentMapId == plan.MemberAssignmentMapId
            && generated.GeneratorFingerprint == Wire.Hash(Wire.Encode(plan.Generator))
            && generated.ReportSha256 == Wire.Hash(Wire.Encode(report))
            && generated.SelectedKeys is not null && generated.SelectedKeys.Count > 0
            && generated.SelectedKeys.Distinct(StringComparer.Ordinal).Count() == generated.SelectedKeys.Count
            && generated.SelectedKeys.SequenceEqual(generated.SelectedKeys.Order(StringComparer.Ordinal))
            && hypothesis.ExploreResultId == plan.ExploreResultId
            && hypothesis.InputSha256 == Wire.Hash(Wire.Encode(hypothesis.Spec)),
            "GeneratedBy no coincide con el reporte/plan de síntesis.");

        ValidatePartitionGeneratedBinding(generated, plan);

        var selected = hypothesis.Spec.Candidates.Select(candidate => candidate.Key)
            .Order(StringComparer.Ordinal).ToList();
        Wire.Require(selected.SequenceEqual(generated.SelectedKeys)
            && report.Spec is not null && selected.All(key => report.Spec.Candidates.Any(candidate => candidate.Key == key)),
            "GeneratedBy no conserva la selección explícita de candidatos del reporte.");
        foreach (var candidate in hypothesis.Spec.Candidates)
        {
            var original = report.Spec!.Candidates.Single(item => item.Key == candidate.Key);
            Wire.Require(Wire.Encode(candidate) == Wire.Encode(original),
                "La hipótesis generada cambió una propuesta del reporte seleccionado.");
        }
    }

    private static void ValidateAblCodeSynthesisGenerator(AblCodeSynthesisGeneratorIdentity generator)
    {
        Wire.Require(generator is not null && !string.IsNullOrWhiteSpace(generator.Provider)
            && !string.IsNullOrWhiteSpace(generator.Model) && !string.IsNullOrWhiteSpace(generator.ModelRevision)
            && !string.IsNullOrWhiteSpace(generator.Precision) && !string.IsNullOrWhiteSpace(generator.Backend)
            && !string.IsNullOrWhiteSpace(generator.SystemVersion) && !string.IsNullOrWhiteSpace(generator.PromptVersion)
            && !string.IsNullOrWhiteSpace(generator.SchemaVersion)
            && IsAblCodeSynthesisSha256(generator.ModelSha256) && IsAblCodeSynthesisSha256(generator.BundleSha256)
            && IsAblCodeSynthesisSha256(generator.PromptSha256) && IsAblCodeSynthesisSha256(generator.SchemaSha256)
            && IsAblCodeSynthesisSha256(generator.ConfigurationSha256)
            && IsAblCodeSynthesisSha256(generator.ModelFingerprint)
            && (generator.RuntimeManifestSha256 is null || IsAblCodeSynthesisSha256(generator.RuntimeManifestSha256))
            && generator.MaxOutputTokens > 0 && generator.MaxPromptUtf8Bytes > 0 && generator.TimeoutSeconds > 0,
            "Identidad de generador de síntesis incompleta o con huellas inválidas.");
    }

    private static bool IsAblCodeSynthesisSha256(string? value) => value is { Length: 64 }
        && value.All(Uri.IsHexDigit);

    private static void ValidateAblCodeSynthesisLocalEvidenceCompleteness(
        AblCodeSynthesisGeneratorIdentity identity, AblCodeSynthesisBasis basis, HashSet<string> citationIds)
    {
        var local = basis.LocalEvidenceCompleteness;
        var scopeContract = identity.SystemVersion == "abl-code-synthesis/14"
            && identity.PromptVersion == "abl-code-synthesis-prompt/14"
            && identity.SchemaVersion == "abl-code-synthesis-json/8"
            || identity.SystemVersion is "abl-code-synthesis/15" or "abl-code-synthesis/16" or AblEvidenceBound.Version
            && identity.PromptVersion == "abl-code-synthesis-prompt/14"
            && identity.SchemaVersion == "abl-code-synthesis-json/8";
        if (!scopeContract)
        {
            Wire.Require(local is null,
                "Un reporte historico no puede adquirir completitud local retrospectiva.");
            return;
        }
        Wire.Require(local is not null && local.Reasons is not null
            && local.Status is "VerifiedComplete" or "Incomplete" or "Unknown"
            && local.Reasons.Count <= 64
            && local.Reasons.All(reason => !string.IsNullOrWhiteSpace(reason) && reason.Length <= 160)
            && local.Reasons.Distinct(StringComparer.Ordinal).Count() == local.Reasons.Count
            && local.Reasons.SequenceEqual(local.Reasons.Order(StringComparer.Ordinal)),
            "La completitud de evidencia local tiene forma, estado o razones invalidos.");
        if (local!.Status == AblCodeSynthesisLocalEvidenceCompleteness.VerifiedCompleteStatus)
            Wire.Require(local.Reasons.Count == 0 && basis.EvidenceIds.Count > 0
                && basis.EvidenceIds.All(citationIds.Contains)
                && basis.AspectSupports is { Count: > 0 }
                && basis.AspectSupports.All(support => support.EvidenceIds.Count > 0
                    && support.EvidenceIds.All(id => basis.EvidenceIds.Contains(id, StringComparer.Ordinal)
                        && citationIds.Contains(id))),
                "La evidencia local verificada necesita citas y soportes integros, no afirmaciones globales.");
        else
            Wire.Require(local.Reasons.Count > 0,
                "La evidencia local incompleta o desconocida requiere razones explicitas.");
    }

    private static bool IsAblSynthesisGroundingIdentity(AblCodeSynthesisGeneratorIdentity identity)
        => (identity.SystemVersion == "abl-code-synthesis/12"
            && identity.PromptVersion == "abl-code-synthesis-prompt/12"
            && identity.SchemaVersion == "abl-code-synthesis-json/8")
            || IsAblSynthesisRoleIdentity(identity);

    private static bool IsAblSynthesisRoleIdentity(AblCodeSynthesisGeneratorIdentity identity)
        => identity.SchemaVersion == "abl-code-synthesis-json/8"
            && ((identity.SystemVersion == "abl-code-synthesis/13"
                    && identity.PromptVersion == "abl-code-synthesis-prompt/13")
                || (identity.SystemVersion == "abl-code-synthesis/14"
                    && identity.PromptVersion == "abl-code-synthesis-prompt/14")
                || (identity.SystemVersion is "abl-code-synthesis/15" or "abl-code-synthesis/16" or AblEvidenceBound.Version
                    && identity.PromptVersion == "abl-code-synthesis-prompt/14"));

    private static bool IsAblCodeSynthesisTextContract(string? value)
        => !string.IsNullOrEmpty(value) && !string.IsNullOrWhiteSpace(value)
            && !value.Any(char.IsControl);

    private static bool IsAblCodeSynthesisSupportId(string? value)
        => value is { Length: >= 2 and <= 6 } && value[0] == 'S'
            && int.TryParse(value.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            && number is >= 1 and <= 10000 && value == "S" + number.ToString(CultureInfo.InvariantCulture);
}
