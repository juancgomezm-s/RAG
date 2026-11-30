using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateDocumentProposalState(WorkspaceState state)
    {
        foreach (var (id, plan) in state.DocumentProposalPlans)
        {
            DocumentProposalProjection.Validate(state, plan.Spec);
            var context = state.DocumentContextResults[plan.Spec.ContextResultId];
            var inputTask = state.Tasks[context.TaskId];
            Wire.Require(state.Tasks.TryGetValue(plan.TaskId, out var task) && id == plan.Id && plan.Version == DocumentProposalProjection.Version
                && id == Wire.Id(plan.Version, Wire.Encode(plan.Spec)) && task.Kind == DocumentProposalProjection.Kind && task.Key == id
                && task.SnapshotId == inputTask.SnapshotId && task.Generation == inputTask.Generation && task.UnitPath is null
                && task.DependsOn.SequenceEqual(new[] { context.TaskId }) && task.EvidenceIds.Count == 0
                && plan.RegisteredRevision > 0 && plan.RegisteredRevision <= state.Revision, "Identidad o dependencias del expediente documental alteradas.");
            if (plan.Spec.SupersedesResultId is { } prior)
                Wire.Require(state.DocumentProposalResults[prior].RegisteredRevision < plan.RegisteredRevision, "Revisión documental sin antecedente anterior al plan.");
        }
        foreach (var (id, result) in state.DocumentProposalResults)
        {
            Wire.Require(state.DocumentProposalPlans.TryGetValue(result.PlanId, out var plan), "Expediente documental sin plan.");
            var task = state.Tasks[plan.TaskId];
            var expected = DocumentProposalProjection.Build(state, plan);
            Wire.Require(id == result.Id && result.Version == DocumentProposalProjection.Version && result.TaskId == task.Id
                && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && result.RegisteredRevision > plan.RegisteredRevision && result.RegisteredRevision <= state.Revision
                && Wire.Encode(result.Report) == Wire.Encode(expected)
                && id == Wire.Id(task.Id, result.Attempt.ToString(CultureInfo.InvariantCulture), result.RegisteredRevision.ToString(CultureInfo.InvariantCulture), Wire.Encode(expected)),
                "Propuestas, citas, desconocidos, discrepancias o procedencia alterados.");
        }
    }
}
