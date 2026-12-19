namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateDataLineageState(WorkspaceState s)
    {
        foreach (var (id, p) in s.DataLineagePlans)
        {
            DataLineageProjection.Input(s, p.TypesResultId, p.ModuleMapId, p.Spec); Wire.Require(s.Tasks.TryGetValue(p.TaskId, out var task), "Linaje sin productor.");
            var types = s.SchemaTypeResults[p.TypesResultId]; var modules = s.ModuleMaps[p.ModuleMapId];
            Wire.Require(id == p.Id && p.Version is DataLineageProjection.Version or DataLineageProjection.TableIdentityVersion or DataLineageProjection.TableCopyVersion or DataLineageProjection.BeforeTablesVersion or DataLineageProjection.PreviousVersion or DataLineageProjection.LegacyVersion && p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec))
                && id == Wire.Id(p.Version, p.TypesResultId, p.ModuleMapId, p.InputSha256)
                && p.RegisteredRevision > 0 && p.RegisteredRevision <= s.Revision
                && task.Kind == (p.Version == DataLineageProjection.Version ? DataLineageProjection.Kind : p.Version == DataLineageProjection.TableIdentityVersion ? DataLineageProjection.TableIdentityKind : p.Version == DataLineageProjection.TableCopyVersion ? DataLineageProjection.TableCopyKind : p.Version == DataLineageProjection.BeforeTablesVersion ? DataLineageProjection.BeforeTablesKind : p.Version == DataLineageProjection.PreviousVersion ? DataLineageProjection.PreviousKind : DataLineageProjection.LegacyKind) && task.Key == id && task.SnapshotId == modules.SnapshotId && task.ProfileId == modules.ProfileId && task.Generation == modules.Generation
                && task.UnitPath is null && task.EvidenceIds.Count == 0 && task.DependsOn.SequenceEqual(new[] { types.TaskId, modules.TaskId }.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)), "Identidad/entradas/dependencias de linaje alterados.");
        }
        foreach (var (id, r) in s.DataLineageResults)
        {
            Wire.Require(s.DataLineagePlans.TryGetValue(r.PlanId, out var p), "Resultado de linaje sin plan."); var task = s.Tasks[p.TaskId]; var expected = DataLineageProjection.Build(s, p, r.Budget);
            Wire.Require(id == r.Id && r.Version == p.Version && r.TaskId == task.Id && r.Attempt >= 1 && r.Attempt <= task.Attempts && Wire.Encode(expected) == Wire.Encode(r.Report)
                && id == Wire.Id(task.Id, r.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), p.Id, Wire.Encode(r.Budget), Wire.Encode(expected)), "Grafo, ciclos, huecos o identidad del linaje alterados.");
        }
    }
}
