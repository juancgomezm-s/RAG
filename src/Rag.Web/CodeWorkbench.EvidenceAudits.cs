using Rag.Core;
namespace Rag.Web;
internal sealed record CodeEvidenceAuditPrepare(string ExpectedSnapshotId, long ExpectedGeneration, string PackageId, string Key);
internal sealed partial class CodeWorkbench
{
    private List<EvidenceAuditPlan> PackageAuditPlans(string snapshotId, long generation)
    {
        var tasks=_workspace!.Tasks().ToDictionary(t=>t.Task.Id,t=>t.Task,StringComparer.Ordinal);
        var packages=ComparisonPackages().Where(p=>p.Current && tasks[p.Result.TaskId].SnapshotId==snapshotId && tasks[p.Result.TaskId].Generation==generation)
            .Select(p=>p.Result.Id).ToHashSet(StringComparer.Ordinal);
        return _workspace.EvidenceAuditPlans().Where(p=>packages.Contains(p.Result.PackageId)).Select(p=>p.Result).ToList();
    }
    private EvidenceAuditPlan RequirePackageAudit(string snapshotId,long generation,string planId)
    {
        var plan=PackageAuditPlans(snapshotId,generation).SingleOrDefault(p=>p.Id==planId);
        Wire.Require(plan is not null,"Auditoría ajena u obsoleta.");return plan;
    }
    public object PackageAuditCatalog(string snapshotId,long generation,CodeSourceRevision? configuration)
    {
        var selected=ComparisonScope(snapshotId,generation,configuration);var plans=PackageAuditPlans(snapshotId,generation);
        var ids=plans.Select(p=>p.Id).ToHashSet(StringComparer.Ordinal);var tasks=_workspace!.Tasks().ToDictionary(t=>t.Task.Id,t=>t.EffectiveState);
        var results=_workspace.EvidenceAuditResults().Where(r=>ids.Contains(r.Result.PlanId)).Select(r=>r.Result).ToList();
        var scopedTasks=_workspace.Tasks().Where(t=>t.Task.SnapshotId==snapshotId&&t.Task.Generation==generation).Select(t=>t.Task.Id).ToHashSet(StringComparer.Ordinal);
        var packages=ComparisonPackages().Where(p=>p.Current&&scopedTasks.Contains(p.Result.TaskId)).ToList();
        return new {packages=packages.TakeLast(100).Select(p=>new{id=p.Result.Id,p.Result.CreatedRevision}),packagesCount=packages.Count,snapshotId,generation,readOnly=_readOnlyAnalysis||selected.Snapshot.IsPartial,
            plans=plans.TakeLast(100).Select(p=>new{p.Id,p.PackageId,state=tasks[p.TaskId].ToString(),units=p.Manifest.Units.Count}),
            results=results.TakeLast(100).Select(r=>new{r.Id,r.PlanId,r.StartedUtc,r.FinishedUtc,r.Report.Complete,r.Report.VerifiedUnits}),
            plansCount=plans.Count,resultsCount=results.Count,limited=plans.Count>100||results.Count>100||packages.Count>100,
            scopeStatement="Observación física puntual, no validez semántica ni garantía de frescura continua. Solo se leen originales de la fuente administrada."};
    }
    public object PreparePackageAudit(string snapshotId,CodeEvidenceAuditPrepare input,CodeSourceRevision? configuration)
    {
        RequireEvaluationWriteScope(snapshotId,input.ExpectedSnapshotId,input.ExpectedGeneration,configuration);
        Wire.Require(!Inspect(snapshotId).Snapshot.IsPartial,"Inventario parcial.");RequireComparisonAfter(snapshotId,input.ExpectedGeneration,input.PackageId);
        return _workspace!.PrepareEvidenceAudit(input.PackageId,new EvidenceAuditSpec(input.Key));
    }
    public object RunPackageAudit(string snapshotId,string planId,CodePackageComparisonRun input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        RequireEvaluationWriteScope(snapshotId,input.ExpectedSnapshotId,input.ExpectedGeneration,configuration);
        RequirePackageAudit(snapshotId,input.ExpectedGeneration,planId);
        return _workspace!.RunEvidenceAudit(planId,new EvidenceAuditLimits(),owner:"web-evidence-audit",cancellation:cancellation);
    }
    public object PackageAuditDetails(string snapshotId,long generation,string resultId,int offset,CodeSourceRevision? configuration)
    {
        ComparisonScope(snapshotId,generation,configuration);Wire.Require(offset is >=0 and <=40000,"Offset fuera de rango.");
        var row=_workspace!.EvidenceAuditResults().SingleOrDefault(r=>r.Result.Id==resultId);Wire.Require(row is not null,"Resultado ajeno u obsoleto.");
        var plan=RequirePackageAudit(snapshotId,generation,row.Result.PlanId);var r=row.Result;
        return new{resultId,plan.PackageId,r.StartedUtc,r.FinishedUtc,r.Budget,r.Report.Complete,r.Report.BytesRead,r.Report.VerifiedUnits,r.Report.VerifiedRanges,r.Report.Decision,
            offset,pageSize=50,units=r.Report.Units.Skip(offset).Take(50),unitCount=r.Report.Units.Count,
            claims=r.Report.Claims.Skip(offset).Take(50),claimCount=r.Report.Claims.Count,
            scopeStatement="Complete solo indica ausencia de truncado por presupuesto/cancelación, no integridad. VerifiedAtRead significa verificado en ese momento; Unknown y no leídos siguen explícitos. No hay aprobación de reglas ni ejecución ABL."};
    }
}
