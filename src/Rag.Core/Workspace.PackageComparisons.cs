namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentPackageComparison(WorkspaceState s, PackageComparisonPlan p) => CurrentHypothesis(s, s.HypothesisPackages[p.AfterPackageId]);
    private static PackageComparisonPlan RequirePackageComparison(WorkspaceState s, string id)
    { Wire.Require(s.PackageComparisonPlans.TryGetValue(id, out var p) && CurrentPackageComparison(s, p), "Comparación desconocida o extremo posterior obsoleto/sustituido."); return p; }
    public PackageComparisonPlan PreparePackageComparison(string beforePackageId, string afterPackageId, PackageComparisonSpec spec) => _store.Update(s =>
    {
        PackageComparisonProjection.Input(s, beforePackageId, afterPackageId, spec); var after = RequireHypothesis(s, afterPackageId);
        var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id(PackageComparisonProjection.Version, beforePackageId, afterPackageId, hash);
        if (s.PackageComparisonPlans.TryGetValue(id, out var previous)) return previous;
        var upstream = s.Tasks[after.TaskId]; var task = Add(s, s.Snapshots[upstream.SnapshotId], PackageComparisonProjection.Kind, id,
            "Comparar expedientes y procedencia declarados; sin fusión o decisión de negocio", upstream.UnitPath, [upstream.Id], 2, null);
        var p = new PackageComparisonPlan(id, PackageComparisonProjection.Version, beforePackageId, afterPackageId, spec, hash, task.Id, s.Revision + 1);
        s.PackageComparisonPlans.Add(id, p); return p;
    });
    public List<AblResultView<PackageComparisonPlan>> PackageComparisonPlans(bool all = false) => _store.Read(s => s.PackageComparisonPlans.Values.OrderBy(p => p.RegisteredRevision)
        .Select(p => new AblResultView<PackageComparisonPlan>(p, CurrentPackageComparison(s, p))).Where(v => all || v.Current).ToList());
    public List<AblResultView<PackageComparisonResult>> PackageComparisonResults(string? planId = null, bool all = false) => _store.Read(s =>
    {
        Wire.Require(planId is null || s.PackageComparisonPlans.ContainsKey(planId), "Plan de comparación desconocido.");
        return s.PackageComparisonResults.Values.Where(r => planId is null || r.PlanId == planId).OrderBy(r => s.PackageComparisonPlans[r.PlanId].RegisteredRevision).ThenBy(r => r.Attempt)
            .Select(r => new AblResultView<PackageComparisonResult>(r, CurrentAbl(s, r.TaskId, r.Attempt) && CurrentPackageComparison(s, s.PackageComparisonPlans[r.PlanId])))
            .Where(v => all || v.Current).ToList();
    });
    public PackageComparisonRunReport RunPackageComparison(string planId, PackageComparisonLimits? limits = null, string owner = "package-comparison-local", int leaseSeconds = 300,
        CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de comparación inválido.");
        var p = _store.Read(s => RequirePackageComparison(s, planId)); var processed = 0; string? result = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, PackageComparisonProjection.Kind, taskId: p.TaskId);
            if (claim is not null) { result = CompletePackageComparison(planId, claim.ClaimToken!, limits, cancellation)?.Id; processed = 1; }
        }
        return new(planId, processed, _store.Read(s => s.Tasks[p.TaskId].State.ToString()), result, cancellation.IsCancellationRequested, PackageComparisonProjection.Scope);
    }
    public PackageComparisonResult? CompletePackageComparison(string planId, string token, PackageComparisonLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); var input = _store.Read(s =>
        {
            var p = RequirePackageComparison(s, planId); var task = RequireAblClaim(s, p.TaskId, token, PackageComparisonProjection.Kind);
            return (State: s, Plan: p, Attempt: task.Attempts);
        });
        try
        {
            var report = PackageComparisonProjection.Build(input.State, input.Plan, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(s =>
            {
                var p = RequirePackageComparison(s, planId); var task = RequireAblClaim(s, p.TaskId, token, PackageComparisonProjection.Kind);
                Wire.Require(task.Attempts == input.Attempt, "Cambió el intento de comparación.");
                var id = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Id, Wire.Encode(limits), Wire.Encode(report));
                var r = new PackageComparisonResult(id, PackageComparisonProjection.Version, p.Id, task.Id, task.Attempts, limits, report);
                s.PackageComparisonResults.Add(id, r); SetAblOutcome(task, WorkState.Resuelta, "Comparación técnica conservada; sin promoción/ejecución de reglas: " + id, []); return r;
            });
        }
        catch (PackageComparisonBudgetException ex) { Finish(input.Plan.TaskId, token, WorkState.Parcial, ex.Message); return null; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { Finish(input.Plan.TaskId, token, WorkState.Parcial, "Comparación cancelada; no se publica salida interrumpida."); return null; }
    }
}
