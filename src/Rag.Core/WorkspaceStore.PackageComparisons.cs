namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidatePackageComparisonState(WorkspaceState s)
    {
        foreach (var (id, p) in s.PackageComparisonPlans)
        {
            PackageComparisonProjection.Input(s, p.BeforePackageId, p.AfterPackageId, p.Spec); var after = s.HypothesisPackages[p.AfterPackageId];
            Wire.Require(s.Tasks.TryGetValue(p.TaskId, out var task), "Comparación sin productor."); var upstream = s.Tasks[after.TaskId];
            Wire.Require(id == p.Id && p.Version == PackageComparisonProjection.Version && p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec))
                && id == Wire.Id(PackageComparisonProjection.Version, p.BeforePackageId, p.AfterPackageId, p.InputSha256)
                && p.RegisteredRevision > after.CreatedRevision && p.RegisteredRevision <= s.Revision
                && task.Kind == PackageComparisonProjection.Kind && task.Key == id && task.SnapshotId == upstream.SnapshotId && task.ProfileId == upstream.ProfileId
                && task.Generation == upstream.Generation && task.UnitPath == upstream.UnitPath && task.DependsOn.SequenceEqual([upstream.Id]) && task.EvidenceIds.Count == 0,
                "Comparación mezcla identidad, revisión, entradas, dependencias o promueve evidencia.");
        }
        foreach (var (id, r) in s.PackageComparisonResults)
        {
            Wire.Require(s.PackageComparisonPlans.TryGetValue(r.PlanId, out var p), "Resultado de comparación sin plan."); var task = s.Tasks[p.TaskId];
            var expected = PackageComparisonProjection.Build(s, p, r.Budget);
            Wire.Require(id == r.Id && r.Version == PackageComparisonProjection.Version && r.TaskId == task.Id && r.Attempt >= 1 && r.Attempt <= task.Attempts
                && Wire.Encode(expected) == Wire.Encode(r.Report)
                && id == Wire.Id(task.Id, r.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Id, Wire.Encode(r.Budget), Wire.Encode(expected)),
                "Resultado de comparación, desconocidos, correspondencias o procedencia alterados.");
        }
    }
}
