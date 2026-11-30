using Rag.Core;

namespace Rag.Web;

internal sealed record CodeAblSynthesisPrepareInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedInputSha256, string? RuleCandidateReportId, string? ProtocolId, string? VariantKey,
    string? MemberAssignmentMapId, AblCodeSynthesisLimits? Limits = null)
{
    public string? ExpectedPartitionManifestId { get; init; }
    public string? PartitionId { get; init; }
}

internal sealed record CodeAblSynthesisRunInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedInputSha256);

internal sealed record CodeAblSynthesisHypothesisInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedReportId, List<string>? SelectedKeys, string? Supersedes = null);

internal sealed record CodeAblSynthesisVariant(string VariantKey, string SystemVersion, string PromptSha256,
    string? ModelVersion, bool Compatible, string? Reason);

internal sealed record CodeAblSynthesisProtocol(string ProtocolId, long RegisteredRevision,
    DateTimeOffset CreatedUtc, List<CodeAblSynthesisVariant> Variants);

internal sealed partial class CodeWorkbench
{
    public object ExplorationAblCodeSynthesis(string snapshotId, string exploreResultId,
        string ruleCandidateReportId, long? expectedGeneration, string? memberAssignmentMapId,
        AblCodeSynthesisLimits? limits, CancellationToken cancellation, CodeSourceRevision? configuration,
        bool partitionPreview = false)
    {
        RequireAvailable();
        limits ??= new();
        limits.Validate();
        cancellation.ThrowIfCancellationRequested();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var generationMatches = !expectedGeneration.HasValue || expectedGeneration.Value == selected.Generation;
        var explicitProfile = configuration is not null
            && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null));
        var status = configuration is null
            ? ProfileStatus(selected.Snapshot, selected.Current)
            : ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile, explicitProfile);
        var analysisCurrent = status.AnalysisCurrent == true && generationMatches;
        var generator = _readOnlyAnalysis ? null : _ablCodeSynthesisConfiguration;
        var canReadContext = generator is not null && explicitProfile && selected.Current && analysisCurrent
            && !selected.Snapshot.IsPartial;
        RuleCandidateReport? ruleReport = null;
        AblCodeSynthesisContext? context = null;
        AblCodeSynthesisPartitionManifest? partitionManifest = null;
        var ruleCanPrepare = false;
        string? blockReason = _readOnlyAnalysis ? "El análisis está montado en solo lectura; no se habilita síntesis."
            : !selected.Current ? "La revisión de código es histórica; el contexto queda disponible solo mediante consultas de lectura históricas."
            : !generationMatches ? "La generación solicitada no coincide con la revisión actual."
            : !explicitProfile ? "Confirma el perfil de análisis antes de preparar una síntesis."
            : generator is null ? "Generación deshabilitada: configure un perfil local explícito --code-generator."
            : !analysisCurrent ? "El perfil o la generación ya no coinciden con el inventario actual."
            : selected.Snapshot.IsPartial ? "El inventario es parcial; no se inicia síntesis desde cobertura incompleta."
            : null;

        var canReadPartitionPreview = generator is not null && explicitProfile && selected.Current && analysisCurrent;
        if (canReadContext || (partitionPreview && canReadPartitionPreview))
        {
            var view = ExplorationRuleCandidates(snapshotId, exploreResultId, new RuleCandidateLimits(), cancellation,
                configuration, memberAssignmentMapId);
            ruleReport = view.Report;
            ruleCanPrepare = view.CanPrepare;
            if (partitionPreview)
                partitionManifest = _workspace!.BuildAblCodeSynthesisPartitionManifest(exploreResultId,
                    ruleCandidateReportId, generator!, limits, cancellation, memberAssignmentMapId);
            else
            {
                context = _workspace!.BuildAblCodeSynthesisContext(exploreResultId, ruleCandidateReportId, generator!,
                    limits, cancellation, memberAssignmentMapId);
                Wire.Require(context.SnapshotId == snapshotId && context.Generation == selected.Generation
                    && context.RuleCandidateReportId == ruleReport.Id,
                    "El contexto no quedó ligado a la revisión, reporte o generación exactos.");
            }
        }

        var compatibleProtocols = generator is null ? new List<CodeAblSynthesisProtocol>()
            : _workspace!.EvaluationProtocols().Where(view => view.Current
                    && view.Result.SnapshotId == snapshotId
                    && view.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
                    && view.Result.Generation == selected.Generation)
                .OrderBy(view => view.Result.RegisteredRevision)
                .Select(view => new CodeAblSynthesisProtocol(
                    view.Result.Id,
                    view.Result.RegisteredRevision,
                    view.Result.CreatedUtc,
                    view.Result.Spec.Variants.Select(variant =>
                {
                    var reason = variant.SystemVersion != generator.Identity.SystemVersion ? "system_version_mismatch"
                        : !variant.InstructionsSha256.Equals(generator.Identity.PromptSha256, StringComparison.OrdinalIgnoreCase) ? "prompt_sha256_mismatch"
                        : variant.ModelVersion != generator.Identity.ModelFingerprint ? "model_fingerprint_mismatch"
                        : null;
                    return new CodeAblSynthesisVariant(variant.Key, variant.SystemVersion, variant.InstructionsSha256,
                        variant.ModelVersion, reason is null, reason);
                }).ToList())).ToList();

        var plans = _workspace!.AblCodeSynthesisPlans(all: true)
            .Where(view => view.Result.ExploreResultId == exploreResultId
                && view.Result.RuleCandidateReportId == ruleCandidateReportId
                && view.Result.SnapshotId == snapshotId
                && view.Result.MemberAssignmentMapId == memberAssignmentMapId)
            .OrderByDescending(view => view.Result.CreatedUtc).ThenBy(view => view.Result.Id, StringComparer.Ordinal)
            .Take(50).Select(view => new
            {
                plan = view.Result,
                current = view.Current,
                reports = _workspace.AblCodeSynthesisReports(view.Result.Id, all: true)
                    .Select(report => new { report = report.Result, current = report.Current }).ToList()
            }).ToList();

        var canPrepare = generator is not null && context is not null && context.Complete
            && context.Citations.Count > 0 && ruleCanPrepare && !selected.Snapshot.IsPartial
            && selected.Current && analysisCurrent && !_readOnlyAnalysis
            && compatibleProtocols.Any(protocol => protocol.Variants.Any(variant => variant.Compatible));
        var canPreparePartition = generator is not null && partitionManifest is not null
            && partitionManifest.Candidates.Any(candidate => candidate.Status == AblCodeSynthesisPartitionManifest.ReadyStatus)
            && selected.Current && analysisCurrent && !selected.Snapshot.IsPartial && !_readOnlyAnalysis
            && compatibleProtocols.Any(protocol => protocol.Variants.Any(variant => variant.Compatible));
        if (blockReason is null && generator is not null && context is not null && context.Citations.Count == 0)
            blockReason = "No hay citas físicas verificadas suficientes para una síntesis.";
        else if (blockReason is null && context is { Complete: false })
            blockReason = "El contexto tiene omisiones o el reporte de candidatos es parcial; no se generará desde cobertura incompleta.";
        else if (blockReason is null && generator is not null && !compatibleProtocols.Any(protocol => protocol.Variants.Any(variant => variant.Compatible)))
            blockReason = "No hay protocolo/variante preregistrados vigentes compatibles con el fingerprint local de prompt, sistema y modelo.";
        else if (blockReason is null && ruleCanPrepare is false)
            blockReason = "El reporte determinista no está completo o no es elegible para preparar una hipótesis.";

        return new
        {
            snapshotId,
            profileId = selected.Snapshot.Profile.Fingerprint,
            generation = selected.Generation,
            current = selected.Current,
            analysisCurrent,
            readOnly = _readOnlyAnalysis,
            enabled = generator is not null,
            canPrepare,
            canRun = canPrepare,
            blockReason,
            generator = generator is null
                ? new { enabled = false, identity = (AblCodeSynthesisGeneratorIdentity?)null, reason = blockReason }
                : new { enabled = true, identity = (AblCodeSynthesisGeneratorIdentity?)generator.Identity, reason = (string?)null },
            context,
            partitionPreview,
            partitionManifest,
            canPreparePartition,
            canRunPartition = canPreparePartition,
            ruleCandidate = ruleReport is null ? null : new { id = ruleReport.Id, complete = ruleReport.Complete },
            compatibleProtocols,
            plans
        };
    }

    public AblCodeSynthesisPlan PrepareExplorationAblCodeSynthesis(string snapshotId, string exploreResultId,
        CodeAblSynthesisPrepareInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var generator = RequireSynthesisConfiguration(snapshotId, input.ExpectedGeneration, input.ExpectedSnapshotId, configuration);
        Wire.Require(!_readOnlyAnalysis && input.ExpectedSnapshotId == snapshotId
            && input.ExpectedGeneration.HasValue && input.ExpectedInputSha256 is { Length: 64 }
            && input.RuleCandidateReportId is { Length: > 0 and <= 256 }
            && input.ProtocolId is { Length: > 0 and <= 256 }
            && input.VariantKey is { Length: > 0 and <= 128 },
            "La preparación requiere un contexto, reporte, protocolo y variante exactos de la revisión actual.");
        cancellation.ThrowIfCancellationRequested();
        var limits = input.Limits ?? new AblCodeSynthesisLimits();
        limits.Validate();
        var hasPartitionRequest = input.ExpectedPartitionManifestId is not null || input.PartitionId is not null;
        if (hasPartitionRequest)
        {
            Wire.Require(input.ExpectedPartitionManifestId is { Length: > 0 and <= 256 }
                && input.PartitionId is { Length: > 0 and <= 256 },
                "La selección de partición está incompleta; no se usa el flujo monolítico como fallback.");
            var manifest = _workspace!.BuildAblCodeSynthesisPartitionManifest(exploreResultId,
                input.RuleCandidateReportId!, generator, limits, cancellation, input.MemberAssignmentMapId);
            Wire.Require(string.Equals(manifest.Id, input.ExpectedPartitionManifestId, StringComparison.Ordinal),
                "El manifiesto de particiones cambió; actualice la vista antes de preparar.");
            return _workspace.PrepareAblCodeSynthesisPartition(manifest, input.PartitionId!, input.ProtocolId!,
                input.VariantKey!, generator, limits, input.ExpectedInputSha256);
        }
        return _workspace!.PrepareAblCodeSynthesis(exploreResultId, input.RuleCandidateReportId!, input.ProtocolId!,
            input.VariantKey!, generator, limits, input.MemberAssignmentMapId, input.ExpectedInputSha256);
    }

    public async Task<AblCodeSynthesisRunReport> RunExplorationAblCodeSynthesis(string snapshotId, string planId,
        CodeAblSynthesisRunInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var generatorConfiguration = RequireSynthesisConfiguration(snapshotId, input.ExpectedGeneration, input.ExpectedSnapshotId, configuration);
        Wire.Require(!_readOnlyAnalysis && input.ExpectedSnapshotId == snapshotId
            && input.ExpectedGeneration.HasValue && input.ExpectedInputSha256 is { Length: 64 },
            "La generación requiere una revisión y huella de entrada exactas.");
        var selected = Inspect(snapshotId);
        var view = _workspace!.AblCodeSynthesisPlanView(planId);
        var plan = view.Result;
        Wire.Require(view.Current && plan.SnapshotId == snapshotId && plan.Generation == selected.Generation
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint
            && plan.InputSha256.Equals(input.ExpectedInputSha256, StringComparison.OrdinalIgnoreCase),
            "El plan no está vigente en esta revisión/perfil/generación o cambió su contexto.");
        var generator = generatorConfiguration.Create();
        using (generator)
            return await _workspace.RunAblCodeSynthesisAsync(planId, generator, cancellation: cancellation)
                .ConfigureAwait(false);
    }

    public object ExplorationAblCodeSynthesisPlan(string snapshotId, string planId, long? generation, bool historical)
    {
        RequireAvailable();
        var view = _workspace!.AblCodeSynthesisPlanView(planId, historical);
        Wire.Require(view.Result.SnapshotId == snapshotId && (!generation.HasValue || generation == view.Result.Generation),
            "El plan no pertenece a la revisión/generación solicitadas.");
        return new
        {
            plan = view.Result,
            current = view.Current,
            reports = _workspace.AblCodeSynthesisReports(planId, all: true)
                .Select(report => new { report = report.Result, current = report.Current }).ToList()
        };
    }

    public object ExplorationAblCodeSynthesisReport(string snapshotId, string reportId, long? generation, bool historical)
    {
        RequireAvailable();
        var view = _workspace!.AblCodeSynthesisReportView(reportId, historical);
        Wire.Require(view.Result.SnapshotId == snapshotId && (!generation.HasValue || generation == view.Result.Generation),
            "El reporte no pertenece a la revisión/generación solicitadas.");
        return new { report = view.Result, current = view.Current };
    }

    public HypothesisPlan PrepareExplorationGeneratedHypothesis(string snapshotId, string reportId,
        CodeAblSynthesisHypothesisInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var generator = RequireSynthesisConfiguration(snapshotId, input.ExpectedGeneration, input.ExpectedSnapshotId, configuration);
        Wire.Require(!_readOnlyAnalysis && input.ExpectedSnapshotId == snapshotId
            && input.ExpectedGeneration.HasValue && input.ExpectedReportId == reportId
            && input.SelectedKeys is { Count: >= 1 and <= 100 }
            && input.SelectedKeys.Distinct(StringComparer.Ordinal).Count() == input.SelectedKeys.Count,
            "La preparación requiere una selección explícita del reporte exacto.");
        cancellation.ThrowIfCancellationRequested();
        var reportView = _workspace!.AblCodeSynthesisReportView(reportId);
        Wire.Require(reportView.Current && reportView.Result.SnapshotId == snapshotId
            && reportView.Result.Generation == input.ExpectedGeneration,
            "El reporte está obsoleto o no pertenece a la activación actual.");
        var planView = _workspace.AblCodeSynthesisPlanView(reportView.Result.PlanId);
        Wire.Require(planView.Current && planView.Result.Generator == generator.Identity,
            "El plan generador no coincide con el perfil local vigente.");
        return _workspace.PrepareGeneratedHypothesis(reportId, input.SelectedKeys, input.ExpectedReportId, input.Supersedes);
    }

    private AblCodeSynthesisConfiguration RequireSynthesisConfiguration(string snapshotId, long? generation,
        string? expectedSnapshotId, CodeSourceRevision? configuration)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis && _ablCodeSynthesisConfiguration is not null,
            "La síntesis está deshabilitada o el análisis está montado en solo lectura.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)),
            "Confirma el perfil de análisis antes de preparar, generar o seleccionar hipótesis.");
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(expectedSnapshotId == snapshotId && selected.Current
            && (!generation.HasValue || generation.Value == selected.Generation),
            "La revisión/generación cambió; consulta el contexto actual antes de continuar.");
        RequireConfiguredProfile(snapshotId, configuration!);
        var profile = ProfileStatus(selected.Snapshot, selected.Current, configuration!.Profile, true);
        Wire.Require(profile.AnalysisCurrent == true,
            "El perfil o la generación de análisis ya no coincide con la revisión actual.");
        return _ablCodeSynthesisConfiguration;
    }
}
