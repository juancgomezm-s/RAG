namespace Rag.Core;

public enum TechnicalEvidenceBasis { Code, Contract, Documentation, Demo, Trial, Proposal }
public enum TechnicalArtifactRelation { Package, Deployment }
public enum TechnicalReuseDecision { Deferred, ReuseCandidate, AdaptCandidate, Rejected }
public sealed record TechnicalArtifactLink(TechnicalArtifactRelation Relation, string RecordId);
public sealed record TechnicalProvenanceSpec(string Key, string UnitPath, TechnicalEvidenceBasis? DeclaredBasis, string InspectedScope,
    string? DeclaredVersion = null, string? DeclaredLicense = null, string? PublishedSha256 = null,
    List<TechnicalArtifactLink>? Links = null, TechnicalReuseDecision? ReuseDecision = null, string? DecisionReason = null);
public sealed record TechnicalProvenanceRecord(string Id, string Version, string SnapshotId, string ProfileId, long Generation,
    string InventorySha256, TechnicalProvenanceSpec Spec, string HashComparison, string Attestation, long RegisteredRevision);
