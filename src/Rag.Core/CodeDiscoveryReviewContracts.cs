namespace Rag.Core;

public sealed record CodeDiscoveryReviewLimits(
    int MaxBindings = 20000,
    int MaxCandidates = 200,
    int MaxReferences = 20000,
    int MaxParents = 128,
    int MaxQuestions = 200,
    int MaxEvidenceReferences = 400,
    int MaxGraphItems = 2000)
{
    internal static HypothesisSuggestionLimits DecisionSuggestions { get; } = new(
        MaxBindings: 20000, MaxCandidates: 10000, MaxReferences: 20000, MaxParents: 128);

    public void Validate()
    {
        Wire.Require(MaxBindings is >= 1 and <= 200000 && MaxCandidates is >= 1 and <= 10000
            && MaxReferences is >= 1 and <= 400000 && MaxParents is >= 1 and <= 512
            && MaxQuestions is >= 1 and <= 10000 && MaxEvidenceReferences is >= 1 and <= 10000
            && MaxGraphItems is >= 1 and <= 10000,
            "Límites del expediente de descubrimiento fuera de rango.");
    }

    internal HypothesisSuggestionLimits Suggestions() => new(MaxBindings, MaxCandidates, MaxReferences, MaxParents);
}

public sealed record CodeDiscoveryQueueCursor(string AfterResultId, string? AfterTargetType, string? AfterTargetId);
public sealed record CodeDiscoveryQueueItem(string ResultId, string RootPath, string TargetType, string TargetId,
    string TargetLabel, string? Outcome, string? DeclaredAuthor = null, string? Reason = null);
public sealed record CodeDiscoveryQueuePage(List<CodeDiscoveryQueueItem> Items, int ResultsExamined,
    bool HasMore, CodeDiscoveryQueueCursor? NextCursor, bool Partial);

public sealed record CodeDiscoveryReviewCitationUse(string TargetType, string TargetId, string? Aspect,
    string? ReferencedEvidenceId, Support? ReferencedSupport);
public sealed record CodeDiscoveryReviewCitation(string EvidenceId, string UnitPath, EvidenceLocation Location,
    string SourceSha256, string RangeSha256, string? Text, bool OriginalBytesVerifiedAtRead,
    List<CodeDiscoveryReviewCitationUse> Uses);
public sealed record CodeDiscoveryReviewQuestion(string Id, string Code, string? NodeId, string? UnitPath,
    string? NodeLabel, List<string> SourceEvidenceIds);
public sealed record CodeDiscoveryReviewTermMatch(string Term, List<string> Fields, List<string> Values);
public sealed record CodeDiscoveryReviewMatchTrace(string TargetType, string TargetId,
    List<CodeDiscoveryReviewTermMatch> Terms);
public sealed record CodeDiscoveryReviewFacet(string Kind, string Value, int Count);
public sealed record CodeDiscoveryReviewGraphNode(string Id, string Kind, string Label, string UnitPath);
public sealed record CodeDiscoveryReviewEvidenceAssociation(string TargetType, string TargetId, List<string> EvidenceIds);
public sealed record CodeDiscoveryReviewGraphRelation(string Id, string From, string To, string Kind,
    List<string> EvidenceIds, List<CodeDiscoveryReviewEvidenceAssociation> Associations);
public sealed record CodeDiscoveryReviewObjectResolution(string Status, string? TargetUnitPath, List<string> CandidateUnitPaths);
public sealed record CodeDiscoveryReviewObjectClass(string Name, string? BaseName, string HeaderEvidenceId,
    EvidenceLocation HeaderLocation, string? BaseEvidenceId, EvidenceLocation? BaseLocation,
    CodeDiscoveryReviewObjectResolution Resolution);
public sealed record CodeDiscoveryReviewSuperSite(string MethodName, string CallerRoutineId, string CallerName,
    string CallerEvidenceId, EvidenceLocation Location, string EvidenceId, string DispatchStatus);
public sealed record CodeDiscoveryReviewObjectRelations(string Id, string GraphId, string StructureMapId, string Version,
    string RootPath, bool Complete, CodeDiscoveryReviewObjectClass? Class, List<CodeDiscoveryReviewSuperSite> SuperSites,
    string ScopeStatement);
public sealed record CodeDiscoveryReviewBufferFields(string Id, string GraphId, string StructureMapId, string Version,
    string RootPath, bool Complete, List<AblExploreBufferFieldAccess> Accesses, string ScopeStatement);
public sealed record CodeDiscoveryReviewReport(
    string Version,
    string SourceId,
    string SnapshotId,
    string ProfileId,
    long Generation,
    bool SnapshotPartial,
    string PlanId,
    string Direction,
    string DynamicMapId,
    string DataMapId,
    string ControlMapId,
    string GraphId,
    string ResultId,
    string RootPath,
    bool KnownGraphWalkComplete,
    int GraphNodes,
    int GraphCandidateEdges,
    int GraphOpenQuestions,
    string? Query,
    List<string> QueryTerms,
    List<CodeDiscoveryReviewFacet> SearchFacets,
    List<CodeDiscoveryReviewMatchTrace> MatchTraces,
    string? SelectedGraphNodeId,
    bool GraphTruncated,
    List<CodeDiscoveryReviewGraphNode> GraphNodeItems,
    List<CodeDiscoveryReviewGraphRelation> GraphRelations,
    bool CandidateDiscoveryAvailable,
    bool CandidateDiscoveryComplete,
    int ExaminedBindings,
    int RemainingBindings,
    List<string> CandidateStopReasons,
    int TotalMatchingCandidates,
    int ReturnedCandidates,
    bool CandidatesTruncated,
    List<HypothesisSuggestionItem> Candidates,
    int TotalOpenQuestions,
    int ReturnedOpenQuestions,
    bool QuestionsTruncated,
    List<CodeDiscoveryReviewQuestion> OpenQuestions,
    int TotalEvidenceReferences,
    int IncludedEvidenceReferences,
    bool EvidenceTruncated,
    List<string> UnanchoredEvidenceReferences,
    List<CodeDiscoveryReviewCitation> Citations,
    string ScopeStatement,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CodeDiscoveryReviewObjectRelations? ObjectRelations = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    CodeDiscoveryReviewBufferFields? BufferFields = null);
