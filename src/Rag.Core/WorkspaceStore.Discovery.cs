namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateDiscoveryState(WorkspaceState s)
    {
        foreach (var (id, p) in s.DiscoveryPlans)
        {
            Wire.Require(s.Snapshots.TryGetValue(p.SnapshotId, out var snapshot), "Recorrido sin inventario.");
            Wire.Require(s.Tasks.TryGetValue(p.TaskId, out var task), "Recorrido sin productor.");
            DiscoveryContract.ValidateRecipe(snapshot, p.Recipe);
            Wire.Require(id == p.Id && p.Version == DiscoveryContract.Version && p.ProfileId == snapshot.Profile.Fingerprint
                && p.Generation >= 1 && p.RegisteredRevision is > 0 && p.RegisteredRevision <= s.Revision
                && p.InputSha256 == Wire.Hash(Wire.Encode(p.Recipe)) && id == DiscoveryContract.PlanId(p.SnapshotId, p.ProfileId, p.Generation, p.InputSha256)
                && task.Kind == DiscoveryContract.Kind && task.Key == id && task.SnapshotId == p.SnapshotId && task.Generation == p.Generation
                && task.ProfileId == p.ProfileId && task.UnitPath == p.Recipe.RootPath && task.DependsOn.Count == 0 && task.EvidenceIds.Count == 0,
                "Identidad/receta/productor del recorrido alterados.");
            DiscoveryCheckpoint? previous = null;
            foreach (var c in s.DiscoveryCheckpoints.Values.Where(c => c.PlanId == p.Id).OrderBy(c => c.Sequence))
            {
                Wire.Require(s.DiscoveryCheckpoints.GetValueOrDefault(c.Id) == c && c.Id == DiscoveryContract.CheckpointId(c)
                    && c.Sequence == (previous?.Sequence ?? 0) + 1 && c.PreviousId == previous?.Id
                    && c.Attempt is >= 1 && c.Attempt <= task.Attempts && c.Attempt >= (previous?.Attempt ?? 0)
                    && c.RegisteredRevision > (previous?.RegisteredRevision ?? p.RegisteredRevision) && c.RegisteredRevision <= s.Revision,
                    "Checkpoint con identidad, secuencia, intento o revisión incoherentes.");
                var before = previous?.CompletedStages ?? 0;
                Wire.Require(before < 6 && (c.CompletedStages == before || c.CompletedStages == before + 1)
                    && (c.StopReason is null ? c.CompletedStages == before + 1 : c.CompletedStages == before && c.StopReason is "STAGE_PENDING" or "SUGGESTIONS_PARTIAL" or "CANCELLED")
                    && Wire.Encode(DiscoveryContract.Prefix(c.Outputs, before)) == Wire.Encode(previous?.Outputs ?? new DiscoveryOutputs()),
                    "Checkpoint salta etapas, cambia el prefijo confirmado o simula avance.");
                Wire.Require(c.StageTaskIds is not null && c.StageTaskIds.SequenceEqual(c.StageTaskIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                    && c.StageTaskIds.All(t => s.Tasks.TryGetValue(t, out var item) && item.SnapshotId == p.SnapshotId && item.ProfileId == p.ProfileId
                        && item.Generation == p.Generation && t != p.TaskId), "Checkpoint mezcla tareas de otra activación o tareas repetidas.");
                DiscoveryContract.ValidateOutputs(s, p, c.CompletedStages, c.Outputs); previous = c;
            }
            Wire.Require(task.State != WorkState.Resuelta || previous?.CompletedStages == 6, "Recorrido resuelto sin todas las etapas.");
        }
        Wire.Require(s.DiscoveryCheckpoints.All(x => x.Key == x.Value.Id && s.DiscoveryPlans.ContainsKey(x.Value.PlanId)), "Checkpoint huérfano o clave alterada.");
    }
}
