using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateEvaluationReferences(WorkspaceState s)
    {
        foreach (var (id, r) in s.EvaluationReferences)
        {
            Wire.Require(id == r.Id && r.RegisteredRevision > 0 && r.RegisteredRevision <= s.Revision && r.InputSha256 == Wire.Hash(Wire.Encode(r.Spec))
                && id == Wire.Id("evaluation-reference", r.ProtocolId, r.BasisResultId, r.ParentId ?? "", r.InputSha256), "Identidad/revisión/contenido de referencia alterados.");
            EvaluationReferenceProjection.Validate(s, r);
        }
        foreach (var (id, p) in s.ReferenceEvaluationPlans)
        {
            Wire.Require(id == p.Id && s.EvaluationResults.ContainsKey(p.SourceResultId) && s.EvaluationReferences.ContainsKey(p.ReferenceId) && s.Tasks.ContainsKey(p.TaskId), "Plan de referencia sin entrada/productor.");
            var source = s.EvaluationResults[p.SourceResultId]; var run = s.EvaluationRuns[source.RunId]; var task = s.Tasks[p.TaskId]; var upstream = s.Tasks[s.HypothesisPackages[run.PackageId!].TaskId];
            EvaluationReferenceProjection.Input(s, source, s.EvaluationReferences[p.ReferenceId], p.Spec);
            Wire.Require(p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec)) && id == Wire.Id("evaluation-reference-plan", source.Id, p.ReferenceId, p.InputSha256)
                && task.Kind == EvaluationReferenceProjection.Kind && task.Key == id && task.SnapshotId == upstream.SnapshotId && task.ProfileId == upstream.ProfileId
                && task.Generation == upstream.Generation && task.UnitPath == upstream.UnitPath && task.DependsOn.SequenceEqual([upstream.Id]) && task.EvidenceIds.Count == 0,
                "Plan de referencia mezcla muestra, dependencias o promueve evidencia.");
        }
        foreach (var (id, r) in s.ReferenceEvaluationResults)
        {
            Wire.Require(id == r.Id && s.ReferenceEvaluationPlans.ContainsKey(r.PlanId) && s.Tasks.ContainsKey(r.TaskId), "Comparación sin plan/productor.");
            var p = s.ReferenceEvaluationPlans[r.PlanId]; var task = s.Tasks[r.TaskId];
            Wire.Require(r.TaskId == p.TaskId && r.SourceResultId == p.SourceResultId && r.ReferenceId == p.ReferenceId && r.Version == EvaluationReferenceProjection.Version && r.Attempt >= 1 && r.Attempt <= task.Attempts, "Comparación mezcla entrada/intento/versión.");
            var expected = EvaluationReferenceProjection.Build(s, s.EvaluationResults[p.SourceResultId], s.EvaluationReferences[p.ReferenceId], p.Spec, r.Budget);
            Wire.Require(Wire.Encode(expected) == Wire.Encode(r.Measurement) && id == Wire.Id(task.Id, r.Attempt.ToString(CultureInfo.InvariantCulture), p.Id, Wire.Encode(r.Budget), Wire.Encode(expected)), "Comparación original/adjudicada o identidad alteradas.");
        }
    }
}
