namespace Rag.Core;

// Offline connector boundary. CredentialReference is an opaque locator only; its value is never a credential.
public enum SnapshotConnectorKind { ApprovedDatabaseView, TypedThirdParty }
public enum SnapshotParameterType { String, Integer, Decimal, Boolean, Date, DateTimeOffset }
public enum SnapshotAclState { Unknown, Present, Malformed }
public enum SnapshotAccessDecision { Deny }
public enum SnapshotValidationState { Valid, Partial, Rejected }

public sealed record SnapshotCredentialReference(string Scheme, string Reference);
public sealed record SnapshotTypedParameter(string Name, SnapshotParameterType Type, string Value);
public sealed record DocumentSnapshotLimits(int MaxPages = 128, int MaxItems = 10000, long MaxPayloadBytes = 67108864,
    int MaxPageItems = 500, int MaxItemBytes = 1048576, int MaxItemMetadataBytes = 16384,
    long MaxMetadataBytes = 16777216);
public sealed record DocumentSnapshotSourceSpec(string SourceId, SnapshotConnectorKind Kind, string ConfigRevision,
    string ConnectorVersion, string NormalizationVersion, DocumentSnapshotLimits Limits,
    SnapshotCredentialReference? Credential = null, string? ApprovedQueryId = null, string? ApprovedViewId = null,
    List<SnapshotTypedParameter>? Parameters = null);

public sealed record SnapshotAclGrant(string PrincipalReference, List<string> Permissions);
public sealed record SnapshotAcl(SnapshotAclState State, List<SnapshotAclGrant> Grants);
public sealed record DocumentSnapshotItem(string ExternalId, string DisplayName, string ContentVersion,
    string ContentSha256, string ContentType, byte[] Payload, SnapshotAcl Acl,
    DateTimeOffset? ModifiedUtc = null, string? CanonicalResourceKey = null);
public sealed record DocumentSnapshotTombstone(string ExternalId, string ContentVersion, DateTimeOffset? DeletedUtc = null);
public sealed record DocumentSnapshotPage(string SourceId, string ConfigRevision, string Watermark,
    string? RequestCursor, string? NextCursor, bool IsFinal, List<DocumentSnapshotItem> Items,
    List<DocumentSnapshotTombstone> Tombstones, string ConnectorVersion, string NormalizationVersion);

public sealed record DocumentSnapshotValidation(SnapshotValidationState State, List<string> Diagnostics,
    bool CompleteEnumeration, string ConfigRevision, string Watermark, int Pages, int Items,
    long PayloadBytes, long MetadataBytes, string ConnectorVersion, string NormalizationVersion);
public sealed record DocumentSnapshotCheckpoint(string Id, string SourceId, string ConfigRevision, string Watermark,
    string? NextCursor, int Pages, int Items, long PayloadBytes, List<DocumentSnapshotItem> ItemsByExternalId,
    long MetadataBytes, List<DocumentSnapshotTombstone> TombstonesByExternalId, List<string> PageIds,
    string ConnectorVersion, string NormalizationVersion, bool Complete, bool Cancelled);
public sealed record DocumentSnapshotCandidateItem(DocumentSnapshotItem Item, SnapshotAccessDecision Access,
    string AccessReason);
public sealed record DocumentSnapshotProposal(string Id, string SourceId, string ConfigRevision, string Watermark,
    List<DocumentSnapshotCandidateItem> Items, List<DocumentSnapshotTombstone> Tombstones,
    DocumentSnapshotValidation Validation, bool CanPublish);
