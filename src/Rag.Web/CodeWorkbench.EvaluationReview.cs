using Rag.Core;

namespace Rag.Web;

internal sealed record CodeEvaluationPreparePlanInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedOutputSha256, EvaluationSpec? Spec);
internal sealed record CodeEvaluationRunPlanInput(string? ExpectedSnapshotId, long? ExpectedGeneration,
    string? ExpectedOutputSha256, EvaluationLimits? Budget);
internal sealed record CodeEvaluationPlanSummary(string Id, string RunId, string InputSha256,
    string TaskId, string ReviewerDeclaration, int JudgmentCount, string TaskState);

internal sealed partial class CodeWorkbench
{
    private const int EvaluationReviewClaimTake = 20;
    private const int EvaluationReviewPlanTake = 10;
    private const int EvaluationReviewResultTake = 10;
    private const int EvaluationReviewMaxJudgments = 500;
    private const int EvaluationReviewMaxBodyBytes = 256 * 1024;

    public object ExplorationEvaluationRunClaims(string snapshotId, string protocolId, string runId,
        long? expectedGeneration, int? claimOffset, int? claimTake, int? planOffset, int? planTake,
        bool historical, CodeSourceRevision? configuration, string? dimension = null, string? claimState = null)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        var currentSnapshot = selected.Current && generation == selected.Generation;
        Wire.Require(currentSnapshot || historical, "La consulta hist\u00f3rica requiere historical=true.");
        var analysisCurrent = EvaluationProfileCurrent(selected, configuration);
        var protocolView = _workspace!.EvaluationProtocols(all: true)
            .SingleOrDefault(row => row.Result.Id == protocolId);
        Wire.Require(protocolView is not null && protocolView.Result.SnapshotId == snapshotId
            && protocolView.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
            && protocolView.Result.Generation == generation,
            "El protocolo no pertenece a la fuente, snapshot, perfil y generaci\u00f3n seleccionados.");
        var runView = _workspace.EvaluationRunView(runId, historical);
        var run = runView.Result;
        Wire.Require(run.ProtocolId == protocolId, "La ejecuci\u00f3n no pertenece al protocolo seleccionado.");
        var currentScope = currentSnapshot && runView.Current && protocolView.Current;
        Wire.Require(currentScope || historical, "La consulta de una ejecuci\u00f3n obsoleta requiere historical=true.");

        var dimensions = new[] { "Rule", "Condition", "Effect", "Exception", "Scope", "Validity", "Evidence" };
        Wire.Require(dimension is null || dimensions.Contains(dimension, StringComparer.Ordinal),
            "La dimensión del filtro no es válida.");
        Wire.Require(claimState is null or "Known" or "Unknown", "El estado del filtro no es válido.");
        var claimStart = EvaluationPageOffset(claimOffset);
        var claimSize = CheckedPageSize(claimTake, EvaluationReviewClaimTake, 1, EvaluationReviewClaimTake);
        var planStart = EvaluationPageOffset(planOffset);
        var planSize = CheckedPageSize(planTake, EvaluationReviewPlanTake, 1, EvaluationReviewPlanTake);
        var allClaims = run.Claims.OrderBy(claim => claim.Dimension, StringComparer.Ordinal)
            .ThenBy(claim => claim.CandidateKey, StringComparer.Ordinal).ThenBy(claim => claim.Id, StringComparer.Ordinal).ToList();
        var filteredClaims = allClaims.Where(claim => (dimension is null || claim.Dimension == dimension)
            && (claimState is null || claim.Unknown == (claimState == "Unknown"))).ToList();
        var packages = run.PackageId is null ? new List<HypothesisPackage>() : _workspace.HypothesisPackages(all: true)
            .Where(row => row.Result.Id == run.PackageId).Select(row => row.Result).ToList();
        var package = packages.SingleOrDefault();
        if (run.Outcome == "Frozen")
        {
            Wire.Require(package is not null && Wire.Hash(Wire.Encode(package)) == run.OutputSha256,
                "El paquete congelado no coincide con su SHA registrado.");
        }
        var claimItems = filteredClaims.Skip(claimStart).Take(claimSize).Select(claim =>
        {
            var candidate = package?.Model.Candidates.SingleOrDefault(item => item.Key == claim.CandidateKey);
            Wire.Require(candidate is not null, "La afirmaci\u00f3n no coincide con el paquete congelado.");
            var field = claim.FieldKey is null ? null : candidate?.Fields.SingleOrDefault(item => item.Key == claim.FieldKey);
            Wire.Require(claim.FieldKey is null || field is not null, "El campo de la afirmaci\u00f3n no coincide con el paquete congelado.");
            var evidencePage = claim.EvidenceIds.Take(100).ToList();
            return (object)new
            {
                claimId = claim.Id,
                claim.CandidateKey,
                claim.Dimension,
                claim.FieldKey,
                claim.Unknown,
                evidenceIds = evidencePage,
                evidenceTotal = claim.EvidenceIds.Count,
                evidencePartial = claim.EvidenceIds.Count > evidencePage.Count,
                concept = candidate?.Concept,
                summary = candidate?.Summary,
                proposal = field?.Proposal
            };
        }).ToList();
        var allPlans = _workspace.EvaluationPlans(runId, all: true)
            .Where(row => historical || row.Current).OrderBy(row => row.Result.InputSha256, StringComparer.Ordinal)
            .ThenBy(row => row.Result.Id, StringComparer.Ordinal).ToList();
        var planPage = Page(allPlans.Select(row => SummarizeEvaluationPlan(row.Result)).ToList(), planStart, planSize);
        var claimsPage = new CodeEvaluationPage<object>(claimItems, filteredClaims.Count, claimStart, claimSize,
            claimStart + claimItems.Count < filteredClaims.Count);
        return new
        {
            snapshotId,
            profileId = selected.Snapshot.Profile.Fingerprint,
            generation,
            protocolId,
            run = Summarize(run),
            current = currentScope,
            historical = !currentScope,
            historyScope = "LatestActivationOnly",
            readOnly = _readOnlyAnalysis || !currentScope,
            analysisCurrent,
            claims = claimsPage,
            claimFilter = new { dimension, state = claimState },
            claimInventory = new
            {
                total = allClaims.Count,
                known = allClaims.Count(claim => !claim.Unknown),
                unknown = allClaims.Count(claim => claim.Unknown),
                dimensions = dimensions.Select(kind => new
                {
                    dimension = kind,
                    total = allClaims.Count(claim => claim.Dimension == kind),
                    unknown = allClaims.Count(claim => claim.Dimension == kind && claim.Unknown)
                }).ToList()
            },
            plans = planPage,
            warnings = (selected.Snapshot.IsPartial ? new[] { "PARTIAL_INVENTORY_DOES_NOT_ESTABLISH_COVERAGE" } : Array.Empty<string>())
                .Concat(new[] { "HISTORY_EXPOSES_LATEST_ACTIVATION_ONLY" })
                .Concat(allClaims.Any(claim => claim.EvidenceIds.Count > 100) ? new[] { "CLAIM_EVIDENCE_LISTS_PAGED_AT_100" } : Array.Empty<string>())
                .Concat(new[] { "DECLARED_REVIEWER_NOT_AUTHENTICATED", "REFERENCE_INDEPENDENCE_NOT_ATTESTED_BY_SYSTEM", "TECHNICAL_MEASUREMENT_ONLY_NOT_F2_ACCEPTANCE" })
                .ToArray()
        };
    }

    public object ExplorationEvaluationPlan(string snapshotId, string protocolId, string runId, string planId,
        long? expectedGeneration, int? resultOffset, int? resultTake, bool historical, CodeSourceRevision? configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var generation = RequireEvaluationGeneration(selected, expectedGeneration);
        var currentSnapshot = selected.Current && generation == selected.Generation;
        Wire.Require(currentSnapshot || historical, "La consulta hist\u00f3rica requiere historical=true.");
        var analysisCurrent = EvaluationProfileCurrent(selected, configuration);
        var protocolView = _workspace!.EvaluationProtocols(all: true).SingleOrDefault(row => row.Result.Id == protocolId);
        Wire.Require(protocolView is not null && protocolView.Result.SnapshotId == snapshotId
            && protocolView.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
            && protocolView.Result.Generation == generation,
            "El protocolo no pertenece a la fuente, snapshot, perfil y generaci\u00f3n seleccionados.");
        var runView = _workspace.EvaluationRunView(runId, historical);
        Wire.Require(runView.Result.ProtocolId == protocolId, "La ejecuci\u00f3n no pertenece al protocolo seleccionado.");
        var planView = _workspace.EvaluationPlanView(planId, historical);
        var plan = planView.Result;
        Wire.Require(plan.RunId == runId, "El plan no pertenece a la ejecuci\u00f3n seleccionada.");
        Wire.Require(plan.Spec.Judgments.Count <= EvaluationReviewMaxJudgments,
            "Este plan contiene m\u00e1s de 500 dict\u00e1menes y no se cargar\u00e1 completo por Web; cons\u00faltalo en CLI o prepara un plan dentro del l\u00edmite Web.");
        var currentScope = currentSnapshot && runView.Current && planView.Current && protocolView.Current;
        Wire.Require(currentScope || historical, "La consulta de un plan obsoleto requiere historical=true.");
        Wire.Require(Wire.Hash(Wire.Encode(plan.Spec)) == plan.InputSha256,
            "La huella del plan no coincide con su especificaci\u00f3n guardada.");
        var package = runView.Result.PackageId is null ? null : _workspace.HypothesisPackages(all: true)
            .SingleOrDefault(row => row.Result.Id == runView.Result.PackageId)?.Result;
        var packageTask = package is null ? null : _workspace.Tasks().SingleOrDefault(row => row.Task.Id == package.TaskId)?.Task;
        var planTask = _workspace!.Tasks().SingleOrDefault(row => row.Task.Id == plan.TaskId);
        Wire.Require(package is not null && package.Id == runView.Result.PackageId
            && Wire.Hash(Wire.Encode(package)) == runView.Result.OutputSha256
            && packageTask is not null && packageTask.SnapshotId == snapshotId
            && packageTask.ProfileId == selected.Snapshot.Profile.Fingerprint && packageTask.Generation == generation
            && planTask is not null && EvaluationPlanTaskMatches(planTask.Task, plan, package,
                snapshotId, selected.Snapshot.Profile.Fingerprint, generation),
            "El plan de medici\u00f3n no comparte el alcance de la tarea y paquete seleccionados.");
        var resultRows = _workspace.EvaluationResults(runId, all: true)
            .Where(row => row.Result.PlanId == planId && (historical || row.Current))
            .OrderBy(row => row.Result.CreatedUtc).ThenBy(row => row.Result.Id, StringComparer.Ordinal).ToList();
        var start = EvaluationPageOffset(resultOffset);
        var size = CheckedPageSize(resultTake, EvaluationReviewResultTake, 1, EvaluationReviewResultTake);
        var summary = SummarizeEvaluationPlan(plan);
        return new
        {
            snapshotId,
            profileId = selected.Snapshot.Profile.Fingerprint,
            generation,
            protocolId,
            run = Summarize(runView.Result),
            current = currentScope,
            historical = !currentScope,
            historyScope = "LatestActivationOnly",
            readOnly = _readOnlyAnalysis || !currentScope,
            analysisCurrent,
            plan = new
            {
                summary.Id,
                summary.RunId,
                summary.InputSha256,
                summary.TaskId,
                spec = plan.Spec,
                summary.ReviewerDeclaration,
                summary.JudgmentCount,
                summary.TaskState
            },
            results = Page(resultRows, start, size),
            scopeStatement = "Dict\u00e1menes declarados sobre una salida congelada; no autentica identidad, independencia, referencia ni aceptaci\u00f3n F2."
        };
    }

    public object PrepareExplorationEvaluationPlan(string snapshotId, string protocolId, string runId,
        CodeEvaluationPreparePlanInput input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        RequireWritableEvaluationRun(snapshotId, protocolId, runId, input.ExpectedGeneration!.Value,
            input.ExpectedOutputSha256, configuration);
        Wire.Require(input.Spec is not null && input.Spec.Judgments is { Count: <= EvaluationReviewMaxJudgments },
            "El plan debe incluir como m\u00e1ximo 500 dict\u00e1menes.");
        var plan = _workspace!.PrepareEvaluation(runId, input.Spec!);
        return new { plan = SummarizeEvaluationPlan(plan), scopeStatement = EvaluationScopeStatement };
    }

    public object RunExplorationEvaluationPlan(string snapshotId, string protocolId, string runId, string planId,
        CodeEvaluationRunPlanInput input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        var scope = RequireWritableEvaluationRun(snapshotId, protocolId, runId, input.ExpectedGeneration!.Value,
            input.ExpectedOutputSha256, configuration);
        var planView = _workspace!.EvaluationPlanView(planId);
        Wire.Require(planView.Result.RunId == runId, "El plan no pertenece a la ejecuci\u00f3n seleccionada.");
        var planTask = _workspace!.Tasks().SingleOrDefault(row => row.Task.Id == planView.Result.TaskId);
        Wire.Require(Wire.Hash(Wire.Encode(planView.Result.Spec)) == planView.Result.InputSha256
            && planTask is not null && EvaluationPlanTaskMatches(planTask.Task, planView.Result, scope.Package,
                snapshotId, Inspect(snapshotId).Snapshot.Profile.Fingerprint, input.ExpectedGeneration.Value),
            "El plan no corresponde a la especificaci\u00f3n y paquete congelado seleccionados.");
        Wire.Require(input.Budget is not null, "Incluye el presupuesto expl\u00edcito de medici\u00f3n.");
        var budget = input.Budget!;
        budget.Validate();
        Wire.Require(budget.MaxClaims <= 20000 && budget.MaxJudgments <= 40000,
            "El presupuesto Web no puede exceder 20.000 afirmaciones y 40.000 dict\u00e1menes.");
        var report = _workspace.RunEvaluation(planId, budget, cancellation: cancellation);
        EvaluationResult? result = null;
        if (report.ResultId is not null)
            result = _workspace.EvaluationResults(runId, all: true)
                .SingleOrDefault(row => row.Current && row.Result.Id == report.ResultId)?.Result;
        if (result is null)
            result = _workspace.EvaluationResults(runId, all: true).Where(row => row.Current && row.Result.PlanId == planId)
                .OrderByDescending(row => row.Result.CreatedUtc).ThenByDescending(row => row.Result.Id, StringComparer.Ordinal)
                .Select(row => row.Result).FirstOrDefault();
        if (result is not null)
            Wire.Require(result.PlanId == planId && result.RunId == runId, "El resultado persistido no corresponde al plan exacto.");
        return new { report, result, scopeStatement = EvaluationScopeStatement };
    }

    private const string EvaluationScopeStatement = "Medici\u00f3n determinista de dict\u00e1menes declarados frente a una salida congelada; no autentica al revisor ni acredita independencia, verdad o aceptaci\u00f3n F2.";

    private (EvaluationRun Run, HypothesisPackage Package) RequireWritableEvaluationRun(string snapshotId,
        string protocolId, string runId, long generation, string? expectedOutputSha256, CodeSourceRevision? configuration)
    {
        RequireCurrentEvaluationProtocol(snapshotId, generation, protocolId);
        var runView = _workspace!.EvaluationRunView(runId);
        var run = runView.Result;
        Wire.Require(run.ProtocolId == protocolId && run.Outcome == "Frozen" && run.PackageId is not null,
            "Solo una salida Frozen del protocolo exacto admite dict\u00e1menes.");
        Wire.Require(IsEvaluationSha(expectedOutputSha256) && expectedOutputSha256 == run.OutputSha256,
            "Confirma el SHA-256 exacto del paquete congelado.");
        var packageView = _workspace.HypothesisPackages(all: true).SingleOrDefault(row => row.Result.Id == run.PackageId);
        Wire.Require(packageView is not null && packageView.Current && Wire.Hash(Wire.Encode(packageView.Result)) == run.OutputSha256,
            "El paquete congelado no est\u00e1 vigente o no coincide con su SHA registrado.");
        var packageTask = _workspace!.Tasks().SingleOrDefault(row => row.Task.Id == packageView.Result.TaskId)?.Task;
        Wire.Require(packageTask is not null && packageTask.SnapshotId == snapshotId
            && packageTask.ProfileId == Inspect(snapshotId).Snapshot.Profile.Fingerprint
            && packageTask.Generation == generation,
            "El paquete pertenece a otra fuente, snapshot, perfil o generaci\u00f3n.");
        return (run, packageView.Result);
    }

    private CodeEvaluationPlanSummary SummarizeEvaluationPlan(EvaluationPlan plan)
    {
        var task = _workspace!.Tasks().SingleOrDefault(row => row.Task.Id == plan.TaskId);
        return new(plan.Id, plan.RunId, plan.InputSha256, plan.TaskId, plan.Spec.ReviewerDeclaration,
            plan.Spec.Judgments.Count, task?.EffectiveState.ToString() ?? "Unknown");
    }

    private static bool EvaluationPlanTaskMatches(WorkItem task, EvaluationPlan plan, HypothesisPackage package,
        string snapshotId, string profileId, long generation) => task.Id == plan.TaskId
        && task.SnapshotId == snapshotId && task.ProfileId == profileId && task.Generation == generation
        && task.DependsOn.Contains(package.TaskId, StringComparer.Ordinal);

    private static bool IsEvaluationSha(string? value) => value is { Length: 64 }
        && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
