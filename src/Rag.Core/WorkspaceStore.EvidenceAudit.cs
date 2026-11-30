namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateEvidenceAuditState(WorkspaceState s)
    {
        foreach (var (id, p) in s.EvidenceAuditPlans)
        {
            Wire.Require(s.HypothesisPackages.ContainsKey(p.PackageId) && s.Tasks.ContainsKey(p.TaskId), "Auditoría sin expediente/productor.");
            var package = s.HypothesisPackages[p.PackageId]; var upstream = s.Tasks[package.TaskId]; var task = s.Tasks[p.TaskId];
            var manifest = EvidenceAuditProjection.Manifest(s, package, p.Spec); var deps = new List<string> { upstream.Id };
            Wire.Require((p.DiscoveryPlanId is null) == (p.DiscoveryCheckpointId is null), "Auditoría mezcla origen de recorrido/checkpoint.");
            if (p.DiscoveryPlanId is { } discovery)
            {
                Wire.Require(s.DiscoveryPlans.TryGetValue(discovery, out var d) && s.DiscoveryCheckpoints.TryGetValue(p.DiscoveryCheckpointId!, out var c)
                    && c.PlanId == d.Id && c.CompletedStages == 6 && c.Outputs.PackageId == package.Id && c.RegisteredRevision < p.RegisteredRevision,
                    "Auditoría ligada a otro recorrido/expediente o anterior a su término.");
                deps.Add(s.DiscoveryPlans[discovery].TaskId);
            }
            Wire.Require(id == p.Id && p.Version == EvidenceAuditProjection.Version && p.RegisteredRevision > package.CreatedRevision && p.RegisteredRevision <= s.Revision
                && p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec)) && Wire.Encode(manifest) == Wire.Encode(p.Manifest)
                && id == EvidenceAuditProjection.PlanId(p.PackageId, p.DiscoveryPlanId, p.DiscoveryCheckpointId, p.InputSha256, manifest)
                && task.Kind == EvidenceAuditProjection.Kind && task.Key == id && task.SnapshotId == upstream.SnapshotId && task.ProfileId == upstream.ProfileId
                && task.Generation == upstream.Generation && task.UnitPath == upstream.UnitPath && task.EvidenceIds.Count == 0
                && task.DependsOn.SequenceEqual(deps.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), "Manifiesto/identidad/dependencias de auditoría alterados.");
        }
        foreach (var (id, r) in s.EvidenceAuditResults)
        {
            Wire.Require(s.EvidenceAuditPlans.ContainsKey(r.PlanId) && s.Tasks.ContainsKey(r.TaskId), "Resultado de auditoría sin plan/productor.");
            var p = s.EvidenceAuditPlans[r.PlanId]; var task = s.Tasks[p.TaskId];
            Wire.Require(id == r.Id && id == EvidenceAuditProjection.ResultId(r) && r.Version == EvidenceAuditProjection.Version && r.TaskId == p.TaskId
                && r.Attempt >= 1 && r.Attempt <= task.Attempts && r.StartedUtc <= r.FinishedUtc, "Resultado de auditoría mezcla identidad, versión, intento o tiempo.");
            EvidenceAuditProjection.ValidateReport(p.Manifest, r.Budget, r.Report);
        }
    }
}
