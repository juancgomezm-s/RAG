namespace Rag.Core;

public sealed record ProjectedCandidateGuard(string IfNodeId, string Branch, EvidenceLocation Predicate,
    List<AblProjectedControlOriginSlice> Origins, bool HasOnlyPhysicalOrigins);
public sealed record ProjectedCandidateOccurrence(string RootPath, long VirtualOffset, string? SelectedNodeId,
    string Status, List<ProjectedCandidateGuard> Guards);
public sealed record ProjectedCandidateEntry(RuleCandidate Candidate, List<ProjectedCandidateOccurrence> Occurrences);
public sealed record ProjectedCandidateReport(string Id, string Version, string BaseReportId, string IncludeMapId,
    string SnapshotId, string ProfileId, long Generation, bool Complete, bool EffectiveContextVerified,
    List<ProjectedCandidateEntry> Candidates, List<string> Warnings, string ScopeStatement);

public sealed partial class Workspace
{
    /// <summary>Read-only report overlay; no projected statement is promoted to an executed rule.</summary>
    public ProjectedCandidateReport SuggestProjectedRuleCandidates(string exploreResultId, string includeMapId,
        string? memberAssignmentMapId = null, CancellationToken cancellation = default)
    {
        var baseline = SuggestRuleCandidates(exploreResultId, cancellation: cancellation,
            memberAssignmentMapId: memberAssignmentMapId);
        Wire.Require(baseline.Complete, "El reporte base no está completo; no se añade una proyección.");
        var map = ProfileIncludeMaps().SingleOrDefault(x => x.Result.Id == includeMapId)?.Result;
        Wire.Require(map is not null && map.SnapshotId == baseline.SnapshotId && map.ProfileId == baseline.ProfileId
            && map.Generation == baseline.Generation, "Mapa de includes desconocido, obsoleto o de otra activación.");
        Wire.Require(map.Projection.Roots.Count <= 32 && baseline.Candidates.Count <= 1000,
            "Presupuesto del reporte proyectado excedido.");
        var units = ProfileIncludeUnits().ToDictionary(x => x.Result.Id, x => x.Result, StringComparer.Ordinal);
        var roots = map.Projection.Roots.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var analyses = new Dictionary<string, AblProjectedControlAnalysis>(StringComparer.Ordinal);
        var entries = new List<ProjectedCandidateEntry>();
        var occurrenceCount = 0;
        var warnings = new SortedSet<string>(StringComparer.Ordinal) { "EFFECTIVE_EXPANSION_UNVERIFIED" };
        foreach (var candidate in baseline.Candidates)
        {
            cancellation.ThrowIfCancellationRequested();
            var occurrences = new List<ProjectedCandidateOccurrence>();
            var action = candidate.Action.Citations.FirstOrDefault();
            if (action is not null)
            {
                foreach (var segment in map.Projection.Segments.Where(s => s.Kind == "Source"
                    && s.SourceUnitResultId is { } id && units.TryGetValue(id, out var unit)
                    && unit.UnitPath == action.UnitPath && unit.SourceSha256 == action.SourceSha256
                    && s.SourceLocation is { } range && action.ByteOffset >= range.ByteOffset
                    && action.ByteOffset < range.ByteOffset + range.ByteLength))
                {
                    Wire.Require(++occurrenceCount <= 10000, "Presupuesto de ocurrencias proyectadas excedido.");
                    var root = roots[segment.RootId];
                    if (!analyses.TryGetValue(root.Id, out var analysis))
                    {
                        analysis = AnalyzeProfileIncludeControl(includeMapId, root.UnitPath, cancellation: cancellation);
                        analyses.Add(root.Id, analysis);
                    }
                    var offset = segment.VirtualOffset + action.ByteOffset - segment.SourceLocation!.ByteOffset;
                    var nodes = analysis.VirtualControl.Nodes;
                    var byId = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
                    var node = nodes.Where(n => !n.Synthetic && n.Extent is { } extent
                            && offset >= extent.ByteOffset && offset < extent.ByteOffset + extent.ByteLength)
                        .OrderBy(n => n.Extent!.ByteLength).ThenByDescending(n => n.Header?.ByteOffset ?? -1).FirstOrDefault();
                    var guards = new List<ProjectedCandidateGuard>();
                    var status = !analysis.Complete ? "PROJECTION_INCOMPLETE" : node is null ? "ACTION_UNMAPPED" : "MAPPED";
                    if (status == "MAPPED")
                    {
                        if (action.ByteLength <= 0 || offset > analysis.VirtualLength - action.ByteLength)
                            status = "ACTION_RANGE_UNVERIFIED";
                        else
                        {
                            var actionSlices = analysis.MapVirtualRange(offset, action.ByteLength);
                            var expectedOffset = action.ByteOffset;
                            foreach (var slice in actionSlices)
                            {
                                if (slice.SourceUnitPath != action.UnitPath || slice.SourceSha256 != action.SourceSha256
                                    || slice.SourceByteOffset != expectedOffset) { status = "ACTION_RANGE_UNVERIFIED"; break; }
                                expectedOffset += slice.VirtualLength;
                            }
                        }
                    }
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    var child = node;
                    while (child?.ParentId is { } parentId && seen.Add(parentId))
                    {
                        if (!byId.TryGetValue(parentId, out var parent)) { status = "ANCESTRY_INCOMPLETE"; break; }
                        if (parent.Kind == "If" && (parent.Predicate is null || parent.Predicate.ByteLength <= 0
                            || child.Role is not ("Then" or "Else")))
                            status = "GUARD_UNAVAILABLE";
                        if (parent.Kind == "If" && parent.Predicate is { ByteLength: > 0 } predicate && child.Role is "Then" or "Else")
                        {
                            var slices = analysis.MapVirtualRange(predicate.ByteOffset, predicate.ByteLength);
                            guards.Add(new(parent.Id, child.Role, predicate, slices,
                                slices.All(s => s.SourceUnitPath is not null && s.SourceByteOffset is not null)));
                        }
                        child = parent;
                    }
                    if (child?.ParentId is { } remaining && seen.Contains(remaining)) status = "ANCESTRY_INCOMPLETE";
                    if (status != "MAPPED") warnings.Add(status);
                    occurrences.Add(new(root.UnitPath, offset, node?.Id, status, guards));
                }
            }
            if (occurrences.Count == 0) warnings.Add("CANDIDATE_WITHOUT_PROJECTED_OCCURRENCE");
            entries.Add(new(candidate, occurrences));
        }
        var refreshed = SuggestRuleCandidates(exploreResultId, cancellation: cancellation, memberAssignmentMapId: memberAssignmentMapId);
        Wire.Require(refreshed.Complete && refreshed.Id == baseline.Id
            && ProfileIncludeMaps().Any(x => x.Result.Id == includeMapId), "Cambió el reporte o mapa durante el análisis.");
        var complete = entries.All(x => x.Occurrences.Count > 0 && x.Occurrences.All(o => o.Status == "MAPPED"));
        var report = new ProjectedCandidateReport("", "projected-candidate-report/1", baseline.Id, map.Id,
            baseline.SnapshotId, baseline.ProfileId, baseline.Generation, complete, false, entries, warnings.ToList(),
            "Guardas textuales de unidad proyectada: no verifican perfil efectivo, AVM, ejecución ni regla de negocio. " +
            "Las ocurrencias repetidas permanecen separadas; los segmentos generados no son citas físicas.");
        return report with { Id = Wire.Hash(Wire.Encode(report)) };
    }
}
