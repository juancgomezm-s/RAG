using Rag.Core;

namespace Rag.Web;

internal sealed record CodeRuleCandidatePrepareInput(string? ReportId, List<string>? SelectedKeys,
    RuleCandidateLimits? Limits = null, string? MemberAssignmentMapId = null);

internal sealed record CodeMemberAssignmentPrepareInput(string? ControlMapId,
    AblMemberAssignmentLimits? Limits = null);

internal sealed record CodeMemberAssignmentRunInput(string? ControlMapId, int? MaxTasks = null,
    string? Owner = null, int? LeaseSeconds = null, AblMemberAssignmentLimits? Limits = null);

internal sealed record CodeRuleCandidateReportView(RuleCandidateReport Report, bool CanPrepare, string? BlockReason,
    IReadOnlyList<string>? FinallyEvidenceIds = null);

internal sealed partial class CodeWorkbench
{
    public CodeRuleCandidateReportView ExplorationRuleCandidates(string snapshotId, string resultId,
        RuleCandidateLimits limits, CancellationToken cancellation, CodeSourceRevision? configuration,
        string? memberAssignmentMapId = null)
    {
        RequireAvailable();
        limits.Validate();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current, "El expediente no pertenece a la revisión actual de esta fuente.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)),
            "Confirma el perfil de análisis antes de consultar candidatos de regla.");
        RequireConfiguredProfile(snapshotId, configuration!);
        var profile = ProfileStatus(selected.Snapshot, selected.Current, configuration!.Profile, true);
        Wire.Require(profile.AnalysisCurrent == true,
            "El perfil o la generación del análisis cambió; actualiza el expediente.");

        var plans = _workspace!.ExplorePlans().Where(plan => plan.SnapshotId == snapshotId
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint && plan.Generation == selected.Generation)
            .Select(plan => plan.Id).ToHashSet(StringComparer.Ordinal);
        var result = _workspace.ExploreResults().SingleOrDefault(item => item.Current
            && item.Result.Id == resultId && plans.Contains(item.Result.PlanId));
        Wire.Require(result is not null, "El recorrido no pertenece al expediente actual o está obsoleto.");

        if (memberAssignmentMapId is not null)
            RequireCurrentMemberAssignmentMap(snapshotId, selected.Snapshot.Profile.Fingerprint, selected.Generation,
                memberAssignmentMapId);
        var report = _workspace.SuggestRuleCandidates(resultId, limits, cancellation, memberAssignmentMapId);
        var blockReason = _readOnlyAnalysis ? "La copia de análisis está en solo lectura."
            : selected.Snapshot.IsPartial ? "El inventario es parcial. No se preparará una hipótesis desde una cobertura incompleta."
            : !result!.Result.Analysis.Complete ? "El recorrido está parcial. No se preparará una hipótesis."
            : !report.Complete ? "El reporte de candidatos está parcial; actualízalo antes de preparar."
            : null;
        // Typed FINALLY roles are a display projection; the report and its CAS identity stay unchanged.
        return new(report, blockReason is null, blockReason, _workspace.RuleCandidateFinallyEvidenceIds(report));
    }

    public object ExportExplorationRuleCandidates(string snapshotId, string resultId, string? expectedReportId,
        RuleCandidateLimits limits, CancellationToken cancellation, CodeSourceRevision? configuration,
        string? memberAssignmentMapId = null)
    {
        Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId) && expectedReportId.Length <= 256,
            "La exportación requiere el ID exacto del reporte mostrado.");
        // Reuse the read path: current profile/revision/map checks and bounded physical citation reads.
        // Never export a different regenerated report under the identity the reviewer selected.
        var view = ExplorationRuleCandidates(snapshotId, resultId, limits, cancellation, configuration, memberAssignmentMapId);
        Wire.Require(view.Report.Id == expectedReportId,
            "El reporte cambió; vuelve a consultarlo antes de exportar. No se sustituye el expediente.");
        cancellation.ThrowIfCancellationRequested();
        return new
        {
            Format = "abl-structural-evidence-package/1",
            Interpretation = "StructuralExtractionNotValidatedRule",
            GeneratedByModel = false,
            SemanticValidation = false,
            RuntimeExecutionVerified = false,
            ReadComplete = view.Report.Complete,
            Notice = "Lectura estructural con citas y límites conservados. No es una regla de negocio validada ni evidencia de ejecución.",
            Report = view.Report,
            view.FinallyEvidenceIds
        };
    }

    public HypothesisPlan PrepareExplorationRuleCandidates(string snapshotId, string resultId,
        CodeRuleCandidatePrepareInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis, "La copia de análisis está en solo lectura.");
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && !selected.Snapshot.IsPartial,
            "Solo se puede preparar desde una revisión actual con inventario completo.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)),
            "Confirma el perfil de análisis antes de preparar una hipótesis.");
        RequireConfiguredProfile(snapshotId, configuration!);
        var profile = ProfileStatus(selected.Snapshot, selected.Current, configuration!.Profile, true);
        Wire.Require(profile.AnalysisCurrent == true,
            "El perfil o la generación del análisis cambió; vuelve a consultar candidatos.");

        if (input.MemberAssignmentMapId is not null)
            RequireCurrentMemberAssignmentMap(snapshotId, selected.Snapshot.Profile.Fingerprint, selected.Generation,
                input.MemberAssignmentMapId);

        Wire.Require(!string.IsNullOrWhiteSpace(input.ReportId) && input.ReportId.Length <= 256,
            "La preparación requiere el ID del reporte exacto mostrado.");
        Wire.Require(input.SelectedKeys is { Count: >= 1 and <= 100 }
            && input.SelectedKeys.All(key => !string.IsNullOrWhiteSpace(key) && key.Length <= 256)
            && input.SelectedKeys.Distinct(StringComparer.Ordinal).Count() == input.SelectedKeys.Count,
            "Selecciona entre 1 y 100 claves existentes, distintas y no vacías.");
        var limits = input.Limits ?? new RuleCandidateLimits();
        limits.Validate();

        var plans = _workspace!.ExplorePlans().Where(plan => plan.SnapshotId == snapshotId
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint && plan.Generation == selected.Generation)
            .Select(plan => plan.Id).ToHashSet(StringComparer.Ordinal);
        var result = _workspace.ExploreResults().SingleOrDefault(item => item.Current
            && item.Result.Id == resultId && item.Result.Analysis.Complete && plans.Contains(item.Result.PlanId));
        Wire.Require(result is not null, "El recorrido no pertenece al expediente actual o está obsoleto/parcial.");

        // Core recalcula y compara el reporte bajo su CAS de escritura antes de crear o reutilizar el plan.
        return _workspace.PrepareRuleCandidateHypothesis(resultId, input.SelectedKeys, limits,
            expectedReportId: input.ReportId, cancellation: cancellation,
            memberAssignmentMapId: input.MemberAssignmentMapId);
    }

    public object ExplorationMemberAssignmentCatalog(string snapshotId, CodeSourceRevision? configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var explicitlyConfigured = configuration is not null
            && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null));
        var currentProfile = false;
        if (explicitlyConfigured)
        {
            RequireConfiguredProfile(snapshotId, configuration!);
            currentProfile = ProfileStatus(selected.Snapshot, selected.Current, configuration!.Profile, true).AnalysisCurrent == true;
        }
        var canPrepare = !_readOnlyAnalysis && selected.Current && !selected.Snapshot.IsPartial
            && explicitlyConfigured && currentProfile;
        var reason = canPrepare ? null : _readOnlyAnalysis ? "La copia de análisis está en solo lectura."
            : !selected.Current ? "La revisión no es la actual de esta fuente."
            : selected.Snapshot.IsPartial ? "El inventario es parcial; no se preparará una extracción desde cobertura incompleta."
            : !explicitlyConfigured ? "Confirma un perfil de análisis explícito antes de preparar o ejecutar extracción."
            : "El perfil o generación no coincide con la revisión actual.";
        var controlMaps = _workspace!.ControlMaps().Where(item => item.Current
                && item.Result.SnapshotId == snapshotId
                && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
                && item.Result.Generation == selected.Generation)
            .Select(item => new { item.Result.Id, item.Result.AdapterVersion, item.Result.Generation,
                item.Result.SnapshotId, item.Result.ProfileId, nodes = item.Result.Nodes.Count,
                edges = item.Result.Edges.Count }).ToList();
        var memberMaps = _workspace.MemberAssignmentMaps().Where(item => item.Current
                && item.Result.SnapshotId == snapshotId
                && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
                && item.Result.Generation == selected.Generation)
            .Select(item => new { item.Result.Id, item.Result.ControlMapId, item.Result.AdapterVersion,
                item.Result.Generation, item.Result.SnapshotId, item.Result.ProfileId,
                assignments = item.Result.Assignments.Count, skipped = item.Result.Skipped.Count,
                diagnostics = item.Result.Diagnostics.Count }).ToList();
        return new
        {
            snapshotId,
            profileId = selected.Snapshot.Profile.Fingerprint,
            selected.Generation,
            current = selected.Current,
            complete = !selected.Snapshot.IsPartial,
            readOnly = _readOnlyAnalysis,
            analysisCurrent = currentProfile,
            canPrepare,
            canRun = canPrepare,
            blockReason = reason,
            controlMaps,
            memberAssignmentMaps = memberMaps,
            limits = new AblMemberAssignmentLimits()
        };
    }

    public AblMemberAssignmentPlan PrepareExplorationMemberAssignments(string snapshotId,
        CodeMemberAssignmentPrepareInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var selected = RequireMemberAssignmentExtraction(snapshotId, input.ControlMapId, configuration);
        var limits = input.Limits ?? new AblMemberAssignmentLimits();
        limits.Validate();
        return _workspace!.PrepareMemberAssignments(SourceId, input.ControlMapId!, limits,
            snapshotId, selected.Generation);
    }

    public AblMemberAssignmentRunReport RunExplorationMemberAssignments(string snapshotId,
        CodeMemberAssignmentRunInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var selected = RequireMemberAssignmentExtraction(snapshotId, input.ControlMapId, configuration);
        var limits = input.Limits ?? new AblMemberAssignmentLimits();
        limits.Validate();
        return _workspace!.RunMemberAssignments(SourceId, input.ControlMapId!, input.MaxTasks ?? 100, limits,
            input.Owner ?? "member-assignment-web", input.LeaseSeconds ?? 300, cancellation,
            snapshotId, selected.Generation);
    }

    private AblSnapshotView RequireMemberAssignmentExtraction(string snapshotId, string? controlMapId,
        CodeSourceRevision? configuration)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis, "La copia de análisis está en solo lectura.");
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && !selected.Snapshot.IsPartial,
            "La extracción requiere una revisión actual con inventario completo.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)),
            "Confirma el perfil de análisis antes de extraer asignaciones a miembros.");
        RequireConfiguredProfile(snapshotId, configuration!);
        var profile = ProfileStatus(selected.Snapshot, selected.Current, configuration!.Profile, true);
        Wire.Require(profile.AnalysisCurrent == true,
            "El perfil o la generación del análisis cambió; actualiza la revisión.");
        Wire.Require(!string.IsNullOrWhiteSpace(controlMapId) && controlMapId.Length <= 256,
            "Selecciona un mapa de control explícito de la revisión actual.");
        var currentControlMap = _workspace!.ControlMaps().Any(item => item.Current
            && item.Result.Id == controlMapId
            && item.Result.SnapshotId == snapshotId
            && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
            && item.Result.Generation == selected.Generation);
        Wire.Require(currentControlMap, "El mapa de control no pertenece a la revisión/perfil/generación actuales.");
        return selected;
    }

    private void RequireCurrentMemberAssignmentMap(string snapshotId, string profileId, long generation,
        string memberAssignmentMapId)
    {
        Wire.Require(memberAssignmentMapId.Length is > 0 and <= 256, "Indica el mapa explícito de asignaciones a miembros.");
        var current = _workspace!.MemberAssignmentMaps().Any(item => item.Current
            && item.Result.Id == memberAssignmentMapId
            && item.Result.SnapshotId == snapshotId
            && item.Result.ProfileId == profileId
            && item.Result.Generation == generation);
        Wire.Require(current, "El mapa de asignaciones no pertenece a la revisión/perfil/generación actuales.");
    }
}
