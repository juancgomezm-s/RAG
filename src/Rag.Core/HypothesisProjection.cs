namespace Rag.Core;

internal sealed class HypothesisBudgetException(string message) : Exception(message);
internal static class HypothesisProjection
{
    internal const string Version = "hypothesis-dossier/1", Kind = "abl.hypothesis.v1", ContrastKind = "abl.hypothesis-contrast.v1";
    internal static bool Key(string? key) => key is not null && key.Length is >= 1 and <= 80 && key.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
    internal static void Text(string value, int limit)
        => Wire.Require(!string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')), "Texto de propuesta inválido/fuera de límite.");
    internal static HashSet<string> AllowedEvidence(WorkspaceState state, AblExploreResult result,
        string? memberAssignmentMapId = null, bool historical = false)
    {
        var graph = state.ExploreGraphs[result.GraphId]; var visited = result.Analysis.Visits.Select(v => v.NodeId).ToHashSet(StringComparer.Ordinal);
        var paths = graph.Graph.Nodes.Where(n => visited.Contains(n.Id) && n.Kind == "Unit").Select(n => n.UnitPath).ToHashSet(StringComparer.Ordinal);
        var ids = graph.Graph.Nodes.Where(n => visited.Contains(n.Id)).Select(n => n.SourceEvidenceId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var id in result.EvidenceByArc.Values) ids.Add(id);
        var edges = result.Analysis.Arcs.Select(a => a.EdgeId).ToHashSet(StringComparer.Ordinal);
        foreach (var e in graph.Graph.Edges.Where(e => edges.Contains(e.Id))) { ids.Add(e.SourceEvidenceId); ids.Add(e.EvidenceId); }
        foreach (var need in graph.Graph.Needs.Where(n => result.Analysis.NeedIds.Contains(n.Id)))
        { foreach (var id in need.SourceEvidenceIds) ids.Add(id); if (need.EvidenceId is not null) ids.Add(need.EvidenceId); }
        var data = state.DataMaps[graph.DataMapId];
        foreach (var b in data.Graph.Bindings.Where(b => paths.Contains(state.DataUnits[b.UnitResultId].UnitPath)))
        {
            ids.Add(b.SourceEvidenceId); ids.Add(b.StatementEvidenceId); ids.Add(b.EvidenceId);
            if (b.PredicateEvidenceId is not null) ids.Add(b.PredicateEvidenceId); if (b.OrderingEvidenceId is not null) ids.Add(b.OrderingEvidenceId);
            foreach (var id in b.TargetEvidenceIds) ids.Add(id);
        }
        var control = state.ControlMaps[data.ControlMapId];
        // Explicit source labels on typed declarations of visited units are evidence
        // for a proposed name, never authority for business validity or execution.
        foreach(var unit in state.StructureUnits.Values.Where(u=>u.SnapshotId==graph.SnapshotId&&u.ProfileId==state.Tasks[result.TaskId].ProfileId&&u.Generation==state.Tasks[result.TaskId].Generation&&paths.Contains(u.UnitPath)))
            foreach(var d in unit.Analysis.DataDeclarations??[])
                if(d.Kind==AblDataDeclarationKind.Field&&d.Options?.Any(o=>o.Kind=="LABEL"&&o.ValueKind=="string")==true&&unit.EvidenceByItem.TryGetValue(d.Id,out var labelEvidence))ids.Add(labelEvidence);
        foreach (var n in control.Nodes.Where(n => paths.Contains(state.Controls[n.UnitResultId].UnitPath)))
        { if (n.EvidenceId is not null) ids.Add(n.EvidenceId); if (n.GuardEvidenceId is not null) ids.Add(n.GuardEvidenceId); }
        if (memberAssignmentMapId is not null)
        {
            Wire.Require(state.MemberAssignmentMaps.TryGetValue(memberAssignmentMapId, out var memberMap)
                && memberMap is not null && (historical || Workspace.CurrentMemberAssignmentMap(state, memberAssignmentMapId))
                && memberMap.ControlMapId == control.Id && memberMap.SnapshotId == graph.SnapshotId
                && memberMap.ProfileId == graph.ProfileId && memberMap.Generation == graph.Generation,
                "Mapa de asignaciones de la propuesta desconocido, obsoleto o ajeno al recorrido.");
            var selectedMemberMap = memberMap!;
            var assignmentResults = selectedMemberMap.UnitResultIds.Where(state.MemberAssignmentUnits.ContainsKey)
                .Select(id => state.MemberAssignmentUnits[id]).ToList();
            foreach (var assignment in selectedMemberMap.Assignments)
            {
                if (!state.Controls.TryGetValue(assignment.ControlUnitResultId, out var controlUnit)
                    || !paths.Contains(controlUnit.UnitPath)) continue;
                var resultUnit = assignmentResults.SingleOrDefault(x => x.ControlUnitResultId == assignment.ControlUnitResultId);
                Wire.Require(resultUnit is not null && resultUnit.ControlMapId == selectedMemberMap.ControlMapId
                    && resultUnit.SnapshotId == graph.SnapshotId && resultUnit.ProfileId == graph.ProfileId
                    && resultUnit.Generation == graph.Generation && resultUnit.UnitPath == controlUnit.UnitPath,
                    "El mapa de asignaciones no conserva su resultado/control original.");
                var selectedResultUnit = resultUnit!;
                foreach (var item in AblMemberAssignmentAnalyzer.EvidenceItems(assignment))
                {
                    Wire.Require(selectedResultUnit.EvidenceByItem.TryGetValue(item.Key, out var evidenceId)
                        && state.Evidence.TryGetValue(evidenceId, out var evidence)
                        && evidence.Location == item.Location && evidence.UnitPath == controlUnit.UnitPath
                        && evidence.SnapshotId == graph.SnapshotId && evidence.SourceSha256 == selectedResultUnit.SourceSha256,
                        "La evidencia de asignación no corresponde al mapa seleccionado.");
                    ids.Add(selectedResultUnit.EvidenceByItem[item.Key]);
                }
            }
        }
        return ids;
    }
    internal static void ValidateSpec(HypothesisSpec spec, HashSet<string> allowed)
    {
        Wire.Require(spec.Candidates is not null && spec.Candidates.Count is >= 1 and <= 10000, "Seleccione candidatos de hipótesis dentro del límite.");
        Wire.Require(spec.Candidates.All(c => c is not null), "Candidato nulo.");
        var keys = spec.Candidates.Select(c => c.Key).ToHashSet(StringComparer.Ordinal); Wire.Require(keys.Count == spec.Candidates.Count && keys.All(Key), "Claves de hipótesis duplicadas/inválidas.");
        foreach (var c in spec.Candidates)
        {
            Text(c.Concept, 120); Text(c.Summary, 2048);
            Wire.Require(c.Aliases is not null && c.Aliases.Count <= 16 && c.Aliases.Distinct(StringComparer.Ordinal).Count() == c.Aliases.Count, "Alias inválidos/duplicados."); foreach (var alias in c.Aliases) Text(alias, 120);
            Wire.Require(c.Aspects is not null && c.Aspects.Count is >= 5 and <= 1000 && c.Aspects.All(a => a is not null) && c.Aspects.Select(a => a.Key).Distinct().Count() == c.Aspects.Count, "Aspectos de hipótesis faltantes/duplicados.");
            foreach (var kind in new[] { "Condition", "Effect", "Exception", "Scope", "Validity" }) Wire.Require(c.Aspects.Any(a => a.Kind == kind), "Campo desconocido debe declararse explícitamente: " + kind);
            foreach (var a in c.Aspects)
            {
                Wire.Require(Key(a.Key) && a.Kind is "Condition" or "Effect" or "Alternative" or "Exception" or "Finalization" or "Scope" or "Validity", "Aspecto inválido."); if (a.Proposal is not null) Text(a.Proposal, 2048);
                Wire.Require(a.EvidenceIds is not null && a.EvidenceIds.Count <= 100 && a.EvidenceIds.Distinct().Count() == a.EvidenceIds.Count && a.EvidenceIds.All(allowed.Contains), "Evidencia ajena al contexto seleccionado.");
            }
            Wire.Require(c.DependsOn is not null && c.DependsOn.Distinct().Count() == c.DependsOn.Count && c.DependsOn.All(keys.Contains), "Dependencia de hipótesis desconocida/duplicada.");
        }
    }
    internal static HypothesisDraft Build(HypothesisPlan plan, AblExploreResult result, HypothesisLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate();
        if (plan.Spec.Candidates.Count > limits.MaxCandidates || plan.Spec.Candidates.Sum(c => (long)c.Aspects.Count) > limits.MaxAspects
            || plan.Spec.Candidates.Sum(c => c.Aspects.Sum(a => (long)a.EvidenceIds.Count)) > limits.MaxReferences) throw new HypothesisBudgetException("Presupuesto de candidatos/aspectos/referencias agotado.");
        var ids = plan.Spec.Candidates.ToDictionary(c => c.Key, c => Wire.Id(plan.Id, c.Key), StringComparer.Ordinal); var candidates = new List<HypothesisCandidate>();
        foreach (var c in plan.Spec.Candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            candidates.Add(new(ids[c.Key], c.Key, c.Concept, c.Aliases, c.Summary, "Inferido",
                c.Aspects.Select(a => new HypothesisField(Wire.Id(ids[c.Key], a.Key), a.Key, a.Kind, a.Proposal, a.Proposal is null ? "Unknown" : "Proposed",
                    a.EvidenceIds.Order(StringComparer.Ordinal).ToList(), null)).ToList(), c.DependsOn.Select(k => ids[k]).Order(StringComparer.Ordinal).ToList(), null));
        }
        var tasks = candidates.ToDictionary(c => c.Id, c => new WorkItem { Id = c.Id, DependsOn = c.DependsOnCandidateIds }, StringComparer.Ordinal);
        return new(candidates, DependencyGraph.Cycles(tasks), result.Analysis.NeedIds.ToList());
    }
    internal static void ValidateContrast(HypothesisContrastSpec spec, HypothesisPackage package)
    {
        Wire.Require(spec.LeftKey != spec.RightKey && package.Model.Candidates.Any(c => c.Key == spec.LeftKey) && package.Model.Candidates.Any(c => c.Key == spec.RightKey)
            && spec.Category is "IncompatibleCandidates" or "DifferentScope" or "InsufficientEvidence", "Contraste sin dos candidatos/categoría admitidos.");
        Text(spec.Note, 2048); Text(spec.TechnicalReviewer, 120);
        var allowed = package.Model.Candidates.SelectMany(c => c.Fields).SelectMany(f => f.SourceEvidenceIds).ToHashSet(StringComparer.Ordinal);
        Wire.Require(spec.EvidenceIds is not null && spec.EvidenceIds.Count <= 100 && spec.EvidenceIds.Distinct().Count() == spec.EvidenceIds.Count && spec.EvidenceIds.All(allowed.Contains), "Contraste con evidencia ajena a propuestas declaradas.");
    }
}
