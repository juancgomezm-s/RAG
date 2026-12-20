namespace Rag.Core;

public sealed partial class WorkspaceStore
{
    private static void ValidateHypothesisState(WorkspaceState state)
    {
        var suggestedReports = new Dictionary<string, HypothesisSuggestionReport>(StringComparer.Ordinal);
        var ruleCandidateReports = new Dictionary<string, RuleCandidateReport>(StringComparer.Ordinal);
        foreach (var (id, plan) in state.HypothesisPlans)
        {
            Wire.Require(id == plan.Id && state.ExploreResults.ContainsKey(plan.ExploreResultId) && state.Tasks.ContainsKey(plan.TaskId), "Plan de hipótesis sin entrada/productor.");
            var result = state.ExploreResults[plan.ExploreResultId]; var task = state.Tasks[plan.TaskId];
            var inputTask = state.Tasks[result.TaskId];
            var originMapId = plan.SuggestedBy?.MemberAssignmentMapId ?? plan.GeneratedBy?.MemberAssignmentMapId;
            var allowedHypothesisEvidence = HypothesisProjection.AllowedEvidence(state, result, originMapId, historical: true);
            if (plan.SuggestedBy?.Version == ObservedHypothesisProjection.Version)
                ObservedHypothesisProjection.Allow(state,result,plan.Spec,plan.SuggestedBy,allowedHypothesisEvidence);
            HypothesisProjection.ValidateSpec(plan.Spec, allowedHypothesisEvidence);
            var expectedTaskDependencies = new List<string> { result.TaskId };
            if ((plan.SuggestedBy?.Version is RuleCandidateBuilder.MemberAssignmentVersion
                    or RuleCandidateBuilder.FinalizationVersion or RuleCandidateBuilder.Version)
                && originMapId is not null)
            {
                Wire.Require(originMapId is not null, "El origen con mapa del plan requiere ID de mapa de asignaciones.");
                var mapId = originMapId!;
                Wire.Require(state.MemberAssignmentMaps.TryGetValue(mapId, out var selectedMap)
                    && selectedMap is not null && selectedMap.SnapshotId == inputTask.SnapshotId
                    && selectedMap.ProfileId == inputTask.ProfileId && selectedMap.Generation == inputTask.Generation,
                    "El origen del plan no conserva el mapa de asignaciones exacto.");
                expectedTaskDependencies.Add(state.MemberAssignmentMaps[mapId].TaskId);
            }
            else if (plan.GeneratedBy is null) Wire.Require(originMapId is null,
                "Un origen distinto de RuleCandidates v3/v4/v5 no puede referir mapa de asignaciones.");
            else
            {
                Wire.Require(plan.SuggestedBy is null,
                    "Una procedencia generativa no puede mezclarse con SuggestedBy.");
                if (originMapId is not null)
                {
                    Wire.Require(state.MemberAssignmentMaps.TryGetValue(originMapId, out var generatedMap)
                        && generatedMap.SnapshotId == inputTask.SnapshotId && generatedMap.ProfileId == inputTask.ProfileId
                        && generatedMap.Generation == inputTask.Generation,
                        "La procedencia generativa no conserva el mapa de asignaciones histórico.");
                    expectedTaskDependencies.Add(state.MemberAssignmentMaps[originMapId].TaskId);
                }
            }
            var expectedPlanId = plan.GeneratedBy is null
                ? HypothesisSuggestionBuilder.PlanId(result.Id, plan.InputSha256, plan.SupersedesPackageId, plan.SuggestedBy)
                : Wire.Id("abl-code-synthesis-hypothesis/1", result.Id, plan.InputSha256, plan.SupersedesPackageId ?? "", Wire.Encode(plan.GeneratedBy));
            Wire.Require(result.Analysis.Complete && plan.InputSha256 == Wire.Hash(Wire.Encode(plan.Spec)) && id == expectedPlanId
                && task.Kind == HypothesisProjection.Kind && task.Key == id && task.UnitPath == result.RootPath && task.DependsOn.SequenceEqual(expectedTaskDependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                && task.SnapshotId == inputTask.SnapshotId && task.ProfileId == inputTask.ProfileId && task.Generation == inputTask.Generation
                && plan.CreatedRevision >= 0 && plan.CreatedRevision <= state.Revision, "Plan mezcla contenido/recorrido/pregunta.");
            if (plan.SuggestedBy is { } origin)
            {
                Wire.Require(origin.SelectedKeys is not null
                    && origin.SelectedKeys.SequenceEqual(origin.SelectedKeys.Order(StringComparer.Ordinal)), "Procedencia o seleccion de sugerencia invalida.");
                if (origin.Version == HypothesisSuggestionBuilder.Version)
                {
                    var reportKey = Wire.Id(result.Id, Wire.Encode(origin.Limits));
                    if (!suggestedReports.TryGetValue(reportKey, out var report))
                    { report = HypothesisSuggestionBuilder.Build(state, result, origin.Limits); suggestedReports.Add(reportKey, report); }
                    var selected = HypothesisSuggestionBuilder.Select(report, origin.SelectedKeys);
                    Wire.Require(report.Id == origin.ReportId && Wire.Encode(selected) == Wire.Encode(plan.Spec), "La sugerencia o su seleccion cambio.");
                }
                else if (origin.Version is RuleCandidateBuilder.Version or RuleCandidateBuilder.FinalizationVersion
                    or RuleCandidateBuilder.PreviousVersion or RuleCandidateBuilder.Version2
                    or RuleCandidateBuilder.MemberAssignmentVersion)
                {
                    var isCurrentRuleVersion = origin.Version == RuleCandidateBuilder.Version;
                    var isFinalizationRuleVersion = origin.Version == RuleCandidateBuilder.FinalizationVersion;
                    var isMemberAssignmentVersion = origin.Version == RuleCandidateBuilder.MemberAssignmentVersion;
                    Wire.Require(isCurrentRuleVersion || isFinalizationRuleVersion
                        || isMemberAssignmentVersion && origin.MemberAssignmentMapId is not null
                        || !isMemberAssignmentVersion && origin.MemberAssignmentMapId is null,
                        "El ID de mapa de asignaciones no corresponde a la versión del reporte de candidatos.");
                    var limits = new RuleCandidateLimits(origin.Limits.MaxBindings, origin.Limits.MaxCandidates,
                        origin.Limits.MaxReferences, origin.Limits.MaxParents);
                    var reportKey = Wire.Id(result.Id, Wire.Encode(limits), origin.Version, origin.MemberAssignmentMapId ?? "");
                    if (!ruleCandidateReports.TryGetValue(reportKey, out var report))
                    {
                        report = isCurrentRuleVersion
                            ? origin.MemberAssignmentMapId is null
                                ? RuleCandidateBuilder.Build(state, result, limits, CancellationToken.None, historical: true).Report
                                : RuleCandidateBuilder.BuildWithMemberAssignments(state, result, limits, origin.MemberAssignmentMapId,
                                    CancellationToken.None, historical: true).Report
                            : isFinalizationRuleVersion
                                ? RuleCandidateBuilder.BuildVersion4(state, result, limits, origin.MemberAssignmentMapId,
                                    CancellationToken.None, historical: true).Report
                            : isMemberAssignmentVersion
                                ? RuleCandidateBuilder.BuildVersion3(state, result, limits, origin.MemberAssignmentMapId!,
                                    CancellationToken.None, historical: true).Report
                                : origin.Version == RuleCandidateBuilder.Version2
                                    ? RuleCandidateBuilder.BuildVersion2(state, result, limits, CancellationToken.None, historical: true).Report
                                    : RuleCandidateBuilder.BuildPrevious(state, result, limits, CancellationToken.None, historical: true).Report;
                        ruleCandidateReports.Add(reportKey, report);
                    }
                    var selected = RuleCandidateBuilder.ToHypothesisSpec(report, origin.SelectedKeys);
                    Wire.Require(report.Complete && report.Id == origin.ReportId && Wire.Encode(selected) == Wire.Encode(plan.Spec),
                        "El reporte o seleccion de candidato de regla cambio.");
                }
                else if (origin.Version == ObservedHypothesisProjection.Version)
                    Wire.Require(Wire.Encode(ObservedHypothesisProjection.Select(state,result,origin))==Wire.Encode(plan.Spec),"Relación candidata modificada.");
                else Wire.Require(false, "Version de procedencia de sugerencia desconocida.");
            }
            if (plan.GeneratedBy is { } generated)
            {
                Wire.Require(state.AblCodeSynthesisPlans is not null && state.AblCodeSynthesisPlans.ContainsKey(generated.PlanId)
                    && state.AblCodeSynthesisReports is not null && state.AblCodeSynthesisReports.ContainsKey(generated.ReportId),
                    "La procedencia generativa no refiere plan/reporte persistido.");
                var synthesisPlan = state.AblCodeSynthesisPlans![generated.PlanId];
                var synthesisReport = state.AblCodeSynthesisReports![generated.ReportId];
                Wire.Require(generated.Version == (synthesisPlan.PartitionManifestId is null
                        ? Workspace.AblCodeSynthesisVersion : AblCodeSynthesisPartitionManifest.PartitionGeneratedByVersion),
                    "Version de procedencia generativa incompatible con el alcance del plan.");
                ValidatePartitionGeneratedBinding(generated, synthesisPlan);
                Wire.Require(generated.PlanId == synthesisPlan.Id && generated.ReportId == synthesisReport.Id
                    && synthesisReport.PlanId == synthesisPlan.Id && synthesisPlan.ExploreResultId == result.Id
                    && synthesisPlan.SnapshotId == inputTask.SnapshotId && synthesisPlan.ProfileId == inputTask.ProfileId
                    && synthesisPlan.Generation == inputTask.Generation && synthesisPlan.InputSha256 == synthesisReport.InputSha256
                    && synthesisReport.State == "Complete" && synthesisReport.Complete && synthesisReport.Spec is not null
                    && generated.ProtocolId == synthesisPlan.ProtocolId && generated.VariantKey == synthesisPlan.VariantKey
                    && generated.MemberAssignmentMapId == synthesisPlan.MemberAssignmentMapId
                    && generated.GeneratorFingerprint == Wire.Hash(Wire.Encode(synthesisPlan.Generator))
                    && generated.ReportSha256 == Wire.Hash(Wire.Encode(synthesisReport))
                    && generated.SelectedKeys is { Count: > 0 }
                    && generated.SelectedKeys.Distinct(StringComparer.Ordinal).Count() == generated.SelectedKeys.Count
                    && generated.SelectedKeys.SequenceEqual(generated.SelectedKeys.Order(StringComparer.Ordinal)),
                    "Procedencia generativa alterada o de otra activación.");
                var selectedSpec = synthesisReport.Spec!.Candidates.Where(candidate => generated.SelectedKeys.Contains(candidate.Key, StringComparer.Ordinal))
                    .OrderBy(candidate => candidate.Key, StringComparer.Ordinal).ToList();
                Wire.Require(selectedSpec.Count == generated.SelectedKeys.Count && Wire.Encode(selectedSpec) == Wire.Encode(plan.Spec.Candidates),
                    "La selección de hipótesis no reproduce el reporte generado.");
                var exactEvidence = synthesisReport.Citations.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal);
                Wire.Require(plan.Spec.Candidates.SelectMany(candidate => candidate.Aspects).SelectMany(aspect => aspect.EvidenceIds)
                    .All(exactEvidence.Contains), "La procedencia generativa usa evidencia ajena a sus citas físicas.");
            }
            if (plan.SupersedesPackageId is { } old) Wire.Require(state.HypothesisPackages.TryGetValue(old, out var previous) && previous.ExploreResultId == result.Id, "Sustitución de otro recorrido/versión inexistente.");
        }
        Wire.Require(state.HypothesisPackages.Values.Where(p => p.SupersedesPackageId is not null).GroupBy(p => p.SupersedesPackageId).All(g => g.Count() == 1), "Dos versiones sustituyen simultáneamente el mismo expediente.");
        foreach (var (id, p) in state.HypothesisPackages)
        {
            Wire.Require(id == p.Id && state.Tasks.ContainsKey(p.TaskId) && state.HypothesisPlans.ContainsKey(p.PlanId), "Expediente sin identidad/productor/plan.");
            var task = state.Tasks[p.TaskId]; var plan = state.HypothesisPlans[p.PlanId]; var result = state.ExploreResults[plan.ExploreResultId]; p.Limits.Validate();
            Wire.Require(task.Id == plan.TaskId && p.ExploreResultId == result.Id && p.Attempt >= 1 && p.Attempt <= task.Attempts && p.Version == HypothesisProjection.Version
                && p.SupersedesPackageId == plan.SupersedesPackageId && p.CreatedRevision >= 0 && p.CreatedRevision <= state.Revision, "Expediente mezcla procedencia/intento/sustitución.");
            var expected = HypothesisProjection.Build(plan, result, p.Limits);
            var normalized = p.Model with { Candidates = p.Model.Candidates.Select(c => c with { EvidenceId = null, Fields = c.Fields.Select(f => f with { EvidenceId = null }).ToList() }).ToList() };
            Wire.Require(Wire.Encode(expected) == Wire.Encode(normalized) && id == Wire.Id(task.Id, p.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), plan.Id, Wire.Encode(p.Model), Wire.Encode(p.Limits)), "Propuestas/desconocidos/dependencias o identidad alterados.");
            foreach (var c in p.Model.Candidates)
            {
                var sources = c.Fields.SelectMany(f => f.SourceEvidenceIds).Distinct().Order(StringComparer.Ordinal).ToList();
                ValidateHypothesisEvidence(state, c.EvidenceId, sources, task.Id, p.Attempt);
                foreach (var f in c.Fields) ValidateHypothesisEvidence(state, f.EvidenceId, f.SourceEvidenceIds, task.Id, p.Attempt);
            }
            if (state.HypothesisPackages.Values.Any(next => next.SupersedesPackageId == p.Id))
                Wire.Require(task.EvidenceIds.All(e => state.Evidence[e].Obsolete), "Expediente sustituido conserva evidencia propia vigente.");
        }
        foreach (var (id, plan) in state.HypothesisContrastPlans)
        {
            Wire.Require(id == plan.Id && state.HypothesisPackages.ContainsKey(plan.PackageId) && state.Tasks.ContainsKey(plan.TaskId), "Plan de contraste sin expediente/productor.");
            var p = state.HypothesisPackages[plan.PackageId]; var task = state.Tasks[plan.TaskId]; HypothesisProjection.ValidateContrast(plan.Spec, p);
            Wire.Require(plan.InputSha256 == Wire.Hash(Wire.Encode(plan.Spec)) && id == Wire.Id("hypothesis-contrast", p.Id, plan.InputSha256)
                && task.Kind == HypothesisProjection.ContrastKind && task.Key == id && task.DependsOn.SequenceEqual([p.TaskId])
                && task.SnapshotId == state.Tasks[p.TaskId].SnapshotId && task.ProfileId == state.Tasks[p.TaskId].ProfileId && task.Generation == state.Tasks[p.TaskId].Generation, "Contraste mezcla contenido/entradas.");
        }
        foreach (var (id, c) in state.HypothesisContrasts)
        {
            Wire.Require(id == c.Id && state.HypothesisContrastPlans.ContainsKey(c.PlanId) && state.Tasks.ContainsKey(c.TaskId), "Contraste sin identidad/plan/productor.");
            var plan = state.HypothesisContrastPlans[c.PlanId]; var p = state.HypothesisPackages[plan.PackageId]; var spec = plan.Spec; var task = state.Tasks[c.TaskId];
            Wire.Require(c.TaskId == plan.TaskId && c.PackageId == p.Id && c.Attempt >= 1 && c.Attempt <= task.Attempts
                && c.LeftCandidateId == p.Model.Candidates.Single(x => x.Key == spec.LeftKey).Id && c.RightCandidateId == p.Model.Candidates.Single(x => x.Key == spec.RightKey).Id
                && c.Category == spec.Category && c.Note == spec.Note && c.TechnicalReviewer == spec.TechnicalReviewer && c.SourceEvidenceIds.SequenceEqual(spec.EvidenceIds)
                && c.State == "TechnicalReviewPending" && id == Wire.Id(task.Id, c.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), plan.Id), "Contraste seleccionó autoridad o alteró propuestas/estado.");
            ValidateHypothesisEvidence(state, c.EvidenceId, c.SourceEvidenceIds, task.Id, c.Attempt);
        }
    }
    private static void ValidateHypothesisEvidence(WorkspaceState state, string? evidenceId, List<string> sourceIds, string taskId, int attempt)
    {
        if (sourceIds.Count == 0) { Wire.Require(evidenceId is null, "Hipótesis sin fuentes recibió evidencia ficticia."); return; }
        Wire.Require(evidenceId is not null && state.Evidence.TryGetValue(evidenceId, out _), "Hipótesis sin evidencia propia."); var e = state.Evidence[evidenceId]; var source = state.Evidence[sourceIds[0]];
        Wire.Require(e.Support == Support.Inferido && e.Location == source.Location && e.UnitPath == source.UnitPath && e.ProducerTaskId == taskId && e.ProducerAttempt == attempt,
            "Hipótesis mezcla sustento/localizador/productor.");
    }
}
