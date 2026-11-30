using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateDocumentEvaluationState(WorkspaceState state)
    {
        foreach (var (id, protocol) in state.DocumentEvaluationProtocols)
        {
            DocumentEvaluationProjection.ValidateProtocol(protocol.Spec);
            Wire.Require(id == protocol.Id && protocol.Version == DocumentEvaluationProjection.Version
                && state.DocumentContextResults.ContainsKey(protocol.ContextResultId)
                && id == Wire.Id(protocol.Version, "protocol", protocol.ContextResultId, Wire.Encode(protocol.Spec))
                && protocol.RegisteredRevision > 0 && protocol.RegisteredRevision <= state.Revision,
                "Protocolo documental sin contexto, metodología o identidad coherentes.");
            Wire.Require(state.DocumentProposalPlans.Values.Where(p => p.Spec.ContextResultId == protocol.ContextResultId)
                .All(p => p.RegisteredRevision > protocol.RegisteredRevision), "Criterios documentales posteriores a la preparación de propuestas.");
        }
        foreach (var (id, run) in state.DocumentEvaluationRuns)
        {
            Wire.Require(state.DocumentEvaluationProtocols.TryGetValue(run.ProtocolId, out var protocol), "Salida documental sin protocolo.");
            Wire.Require(id == run.Id && id == DocumentEvaluationProjection.RunId(protocol, run.VariantKey) && run.Claims is not null
                && run.RegisteredRevision > protocol.RegisteredRevision && run.RegisteredRevision <= state.Revision, "Salida documental sin variante o revisión válida.");
            if (run.Outcome == "Frozen")
            {
                Wire.Require(run.ProposalResultId is not null && state.DocumentProposalResults.ContainsKey(run.ProposalResultId), "Salida congelada sin expediente documental.");
                var proposal = state.DocumentProposalResults[run.ProposalResultId];
                var plan = state.DocumentProposalPlans[proposal.PlanId];
                Wire.Require(plan.Spec.ContextResultId == protocol.ContextResultId && plan.RegisteredRevision > protocol.RegisteredRevision
                    && proposal.RegisteredRevision < run.RegisteredRevision && run.ReasonCode is null
                    && run.OutputSha256 == Wire.Hash(Wire.Encode(proposal))
                    && Wire.Encode(run.Claims) == Wire.Encode(DocumentEvaluationProjection.Claims(id, proposal)), "Salida documental congelada alterada o de otro contexto.");
            }
            else Wire.Require(run.Outcome is "Failed" or "Cancelled" or "NoOutput" && HypothesisProjection.Key(run.ReasonCode)
                && run.ProposalResultId is null && run.OutputSha256 is null && run.Claims.Count == 0, "Variante documental sin salida incoherente.");
        }
        foreach (var (id, plan) in state.DocumentEvaluationPlans)
        {
            Wire.Require(state.DocumentEvaluationRuns.TryGetValue(plan.RunId, out var run) && run.Outcome == "Frozen", "Dictámenes documentales sin salida congelada.");
            DocumentEvaluationProjection.ValidateReview(state, run, plan.Spec);
            var producer = state.Tasks[state.DocumentProposalResults[run.ProposalResultId!].TaskId];
            Wire.Require(id == plan.Id && id == Wire.Id(DocumentEvaluationProjection.Version, "review", run.Id, Wire.Encode(plan.Spec))
                && state.Tasks.TryGetValue(plan.TaskId, out var task) && task.Kind == DocumentEvaluationProjection.Kind && task.Key == id
                && task.SnapshotId == producer.SnapshotId && task.ProfileId == producer.ProfileId && task.Generation == producer.Generation
                && task.UnitPath is null && task.DependsOn.SequenceEqual(new[] { producer.Id }) && task.EvidenceIds.Count == 0
                && plan.RegisteredRevision > run.RegisteredRevision && plan.RegisteredRevision <= state.Revision,
                "Plan de medición documental alterado o dictamen promovido a evidencia.");
        }
        foreach (var (id, result) in state.DocumentEvaluationResults)
        {
            Wire.Require(state.DocumentEvaluationPlans.TryGetValue(result.PlanId, out var plan), "Medición documental sin plan.");
            var task = state.Tasks[plan.TaskId];
            var expected = DocumentEvaluationProjection.Build(state, state.DocumentEvaluationRuns[plan.RunId], plan.Spec, result.Budget);
            Wire.Require(id == result.Id && result.Version == DocumentEvaluationProjection.Version && result.RunId == plan.RunId
                && result.TaskId == task.Id && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && Wire.Encode(result.Measurement) == Wire.Encode(expected)
                && id == Wire.Id(task.Id, result.Attempt.ToString(CultureInfo.InvariantCulture), plan.Id, Wire.Encode(result.Budget), Wire.Encode(expected)),
                "Conteos, límites, umbrales o identidad de medición documental alterados.");
        }
    }
}
