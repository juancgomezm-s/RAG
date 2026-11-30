namespace Rag.Core;

public sealed partial class Workspace
{
    public HypothesisSuggestionReport SuggestHypotheses(string resultId, HypothesisSuggestionLimits? limits = null, CancellationToken cancellation = default)
        => _store.Read(state => HypothesisSuggestionBuilder.Build(state, HypothesisInput(state, resultId), limits ?? new(), cancellation));

    public HypothesisPlan PrepareSuggestedHypothesis(string resultId, IEnumerable<string>? selectedKeys = null,
        HypothesisSuggestionLimits? limits = null, string? supersedes = null, string? expectedReportId = null, CancellationToken cancellation = default)
        => _store.Update(state =>
        {
            var input = HypothesisInput(state, resultId);
            var report = HypothesisSuggestionBuilder.Build(state, input, limits ?? new(), cancellation);
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(expectedReportId is null || expectedReportId == report.Id, "La vista previa no coincide con la sugerencia seleccionada; revise resultado/límites/versión.");
            var spec = HypothesisSuggestionBuilder.Select(report, selectedKeys); cancellation.ThrowIfCancellationRequested();
            var origin = new HypothesisSuggestionOrigin(report.Version, report.Id, report.Limits, spec.Candidates.Select(c => c.Key).ToList());
            return PrepareHypothesisInState(state, input, spec, supersedes, origin);
        });
}
