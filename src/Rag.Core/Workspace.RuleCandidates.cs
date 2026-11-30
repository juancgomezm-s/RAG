namespace Rag.Core;

public sealed partial class Workspace
{
    internal static bool RuleCandidateDataMapCurrent(WorkspaceState state, AblDataMap map) => CurrentDataMap(state, map);
    internal static bool RuleCandidateControlMapCurrent(WorkspaceState state, AblControlMap map) => CurrentControlMap(state, map);

    private static RuleCandidateBuilder.BuildInput BuildRuleCandidate(WorkspaceState state, AblExploreResult result,
        RuleCandidateLimits limits, CancellationToken cancellation, string? memberAssignmentMapId, bool historical = false) =>
        memberAssignmentMapId is null
            ? RuleCandidateBuilder.Build(state, result, limits, cancellation, historical)
            : RuleCandidateBuilder.BuildWithMemberAssignments(state, result, limits, memberAssignmentMapId, cancellation, historical);

    public RuleCandidateReport SuggestRuleCandidates(string exploreResultId, RuleCandidateLimits? limits = null,
        CancellationToken cancellation = default, string? memberAssignmentMapId = null)
    {
        limits ??= new();
        var input = _store.Read(state => BuildRuleCandidate(state, HypothesisInput(state, exploreResultId), limits,
            cancellation, memberAssignmentMapId));
        var report = input.Report;
        if (!report.Complete || cancellation.IsCancellationRequested || input.CitationIds.Count == 0)
            return cancellation.IsCancellationRequested && !report.StopReasons.Contains("CANCELLED", StringComparer.Ordinal)
                ? report with { Complete = false, StopReasons = report.StopReasons.Append("CANCELLED").Distinct(StringComparer.Ordinal).ToList() }
                : report;

        if (input.CitationIds.Count > 10000)
            return report with { Complete = false, StopReasons = report.StopReasons.Append("EVIDENCE_READ_RANGE_BUDGET").Distinct(StringComparer.Ordinal).ToList() };
        var metadata = _store.Read(state =>
        {
            var snapshot = state.Snapshots[report.SnapshotId];
            var records = input.CitationIds.Select(id => state.Evidence[id]).ToList();
            var paths = records.Select(e => e.UnitPath).Distinct(StringComparer.Ordinal).ToList();
            var units = paths.Select(path => snapshot.Entries.SingleOrDefault(e => e.Path == path)).ToList();
            var totalBytes = units.Where(u => u?.Bytes is not null).Sum(u => u!.Bytes!.Value);
            return (snapshot, records, units, totalBytes);
        });
        if (metadata.units.Count > 1000 || metadata.units.Any(u => u is null || u.State != EntryState.Incluida || u.Bytes is null || u.Bytes > 4L * 1024 * 1024)
            || metadata.totalBytes > 64L * 1024 * 1024)
            return report with { Complete = false, StopReasons = report.StopReasons.Append("ORIGINAL_READ_BUDGET").Distinct(StringComparer.Ordinal).ToList() };

        IReadOnlyList<AblEvidenceExcerpt> excerpts;
        try
        {
            excerpts = ReadAblEvidenceBatch(input.SourceId, input.Root, report.SnapshotId, input.CitationIds, cancellation);
        }
        catch (OperationCanceledException)
        {
            return report with { Complete = false, StopReasons = report.StopReasons.Append("CANCELLED").Distinct(StringComparer.Ordinal).ToList() };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentOutOfRangeException)
        {
            return report with { Complete = false, StopReasons = report.StopReasons.Append("CITATION_READ_FAILED").Distinct(StringComparer.Ordinal).ToList() };
        }
        if (cancellation.IsCancellationRequested)
            return report with { Complete = false, StopReasons = report.StopReasons.Append("CANCELLED").Distinct(StringComparer.Ordinal).ToList() };
        var byId = excerpts.ToDictionary(e => e.Evidence.Id, StringComparer.Ordinal);
        var refreshed = _store.Read(state => BuildRuleCandidate(state, HypothesisInput(state, exploreResultId), limits,
            CancellationToken.None, memberAssignmentMapId).Report);
        if (cancellation.IsCancellationRequested)
            return report with { Complete = false, StopReasons = report.StopReasons.Append("CANCELLED").Distinct(StringComparer.Ordinal).ToList() };
        Wire.Require(refreshed.Id == report.Id, "El resultado/mapas cambiaron mientras se leían citas; regenere el reporte.");
        report = RuleCandidateBuilder.AttachEvidence(report, byId);
        if (report.Candidates.SelectMany(RuleCandidateBuilder.CitationIds).Any(id =>
                !byId.TryGetValue(id, out var excerpt) || string.IsNullOrEmpty(excerpt.RangeSha256) || excerpt.Text is null)
            || report.Declarations.Any(d => !byId.TryGetValue(d.EvidenceId, out var excerpt) || string.IsNullOrEmpty(excerpt.RangeSha256)))
            report = report with { Complete = false, StopReasons = report.StopReasons.Append("CITATION_TEXT_UNAVAILABLE").Distinct(StringComparer.Ordinal).ToList() };
        return report;
    }

    public HypothesisPlan PrepareRuleCandidateHypothesis(string exploreResultId, IEnumerable<string>? selectedKeys = null,
        RuleCandidateLimits? limits = null, string? supersedes = null, string? expectedReportId = null,
        CancellationToken cancellation = default, string? memberAssignmentMapId = null)
    {
        cancellation.ThrowIfCancellationRequested();
        limits ??= new();
        Wire.Require(!string.IsNullOrWhiteSpace(expectedReportId), "Prepare requiere el ID del reporte exacto mostrado.");
        Wire.Require(selectedKeys is not null, "Prepare requiere selección explícita de candidatos.");
        var report = SuggestRuleCandidates(exploreResultId, limits, cancellation, memberAssignmentMapId);
        Wire.Require(report.Complete && report.Id == expectedReportId, "El reporte está incompleto, cancelado, obsoleto o no coincide; no se crea plan.");
        var keys = selectedKeys!.ToList();
        Wire.Require(keys.Count > 0 && keys.Distinct(StringComparer.Ordinal).Count() == keys.Count
            && keys.All(key => report.Candidates.Any(candidate => candidate.Key == key)),
            "Seleccione una o más claves existentes, únicas y no vacías.");
        return _store.Update(state =>
        {
            cancellation.ThrowIfCancellationRequested();
            var input = HypothesisInput(state, exploreResultId);
            var current = BuildRuleCandidate(state, input, limits, cancellation, memberAssignmentMapId).Report;
            Wire.Require(current.Id == expectedReportId, "El resultado/mapas cambiaron antes de preparar el plan.");
            var spec = RuleCandidateBuilder.ToHypothesisSpec(report, keys);
            var origin = new HypothesisSuggestionOrigin(report.Version, report.Id,
                new HypothesisSuggestionLimits(limits.MaxBindings, limits.MaxCandidates, limits.MaxEvidenceReferences, limits.MaxParents),
                keys.Order(StringComparer.Ordinal).ToList())
            { MemberAssignmentMapId = report.MemberAssignmentMapId };
            return PrepareHypothesisInState(state, input, spec, supersedes, origin);
        });
    }
}
