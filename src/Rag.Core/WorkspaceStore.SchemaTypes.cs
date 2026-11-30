namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateSchemaTypeState(WorkspaceState s)
    {
        foreach (var (id, p) in s.SchemaTypePlans)
        {
            SchemaTypeProjection.Input(s, p.DataMapId, p.ValueMapId, p.Spec, p.DiscoveryPlanId, p.DiscoveryCheckpointId);
            Wire.Require(s.Tasks.TryGetValue(p.TaskId, out var task), "Plan de tipos sin productor."); var d = s.DataMaps[p.DataMapId]; var v = s.ValueMaps[p.ValueMapId];
            Wire.Require(id == p.Id && p.Version == SchemaTypeProjection.Version && p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec))
                && id == SchemaTypeProjection.PlanId(p.DataMapId, p.ValueMapId, p.DiscoveryPlanId, p.DiscoveryCheckpointId, p.InputSha256)
                && p.RegisteredRevision > 0 && p.RegisteredRevision <= s.Revision && (p.DiscoveryCheckpointId is null || s.DiscoveryCheckpoints[p.DiscoveryCheckpointId].RegisteredRevision < p.RegisteredRevision)
                && task.Kind == SchemaTypeProjection.Kind && task.Key == id && task.SnapshotId == d.SnapshotId && task.ProfileId == d.ProfileId && task.Generation == d.Generation
                && task.UnitPath is null && task.EvidenceIds.Count == 0 && task.DependsOn.SequenceEqual(new[] { d.TaskId, v.TaskId }.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), "Identidad/entradas/dependencias del plan de tipos alterados.");
        }
        foreach (var (id, r) in s.SchemaTypeResults)
        {
            Wire.Require(s.SchemaTypePlans.TryGetValue(r.PlanId, out var p), "Informe de tipos sin plan."); var task = s.Tasks[p.TaskId]; var expected = SchemaTypeProjection.Build(s, p, r.Budget);
            Wire.Require(id == r.Id && r.Version == SchemaTypeProjection.Version && r.TaskId == task.Id && r.Attempt >= 1 && r.Attempt <= task.Attempts
                && Wire.Encode(expected) == Wire.Encode(r.Report) && id == Wire.Id(task.Id, r.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Id, Wire.Encode(r.Budget), Wire.Encode(expected)), "Informe, tipos, desconocidos o comparación nominal alterados.");
        }
    }
}
