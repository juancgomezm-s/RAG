using Rag.Core;
namespace Rag.Web;
internal sealed record CodeIncludesBuild(long ExpectedGeneration, int MaxTasks = 25);
internal sealed partial class CodeWorkbench
{
    private AblSnapshotView IncludesScope(string snapshotId, long generation, CodeSourceRevision? configuration, bool writing = false)
    {
        RequireAvailable(); var selected = Inspect(snapshotId); RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && selected.Generation == generation, "La revisión o generación de includes cambió.");
        Wire.Require(configuration is not null && (configuration.AnalysisProfileExplicit ?? (configuration.RepositorySourceId is null)), "Se requiere perfil explícito.");
        RequireConfiguredProfile(snapshotId, configuration);
        Wire.Require(ProfileStatus(selected.Snapshot, true, configuration.Profile, true).AnalysisCurrent == true, "El perfil no está vigente.");
        if (writing) Wire.Require(!_readOnlyAnalysis && !selected.Snapshot.IsPartial, "Includes en solo lectura o inventario parcial.");
        return selected;
    }
    private AblProfileIncludeMap IncludesMap(string snapshotId, long generation, string mapId)
    {
        var map = _workspace!.ProfileIncludeMaps().SingleOrDefault(v => v.Result.Id == mapId && v.Result.SnapshotId == snapshotId && v.Result.Generation == generation);
        Wire.Require(map is not null, "Mapa de includes ajeno u obsoleto."); return map.Result;
    }
    public object IncludesCatalog(string snapshotId, long generation, CodeSourceRevision? configuration)
    {
        var selected = IncludesScope(snapshotId, generation, configuration);
        var maps = _workspace!.ProfileIncludeMaps().Where(v => v.Result.SnapshotId == snapshotId && v.Result.Generation == generation).Select(v => v.Result).ToList();
        return new { snapshotId, generation, profileId = selected.Snapshot.Profile.Fingerprint, readOnly = _readOnlyAnalysis || selected.Snapshot.IsPartial,
            maps = maps.TakeLast(100).Select(m => new { m.Id, m.Projection.Complete, m.Projection.BudgetExhausted, roots = m.Projection.Roots.Count }), total = maps.Count, limited = maps.Count > 100,
            scopeStatement = "Construye procedencia de includes y sustituciones declaradas del perfil, con continuación acotada. No ejecuta PREPROCESS/COMPILE ni demuestra configuración AVM." };
    }
    public object BuildIncludes(string snapshotId, CodeIncludesBuild input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        IncludesScope(snapshotId, input.ExpectedGeneration, configuration, true);
        Wire.Require(input.MaxTasks is >= 1 and <= 100, "Presupuesto de includes fuera de 1-100 tareas.");
        var run = _workspace!.RunIncludesProfile(SourceId, input.MaxTasks, limits: new AblIncludeLimits(10000, 20000, 10000, 64, 16 * 1024 * 1024),
            owner: "includes-profile-web", cancellation: cancellation, expectedSnapshotId: snapshotId, expectedGeneration: input.ExpectedGeneration);
        var map = _workspace.ProfileIncludeMaps().FirstOrDefault(v => v.Result.TaskId == run.Plan.MapTaskId)?.Result;
        return new { snapshotId, generation = input.ExpectedGeneration, run.Processed, run.RemainingUnits, run.MapState, run.Cancelled, run.BudgetExhausted,
            mapId = map?.Id, complete = map?.Projection.Complete, run.ScopeStatement };
    }
    public object IncludesRoots(string snapshotId, long generation, string mapId, int offset, CodeSourceRevision? configuration)
    {
        IncludesScope(snapshotId, generation, configuration); var map = IncludesMap(snapshotId, generation, mapId);
        Wire.Require(offset is >= 0 and <= 100000, "Paginación de includes inválida.");
        return new { snapshotId, generation, mapId, total = map.Projection.Roots.Count, offset, take = 50,
            roots = map.Projection.Roots.Skip(offset).Take(50), map.Projection.Complete, map.Projection.BudgetExhausted };
    }
    public object IncludesLocate(string snapshotId, long generation, string mapId, string rootPath, long offset, CodeSourceRevision? configuration)
    {
        IncludesScope(snapshotId, generation, configuration); IncludesMap(snapshotId, generation, mapId);
        Wire.Require(rootPath.Length <= 1024 && offset >= 0, "Consulta de procedencia inválida.");
        return _workspace!.LocateProfileInclude(mapId, rootPath, offset);
    }
}
