using Rag.Core;

namespace Rag.Web;

internal sealed record CodeExplorationAugmentationInput(string SnapshotId, long Generation, string GraphId);

internal sealed partial class CodeWorkbench
{
    private sealed record ExplorationAugmentationTarget(AblSnapshotView Selected, AblExploreResult Result,
        AblExploreGraph Graph, AblExploreObjectRelations? ObjectMap, AblExploreBufferFieldMap? BufferMap);

    public object ExplorationAugmentationStatus(string snapshotId, string resultId, CodeSourceRevision configuration)
    {
        RequireAvailable();
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        var profile = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        var plans = _workspace!.ExplorePlans().Where(plan => plan.SnapshotId == snapshotId
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint && plan.Generation == selected.Generation)
            .Select(plan => plan.Id).ToHashSet(StringComparer.Ordinal);
        var resultView = _workspace.ExploreResults().SingleOrDefault(item => item.Current
            && item.Result.Id == resultId && plans.Contains(item.Result.PlanId));
        var result = resultView?.Result;
        var graphView = result is null ? null : _workspace.ExploreGraphs().SingleOrDefault(item => item.Current
            && item.Result.Id == result.GraphId && item.Result.SnapshotId == snapshotId
            && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint && item.Result.Generation == selected.Generation);
        var graph = graphView?.Result;
        var valid = !_readOnlyAnalysis && selected.Current && selected.Generation > 0 && profile.AnalysisCurrent == true
            && result is not null && graph is not null;
        var objectView = graph is null ? null : _workspace.ExploreObjectRelations(graph.Id);
        var bufferView = graph is null ? null : _workspace.ExploreBufferFields(graph.Id);
        var objectReady = objectView?.Current == true;
        var bufferReady = bufferView?.Current == true;
        var reason = _readOnlyAnalysis ? "El espacio de análisis es de solo lectura."
            : !selected.Current ? "La revisión ya no está activa."
            : profile.AnalysisCurrent != true ? "El perfil o la configuración no coinciden con la revisión."
            : result is null ? "El expediente no pertenece a la revisión y activación actuales."
            : graph is null ? "El grafo del expediente está obsoleto o no corresponde a la activación actual."
            : null;
        return new
        {
            canRun = valid && (!objectReady || !bufferReady),
            canRunObjectRelations = valid && objectView is null,
            canRunBufferFields = valid && bufferView is null,
            snapshotId,
            resultId,
            graphId = graph?.Id ?? result?.GraphId,
            generation = selected.Generation,
            configurationRevision = configuration.ConfigurationRevision ?? configuration.Number,
            objectRelations = new
            {
                state = objectView is null ? "missing" : !objectView.Current ? "stale"
                    : objectView.Result.Units.All(unit => unit.Complete) ? "ready" : "partial",
                current = objectView?.Current,
                resultId = objectView?.Result.Id,
                attempt = objectView?.Result.Attempt,
                units = objectView?.Result.Units.Count,
                graphId = objectView?.Result.GraphId,
                snapshotId = objectView?.Result.SnapshotId,
                profileId = objectView?.Result.ProfileId,
                generation = objectView?.Result.Generation,
                structureMapId = objectView?.Result.StructureMapId
            },
            bufferFields = new
            {
                state = bufferView is null ? "missing" : !bufferView.Current ? "stale"
                    : bufferView.Result.Units.All(unit => unit.Complete) ? "ready" : "partial",
                current = bufferView?.Current,
                resultId = bufferView?.Result.Id,
                attempt = bufferView?.Result.Attempt,
                units = bufferView?.Result.Units.Count,
                graphId = bufferView?.Result.GraphId,
                snapshotId = bufferView?.Result.SnapshotId,
                profileId = bufferView?.Result.ProfileId,
                generation = bufferView?.Result.Generation,
                structureMapId = bufferView?.Result.StructureMapId,
                dataMapId = bufferView?.Result.DataMapId,
                schemaMapId = bufferView?.Result.SchemaMapId
            },
            reason
        };
    }

    public object RunExplorationAugmentations(string routeSnapshotId, string resultId,
        CodeExplorationAugmentationInput input, CodeSourceRevision configuration, CancellationToken cancellation)
    {
        RequireAvailable();
        Wire.Require(!_readOnlyAnalysis, "El espacio de análisis es de solo lectura.");
        Wire.Require(input.SnapshotId == routeSnapshotId, "El snapshot de la ruta y el cuerpo no coinciden.");
        RequireConfiguredProfile(routeSnapshotId, configuration);
        var target = RequireCurrentAugmentationTarget(routeSnapshotId, resultId, input.GraphId, input.Generation, configuration);
        cancellation.ThrowIfCancellationRequested();

        var objectReport = target.ObjectMap is null
            ? _workspace!.RunExploreObjectRelations(target.Graph.Id, cancellation)
            : ExistingObjectReport(target.ObjectMap);
        if (cancellation.IsCancellationRequested)
            return AugmentationResponse("object-relations", routeSnapshotId, resultId, input.GraphId, input.Generation,
                objectReport, null, "Cancelada; se conservan los mapas confirmados.");

        // Fence the second write again: the source activation or graph may have advanced while OO ran.
        target = RequireCurrentAugmentationTarget(routeSnapshotId, resultId, input.GraphId, input.Generation, configuration);
        var bufferReport = target.BufferMap is null
            ? _workspace!.RunExploreBufferFields(target.Graph.Id, cancellation)
            : ExistingBufferReport(target.BufferMap);
        var stage = cancellation.IsCancellationRequested ? "cancelled"
            : objectReport.TaskState != "Resuelta" || bufferReport.TaskState != "Resuelta" ? "partial" : "ready";
        return AugmentationResponse(stage, routeSnapshotId, resultId, input.GraphId, input.Generation,
            objectReport, bufferReport, cancellation.IsCancellationRequested ? "Cancelada; se conservan los mapas confirmados."
                : stage == "partial" ? "Uno o ambos mapas quedaron parciales; no se reintentaron automáticamente." : null);
    }

    private ExplorationAugmentationTarget RequireCurrentAugmentationTarget(string snapshotId, string resultId,
        string graphId, long generation, CodeSourceRevision configuration)
    {
        Wire.Require(generation > 0, "La generación debe ser positiva.");
        var selected = Inspect(snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        Wire.Require(selected.Current && selected.Generation == generation,
            "El snapshot o su generación cambiaron; actualiza el explorador.");
        RequireConfiguredProfile(snapshotId, configuration);
        var profile = ProfileStatus(selected.Snapshot, selected.Current, configuration.Profile,
            configuration.AnalysisProfileExplicit != false);
        Wire.Require(profile.AnalysisCurrent == true, "El perfil o la configuración ya no coinciden con la revisión.");
        var planIds = _workspace!.ExplorePlans().Where(plan => plan.SnapshotId == snapshotId
            && plan.ProfileId == selected.Snapshot.Profile.Fingerprint && plan.Generation == generation)
            .Select(plan => plan.Id).ToHashSet(StringComparer.Ordinal);
        var result = _workspace.ExploreResults().SingleOrDefault(item => item.Current
            && item.Result.Id == resultId && item.Result.GraphId == graphId && planIds.Contains(item.Result.PlanId))?.Result;
        Wire.Require(result is not null, "El expediente dejó de estar vigente o pertenece a otro grafo.");
        var graph = _workspace.ExploreGraphs().SingleOrDefault(item => item.Current && item.Result.Id == graphId
            && item.Result.TaskId == _workspace.ExplorePlans().Single(plan => plan.Id == result.PlanId).GraphTaskId
            && item.Result.SnapshotId == snapshotId && item.Result.ProfileId == selected.Snapshot.Profile.Fingerprint
            && item.Result.Generation == generation)?.Result;
        Wire.Require(graph is not null, "El grafo dejó de estar vigente para este expediente.");
        var objectMap = _workspace.ExploreObjectRelations(graphId);
        var bufferMap = _workspace.ExploreBufferFields(graphId);
        return new(selected, result, graph, objectMap?.Current == true ? objectMap.Result : null,
            bufferMap?.Current == true ? bufferMap.Result : null);
    }

    private static AblObjectRelationRunReport ExistingObjectReport(AblExploreObjectRelations map) =>
        new(map.GraphId, map.Units.All(unit => unit.Complete) ? "Resuelta" : "Parcial", map.Id, false,
            map.Units.Count, "Mapa OO vigente ya existente; no se repitió.");

    private static AblBufferFieldRunReport ExistingBufferReport(AblExploreBufferFieldMap map) =>
        new(map.GraphId, map.Units.All(unit => unit.Complete) ? "Resuelta" : "Parcial", map.Id, false,
            map.Units.Count, "Mapa BUFFER-FIELD vigente ya existente; no se repitió.");

    private static object AugmentationResponse(string stage, string snapshotId, string resultId, string graphId,
        long generation, AblObjectRelationRunReport? objectRelations, AblBufferFieldRunReport? bufferFields, string? reason) =>
        new
        {
            stage,
            snapshotId,
            resultId,
            graphId,
            generation,
            objectRelations,
            bufferFields,
            reason
        };
}
