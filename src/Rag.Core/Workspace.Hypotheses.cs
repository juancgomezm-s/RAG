namespace Rag.Core;

public sealed partial class Workspace
{
    private static bool BaseCurrentHypothesis(WorkspaceState state, HypothesisPackage p) => CurrentAbl(state, p.TaskId, p.Attempt)
        && CurrentExploreResult(state, state.ExploreResults[p.ExploreResultId])
        && CurrentHypothesisAssignmentDependency(state, state.HypothesisPlans[p.PlanId]);
    private static bool CurrentHypothesisAssignmentDependency(WorkspaceState state, HypothesisPlan plan)
    {
        var origin = plan.SuggestedBy;
        if (origin?.Version == RuleCandidateBuilder.MemberAssignmentVersion
            || origin is { MemberAssignmentMapId: not null }
                && (origin.Version == RuleCandidateBuilder.FinalizationVersion || origin.Version == RuleCandidateBuilder.Version))
            return origin.MemberAssignmentMapId is { } mapId && CurrentMemberAssignmentMap(state, mapId);
        if (origin?.MemberAssignmentMapId is not null) return false;
        if (plan.GeneratedBy is not { } generated) return true;
        if (generated.Version is not (Workspace.AblCodeSynthesisVersion or AblCodeSynthesisPartitionManifest.PartitionGeneratedByVersion)
            || state.AblCodeSynthesisReports is null
            || !state.AblCodeSynthesisReports.ContainsKey(generated.ReportId))
            return false;
        var report = state.AblCodeSynthesisReports[generated.ReportId];
        if (report.PlanId != generated.PlanId || !Workspace.CurrentAblCodeSynthesisReport(state, report)
            || state.AblCodeSynthesisPlans is null
            || !state.AblCodeSynthesisPlans.ContainsKey(generated.PlanId)) return false;
        var synthesisPlan = state.AblCodeSynthesisPlans[generated.PlanId];
        if (generated.MemberAssignmentMapId != synthesisPlan.MemberAssignmentMapId
            || generated.PartitionManifestId != synthesisPlan.PartitionManifestId
            || generated.PartitionId != synthesisPlan.PartitionId
            || generated.PartitionCandidateKey != synthesisPlan.PartitionCandidateKey
            || (generated.Version == AblCodeSynthesisPartitionManifest.PartitionGeneratedByVersion)
                != (synthesisPlan.PartitionManifestId is not null)) return false;
        if (synthesisPlan.PartitionManifestId is not null
            && (!CurrentAblCodeSynthesisPartitionBinding(state, synthesisPlan)
                || generated.SelectedKeys is not { Count: 1 }
                || generated.SelectedKeys[0] != synthesisPlan.PartitionCandidateKey)) return false;
        return generated.MemberAssignmentMapId is null || CurrentMemberAssignmentMap(state, generated.MemberAssignmentMapId);
    }
    private static bool CurrentHypothesis(WorkspaceState state, HypothesisPackage p) => BaseCurrentHypothesis(state, p)
        && !state.HypothesisPackages.Values.Any(next => next.SupersedesPackageId == p.Id && BaseCurrentHypothesis(state, next));
    private static HypothesisPackage RequireHypothesis(WorkspaceState state, string id)
    { Wire.Require(state.HypothesisPackages.TryGetValue(id, out var p) && CurrentHypothesis(state, p), "Expediente desconocido/obsoleto/sustituido."); return p; }
    private static AblExploreResult HypothesisInput(WorkspaceState state, string id)
    { var r = RequireExploreResult(state, id); Wire.Require(r.Analysis.Complete, "Termine el recorrido técnico antes de proponer el expediente; sus preguntas siguen pendientes."); return r; }
    public HypothesisPlan PrepareHypothesis(string resultId, HypothesisSpec spec, string? supersedes = null) => _store.Update(state =>
        PrepareHypothesisInState(state, HypothesisInput(state, resultId), spec, supersedes, null));
    private HypothesisPlan PrepareHypothesisInState(WorkspaceState state, AblExploreResult result, HypothesisSpec spec,
        string? supersedes, HypothesisSuggestionOrigin? origin, HypothesisGeneratedBy? generatedBy = null)
    {
        var assignmentMapId = origin?.MemberAssignmentMapId ?? generatedBy?.MemberAssignmentMapId;
        if (origin?.Version == RuleCandidateBuilder.MemberAssignmentVersion
            || assignmentMapId is not null
                && (origin?.Version == RuleCandidateBuilder.FinalizationVersion || origin?.Version == RuleCandidateBuilder.Version))
            Wire.Require(assignmentMapId is not null && CurrentMemberAssignmentMap(state, assignmentMapId),
                "El mapa de asignaciones seleccionado es desconocido u obsoleto.");
        else if (generatedBy is null) Wire.Require(assignmentMapId is null, "El mapa de asignaciones solo se admite en RuleCandidates v3/v4/v5 o síntesis ABL.");
        else Wire.Require(assignmentMapId is null || CurrentMemberAssignmentMap(state, assignmentMapId),
            "El mapa de asignaciones generado quedó obsoleto.");
        if (generatedBy is not null)
        {
            Wire.Require(origin is null
                && state.AblCodeSynthesisPlans is not null && state.AblCodeSynthesisPlans.ContainsKey(generatedBy.PlanId)
                && state.AblCodeSynthesisReports is not null && state.AblCodeSynthesisReports.ContainsKey(generatedBy.ReportId),
                "Procedencia generativa incompleta o ajena a una salida reabierta exacta.");
            var generatedPlan = state.AblCodeSynthesisPlans![generatedBy.PlanId];
            var generatedReport = state.AblCodeSynthesisReports![generatedBy.ReportId];
            var partitioned = generatedPlan.PartitionManifestId is not null;
            Wire.Require(generatedBy.Version == (partitioned
                    ? AblCodeSynthesisPartitionManifest.PartitionGeneratedByVersion : Workspace.AblCodeSynthesisVersion)
                && generatedBy.PartitionManifestId == generatedPlan.PartitionManifestId
                && generatedBy.PartitionId == generatedPlan.PartitionId
                && generatedBy.PartitionCandidateKey == generatedPlan.PartitionCandidateKey,
                "GeneratedBy no conserva la versión/alcance de la partición del plan.");
            Wire.Require(generatedPlan.MemberAssignmentMapId == assignmentMapId
                && generatedReport.PlanId == generatedPlan.Id && generatedReport.State == "Complete"
                && generatedReport.Complete && generatedReport.Spec is not null
                && Wire.Hash(Wire.Encode(generatedReport)) == generatedBy.ReportSha256
                && generatedBy.SelectedKeys is { Count: > 0 }
                && generatedBy.SelectedKeys.SequenceEqual(generatedBy.SelectedKeys.Order(StringComparer.Ordinal)),
                "Procedencia generativa incompleta o ajena a una salida reabierta exacta.");
            var selected = generatedReport.Spec!.Candidates.Where(candidate => generatedBy.SelectedKeys.Contains(candidate.Key, StringComparer.Ordinal))
                .OrderBy(candidate => candidate.Key, StringComparer.Ordinal).ToList();
            Wire.Require(selected.Count == generatedBy.SelectedKeys.Count && Wire.Encode(selected) == Wire.Encode(spec.Candidates),
                "La selección de hipótesis generada no coincide con el reporte.");
            if (partitioned)
                Wire.Require(CurrentAblCodeSynthesisPartitionBinding(state, generatedPlan)
                    && generatedBy.SelectedKeys.Count == 1 && generatedBy.SelectedKeys[0] == generatedPlan.PartitionCandidateKey
                    && generatedReport.PartitionCandidateContextComplete == true,
                    "La selección no pertenece a la candidatura exacta de su partición.");
            var exactEvidence = generatedReport.Citations.Select(citation => citation.EvidenceId).ToHashSet(StringComparer.Ordinal);
            Wire.Require(spec.Candidates.SelectMany(candidate => candidate.Aspects).SelectMany(aspect => aspect.EvidenceIds)
                .All(exactEvidence.Contains), "La hipótesis generada cita evidencia fuera del contexto físico original.");
        }
        var allowed = HypothesisProjection.AllowedEvidence(state, result, assignmentMapId);
        if (origin?.Version == ObservedHypothesisProjection.Version)
            ObservedHypothesisProjection.Allow(state,result,spec,origin,allowed);
        HypothesisProjection.ValidateSpec(spec, allowed);
        if (supersedes is not null) Wire.Require(RequireHypothesis(state, supersedes).ExploreResultId == result.Id, "Solo se sustituye una versión del mismo recorrido.");
        Wire.Require(origin is null || generatedBy is null, "Una hipótesis no puede mezclar orígenes sugeridos y generados.");
        var hash = Wire.Hash(Wire.Encode(spec));
        var id = generatedBy is null ? HypothesisSuggestionBuilder.PlanId(result.Id, hash, supersedes, origin)
            : Wire.Id("abl-code-synthesis-hypothesis/1", result.Id, hash, supersedes ?? "", Wire.Encode(generatedBy));
        if (state.HypothesisPlans.TryGetValue(id, out var previous)) return previous;
        var dependencies = new List<string> { result.TaskId };
        if (assignmentMapId is not null) dependencies.Add(state.MemberAssignmentMaps[assignmentMapId].TaskId);
        var graph = state.ExploreGraphs[result.GraphId]; var task = Add(state, state.Snapshots[graph.SnapshotId], HypothesisProjection.Kind, id,
            "Materializar propuestas de hipótesis, sin aprobación de negocio " + HypothesisProjection.Version, result.RootPath, dependencies, 2, null);
        var plan = new HypothesisPlan(id, result.Id, hash, spec, supersedes, task.Id, origin, state.Revision + 1)
        { GeneratedBy = generatedBy };
        state.HypothesisPlans.Add(id, plan); return plan;
    }
    public HypothesisContrastPlan PrepareHypothesisContrast(string packageId, HypothesisContrastSpec spec) => _store.Update(state =>
    {
        var p = RequireHypothesis(state, packageId); HypothesisProjection.ValidateContrast(spec, p); var hash = Wire.Hash(Wire.Encode(spec)); var id = Wire.Id("hypothesis-contrast", p.Id, hash);
        if (state.HypothesisContrastPlans.TryGetValue(id, out var previous)) return previous;
        var task = state.Tasks[p.TaskId]; var producer = Add(state, state.Snapshots[task.SnapshotId], HypothesisProjection.ContrastKind, id,
            "Conservar contraste técnico explícito sin elegir autoridad", task.UnitPath, [task.Id], 2, null);
        var plan = new HypothesisContrastPlan(id, p.Id, hash, spec, producer.Id); state.HypothesisContrastPlans.Add(id, plan); return plan;
    });
    public HypothesisRunReport RunHypothesis(string planId, HypothesisLimits? limits = null, string owner = "hypothesis-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario"); Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease de hipótesis inválido.");
        var taskId = _store.Read(state =>
        {
            if (state.HypothesisPlans.TryGetValue(planId, out var plan))
            { HypothesisInput(state, plan.ExploreResultId); Wire.Require(CurrentHypothesisAssignmentDependency(state, plan), "El mapa de asignaciones seleccionado quedó obsoleto; vuelva a generar la propuesta."); if (plan.SupersedesPackageId is not null && !state.HypothesisPackages.Values.Any(p => p.PlanId == plan.Id)) RequireHypothesis(state, plan.SupersedesPackageId); return plan.TaskId; }
            Wire.Require(state.HypothesisContrastPlans.TryGetValue(planId, out var contrast), "Plan de hipótesis/contraste desconocido."); RequireHypothesis(state, contrast.PackageId); return contrast.TaskId;
        });
        var processed = 0; string? resultId = null;
        if (!cancellation.IsCancellationRequested)
        {
            var claim = Claim(owner, leaseSeconds, taskId: taskId);
            if (claim is not null)
            {
                resultId = claim.Kind == HypothesisProjection.Kind ? CompleteHypothesis(claim.Id, claim.ClaimToken!, planId, limits, cancellation)?.Id
                    : CompleteHypothesisContrast(claim.Id, claim.ClaimToken!, planId, cancellation)?.Id; processed = 1;
            }
        }
        return new(planId, processed, Tasks().Single(t => t.Task.Id == taskId).EffectiveState.ToString(), resultId, cancellation.IsCancellationRequested,
            "Propuestas y contrastes técnicos declarados, con referencias de evidencia; sin validar semántica, descubrir reglas automáticamente, aprobar/publicar negocio o aceptar F0/F1/F2.");
    }
    public HypothesisPackage? CompleteHypothesis(string id, string token, string planId, HypothesisLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate(); var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, HypothesisProjection.Kind); Wire.Require(state.HypothesisPlans.TryGetValue(planId, out var plan) && plan.TaskId == id, "Claim de otro expediente.");
            Wire.Require(CurrentHypothesisAssignmentDependency(state, plan), "El mapa de asignaciones seleccionado quedó obsoleto; no se publica una propuesta vencida.");
            var result = HypothesisInput(state, plan.ExploreResultId); if (plan.SupersedesPackageId is not null) RequireHypothesis(state, plan.SupersedesPackageId); return (Plan: plan, Result: result);
        });
        try
        {
            var draft = HypothesisProjection.Build(input.Plan, input.Result, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, HypothesisProjection.Kind); HypothesisInput(state, input.Result.Id);
                Wire.Require(CurrentHypothesisAssignmentDependency(state, input.Plan), "El mapa de asignaciones cambió antes de publicar la propuesta.");
                HypothesisPackage? previous = input.Plan.SupersedesPackageId is { } old ? RequireHypothesis(state, old) : null;
                string? Relation(List<string> sourceIds, string claim)
                { if (sourceIds.Count == 0) return null; var source = state.Evidence[sourceIds[0]]; return AddEvidenceInState(state, task.SnapshotId, source.UnitPath, source.Location, Support.Inferido, claim, task.Id, HypothesisProjection.Version).Id; }
                draft = draft with { Candidates = draft.Candidates.Select(c => c with {
                    EvidenceId = Relation(c.Fields.SelectMany(f => f.SourceEvidenceIds).Distinct().Order(StringComparer.Ordinal).ToList(), "Hipótesis declarada " + c.Id + "; evidencia referenciada, no validación de su contenido."),
                    Fields = c.Fields.Select(f => f with { EvidenceId = Relation(f.SourceEvidenceIds, "Aspecto propuesto " + f.Id + "; " + f.State + ", sin validación semántica.") }).ToList() }).ToList() };
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), input.Plan.Id, Wire.Encode(draft), Wire.Encode(limits));
                var result = new HypothesisPackage(resultId, task.Id, task.Attempts, input.Plan.Id, input.Result.Id, HypothesisProjection.Version, Now, input.Plan.SupersedesPackageId, draft, limits, state.Revision + 1);
                state.HypothesisPackages.Add(result.Id, result);
                if (previous is not null)
                {
                    var retired = state.Tasks[previous.TaskId].EvidenceIds.Concat(state.HypothesisContrasts.Values.Where(c => c.PackageId == previous.Id).Select(c => c.EvidenceId).OfType<string>()).ToHashSet(StringComparer.Ordinal);
                    foreach (var evidenceId in retired) state.Evidence[evidenceId] = state.Evidence[evidenceId] with { Obsolete = true };
                }
                foreach (var c in draft.Candidates) Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id + ":" + c.Id,
                    "Revisar hipótesis declarada y sus desconocidos", task.UnitPath, [task.Id], 10, "Referenciar evidencia no demuestra soporte semántico ni política aprobada.");
                var evidence = draft.Candidates.Select(c => c.EvidenceId).Concat(draft.Candidates.SelectMany(c => c.Fields).Select(f => f.EvidenceId)).OfType<string>().ToList();
                SetAblOutcome(task, WorkState.Resuelta, $"Expediente {resultId}: {draft.Candidates.Count} propuestas, preguntas abiertas conservadas.", evidence); return result;
            });
        }
        catch (HypothesisBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Sin expediente incompleto; entradas conservadas."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Expediente cancelado; sin publicar propuestas interrumpidas."); return null; }
    }
    public HypothesisContrast? CompleteHypothesisContrast(string id, string token, string planId, CancellationToken cancellation = default)
    {
        _store.Read(state => { RequireAblClaim(state, id, token, HypothesisProjection.ContrastKind); Wire.Require(state.HypothesisContrastPlans.TryGetValue(planId, out var p) && p.TaskId == id, "Claim de otro contraste."); RequireHypothesis(state, p.PackageId); return true; });
        if (cancellation.IsCancellationRequested) { Finish(id, token, WorkState.Parcial, "Contraste cancelado; sin publicar."); return null; }
        return _store.Update(state =>
        {
            var task = RequireAblClaim(state, id, token, HypothesisProjection.ContrastKind); Wire.Require(state.HypothesisContrastPlans.TryGetValue(planId, out var plan) && plan.TaskId == id, "Claim de otro contraste.");
            var p = RequireHypothesis(state, plan.PackageId); var spec = plan.Spec; HypothesisProjection.ValidateContrast(spec, p);
            var left = p.Model.Candidates.Single(c => c.Key == spec.LeftKey); var right = p.Model.Candidates.Single(c => c.Key == spec.RightKey); string? evidenceId = null;
            if (spec.EvidenceIds.Count > 0)
            { var source = state.Evidence[spec.EvidenceIds[0]]; evidenceId = AddEvidenceInState(state, task.SnapshotId, source.UnitPath, source.Location, Support.Inferido, "Contraste técnico declarado " + plan.Id + "; sin autoridad o aprobación de negocio.", task.Id, HypothesisProjection.Version).Id; }
            var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), plan.Id);
            var result = new HypothesisContrast(resultId, task.Id, task.Attempts, plan.Id, p.Id, left.Id, right.Id, spec.Category, spec.Note, spec.TechnicalReviewer, Now, spec.EvidenceIds, evidenceId, "TechnicalReviewPending");
            state.HypothesisContrasts.Add(result.Id, result); Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id,
                "Contraste pendiente: " + spec.Category, task.UnitPath, [task.Id], 10, "Conservar ambas propuestas sin seleccionar política/autoridad por defecto.");
            SetAblOutcome(task, WorkState.Resuelta, "Contraste registrado, revisión empresarial pendiente: " + result.Id, evidenceId is null ? [] : [evidenceId]); return result;
        });
    }
    public List<AblResultView<HypothesisPackage>> HypothesisPackages(bool all = false) => _store.Read(state => state.HypothesisPackages.Values.OrderBy(p => p.CreatedUtc)
        .Select(p => new AblResultView<HypothesisPackage>(p, CurrentHypothesis(state, p))).Where(p => all || p.Current).ToList());
    public HypothesisGraph HypothesisGraph(string packageId) => _store.Read(state =>
    {
        var p = RequireHypothesis(state, packageId); var contrasts = state.HypothesisContrasts.Values.Where(c => c.PackageId == p.Id && CurrentAbl(state, c.TaskId, c.Attempt)).OrderBy(c => c.CreatedUtc).ToList();
        return new HypothesisGraph(p.Id, p.Model.Candidates, contrasts, p.Model.DependencyCycles, p.Model.OpenQuestionIds,
            "Propuestas/contrastes declarados y relaciones candidatas; no semántica validada, autoridad elegida, operación ejecutable o publicación comercial.");
    });
    public List<HypothesisConcept> HypothesisConcepts(string packageId, string? name = null) => _store.Read(state =>
    {
        var p = RequireHypothesis(state, packageId); if (name is not null) HypothesisProjection.Text(name, 120);
        return p.Model.Candidates.GroupBy(c => c.Concept, StringComparer.OrdinalIgnoreCase)
            .Select(g => new HypothesisConcept(g.First().Concept, g.Select(c => c.Id).ToList(), g.SelectMany(c => c.Aliases).Distinct(StringComparer.OrdinalIgnoreCase).ToList()))
            .Where(g => name is null || g.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || g.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase)).OrderBy(g => g.Name, StringComparer.Ordinal).ToList();
    });
    public List<EvidenceRecord> HypothesisEvidence(string packageId, string key) => _store.Read(state =>
    {
        var p = RequireHypothesis(state, packageId); var c = p.Model.Candidates.SingleOrDefault(c => c.Key == key); Wire.Require(c is not null, "Candidato ajeno al expediente.");
        return c.Fields.SelectMany(f => f.SourceEvidenceIds.Concat(f.EvidenceId is null ? [] : [f.EvidenceId])).Concat(c.EvidenceId is null ? [] : [c.EvidenceId]).Distinct()
            .Select(id => state.Evidence[id]).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
    });
}
