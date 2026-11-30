namespace Rag.Core;

public sealed record SchemaTypeSpec(string Key);
public sealed record SchemaTypeLimits(int MaxBindings = 40000, int MaxAssignments = 10000, int MaxEvidence = 200000, int MaxDepth = 32)
{
    public void Validate() => Wire.Require(MaxBindings is >= 1 and <= 400000 && MaxAssignments is >= 1 and <= 100000
        && MaxEvidence is >= 1 and <= 400000 && MaxDepth is >= 1 and <= 256, "Presupuestos de tipos fuera de rango.");
}
public sealed record SchemaTypePlan(string Id, string Version, string DataMapId, string ValueMapId, string? DiscoveryPlanId,
    string? DiscoveryCheckpointId, SchemaTypeSpec Spec, string InputSha256, string TaskId, long RegisteredRevision);
public sealed record SchemaTypeCandidate(string SchemaObjectId, string SchemaEvidenceId, string? TypeName, int? Extent);
public sealed record SchemaTypeFact(string BindingId, string UnitPath, string Role, string? Name, string BindingStatus,
    string Status, string? TypeName, string Shape, List<SchemaTypeCandidate> Candidates, List<string> EvidenceIds, List<string> Reasons);
public sealed record SchemaTypeValue(string? TypeName, bool Scalar, string Origin, string Status, List<string> BindingIds, List<string> EvidenceIds);
public sealed record SchemaTypeAssignment(string UnitPath, string ValueResultId, string StepId, string? DataStatementId,
    SchemaTypeValue Source, SchemaTypeValue Target, AblComparison OriginalTypeProof, AblComparison NominalTypeProof,
    bool ContextDependent, string RuntimeStatus, List<string> EvidenceIds, List<string> Reasons);
public sealed record SchemaTypeReport(List<SchemaTypeFact> Facts, List<SchemaTypeAssignment> Assignments,
    List<string> ProfileUnknowns, List<string> Limitations, string Decision);
public sealed record SchemaTypeResult(string Id, string Version, string PlanId, string TaskId, int Attempt, SchemaTypeLimits Budget, SchemaTypeReport Report);
public sealed record SchemaTypeRunReport(string PlanId, int Processed, string TaskState, string? ResultId, bool Cancelled, string ScopeStatement);
