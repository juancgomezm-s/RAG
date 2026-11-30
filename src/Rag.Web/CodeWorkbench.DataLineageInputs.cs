using Rag.Core;
namespace Rag.Web;
internal sealed record CodeLineageInputs(long ExpectedGeneration, List<string>? SchemaPaths, int MaxTasks = 50);
internal sealed partial class CodeWorkbench
{
    public object BuildLineageInputs(string snapshotId, CodeLineageInputs input, CodeSourceRevision? configuration, CancellationToken cancellation)
    {
        var (modules,data,modulesMap,dataMap) = BuildLineageInputsCore(snapshotId,input,configuration,cancellation);
        var processed = modules.Processed + (data?.Processed ?? 0);
        var ready = modules.MapState == "Resuelta" && data?.MapState == "Resuelta" && modulesMap is not null && dataMap is not null;
        return new
        {
            kind = "LineageInputs", snapshotId, generation = input.ExpectedGeneration,
            stage = ready ? "Ready" : modules.MapState != "Resuelta" ? "ModulesPending" : "DataPending",
            processed, budget = input.MaxTasks, cancelled = cancellation.IsCancellationRequested,
            moduleState = modules.MapState, dataState = data?.MapState ?? "NotRun",
            moduleMapId = modulesMap?.Id, dataMapId = dataMap?.Id,
            remainingModuleUnits = modules.RemainingUnits, remainingDataUnits = data?.RemainingUnits,
            message = ready ? "Entradas listas; preparar tipos/plan y ejecutar linaje siguen siendo acciones separadas."
                : "No se completaron las entradas. Consulte los estados y continúe explícitamente si hay tareas pendientes; no se reintentan fallos automáticamente.",
            scopeStatement = "Construcción textual sobre copia inventariada. No ejecuta ABL ni modelos; presupuestos por etapa internos conservados. No equivale a regla aceptada."
        };
    }
    private (AblModuleRunReport Modules,AblDataRunReport? Data,AblModuleMap? ModulesMap,AblDataMap? DataMap) BuildLineageInputsCore(
        string snapshotId,CodeLineageInputs input,CodeSourceRevision? configuration,CancellationToken cancellation)
    {
        var selected = LineageScope(snapshotId, input.ExpectedGeneration, configuration, true);
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(input.MaxTasks is >= 1 and <= 200 && input.SchemaPaths is { Count: >= 1 and <= 20 }
            && input.SchemaPaths.Distinct(StringComparer.Ordinal).Count() == input.SchemaPaths.Count, "Seleccione 1–20 esquemas distintos y un presupuesto de 1–200 tareas.");
        foreach (var path in input.SchemaPaths)
            Wire.Require(!string.IsNullOrWhiteSpace(path) && Paths.SafeRelative(path)
                && Path.GetExtension(path).Equals(".df", StringComparison.OrdinalIgnoreCase)
                && selected.Snapshot.Entries.Any(e => e.Path == path && e.State == EntryState.Incluida && !e.IsDirectory && e.Sha256 is not null),
                "Esquema ajeno al inventario incluido. No se construyeron mapas.");
        var modules = _workspace!.RunModules(SourceId, input.MaxTasks, owner: "lineage-web-inputs", cancellation: cancellation,
            expectedSnapshotId: snapshotId, expectedGeneration: input.ExpectedGeneration);
        LineageScope(snapshotId, input.ExpectedGeneration, configuration, true);
        AblDataRunReport? data = null;
        if (modules.MapState == "Resuelta" && modules.Processed < input.MaxTasks && !cancellation.IsCancellationRequested)
            data = _workspace.RunData(SourceId, input.SchemaPaths, input.MaxTasks - modules.Processed, owner: "lineage-web-inputs", cancellation: cancellation,
                expectedSnapshotId: snapshotId, expectedGeneration: input.ExpectedGeneration);
        var modulesMap = _workspace.ModuleMaps().FirstOrDefault(v => v.Result.TaskId == modules.Plan.MapTaskId)?.Result;
        var dataMap = data is null ? null : _workspace.DataMaps().FirstOrDefault(v => v.Result.TaskId == data.Plan.MapTaskId)?.Result;
        return (modules,data,modulesMap,dataMap);
    }
}
