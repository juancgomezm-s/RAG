namespace Rag.Core;

// Internal projection for synthesis and the explicit rule-candidates/5 assessment.
// Legacy reports never receive this projection; their hashes remain unchanged.
internal sealed record AblControlLocalGuardLink(string IfNodeId, string BranchNodeId, string Branch,
    string MethodScopeId, string GuardEvidenceId, string StatementNodeId, string StatementEvidenceId,
    string UnitResultId, string SnapshotId, string ProfileId, long Generation);

public sealed partial class Workspace
{
    internal static List<AblControlLocalGuardLink> LocalGuardLinksInState(WorkspaceState state,
        string controlMapId, string unitPath, string statementEvidenceId,
        IReadOnlyCollection<string>? expectedGuardEvidenceIds = null, int maxParents = 128,
        bool requireCurrent = true, bool allowModuleScope = false)
    {
        if (maxParents is < 1 or > 512
            || !state.ControlMaps.TryGetValue(controlMapId, out var map)
            || (requireCurrent && !CurrentControlMap(state, map))
            || !state.Evidence.TryGetValue(statementEvidenceId, out var statementEvidence)
            || (requireCurrent && statementEvidence.Obsolete)
            || statementEvidence.UnitPath != unitPath || statementEvidence.Location.ByteLength <= 0
            || !state.Snapshots.TryGetValue(map.SnapshotId, out var snapshot)
            || !string.Equals(statementEvidence.SourceId, snapshot.SourceId, StringComparison.Ordinal)
            || !string.Equals(statementEvidence.SnapshotId, map.SnapshotId, StringComparison.Ordinal)
            || !string.Equals(statementEvidence.ProfileId, map.ProfileId, StringComparison.Ordinal)
            || statementEvidence.Generation != map.Generation)
            return [];

        var matchingUnits = map.UnitResultIds.Select(id => state.Controls.GetValueOrDefault(id))
            .Where(unit => unit is not null && unit.UnitPath == unitPath).Cast<AblControlResult>().Take(2).ToList();
        if (matchingUnits.Count != 1) return [];
        var unit = matchingUnits[0];
        if (unit.SnapshotId != map.SnapshotId || unit.ProfileId != map.ProfileId || unit.Generation != map.Generation
            || statementEvidence.SourceSha256 != unit.SourceSha256)
            return [];

        AblControlContext context;
        try
        {
            context = ControlContextInState(state, controlMapId, unitPath,
                statementEvidence.Location.ByteOffset, maxParents, requireCurrent);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or KeyNotFoundException)
        {
            return [];
        }
        if (context.SelectedNodeId is null || context.Truncated || context.Ancestors.Count == 0
            || context.Ancestors[0].Id != context.SelectedNodeId)
            return [];

        var ancestors = context.Ancestors;
        var selected = ancestors[0];
        var selectedIndex = 0;
        var methodIndex = ancestors.FindIndex(node => node.Node.Kind is "Method" or "Constructor" or "Procedure" or "Function");
        if (methodIndex < 0 && allowModuleScope) methodIndex = ancestors.FindIndex(node => node.Node.Kind == "Module");
        if (methodIndex < 0) return [];
        var method = ancestors[methodIndex];
        var methodScopeId = method.LocalId;
        if (selected.UnitResultId != unit.Id || selected.Node.ScopeId != methodScopeId
            || method.Node.Extent is not { } methodExtent
            || statementEvidence.Location.ByteOffset < methodExtent.ByteOffset
            || statementEvidence.Location.ByteOffset >= methodExtent.ByteOffset + methodExtent.ByteLength)
            return [];

        var expected = expectedGuardEvidenceIds is null
            ? null : expectedGuardEvidenceIds.ToHashSet(StringComparer.Ordinal);
        var links = new List<AblControlLocalGuardLink>();
        foreach (var candidate in context.Guards.Where(guard => (guard.Branch is "Then" or "Else")
                     && guard.EvidenceId is { } evidenceId
                     && (expected is null || expected.Contains(evidenceId))))
        {
            var guard = ancestors.FirstOrDefault(node => node.Id == candidate.IfNodeId && node.Node.Kind == "If");
            if (guard is null || guard.GuardEvidenceId != candidate.EvidenceId
                || guard.Node.Extent is not { } guardExtent
                || statementEvidence.Location.ByteOffset < guardExtent.ByteOffset
                || statementEvidence.Location.ByteOffset >= guardExtent.ByteOffset + guardExtent.ByteLength)
                continue;

            var guardIndex = ancestors.FindIndex(node => node.Id == guard.Id);
            var branchIndex = ancestors.FindIndex(node => node.Node.ParentId == guard.LocalId
                && node.Node.Role == candidate.Branch);
            if (guardIndex <= 0 || branchIndex < 0 || branchIndex >= guardIndex
                || selectedIndex > branchIndex || guard.Node.ScopeId != methodScopeId
                || ancestors[branchIndex].Node.ScopeId != methodScopeId
                || ancestors[branchIndex].UnitResultId != unit.Id
                || guard.UnitResultId != unit.Id)
                continue;

            var branch = ancestors[branchIndex];
            var intervalStart = guard.Node.Header?.ByteOffset ?? guardExtent.ByteOffset;
            var intervalEnd = statementEvidence.Location.ByteOffset;
            if (branch.Node.Extent is not { } branchExtent
                || intervalEnd < branchExtent.ByteOffset
                || intervalEnd >= branchExtent.ByteOffset + branchExtent.ByteLength
                || HasLocalOpaqueBoundary(map, unit, method, intervalStart, intervalEnd))
                continue;

            if (!state.Evidence.TryGetValue(candidate.EvidenceId!, out var guardEvidence)
                || (requireCurrent && guardEvidence.Obsolete)
                || guardEvidence.UnitPath != unitPath || guardEvidence.SourceId != snapshot.SourceId
                || guardEvidence.SnapshotId != map.SnapshotId || guardEvidence.ProfileId != map.ProfileId
                || guardEvidence.Generation != map.Generation || guardEvidence.SourceSha256 != unit.SourceSha256
                || guardEvidence.Location.ByteOffset < 0 || guardEvidence.Location.ByteLength <= 0)
                continue;

            links.Add(new(guard.Id, branch.Id, candidate.Branch, methodScopeId, candidate.EvidenceId!,
                selected.Id, statementEvidenceId, unit.Id, map.SnapshotId, map.ProfileId, map.Generation));
        }
        return links.Distinct().OrderBy(link => link.IfNodeId, StringComparer.Ordinal)
            .ThenBy(link => link.Branch, StringComparer.Ordinal)
            .ThenBy(link => link.GuardEvidenceId, StringComparer.Ordinal).ToList();
    }

    private static bool HasLocalOpaqueBoundary(AblControlMap map, AblControlResult unit,
        AblControlMapNode method,
        long intervalStart, long intervalEnd)
    {
        if (intervalEnd < intervalStart) return true;
        var methodEnd = method.Node.Extent is { } extent ? extent.ByteOffset + extent.ByteLength : intervalEnd;
        if (intervalStart < (method.Node.Header?.ByteOffset ?? intervalStart)
            || intervalEnd >= methodEnd) return true;

        bool InInterval(EvidenceLocation? location) => location is { } range
            && range.ByteOffset < intervalEnd && range.ByteOffset + Math.Max(1, range.ByteLength) > intervalStart;

        // A directive/include or an unparsed local construct can change which text is in
        // the branch. Global profile uncertainty alone is intentionally not a barrier.
        if (unit.Analysis.Diagnostics.Any(diagnostic => InInterval(diagnostic.Location)
            && diagnostic.Code is not ("CONTROL_CONTEXT_UNKNOWN" or "CONTROL_RUNTIME_UNKNOWN" or "CONTROL_OBJECT_DISPATCH_UNKNOWN")))
            return true;

        var localScopes = new HashSet<string>(StringComparer.Ordinal) { method.LocalId };
        if (method.Node.ParentId is { } parentId) localScopes.Add(parentId);
        return map.Nodes.Any(node => node.UnitResultId == unit.Id
            && (node.Node.Kind is "OpaqueInclude" or "OpaqueDeclaration")
            && localScopes.Contains(node.Node.ScopeId ?? string.Empty)
            && node.Node.Header is { } header
            && header.ByteOffset < intervalEnd
            && header.ByteOffset + Math.Max(1, header.ByteLength) > intervalStart);
    }
}
