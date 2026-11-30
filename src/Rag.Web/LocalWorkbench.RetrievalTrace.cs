using System.Text.Json.Serialization;
using Rag.Core;

namespace Rag.Web;

internal sealed record RetrievalTraceView(string Coverage)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IndexSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PublicationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RequestSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? CorpusResultIds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? CorpusCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LexicalSearchTraceView? Lexical { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HybridSearchTraceView? Hybrid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HybridContextTraceView? Context { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AnswerSummaryTraceView? AnswerSummary { get; init; }
}

internal sealed record LexicalSearchTraceView(string Match, List<string> Terms, int TotalHits, bool PartialCorpus,
    List<LexicalSearchTraceHitView> Hits);
internal sealed record LexicalSearchTraceHitView(string ResultId, string EvidenceId, int Rank, List<string> MatchedTerms);
internal sealed record HybridSearchTraceView(string Mode, string Match, List<string> Terms, int LexicalWindow, int VectorWindow,
    int TopK, double MinCosine, int LexicalMatches, int VectorMatches, int BelowCosine, int TotalCandidates,
    int CandidatesInWindows, int LexicalWindowCount, int VectorWindowCount, bool Limited,
    List<HybridSearchTraceHitView> Hits)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchRequestSha256 { get; init; }
}
internal sealed record HybridSearchTraceHitView(string ResultId, string EvidenceId, int Rank, int? LexicalRank, int? VectorRank,
    double? LexicalScore, double? VectorScore, double? FusionScore, List<string> MatchedTerms);
internal sealed record HybridContextTraceView(int NeighborRadius, int MaxResources, int MaxSegments, int MaxUtf8Bytes,
    int TotalMatches, int AnchorCount, int MatchesOutsideWindow, int IncludedResources, int IncludedSegments, int Utf8Bytes,
    bool PartialInput, bool Limited, RetrievalExclusionCountsView ExclusionCounts)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExpandDocxTableRows { get; init; }
}
internal sealed record RetrievalExclusionCountsView(int ResourceBudget, int SegmentBudget, int Utf8ByteBudget, int AnchorNotIncluded);
internal sealed record AnswerSummaryTraceView(string Status, string Reason, bool ContextLimited)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RankingLimited { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PartialCorpus { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ContextOmissions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PromptOmissions { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? PromptUtf8Bytes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxPromptUtf8Bytes { get; init; }
}

internal sealed partial class LocalWorkbench
{
    private static RetrievalTraceView LexicalSearchTrace(DocumentSearchReport report, List<CitationView> citations)
    {
        var citationsByEvidence = citations.ToDictionary(citation => citation.Id, StringComparer.Ordinal);
        var hits = new List<LexicalSearchTraceHitView>();
        for (var i = 0; i < report.Hits.Count; i++)
        {
            var hit = report.Hits[i];
            if (!citationsByEvidence.TryGetValue(hit.Citation.Id, out var citation)) continue;
            hits.Add(new(citation.ResultId, citation.Id, i + 1, hit.MatchedTerms.Take(16).ToList()));
        }
        return new RetrievalTraceView("lexical-search")
        {
            CorpusResultIds = [report.ResultId],
            CorpusCount = 1,
            Lexical = new(report.Match, report.Terms.Take(16).ToList(), report.TotalMatches, report.PartialCorpus, hits)
        };
    }

    private static RetrievalTraceView HybridSearchTrace(DocumentHybridReport report, List<CitationView> citations)
    {
        return new RetrievalTraceView("hybrid-search")
        {
            IndexSha256 = report.IndexSha256,
            RequestSha256 = report.RequestSha256,
            CorpusResultIds = report.Corpora.Select(corpus => corpus.ResultId).Take(8).ToList(),
            CorpusCount = report.Corpora.Count,
            Hybrid = HybridSearchDetails(report, citations)
        };
    }

    private static RetrievalTraceView HybridContextTrace(DocumentHybridContextReport report, List<CitationView> citations,
        string? publicationId = null, bool includeCorpusIds = true, AnswerSummaryTraceView? answerSummary = null)
    {
        var exclusions = report.Context.Exclusions;
        return new RetrievalTraceView("hybrid-context")
        {
            IndexSha256 = report.Search.IndexSha256,
            PublicationId = publicationId,
            RequestSha256 = report.RequestSha256,
            CorpusResultIds = includeCorpusIds ? report.Search.Corpora.Select(corpus => corpus.ResultId).Take(8).ToList() : null,
            CorpusCount = report.Search.Corpora.Count,
            Hybrid = HybridSearchDetails(report.Search, citations) with { SearchRequestSha256 = report.Search.RequestSha256 },
            Context = new(report.NeighborRadius, report.MaxResources, report.MaxSegments, report.MaxUtf8Bytes,
                report.Context.TotalMatches, report.Context.AnchorCount, report.Context.MatchesOutsideWindow,
                report.Context.IncludedResources, report.Context.Fragments.Count, report.Context.Utf8Bytes,
                report.Context.PartialInput, report.Limited,
                new(exclusions.Count(item => item.Reason == DocumentContextExclusionReason.ResourceBudget),
                    exclusions.Count(item => item.Reason == DocumentContextExclusionReason.SegmentBudget),
                    exclusions.Count(item => item.Reason == DocumentContextExclusionReason.Utf8ByteBudget),
                    exclusions.Count(item => item.Reason == DocumentContextExclusionReason.AnchorNotIncluded)))
                { ExpandDocxTableRows = report.ExpandDocxTableRows },
            AnswerSummary = answerSummary
        };
    }

    private static HybridSearchTraceView HybridSearchDetails(DocumentHybridReport report, List<CitationView> citations)
    {
        var lexicalBySegment = report.Lexical.ToDictionary(hit => hit.SegmentId, StringComparer.Ordinal);
        var vectorBySegment = report.Vector.ToDictionary(hit => hit.SegmentId, StringComparer.Ordinal);
        var citationsByEvidence = citations.ToDictionary(citation => citation.Id, StringComparer.Ordinal);
        var hits = new List<HybridSearchTraceHitView>();
        foreach (var hit in report.Hits)
        {
            if (!citationsByEvidence.TryGetValue(hit.Citation.Id, out var citation)) continue;
            var lexical = lexicalBySegment.GetValueOrDefault(hit.Segment.Id);
            var vector = vectorBySegment.GetValueOrDefault(hit.Segment.Id);
            hits.Add(new(citation.ResultId, citation.Id, hit.Rank, hit.LexicalRank, hit.VectorRank,
                lexical?.Score, vector?.Score, hit.FusionScore, lexical?.MatchedTerms.Take(16).ToList() ?? []));
        }
        return new(report.Mode.ToString().ToLowerInvariant(), report.Match, report.Terms.Take(16).ToList(),
            report.LexicalWindow, report.VectorWindow, report.TopK, report.MinCosine, report.LexicalMatches,
            report.VectorMatches, report.BelowCosine, report.TotalCandidates, report.CandidatesInWindows,
            report.Lexical.Count, report.Vector.Count, report.Limited, hits);
    }

    private static RetrievalTraceView AnswerSummaryTrace(DocumentAnswerReport report, string? publicationId = null) =>
        new RetrievalTraceView("answer-summary")
        {
            IndexSha256 = report.IndexSha256,
            PublicationId = publicationId,
            RequestSha256 = report.ContextRequestSha256,
            AnswerSummary = AnswerSummary(report)
        };

    private static AnswerSummaryTraceView AnswerSummary(DocumentAnswerReport report)
    {
        var scope = report.Scope;
        return new(report.Status.ToString(), report.Reason.ToString(), report.ContextLimited)
        {
            RankingLimited = scope?.RankingLimited,
            PartialCorpus = scope?.PartialCorpus,
            ContextOmissions = scope?.ContextOmissions,
            PromptOmissions = scope?.PromptOmissions,
            PromptUtf8Bytes = scope?.PromptUtf8Bytes,
            MaxPromptUtf8Bytes = scope?.MaxPromptUtf8Bytes
        };
    }
}
