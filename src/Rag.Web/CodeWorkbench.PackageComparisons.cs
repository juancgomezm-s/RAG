using Rag.Core;
namespace Rag.Web;
internal sealed record CodePackageComparisonPrepare(string ExpectedSnapshotId, long ExpectedGeneration, string BeforePackageId, string AfterPackageId, PackageComparisonSpec Spec);
internal sealed record CodePackageComparisonRun(string ExpectedSnapshotId, long ExpectedGeneration);
internal sealed partial class CodeWorkbench
{
    private AblSnapshotView ComparisonScope(string snapshotId, long generation, CodeSourceRevision? configuration)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && selected.Generation == generation, "La revisión o generación cambió.");
        Wire.Require(configuration is not null, "Falta configuración de fuente."); RequireConfiguredProfile(snapshotId, configuration);
        Wire.Require(ProfileStatus(selected.Snapshot, true, configuration.Profile, configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)).AnalysisCurrent == true,
            "El perfil no está vigente."); return selected;
    }
    private List<AblResultView<HypothesisPackage>> ComparisonPackages()
    {
        var tasks = _workspace!.Tasks().ToDictionary(t => t.Task.Id, t => t.Task, StringComparer.Ordinal);
        return _workspace.HypothesisPackages(all: true).Where(p => tasks.TryGetValue(p.Result.TaskId, out var t) && t.SourceId == SourceId).ToList();
    }
    private void RequireComparisonAfter(string snapshotId, long generation, string packageId)
    {
        var row = ComparisonPackages().SingleOrDefault(p => p.Result.Id == packageId && p.Current);
        Wire.Require(row is not null, "Expediente posterior ajeno u obsoleto.");
        var task = _workspace!.Tasks().Single(t => t.Task.Id == row.Result.TaskId).Task;
        Wire.Require(task.SnapshotId == snapshotId && task.Generation == generation, "Expediente posterior fuera de la revisión fijada.");
    }
    private PackageComparisonPlan RequireComparisonPlan(string snapshotId, long generation, string planId)
    {
        var row = _workspace!.PackageComparisonPlans().SingleOrDefault(p => p.Result.Id == planId);
        Wire.Require(row is not null, "Plan de comparación ajeno u obsoleto."); RequireComparisonAfter(snapshotId, generation, row.Result.AfterPackageId); return row.Result;
    }
    public object PackageComparisonCatalog(string snapshotId, long generation, int offset, CodeSourceRevision? configuration)
    {
        var selected = ComparisonScope(snapshotId, generation, configuration);
        Wire.Require(offset is >= 0 and <= 1000000, "Offset fuera de rango.");
        var tasks = _workspace!.Tasks().ToDictionary(t => t.Task.Id, t => t.Task, StringComparer.Ordinal);
        var packages = ComparisonPackages().OrderByDescending(p => p.Result.CreatedRevision).ThenBy(p => p.Result.Id).ToList();
        var afterIds = packages.Where(p => p.Current && tasks[p.Result.TaskId].SnapshotId == snapshotId && tasks[p.Result.TaskId].Generation == generation)
            .Select(p => p.Result.Id).ToHashSet(StringComparer.Ordinal);
        var plans = _workspace.PackageComparisonPlans().Where(p => afterIds.Contains(p.Result.AfterPackageId)).Select(p => p.Result).ToList();
        var ids = plans.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var results = _workspace.PackageComparisonResults().Where(r => ids.Contains(r.Result.PlanId)).Select(r => r.Result).ToList();
        var packageIds = packages.Select(p => p.Result.Id).ToHashSet(StringComparer.Ordinal);
        var auditPlans = _workspace.EvidenceAuditPlans(all: true).Where(p => packageIds.Contains(p.Result.PackageId)).ToDictionary(p => p.Result.Id, p => p.Result);
        var audits = _workspace.EvidenceAuditResults(all: true).Where(r => auditPlans.ContainsKey(r.Result.PlanId)).Select(r => new { id = r.Result.Id,
            packageId = auditPlans[r.Result.PlanId].PackageId, r.Result.StartedUtc, r.Result.FinishedUtc, r.Result.Report.Complete, r.Result.Report.VerifiedUnits, unitCount = r.Result.Report.Units.Count, r.Current }).ToList();
        return new { snapshotId, generation, readOnly = _readOnlyAnalysis || selected.Snapshot.IsPartial, offset, total = packages.Count, pageSize = 50,
            packages = packages.Skip(offset).Take(50).Select(p => new { id = p.Result.Id, p.Current, p.Result.CreatedRevision,
                snapshotId = tasks[p.Result.TaskId].SnapshotId, profileId = tasks[p.Result.TaskId].ProfileId, canBeAfter = afterIds.Contains(p.Result.Id), candidates = p.Result.Model.Candidates.Count }),
            plans = plans.TakeLast(100).Select(p => new { p.Id, p.BeforePackageId, p.AfterPackageId, state = tasks[p.TaskId].State.ToString() }),
            results = results.TakeLast(100).Select(r => new { r.Id, r.PlanId, pairs = r.Report.Pairs.Count }),
            audits = audits.TakeLast(100), auditsCount = audits.Count,
            historyLimited = plans.Count > 100 || results.Count > 100 || audits.Count > 100,
            scopeStatement = "Comparación técnica, no cambio de política, fusión ni aceptación. El extremo anterior puede ser histórico; el posterior debe seguir vigente." };
    }
    public object PreparePackageComparison(string snapshotId, CodePackageComparisonPrepare input, CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        Wire.Require(!Inspect(snapshotId).Snapshot.IsPartial, "No preparar desde inventario parcial.");
        RequireComparisonAfter(snapshotId, input.ExpectedGeneration, input.AfterPackageId);
        Wire.Require(ComparisonPackages().Any(p => p.Result.Id == input.BeforePackageId), "Expediente anterior ajeno.");
        Wire.Require(input.Spec is not null, "Falta especificación.");
        return _workspace!.PreparePackageComparison(input.BeforePackageId, input.AfterPackageId, input.Spec);
    }
    public object RunPackageComparison(string snapshotId, string planId, CodePackageComparisonRun input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        RequireEvaluationWriteScope(snapshotId, input.ExpectedSnapshotId, input.ExpectedGeneration, configuration);
        RequireComparisonPlan(snapshotId, input.ExpectedGeneration, planId);
        return _workspace!.RunPackageComparison(planId, owner: "web-package-comparison", cancellation: cancellation);
    }
    public object PackageComparisonDetails(string snapshotId, long generation, string resultId, int offset, CodeSourceRevision? configuration)
    {
        ComparisonScope(snapshotId, generation, configuration); Wire.Require(offset is >= 0 and <= 20000, "Offset fuera de rango.");
        var row = _workspace!.PackageComparisonResults().SingleOrDefault(r => r.Result.Id == resultId);
        Wire.Require(row is not null, "Resultado ajeno u obsoleto.");
        var plan = RequireComparisonPlan(snapshotId, generation, row.Result.PlanId); var report = row.Result.Report;
        return new { resultId, plan, row.Result.Budget, report.ProfileChanged, report.OrderBasis, report.Decision, report.BeforeAudit, report.AfterAudit,
            pairs = report.Pairs.Skip(offset).Take(20), offset, total = report.Pairs.Count, pageSize = 20,
            added = report.AddedCandidateKeys.Take(100), addedCount = report.AddedCandidateKeys.Count,
            removed = report.RemovedCandidateKeys.Take(100), removedCount = report.RemovedCandidateKeys.Count,
            ambiguities = report.Ambiguities.Take(100), ambiguityCount = report.Ambiguities.Count,
            limited = report.AddedCandidateKeys.Count > 100 || report.RemovedCandidateKeys.Count > 100 || report.Ambiguities.Count > 100,
            scopeStatement = "Cambios literales y procedencia; evidencia no auditada conserva estado desconocido. No demuestra cambio de comportamiento." };
    }
}
