namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool CurrentValueMapForPropagation(WorkspaceState state, AblValueMap map) =>
        CurrentAbl(state, map.TaskId, map.Attempt)
        && map.UnitResultIds.All(id => state.Values.TryGetValue(id, out var value) && CurrentValue(state, value));

    public AblDataOriginPropagationResult PropagateDataOrigins(
        string valueMapId,
        string moduleMapId,
        AblDataOriginPropagationLimits? limits = null,
        CancellationToken cancellation = default)
    {
        Wire.Text(valueMapId, "mapa simbolico");
        Wire.Text(moduleMapId, "mapa de modulos");
        limits ??= new();
        limits.Validate();

        cancellation.ThrowIfCancellationRequested();
        var input = _store.Read(state =>
        {
            Wire.Require(state.ValueMaps.TryGetValue(valueMapId, out var values) && CurrentValueMapForPropagation(state, values),
                "Mapa simbolico desconocido u obsoleto para propagar origenes.");
            Wire.Require(state.ModuleMaps.TryGetValue(moduleMapId, out var modules) && CurrentModuleMap(state, modules),
                "Mapa de modulos desconocido u obsoleto para propagar origenes.");
            Wire.Require(modules.ValueMapId == values.Id,
                "El mapa de modulos no se construyo desde el mapa simbolico solicitado.");
            var snapshot = state.Snapshots[values.SnapshotId];
            var coverage = new AblDataOriginInputCoverage(snapshot.IsPartial,
                values.UnitResultIds.All(id => state.Values[id].Analysis.Complete),
                modules.UnitResultIds.All(id => state.ModuleUnits[id].Analysis.Complete),
                snapshot.Profile.Unknowns());
            return (Values: values, Modules: modules, Coverage: coverage);
        });

        cancellation.ThrowIfCancellationRequested();
        var result = AblDataOriginPropagationProjection.Build(input.Values, input.Modules, limits, cancellation, input.Coverage);
        cancellation.ThrowIfCancellationRequested();

        _store.Read(state =>
        {
            Wire.Require(state.ValueMaps.TryGetValue(valueMapId, out var currentValues)
                && CurrentValueMapForPropagation(state, currentValues)
                && currentValues.Id == input.Values.Id,
                "El mapa simbolico cambio de vigencia durante la propagacion; recalcular con mapas actuales.");
            Wire.Require(state.ModuleMaps.TryGetValue(moduleMapId, out var currentModules)
                && CurrentModuleMap(state, currentModules)
                && currentModules.Id == input.Modules.Id
                && currentModules.ValueMapId == currentValues.Id,
                "El mapa de modulos cambio de vigencia durante la propagacion; recalcular con mapas actuales.");
            return true;
        });
        return result;
    }
}