namespace Rag.Core;

internal static class RuleCandidateControlAssessmentBuilder
{
    // A proof about unexpanded source syntax. Never a proof of an effective profile,
    // a runtime path, or the truth of a predicate.
    internal static RuleCandidateControlAssessment Build(WorkspaceState state, AblControlMap map,
        AblControlContext context, IReadOnlyCollection<string> actionIds,
        IReadOnlyCollection<string> conditionIds, int maxParents, bool historical)
    {
        var unit = map.UnitResultIds.Select(id => state.Controls[id]).Single(u => u.UnitPath == context.UnitPath);
        var missing = state.Snapshots[map.SnapshotId].Profile.Unknowns();
        var global = new List<string>();
        var local = new List<string>();
        if (missing.Count > 0) global.Add("PROFILE_FIELDS_MISSING");
        if (unit.Analysis.Nodes.Any(n => n.Kind == "OpaqueInclude")) global.Add("UNEXPANDED_INCLUDE");
        if (unit.Analysis.Nodes.Any(n => n.Kind == "OpaqueDeclaration")) global.Add("OPAQUE_DECLARATION");
        if (unit.Analysis.Diagnostics.Any(d => d.Code == "CONTROL_PREPROCESSOR")) global.Add("PREPROCESSOR_UNEVALUATED");
        if (unit.Analysis.ContextUnknown) global.Add("STORED_CONTEXT_UNKNOWN");
        if (!unit.Analysis.Complete) { global.Add("SOURCE_PARTIAL"); local.Add("SOURCE_PARTIAL"); }
        if (context.SelectedNodeId is null) { global.Add("LOCATION_UNMAPPED"); local.Add("LOCATION_UNMAPPED"); }
        if (context.Truncated) { global.Add("ANCESTRY_TRUNCATED"); local.Add("ANCESTRY_TRUNCATED"); }
        if (conditionIds.Count == 0) local.Add("NO_LOCAL_CONDITION_NOT_UNCONDITIONAL");

        var links = new List<AblControlLocalGuardLink>();
        if (local.Count == 0)
            foreach (var evidenceId in actionIds)
                links.AddRange(Workspace.LocalGuardLinksInState(state, map.Id, context.UnitPath,
                    evidenceId, conditionIds, maxParents, !historical, allowModuleScope: true));
        var expected = context.Guards.Where(g => g.Branch is "Then" or "Else").ToList();
        // Every guard and every condition citation must be covered. A WHERE-only
        // predicate or one valid guard among several is not a complete local proof.
        var linked = local.Count == 0 && expected.Count > 0 && expected.Count == context.Guards.Count
            && expected.All(g => links.Any(l => l.IfNodeId == g.IfNodeId && l.Branch == g.Branch
                && l.GuardEvidenceId == g.EvidenceId))
            && conditionIds.All(id => links.Any(l => l.GuardEvidenceId == id));
        // Preserve the existing declared-context extraction for predicates (e.g.
        // WHERE) when that context is already known. This does not discharge any
        // unknown profile/preprocessor flag; the new recovery path requires links.
        var declaredContext = local.Count == 0 && !context.ContextUnknown;
        var mapped = linked || declaredContext;
        if (declaredContext && !linked) local.Add("DECLARED_CONTEXT_CONDITION_CITATIONS");
        if (!mapped && conditionIds.Count > 0) local.Add("LOCAL_GUARD_LINK_UNPROVEN");
        var proof = mapped ? links.Select(l => new RuleCandidateLocalGuardLink(l.IfNodeId, l.BranchNodeId,
                l.Branch, l.MethodScopeId, l.GuardEvidenceId, l.StatementEvidenceId))
            .Distinct().OrderBy(l => l.IfNodeId, StringComparer.Ordinal).ThenBy(l => l.Branch, StringComparer.Ordinal)
            .ThenBy(l => l.StatementEvidenceId, StringComparer.Ordinal).ToList() : [];
        return new("rule-control-assessment/1", map.Id, unit.Id, context.SelectedNodeId,
            mapped ? "TextuallyMapped" : "Unknown", context.ContextUnknown || !unit.Analysis.Complete || context.Truncated,
            unit.Analysis.Complete, false, missing, global.Distinct().Order(StringComparer.Ordinal).ToList(),
            local.Distinct().Order(StringComparer.Ordinal).ToList(), proof);
    }
}
