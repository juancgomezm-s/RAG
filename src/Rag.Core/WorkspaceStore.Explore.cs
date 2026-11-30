namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateExploreState(WorkspaceState state)
    {
        foreach (var (id, plan) in state.ExplorePlans)
        {
            Wire.Require(id == plan.Id && state.DynamicMaps.TryGetValue(plan.DynamicMapId, out _) && state.DataMaps.TryGetValue(plan.DataMapId, out _), "Plan de exploración sin entradas.");
            var dynamic = state.DynamicMaps[plan.DynamicMapId]; var data = state.DataMaps[plan.DataMapId];
            Wire.Require(plan.Id == Wire.Id("explore-plan", dynamic.Id, data.Id, plan.Direction, Wire.Encode(plan.Roots)) && plan.Direction is "incoming" or "outgoing" or "both"
                && plan.SnapshotId == dynamic.SnapshotId && plan.ProfileId == dynamic.ProfileId && plan.Generation == dynamic.Generation
                && data.SnapshotId == plan.SnapshotId && data.ProfileId == plan.ProfileId && data.Generation == plan.Generation && dynamic.Graph.Complete, "Plan mezcla identidad/revisión/dirección/entradas parciales.");
            var structureId = state.ContractMaps[state.ValueMaps[state.ModuleMaps[dynamic.ModuleMapId].ValueMapId].ContractMapId].StructureMapId;
            Wire.Require(state.SchemaMaps[data.SchemaMapId].StructureMapId == structureId && plan.Roots.Count is >= 1 and <= 10000
                && plan.Roots.SequenceEqual(plan.Roots.Distinct().Order(StringComparer.Ordinal)) && plan.RootTaskIds.Count == plan.Roots.Count, "Plan sin conjunto de entradas estable.");
            var paths = dynamic.UnitResultIds.Select(unitId => state.DynamicUnits[unitId].UnitPath).ToHashSet(StringComparer.Ordinal);
            Wire.Require(plan.Roots.All(paths.Contains) && state.Tasks.TryGetValue(plan.GraphTaskId, out _), "Entrada o productor ajeno al plan.");
            var producer = state.Tasks[plan.GraphTaskId];
            Wire.Require(producer.Kind == AblExploreGraphBuilder.GraphKind && producer.SnapshotId == plan.SnapshotId && producer.ProfileId == plan.ProfileId && producer.Generation == plan.Generation
                && producer.DependsOn.Count == 2 && producer.DependsOn.Contains(dynamic.TaskId) && producer.DependsOn.Contains(data.TaskId)
                && producer.Key == Wire.Id(dynamic.Id, data.Id), "Plan de exploración sin productor/dependencias exactas.");
            for (var i = 0; i < plan.Roots.Count; i++)
            {
                Wire.Require(state.Tasks.TryGetValue(plan.RootTaskIds[i], out var task), "Entrada sin tarea persistente.");
                Wire.Require(task.Kind == AblExploreGraphBuilder.WalkKind && task.UnitPath == plan.Roots[i] && task.Key == plan.Id + ":" + task.UnitPath
                    && task.SnapshotId == plan.SnapshotId && task.ProfileId == plan.ProfileId && task.Generation == plan.Generation
                    && task.DependsOn.SequenceEqual([producer.Id]) && task.Priority == AblExploreGraphBuilder.Priority(state, dynamic, data, task.UnitPath), "Tarea de otra entrada/pregunta/prioridad.");
            }
        }
        foreach (var (id, graph) in state.ExploreGraphs)
        {
            Wire.Require(id == graph.Id && state.Tasks.TryGetValue(graph.TaskId, out _), "Mapa de investigación sin productor."); var task = state.Tasks[graph.TaskId]; graph.Limits.Validate();
            Wire.Require(state.DynamicMaps.ContainsKey(graph.DynamicMapId) && state.DataMaps.ContainsKey(graph.DataMapId), "Mapa de investigación sin entradas.");
            var dynamic = state.DynamicMaps[graph.DynamicMapId]; var data = state.DataMaps[graph.DataMapId];
            Wire.Require(task.Kind == AblExploreGraphBuilder.GraphKind && task.SnapshotId == graph.SnapshotId && task.ProfileId == graph.ProfileId && task.Generation == graph.Generation
                && graph.Attempt >= 1 && graph.Attempt <= task.Attempts && graph.Version == AblExploreGraphBuilder.Version
                && state.ExplorePlans.Values.Any(p => p.GraphTaskId == task.Id && p.DynamicMapId == dynamic.Id && p.DataMapId == data.Id), "Mapa de investigación mezcla procedencia/intento.");
            var expected = AblExploreGraphBuilder.Build(state, dynamic, data, graph.Limits);
            var normalized = graph.Graph with { Edges = graph.Graph.Edges.Select(e => e with { EvidenceId = "" }).ToList(), Needs = graph.Graph.Needs.Select(n => n with { EvidenceId = null }).ToList() };
            Wire.Require(Wire.Encode(expected) == Wire.Encode(normalized) && graph.Id == Wire.Id(task.Id, graph.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), dynamic.Id, data.Id, Wire.Encode(graph.Graph)), "Relaciones/preguntas/ciclos de investigación alterados.");
            foreach (var edge in graph.Graph.Edges) ValidateExploreEvidence(state, edge.EvidenceId, edge.SourceEvidenceId, task.Id, graph.Attempt);
            foreach (var need in graph.Graph.Needs)
                if (need.SourceEvidenceIds.Count > 0) { Wire.Require(need.EvidenceId is not null, "Pregunta sin evidencia inferida."); ValidateExploreEvidence(state, need.EvidenceId, need.SourceEvidenceIds[0], task.Id, graph.Attempt); }
                else Wire.Require(need.EvidenceId is null, "Pregunta de alcance sin bytes recibió evidencia ficticia.");
        }
        foreach (var (id, result) in state.ExploreResults)
        {
            Wire.Require(id == result.Id && state.Tasks.ContainsKey(result.TaskId) && state.ExplorePlans.ContainsKey(result.PlanId) && state.ExploreGraphs.ContainsKey(result.GraphId), "Recorrido sin identidad/entradas.");
            var task = state.Tasks[result.TaskId]; var plan = state.ExplorePlans[result.PlanId]; var graph = state.ExploreGraphs[result.GraphId]; result.Limits.Validate();
            Wire.Require(task.Kind == AblExploreGraphBuilder.WalkKind && plan.RootTaskIds.Contains(task.Id) && task.UnitPath == result.RootPath
                && task.DependsOn.SequenceEqual([graph.TaskId]) && graph.TaskId == plan.GraphTaskId && result.Attempt >= 1 && result.Attempt <= task.Attempts,
                "Recorrido de otra entrada/pregunta/intento.");
            AblExploreResult? previous = null;
            if (result.PreviousResultId is { } prior)
            {
                Wire.Require(state.ExploreResults.TryGetValue(prior, out previous) && previous.TaskId == result.TaskId && previous.PlanId == result.PlanId
                    && previous.GraphId == result.GraphId && previous.Attempt < result.Attempt && !previous.Analysis.Complete, "Checkpoint no anterior o de otro recorrido.");
            }
            var expected = AblExploreWalker.Advance(graph, result.RootPath, plan.Direction, result.Limits, previous);
            Wire.Require(Wire.Encode(expected) == Wire.Encode(result.Analysis) && result.Id == Wire.Id(task.Id, result.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), plan.Id,
                graph.Id, previous?.Id ?? "", Wire.Encode(result.Analysis), Wire.Encode(result.Limits)), "Visitas/fronteras/cursor/preguntas o identidad del recorrido alterados.");
            Wire.Require(result.EvidenceByArc.Count == result.Analysis.Arcs.Count, "Recorrido con evidencia faltante/adicional.");
            var edges = graph.Graph.Edges.ToDictionary(e => e.Id, StringComparer.Ordinal);
            foreach (var arc in result.Analysis.Arcs)
            { Wire.Require(result.EvidenceByArc.TryGetValue(arc.Id, out var evidenceId), "Paso de investigación sin evidencia."); ValidateExploreEvidence(state, evidenceId, edges[arc.EdgeId].EvidenceId, task.Id, result.Attempt); }
            if (task.Attempts == result.Attempt && task.State is WorkState.Resuelta or WorkState.Parcial)
                Wire.Require(task.State == (result.Analysis.Complete ? WorkState.Resuelta : WorkState.Parcial), "Recorrido truncado presentado como completo.");
        }
    }
    private static void ValidateExploreEvidence(WorkspaceState state, string id, string sourceId, string taskId, int attempt)
    {
        Wire.Require(state.Evidence.TryGetValue(id, out var evidence) && state.Evidence.ContainsKey(sourceId), "Investigación sin evidencia de origen."); var source = state.Evidence[sourceId];
        Wire.Require(evidence.Support == Support.Inferido && evidence.UnitPath == source.UnitPath && evidence.Location == source.Location
            && evidence.ProducerTaskId == taskId && evidence.ProducerAttempt == attempt, "Investigación mezcla evidencia/soporte/productor.");
    }
}
