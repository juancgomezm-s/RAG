using System.Globalization;

namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateEvaluationState(WorkspaceState s)
    {
        foreach (var (id, p) in s.EvaluationProtocols)
        {
            Wire.Require(id == p.Id && s.Snapshots.ContainsKey(p.SnapshotId), "Protocolo sin instantánea/identidad.");
            var snapshot = s.Snapshots[p.SnapshotId]; HypothesisEvaluationProjection.ValidateProtocol(p.Spec);
            Wire.Require(p.ProfileId == snapshot.Profile.Fingerprint && p.Generation >= 1 && p.Generation <= s.SourceGenerations[snapshot.SourceId]
                && p.RegisteredRevision > 0 && p.RegisteredRevision <= s.Revision && p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec))
                && id == Wire.Id("evaluation-protocol", snapshot.Id, p.Generation.ToString(CultureInfo.InvariantCulture), p.InputSha256), "Protocolo mezcla revisión/perfil/contenido.");
            Wire.Require(s.HypothesisPackages.Values.Where(x => s.Tasks[x.TaskId].SnapshotId == p.SnapshotId && s.Tasks[x.TaskId].Generation == p.Generation)
                .All(x => x.CreatedRevision > p.RegisteredRevision), "Compromiso de referencia/criterios posterior o sin orden verificable respecto a la salida.");
            Wire.Require(s.HypothesisPlans.Values.Where(x => s.Tasks[x.TaskId].SnapshotId == p.SnapshotId && s.Tasks[x.TaskId].Generation == p.Generation)
                .All(x => x.CreatedRevision > p.RegisteredRevision), "Las propuestas se prepararon antes del compromiso de referencia/criterios.");
        }
        foreach (var (id, r) in s.EvaluationRuns)
        {
            Wire.Require(id == r.Id && s.EvaluationProtocols.ContainsKey(r.ProtocolId), "Run de evaluación sin protocolo.");
            var p = s.EvaluationProtocols[r.ProtocolId]; Wire.Require(p.Spec.Variants.Any(v => v.Key == r.VariantKey)
                && id == Wire.Id("evaluation-run", p.Id, r.VariantKey) && r.Claims is not null && r.RegisteredRevision >= 0 && r.RegisteredRevision <= s.Revision, "Run no previsto/identidad o afirmaciones inválidas.");
            if (r.Outcome == "Frozen")
            {
                Wire.Require(r.PackageId is not null && s.HypothesisPackages.ContainsKey(r.PackageId), "Run congelado sin expediente.");
                var package = s.HypothesisPackages[r.PackageId]; var task = s.Tasks[package.TaskId];
                Wire.Require(task.SnapshotId == p.SnapshotId && task.ProfileId == p.ProfileId && task.Generation == p.Generation && package.CreatedRevision > p.RegisteredRevision
                    && r.ReasonCode is null && r.OutputSha256 == Wire.Hash(Wire.Encode(package))
                    && Wire.Encode(r.Claims) == Wire.Encode(HypothesisEvaluationProjection.Claims(id, package)), "Salida congelada alterada o de otra activación.");
            }
            else Wire.Require(r.Outcome is "Failed" or "Cancelled" or "NoOutput" && HypothesisProjection.Key(r.ReasonCode)
                && r.PackageId is null && r.OutputSha256 is null && r.Claims.Count == 0, "Resultado sin salida inválido.");
        }
        foreach (var (id, p) in s.EvaluationPlans)
        {
            Wire.Require(id == p.Id && s.EvaluationRuns.TryGetValue(p.RunId, out var r) && r.Outcome == "Frozen" && s.Tasks.ContainsKey(p.TaskId), "Plan de medición sin salida/productor.");
            var run = s.EvaluationRuns[p.RunId]; var protocol = s.EvaluationProtocols[run.ProtocolId]; var task = s.Tasks[p.TaskId];
            HypothesisEvaluationProjection.ValidateSpec(p.Spec, run, protocol);
            Wire.Require(p.InputSha256 == Wire.Hash(Wire.Encode(p.Spec)) && id == Wire.Id("evaluation-plan", run.Id, p.InputSha256)
                && task.Kind == HypothesisEvaluationProjection.Kind && task.Key == id && task.SnapshotId == protocol.SnapshotId && task.ProfileId == protocol.ProfileId
                && task.Generation == protocol.Generation && task.UnitPath == s.Tasks[s.HypothesisPackages[run.PackageId!].TaskId].UnitPath
                && task.DependsOn.SequenceEqual([s.HypothesisPackages[run.PackageId!].TaskId]) && task.EvidenceIds.Count == 0,
                "Plan de medición mezcla entrada/procedencia o promueve dictamen a evidencia.");
        }
        foreach (var (id, r) in s.EvaluationResults)
        {
            Wire.Require(id == r.Id && s.EvaluationPlans.ContainsKey(r.PlanId) && s.Tasks.ContainsKey(r.TaskId), "Medición sin plan/productor.");
            var plan = s.EvaluationPlans[r.PlanId]; var run = s.EvaluationRuns[plan.RunId]; var task = s.Tasks[r.TaskId]; r.Budget.Validate();
            Wire.Require(r.TaskId == plan.TaskId && r.RunId == run.Id && r.Attempt >= 1 && r.Attempt <= task.Attempts && r.Version == HypothesisEvaluationProjection.Version,
                "Medición mezcla run/intento/versión.");
            var expected = HypothesisEvaluationProjection.Build(s.EvaluationProtocols[run.ProtocolId], run, plan.Spec, r.Budget);
            Wire.Require(Wire.Encode(expected) == Wire.Encode(r.Measurement) && id == Wire.Id(task.Id, r.Attempt.ToString(CultureInfo.InvariantCulture), plan.Id, Wire.Encode(r.Budget), Wire.Encode(expected)),
                "Conteos, denominadores, criterios o identidad de medición alterados.");
        }
    }
}
