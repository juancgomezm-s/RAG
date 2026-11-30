namespace Rag.Core;

public sealed record EvidenceAuditSpec(string Key, int MaxEvidence = 40000);
public sealed record EvidenceAuditLimits(int MaxUnits = 1000, long MaxTotalBytes = 64L * 1024 * 1024,
    int MaxFileBytes = 4 * 1024 * 1024, int MaxRanges = 40000)
{
    public void Validate() => Wire.Require(MaxUnits is >= 1 and <= 10000 && MaxTotalBytes is >= 1 and <= 1024L * 1024 * 1024
        && MaxFileBytes is >= 1 and <= 64 * 1024 * 1024 && MaxRanges is >= 1 and <= 400000, "Presupuestos de auditoría fuera de rango.");
}
public sealed record EvidenceAuditAnchor(string EvidenceId, EvidenceLocation Location, Support Support);
public sealed record EvidenceAuditUnit(string UnitPath, string SourceSha256, long ExpectedBytes, List<EvidenceAuditAnchor> Anchors);
public sealed record EvidenceAuditClaim(string CandidateKey, string? FieldKey, string Dimension, bool Unknown, List<string> EvidenceIds);
public sealed record EvidenceAuditManifest(List<EvidenceAuditClaim> Claims, List<EvidenceAuditUnit> Units);
public sealed record EvidenceAuditPlan(string Id, string Version, string PackageId, string? DiscoveryPlanId, string? DiscoveryCheckpointId,
    EvidenceAuditSpec Spec, string InputSha256, EvidenceAuditManifest Manifest, string TaskId, long RegisteredRevision);
public enum EvidenceAuditStatus { VerifiedAtRead, Changed, Missing, AccessDenied, UnsafePath, Unstable, IoError, BudgetExceeded, Cancelled }
public sealed record EvidenceAuditRange(string EvidenceId, long ByteOffset, long ByteLength, string Sha256);
public sealed record EvidenceAuditObservation(string UnitPath, EvidenceAuditStatus Status, long BytesRead, long? ObservedBytes,
    string? ObservedSha256, List<EvidenceAuditRange> Ranges, string? DiagnosticCode);
public sealed record EvidenceAuditClaimCheck(string CandidateKey, string? FieldKey, string Dimension, bool Unknown, string Status, List<string> EvidenceIds);
public sealed record EvidenceAuditReport(bool Complete, long BytesRead, int VerifiedUnits, int VerifiedRanges,
    List<EvidenceAuditObservation> Units, List<EvidenceAuditClaimCheck> Claims, string Decision);
public sealed record EvidenceAuditResult(string Id, string Version, string PlanId, string TaskId, int Attempt,
    DateTimeOffset StartedUtc, DateTimeOffset FinishedUtc, EvidenceAuditLimits Budget, EvidenceAuditReport Report);
public sealed record EvidenceAuditRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled, string ScopeStatement);
