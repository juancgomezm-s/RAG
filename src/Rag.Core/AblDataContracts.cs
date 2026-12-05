using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record AblDataLimits(int MaxStatements = 10000, int MaxAccesses = 20000, int MaxBindings = 40000, int MaxDependencies = 40000)
{
    public void Validate() => Wire.Require(MaxStatements is >= 1 and <= 100000 && MaxAccesses is >= 1 and <= 200000
        && MaxBindings is >= 1 and <= 400000 && MaxDependencies is >= 1 and <= 400000, "Presupuesto de accesos a datos fuera de rango.");
}
public sealed record AblDataStatement(string Id, string Operation, string? ScopeId, EvidenceLocation Location,
    EvidenceLocation? Predicate, EvidenceLocation? Ordering, List<string> Flags, bool FormUnknown)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AblBufferCopySelection? CopySelection { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CopyAssignmentOf { get; init; }
}
public sealed record AblBufferCopyField(string Id, string Name, EvidenceLocation Location);
public sealed record AblBufferCopySelection(string Mode, List<AblBufferCopyField> Fields);
public sealed record AblDataAccess(string Id, string StatementId, string Role, string? Name, EvidenceLocation Location);
public sealed record AblDataDraft(bool Complete, bool ContextUnknown, int RemainingTokens, List<AblDataStatement> Statements,
    List<AblDataAccess> Accesses, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblDataLimits Limits)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AblTableInterface? TableInterface { get; init; }
}
public sealed record AblDataResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string StructureResultId, DateTimeOffset CreatedUtc,
    AblDataDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblDataBinding(string Id, string UnitResultId, string AccessId, string StatementId, string Role, string? Name,
    string Status, List<string> CandidateIds, List<string> Reasons, string SourceEvidenceId, string StatementEvidenceId,
    string? PredicateEvidenceId, string? OrderingEvidenceId, List<string> TargetEvidenceIds, string EvidenceId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? ContextReasons { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeclarationEvidenceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetDeclarationEvidenceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? SourceContextEvidenceIds { get; init; }
}
public sealed record AblDataDependency(string Id, string FromBindingId, string ToBindingId, string Kind, string EvidenceId);
public sealed record AblDataGraph(List<AblDataBinding> Bindings, List<AblDataDependency> Dependencies);
public sealed record AblDataMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string SchemaMapId, string ControlMapId, List<string> UnitResultIds,
    AblDataGraph Graph, AblDataLimits Limits);
public sealed record AblDataPlan(AblSchemaPlan Schema, AblControlPlan Control, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblDataRunReport(AblDataPlan Plan, int Processed, int RemainingUnits, string MapState, bool Cancelled,
    bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblDataLookup(string MapId, List<AblSchemaMapObject> Candidates, List<AblDataBinding> Uses, string ScopeStatement);
public sealed record AblDataContext(string MapId, AblDataBinding Access, AblDataStatement Statement, AblControlContext Control,
    List<AblDataDependency> Dependencies, string ScopeStatement);
