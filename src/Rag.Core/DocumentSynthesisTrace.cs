namespace Rag.Core;

public enum DocumentSynthesisStageKind { Prepared = 1, Selection, EvidenceReview, RefinementDecision, GroundingReview, FinalSelection }
public enum DocumentSynthesisRefinementDecision { Skipped = 1, RolledBack, Accepted }
public sealed record DocumentSynthesisStage(int Number, DocumentSynthesisStageKind Stage, string? PayloadSha256,
    int InputItems, int RetainedItems, string State, List<string> InputEvidenceIds, List<string> RetainedEvidenceIds,
    int OmittedInputIds, int OmittedRetainedIds)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DocumentSynthesisRefinementDecision? Decision { get; init; }
}
public sealed record DocumentSynthesisTrace(string Version, List<DocumentSynthesisStage> Stages, int OmittedStages);

// Diagnostic only: no prompt, model response, question, claim text, credentials or reasoning is retained.
internal sealed class DocumentSynthesisTraceBuilder
{
    internal const int MaxStages = 16;
    internal const int MaxIds = 16;
    private readonly List<DocumentSynthesisStage> _stages = [];
    private int _omitted;
    internal void Add(DocumentSynthesisStageKind stage, string? payload, int inputItems, int retainedItems,
        string state, IEnumerable<string> inputIds, IEnumerable<string> retainedIds, DocumentSynthesisRefinementDecision? decision = null)
    {
        if (_stages.Count == MaxStages) { _omitted++; return; }
        var input = inputIds.Where(DocumentDocxValidation.IsLowerHex).Where(id => id.Length == 64).Distinct(StringComparer.Ordinal).ToList();
        var retained = retainedIds.Where(DocumentDocxValidation.IsLowerHex).Where(id => id.Length == 64).Distinct(StringComparer.Ordinal).ToList();
        // All states and stages originate in validated code, never free-form model strings.
        var safeState = state is "ready" or "answered" or "partial" or "insufficient" or "unverified" ? state : "unverified";
        _stages.Add(new(_stages.Count + 1, stage, payload is null ? null : Wire.Hash(payload),
            Math.Max(0, inputItems), Math.Max(0, retainedItems), safeState, input.Take(MaxIds).ToList(), retained.Take(MaxIds).ToList(),
            Math.Max(0, input.Count - MaxIds), Math.Max(0, retained.Count - MaxIds)) { Decision = decision });
    }
    internal DocumentSynthesisTrace Build() => new("document-synthesis-stage-trace/2", _stages.ToList(), _omitted);
}
