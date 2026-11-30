using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record AblSchemaLimits(int MaxObjects = 10000, int MaxIndexFields = 20000, int MaxBindings = 20000)
{
    public void Validate() => Wire.Require(MaxObjects is >= 1 and <= 100000 && MaxIndexFields is >= 1 and <= 200000
        && MaxBindings is >= 1 and <= 200000, "Presupuesto de esquema fuera de rango.");
}
public sealed record AblSchemaIndexField(string Id, string Name, string FieldId, string Direction, EvidenceLocation Location)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Abbreviated { get; init; }
}
public sealed record AblSchemaObject(string Id, string Kind, string Name, string? Database, string? ParentId, string? TypeName,
    int? Extent, bool? Mandatory, bool? Unique, bool? Primary, bool? Inactive, EvidenceLocation Location, List<AblSchemaIndexField> IndexFields)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? WordIndex { get; init; }
}
public sealed record AblSchemaSequence(string Id, string Name, string? Database, string Initial, string Increment,
    bool CycleOnLimit, string? Minimum, string? Maximum, EvidenceLocation Location);
public sealed record AblSchemaTriggerDeclaration(string Id, string OwnerId, SchemaTriggerEvent Event,
    bool OverrideDeclared, string? DeclaredCrc, string? Procedure, EvidenceLocation Location);
public sealed record AblSchemaValidationDeclaration(string Id, string OwnerId, string Kind, string Text,
    EvidenceLocation Location);
public sealed record AblSchemaDraft(bool Complete, int RemainingTokens, List<AblSchemaObject> Objects, List<AblDiagnostic> Diagnostics,
    AblLimits TextLimits, AblSchemaLimits Limits)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AblSchemaSequence>? Sequences { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AblSchemaTriggerDeclaration>? TriggerDeclarations { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AblSchemaValidationDeclaration>? ValidationDeclarations { get; init; }
}
public sealed record AblSchemaResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string? DeclaredSchemaVersion, DateTimeOffset CreatedUtc,
    AblSchemaDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblSchemaMapObject(string Id, string LocalId, string UnitResultId, AblSchemaObject Definition, string EvidenceId);
public sealed record AblSchemaBinding(string Id, string StructureResultId, string ItemId, string Operation, string? TargetName,
    string Status, string Reason, List<string> CandidateIds, string SourceEvidenceId, string EvidenceId);
public sealed record AblSchemaMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, string? DeclaredSchemaVersion, DateTimeOffset CreatedUtc, List<string> SchemaUnitPaths, List<string> SchemaResultIds,
    string StructureMapId, List<AblSchemaMapObject> Objects, List<AblSchemaBinding> Bindings, AblSchemaLimits Limits);
public sealed record AblSchemaPlan(AblStructurePlan Structure, List<string> SchemaUnitPaths, List<string> SchemaTaskIds, string MapTaskId);
public sealed record AblSchemaRunReport(AblSchemaPlan Plan, int Processed, int RemainingSchemaUnits, string MapState, bool Cancelled,
    bool BudgetExhausted, List<string> Results, string ScopeStatement);
public sealed record AblSchemaLookup(string MapId, string Kind, string Name, List<AblSchemaMapObject> Candidates, List<AblSchemaBinding> Uses,
    string ScopeStatement);
