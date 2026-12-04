namespace Rag.Core;

public sealed record AblStructureLimits(int MaxItems = 10000, int MaxDepth = 128)
{
    public void Validate()
    {
        Wire.Require(MaxItems is >= 1 and <= 100000 && MaxDepth is >= 1 and <= 4096, "Presupuesto estructural fuera de rango.");
    }
}
public enum AblRoutineKind { Procedure, Function, FunctionForward, Method, Constructor }
public enum AblDeclarationKind { Parameter, Variable, Buffer }
public enum AblCallKind { Run, Function }
public enum AblLocalBinding { UniqueLocalDefinition, Unresolved, Ambiguous, ContextDependent, Dynamic, External }
public sealed record AblRoutine(string Id, string Name, AblRoutineKind Kind, string? ReturnType,
    EvidenceLocation Header, EvidenceLocation? Body, bool Closed, bool IsDefinition);
public sealed record AblDeclaration(string Id, string Name, AblDeclarationKind Kind, string? Direction, string? TypeName,
    string? TargetName, string? ScopeId, EvidenceLocation Location, bool DetailsComplete)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DeclaringClass { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? TargetKind { get; init; }
}
public sealed record AblLocalCall(string Id, AblCallKind Kind, string? Name, string? ScopeId, EvidenceLocation Location,
    AblLocalBinding Binding, string? RoutineId);
public sealed record AblDataReference(string Id, string Operation, string? TargetName, string? ScopeId,
    EvidenceLocation Location, string? BufferDeclarationId);
public sealed record AblStructureDraft(bool Complete, bool LocalBindingSafe, string? Encoding, int Tokens,
    List<AblRoutine> Routines, List<AblDeclaration> Declarations, List<AblLocalCall> Calls,
    List<AblDataReference> DataReferences, List<AblDiagnostic> Diagnostics, AblLimits TextLimits, AblStructureLimits Limits)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblDataDeclaration>? DataDeclarations { get; init; }
}
public enum AblDataDeclarationKind { TempTable, Field, Dataset, TableParameter, DatasetParameter, TableHandleParameter, DatasetHandleParameter, BufferParameter, BeforeTable, Index, DataRelation }
/// <summary>Typed syntax, not a scalar binding or an AVM object identity. Target names are unresolved.</summary>
public sealed record AblDataDeclaration(string Id, string Name, AblDataDeclarationKind Kind, string? ScopeId,
    string? DeclaringClass, string? ParentId, string? Direction, string? TypeName, List<string> TargetNames, EvidenceLocation Location)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblDataOption>? Options {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblDataIndexField>? IndexFields {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<AblDataRelationPair>? RelationFields {get;init;}
}
public sealed record AblDataOption(string Kind,string Value,string ValueKind,EvidenceLocation Location);
public sealed record AblDataIndexField(string Name,string? Order,EvidenceLocation Location);
public sealed record AblDataRelationPair(string ParentField,string ChildField,EvidenceLocation Location);
public sealed record AblStructureResult(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string UnitPath, string SourceSha256, string AdapterVersion, string LexicalResultId, DateTimeOffset CreatedUtc,
    AblStructureDraft Analysis, Dictionary<string, string> EvidenceByItem);
public sealed record AblStructureNode(string Id, string Kind, string Name, string UnitResultId, string LocalId, string? EvidenceId);
public sealed record AblStructureEdge(string? From, string? To, string Kind, string? TargetName,
    string UnitResultId, string ItemId, string EvidenceId, EvidenceLocation Location);
public sealed record AblStructureMap(string Id, string TaskId, int Attempt, string SnapshotId, string ProfileId, long Generation,
    string AdapterVersion, DateTimeOffset CreatedUtc, string LexicalGraphId, List<string> UnitResultIds, List<AblStructureNode> Nodes,
    List<AblStructureEdge> Edges, List<List<string>> CallCycles, AblLimits Limits);
public sealed record AblStructurePlan(AblPlan Lexical, List<string> UnitTaskIds, string MapTaskId);
public sealed record AblStructureRunReport(AblStructurePlan Plan, int Processed, int RemainingLexicalUnits,
    int RemainingStructureUnits, string MapState, bool Cancelled, bool BudgetExhausted, List<string> Results, string ScopeStatement);
