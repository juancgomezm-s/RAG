namespace Rag.Core;

public sealed record DocumentVectorSpace(string Model, string Revision, int Dimensions);
public sealed record DocumentSegmentVector(string SegmentId, string SegmentSha256, double[] Values);
public sealed record DocumentHybridIndexSpec(List<string> CorpusResultIds, DocumentVectorSpace Space,
    List<DocumentSegmentVector> Vectors, bool AllowPartial = false);
public sealed record DocumentHybridIndex(string Version, string Sha256, DocumentHybridIndexSpec Spec);

public enum DocumentHybridMode { Lexical = 1, Vector, Hybrid }
public sealed record DocumentHybridSearchSpec(string Query, DocumentHybridMode Mode, DocumentVectorSpace? Space = null,
    double[]? QueryVector = null, string Match = "all", int LexicalWindow = 20, int VectorWindow = 20, int TopK = 10,
    double MinCosine = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreferredLexicalTerm { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxQueryTerms { get; init; }
    /// <summary>Null keeps the order by number of matched words; <see cref="InformativeRanking.Version"/> weighs them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TermRanking { get; init; }
    /// <summary>
    /// Leaves out the passages about something else when there are passages that name what was asked. For a direct question;
    /// a search that shows its candidates keeps them all.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool FocusTerms { get; init; }
}
public sealed record DocumentHybridContextSpec(DocumentHybridSearchSpec Search, int NeighborRadius = 1,
    int MaxResources = 5, int MaxSegments = 24, int MaxUtf8Bytes = 32768)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExpandDocxTableRows { get; init; }
}
public sealed record DocumentHybridSignalHit(int Rank, string SegmentId, double Score, List<string> MatchedTerms);
public sealed record DocumentHybridHit(int Rank, string CorpusResultId, string ResourceId, string UnitPath,
    DocumentSegment Segment, EvidenceRecord Citation, int? LexicalRank, int? VectorRank, double? FusionScore);
public sealed record DocumentHybridReport(string Version, string IndexSha256, string RequestSha256,
    List<DocumentContextCorpus> Corpora, DocumentVectorSpace Space, string Query, DocumentHybridMode Mode, string Match,
    List<string> Terms, int LexicalWindow, int VectorWindow, int TopK, double MinCosine,
    int LexicalMatches, int VectorMatches, int BelowCosine, List<DocumentHybridSignalHit> Lexical, List<DocumentHybridSignalHit> Vector,
    int TotalCandidates, int CandidatesInWindows, List<DocumentHybridHit> Hits, bool Limited)
{
    /// <summary>Weight of each query word, only when the words were weighed.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<DocumentTermWeight>? TermWeights { get; init; }
    /// <summary>Names in the question that limited the passages, only when there were any.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Names { get; init; }
    /// <summary>Words the question adds to a name and that are part of no name in the library, only when there were any.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Qualifiers { get; init; }
    /// <summary>What the question is about, when no passage says it with that word. See <see cref="DocumentQuerySupport"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? AbsentSubject { get; init; }
}
public sealed record DocumentHybridContextReport(DocumentHybridReport Search, DocumentContextReport Context,
    List<DocumentContextCitation> Citations, bool Limited, string RequestSha256,
    int NeighborRadius, int MaxResources, int MaxSegments, int MaxUtf8Bytes)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExpandDocxTableRows { get; init; }
}
