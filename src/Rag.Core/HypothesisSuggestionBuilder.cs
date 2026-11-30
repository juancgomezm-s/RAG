namespace Rag.Core;

internal static class HypothesisSuggestionBuilder
{
    internal const string Version = "hypothesis-suggestions/1";
    internal static HypothesisSuggestionReport Build(WorkspaceState state, AblExploreResult result, HypothesisSuggestionLimits limits,
        CancellationToken cancellation = default)
    {
        limits.Validate();
        var graph = state.ExploreGraphs[result.GraphId]; var data = state.DataMaps[graph.DataMapId];
        var visited = result.Analysis.Visits.Select(v => v.NodeId).ToHashSet(StringComparer.Ordinal);
        var paths = graph.Graph.Nodes.Where(n => n.Kind == "Unit" && visited.Contains(n.Id)).Select(n => n.UnitPath).ToHashSet(StringComparer.Ordinal);
        var bindings = data.Graph.Bindings.Where(b => paths.Contains(state.DataUnits[b.UnitResultId].UnitPath))
            .OrderBy(b => state.DataUnits[b.UnitResultId].UnitPath, StringComparer.Ordinal)
            .ThenBy(b => state.Evidence[b.SourceEvidenceId].Location.ByteOffset).ThenBy(b => b.Id, StringComparer.Ordinal).ToList();
        var items = new List<HypothesisSuggestionItem>(); var skipped = new List<HypothesisSuggestionSkip>();
        var stops = new List<string>(); var examined = 0; long references = 0;
        if (cancellation.IsCancellationRequested) stops.Add("CANCELLED");
        foreach (var binding in bindings)
        {
            if (stops.Count > 0) break;
            if (cancellation.IsCancellationRequested) { stops.Add("CANCELLED"); break; }
            if (examined >= limits.MaxBindings) { stops.Add("BINDING_BUDGET"); break; }
            var unit = state.DataUnits[binding.UnitResultId]; var statement = unit.Analysis.Statements.Single(s => s.Id == binding.StatementId);
            if (binding.Name is null || binding.Role == "Unknown" || statement.FormUnknown || statement.Operation == "OpaqueData")
            { skipped.Add(new(binding.Id, unit.UnitPath, "ACCESS_FORM_UNKNOWN")); examined++; continue; }
            if (binding.Name.Length > 120)
            { skipped.Add(new(binding.Id, unit.UnitPath, "CONCEPT_NAME_TOO_LONG")); examined++; continue; }
            if (binding.Status == "LocalDeclaration")
            { skipped.Add(new(binding.Id, unit.UnitPath, "LOCAL_DECLARATION_NOT_BUSINESS_CONCEPT")); examined++; continue; }
            if (items.Count >= limits.MaxCandidates) { stops.Add("CANDIDATE_BUDGET"); break; }
            var access = unit.Analysis.Accesses.Single(a => a.Id == binding.AccessId);
            // La vigencia se comprueba en Workspace; la reconstrucción histórica usa los mismos hechos inmutables.
            var context = Workspace.ControlContextInState(state, data.ControlMapId, unit.UnitPath, access.Location.ByteOffset, limits.MaxParents, false);
            var conditionIds = context.Guards.Select(g => g.EvidenceId).OfType<string>()
                .Concat(new[] { binding.PredicateEvidenceId }.OfType<string>()).Distinct().Order(StringComparer.Ordinal).ToList();
            var effectIds = new[] { binding.SourceEvidenceId, binding.StatementEvidenceId, binding.EvidenceId }.Concat(binding.TargetEvidenceIds)
                .Distinct().Order(StringComparer.Ordinal).ToList();
            var handlerIds = context.DeclaredHandlers.Select(n => n.Id).Order(StringComparer.Ordinal).ToList();
            var exceptionIds = context.DeclaredHandlers.Select(n => n.EvidenceId).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
            if (conditionIds.Count > 100 || effectIds.Count > 100 || exceptionIds.Count > 100)
            { stops.Add("ASPECT_REFERENCE_BUDGET"); break; }
            var key = "s_" + binding.Id;
            var warnings = binding.Reasons.Concat(new[] { "TECHNICAL_NAME_NOT_VALIDATED_BUSINESS_CONCEPT", "RUNTIME_EFFECT_NOT_CONFIRMED", "BUSINESS_SCOPE_AND_VALIDITY_UNKNOWN" }).ToList();
            if (context.ContextUnknown) warnings.Add("CONTROL_CONTEXT_UNKNOWN");
            if (context.Truncated) warnings.Add("CONTROL_CONTEXT_TRUNCATED");
            if (conditionIds.Count == 0) warnings.Add("CONDITION_UNKNOWN_NOT_UNCONDITIONAL");
            string? condition = conditionIds.Count > 0 && !context.ContextUnknown && !context.Truncated
                ? "Contexto textual con guardas/rangos de predicado referenciados" + (context.Guards.Count == 0 ? "." : ": " + string.Join(", ", context.Guards.Select(g => g.Branch)) + ".") + " Sin evaluar condición o camino ejecutado."
                : null;
            var proposal = new HypothesisProposal(key, binding.Name, [],
                "Sugerencia técnica para revisar el acceso " + binding.Role + " a " + binding.Name + "; no política de negocio aprobada.",
                [new("condition", "Condition", condition, conditionIds),
                 new("effect", "Effect", "Ocurrencia textual " + binding.Role + " en " + statement.Operation + " sobre " + binding.Name + "; no demuestra ejecución, valor o efecto confirmado de BD.", effectIds),
                 new("exception", "Exception", null, exceptionIds),
                 new("scope", "Scope", null, [binding.StatementEvidenceId]),
                 new("validity", "Validity", null, [])], []);
            var cost = proposal.Aspects.Sum(a => (long)a.EvidenceIds.Count);
            if (references + cost > limits.MaxReferences) { stops.Add("REFERENCE_BUDGET"); break; }
            references += cost; examined++;
            items.Add(new(key, unit.UnitPath, unit.Id, binding.Id, statement.Id, binding.Role, binding.Status, context.ContextUnknown,
                context.Truncated, context.Guards, handlerIds, warnings.Distinct().Order(StringComparer.Ordinal).ToList(), proposal));
        }
        var keys = items.ToDictionary(i => i.BindingId, i => i.Key, StringComparer.Ordinal);
        var relations = data.Graph.Dependencies.Where(d => keys.ContainsKey(d.FromBindingId) && keys.ContainsKey(d.ToBindingId))
            .OrderBy(d => d.Id, StringComparer.Ordinal).Select(d => new HypothesisSuggestionRelation(keys[d.FromBindingId], keys[d.ToBindingId], d.Kind, d.Id)).ToList();
        var spec = new HypothesisSpec(items.Select(i => i.Proposal).ToList());
        if (items.Count > 0) HypothesisProjection.ValidateSpec(spec, HypothesisProjection.AllowedEvidence(state, result));
        var report = new HypothesisSuggestionReport("", Version, result.Id, data.Id, data.ControlMapId, limits, stops.Count == 0, examined,
            bindings.Count - examined, items, skipped, relations, spec, result.Analysis.NeedIds.Order(StringComparer.Ordinal).ToList(), stops,
            "Sugerencias deterministas desde nombres/accesos y contexto textual materializados. Inferido, sin interpretación semántica de negocio, condiciones/valores ejecutados, autoridad, publicación o aceptación F0/F1/F2. Omitidos y desconocidos explícitos; no cobertura global de reglas.");
        return report with { Id = Wire.Hash(Wire.Encode(report)) };
    }
    internal static HypothesisSpec Select(HypothesisSuggestionReport report, IEnumerable<string>? selectedKeys)
    {
        Wire.Require(report.Complete, "Sugerencias parciales; amplíe su presupuesto antes de preparar un expediente.");
        var keys = selectedKeys?.ToList() ?? report.Items.Select(i => i.Key).ToList();
        Wire.Require(keys.Count > 0 && keys.Distinct(StringComparer.Ordinal).Count() == keys.Count && keys.All(k => report.Items.Any(i => i.Key == k)),
            "Seleccione claves existentes, únicas y no vacías; un recorrido sin sugerencias no genera un expediente ficticio.");
        var selection = keys.ToHashSet(StringComparer.Ordinal);
        return new(report.Spec.Candidates.Where(c => selection.Contains(c.Key)).OrderBy(c => c.Key, StringComparer.Ordinal).ToList());
    }
    internal static string PlanId(string resultId, string inputHash, string? supersedes, HypothesisSuggestionOrigin? origin)
        => origin is null ? Wire.Id("hypothesis-plan", resultId, inputHash, supersedes ?? "")
            : Wire.Id("hypothesis-suggested-plan", resultId, inputHash, supersedes ?? "", Wire.Encode(origin));
}
