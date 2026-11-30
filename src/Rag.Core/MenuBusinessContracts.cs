namespace Rag.Core;

public sealed record MenuDataEvidence(string Category,string UnitPath,string Operation,string? Name,string EvidenceId,
    string Qualification,string? TriggerDeclarationId=null);
public sealed record MenuTriggerEvidence(string Table,string Event,string? Procedure,string EvidenceId,string State);
public sealed record MenuBusinessAnswer(string Question,string SnapshotId,string ProfileId,long Generation,string Status,string Text,
    string? SelectedMenuItem,AblMenuReport Menu,List<MenuCandidateEdge> SelectedEdges,List<MenuDataEvidence> DirectUnitWrites,
    List<MenuTriggerEvidence> DeclaredTriggers,List<MenuDataEvidence> ConditionalTriggerUnitWrites,
    IReadOnlyList<AblEvidenceExcerpt> VerifiedEvidence,List<string> Gaps,string MatchingMethod);
