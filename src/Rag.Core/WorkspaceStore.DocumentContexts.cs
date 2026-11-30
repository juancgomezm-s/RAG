using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateDocumentContextState(WorkspaceState state)
    {
        foreach (var (id, plan) in state.DocumentContextPlans)
        {
            DocumentContextProjection.Validate(state, plan.Spec);
            Wire.Require(state.Tasks.TryGetValue(plan.TaskId, out var task), "Plan de contexto sin tarea.");
            var inputs = plan.Spec.CorpusResultIds.Select(resultId => state.DocumentCorpusResults[resultId]).ToList();
            var anchor = state.DocumentCorpusPlans[inputs[0].PlanId];
            Wire.Require(id == plan.Id && plan.Version == DocumentContextProjection.Version
                && id == Wire.Id(plan.Version, Wire.Encode(plan.Spec))
                && task.Kind == DocumentContextProjection.Kind && task.Key == id
                && task.SnapshotId == anchor.SnapshotId && task.Generation == anchor.Generation && task.UnitPath is null
                && task.DependsOn.SequenceEqual(inputs.Select(c => c.TaskId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                && task.EvidenceIds.Count == 0 && plan.RegisteredRevision > 0 && plan.RegisteredRevision <= state.Revision,
                "Identidad o dependencias del contexto alteradas.");
        }
        foreach (var (id, result) in state.DocumentContextResults)
        {
            Wire.Require(state.DocumentContextPlans.TryGetValue(result.PlanId, out var plan), "Contexto sin plan.");
            var task = state.Tasks[plan.TaskId];
            var expected = DocumentContextProjection.Build(state, plan.Spec);
            Wire.Require(id == result.Id && result.Version == DocumentContextProjection.Version && result.TaskId == task.Id
                && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && Wire.Encode(result.Report) == Wire.Encode(expected)
                && id == Wire.Id(task.Id, result.Attempt.ToString(CultureInfo.InvariantCulture), Wire.Encode(expected)),
                "Texto, selección, citas o exclusiones del contexto alterados.");
        }
    }
}
