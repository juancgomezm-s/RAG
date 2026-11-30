namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentEvidenceAudit(WorkspaceState s, EvidenceAuditPlan p) => CurrentHypothesis(s, s.HypothesisPackages[p.PackageId])
        && p.Manifest.Units.SelectMany(u => u.Anchors).All(a => !s.Evidence[a.EvidenceId].Obsolete)
        && (p.DiscoveryPlanId is null || CurrentDiscovery(s, s.DiscoveryPlans[p.DiscoveryPlanId], s.DiscoveryCheckpoints[p.DiscoveryCheckpointId!].Outputs));
    private static EvidenceAuditPlan RequireEvidenceAudit(WorkspaceState s, string id)
    { Wire.Require(s.EvidenceAuditPlans.TryGetValue(id, out var p) && CurrentEvidenceAudit(s, p), "Auditoría desconocida, obsoleta o de expediente sustituido."); return p; }
    private EvidenceAuditPlan PrepareEvidenceAuditInState(WorkspaceState s, string packageId, EvidenceAuditSpec spec, string? discoveryId, string? checkpointId)
    {
        var package = RequireHypothesis(s, packageId); var manifest = EvidenceAuditProjection.Manifest(s, package, spec); var hash = Wire.Hash(Wire.Encode(spec));
        var id = EvidenceAuditProjection.PlanId(packageId, discoveryId, checkpointId, hash, manifest);
        if (s.EvidenceAuditPlans.TryGetValue(id, out var existing)) return existing;
        var sourceTask = s.Tasks[package.TaskId]; var deps = new List<string> { sourceTask.Id };
        if (discoveryId is not null) deps.Add(s.DiscoveryPlans[discoveryId].TaskId);
        var task = Add(s, s.Snapshots[sourceTask.SnapshotId], EvidenceAuditProjection.Kind, id, "Verificar hashes/rangos de evidencias conocidas; sin validación semántica", sourceTask.UnitPath, deps, 2, null);
        var p = new EvidenceAuditPlan(id, EvidenceAuditProjection.Version, packageId, discoveryId, checkpointId, spec, hash, manifest, task.Id, s.Revision + 1);
        s.EvidenceAuditPlans.Add(id, p); return p;
    }
    public EvidenceAuditPlan PrepareEvidenceAudit(string packageId, EvidenceAuditSpec spec) => _store.Update(s => PrepareEvidenceAuditInState(s, packageId, spec, null, null));
    public EvidenceAuditPlan PrepareDiscoveryEvidenceAudit(string discoveryId, EvidenceAuditSpec spec) => _store.Update(s =>
    {
        var d = RequireDiscovery(s, discoveryId); var c = DiscoveryContract.Last(s, d.Id);
        Wire.Require(s.Tasks[d.TaskId].State == WorkState.Resuelta && c?.CompletedStages == 6 && c.Outputs.PackageId is not null,
            "La auditoría requiere un recorrido terminado con expediente; NoOutput no crea evidencia ficticia.");
        return PrepareEvidenceAuditInState(s, c.Outputs.PackageId, spec, d.Id, c.Id);
    });
    public List<AblResultView<EvidenceAuditPlan>> EvidenceAuditPlans(bool all = false) => _store.Read(s => s.EvidenceAuditPlans.Values.OrderBy(p => p.RegisteredRevision)
        .Select(p => new AblResultView<EvidenceAuditPlan>(p, CurrentEvidenceAudit(s, p))).Where(v => all || v.Current).ToList());
    public List<AblResultView<EvidenceAuditResult>> EvidenceAuditResults(string? planId = null, bool all = false) => _store.Read(s =>
    {
        Wire.Require(planId is null || s.EvidenceAuditPlans.ContainsKey(planId), "Plan de auditoría desconocido.");
        return s.EvidenceAuditResults.Values.Where(r => planId is null || r.PlanId == planId).OrderBy(r => r.FinishedUtc).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<EvidenceAuditResult>(r, CurrentAbl(s, r.TaskId, r.Attempt) && CurrentEvidenceAudit(s, s.EvidenceAuditPlans[r.PlanId])))
            .Where(v => all || v.Current).ToList();
    });
    public EvidenceAuditRunReport RunEvidenceAudit(string planId, EvidenceAuditLimits? limits = null, string owner = "evidence-audit-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de auditoría inválido.");
        var p = _store.Read(s => RequireEvidenceAudit(s, planId)); var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, EvidenceAuditProjection.Kind, taskId: p.TaskId);
            if (claim is not null) { resultId = CompleteEvidenceAudit(planId, claim.ClaimToken!, limits, cancellation).Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(s => s.Tasks[p.TaskId].State.ToString()), resultId, cancellation.IsCancellationRequested, EvidenceAuditProjection.Scope);
    }
    public EvidenceAuditResult CompleteEvidenceAudit(string planId, string token, EvidenceAuditLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); var started = Now;
        var input = _store.Read(s =>
        {
            var p = RequireEvidenceAudit(s, planId); var task = RequireAblClaim(s, p.TaskId, token, EvidenceAuditProjection.Kind);
            return (Plan: p, Attempt: task.Attempts, Root: s.Snapshots[task.SnapshotId].Root);
        });
        var observations = new List<EvidenceAuditObservation>(); var attempts = 0; long bytesRead = 0;
        var rangeBudgetExceeded = input.Plan.Manifest.Units.Sum(u => (long)u.Anchors.Count) > limits.MaxRanges;
        foreach (var unit in input.Plan.Manifest.Units)
        {
            EvidenceAuditObservation observation;
            if (cancellation.IsCancellationRequested) observation = EvidenceAuditReader.NotRead(unit, EvidenceAuditStatus.Cancelled, "CANCELLED");
            else if (rangeBudgetExceeded) observation = EvidenceAuditReader.NotRead(unit, EvidenceAuditStatus.BudgetExceeded, "RANGE_BUDGET");
            else if (attempts >= limits.MaxUnits) observation = EvidenceAuditReader.NotRead(unit, EvidenceAuditStatus.BudgetExceeded, "UNIT_BUDGET");
            else { attempts++; observation = EvidenceAuditReader.Read(input.Root, unit, limits, limits.MaxTotalBytes - bytesRead, cancellation); }
            observations.Add(observation); bytesRead += observation.BytesRead;
        }
        var report = EvidenceAuditProjection.Report(input.Plan.Manifest, observations); EvidenceAuditProjection.ValidateReport(input.Plan.Manifest, limits, report);
        return _store.Update(s =>
        {
            var p = RequireEvidenceAudit(s, planId); var task = RequireAblClaim(s, p.TaskId, token, EvidenceAuditProjection.Kind);
            Wire.Require(task.Attempts == input.Attempt, "Cambió el intento durante la lectura física.");
            var result = new EvidenceAuditResult("", EvidenceAuditProjection.Version, p.Id, task.Id, task.Attempts, started, Now, limits, report);
            result = result with { Id = EvidenceAuditProjection.ResultId(result) }; s.EvidenceAuditResults.Add(result.Id, result);
            SetAblOutcome(task, report.Complete ? WorkState.Resuelta : WorkState.Parcial,
                $"Auditoría física {result.Id}: {report.VerifiedUnits}/{report.Units.Count} unidades conocidas verificadas al leer; no validación semántica.", []);
            return result;
        });
    }
}
