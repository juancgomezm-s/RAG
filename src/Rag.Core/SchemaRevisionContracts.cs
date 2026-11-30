using System.Text.Json.Serialization;

namespace Rag.Core;

public sealed record SchemaRevisionOptions(string? Kind = null, int Offset = 0, int MaxItems = 100,
    int MaxDetails = 20, bool AllowProfileChange = false, bool AllowSelectionChange = false);

public sealed record SchemaRevisionSelection(string MapId, string SnapshotId, string ProfileId, long Generation,
    bool Current, string? DeclaredSchemaVersion, List<string> Units);

public sealed record SchemaRevisionKey(string Kind, string? Database, string? Table, string Name);

public sealed record SchemaRevisionCandidate(string ObjectId, string Name, string? ParentObjectId, EvidenceRecord Evidence);

public enum SchemaRevisionMatch { Ambiguous, OnlyBefore, OnlyAfter, Paired }
public enum SchemaRevisionProof { SameRecordedValue, Different, Unknown }

public sealed record SchemaRevisionAttribute(string Name, string? Before, string? After, SchemaRevisionProof Proof);

public sealed record SchemaRevisionIndexMember(int Position, string Direction, string FieldObjectId, EvidenceRecord Evidence)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Abbreviated { get; init; }
}

public sealed record SchemaRevisionIndexChange(string Name, SchemaRevisionIndexMember? Before, SchemaRevisionIndexMember? After);

public sealed record SchemaRevisionIndexDiff(int ChangeCount, List<SchemaRevisionIndexChange> Changes);

public sealed record SchemaRevisionRow(SchemaRevisionKey Key, SchemaRevisionMatch Match, bool AmbiguousParent,
    int BeforeCount, int AfterCount, List<SchemaRevisionCandidate> Before, List<SchemaRevisionCandidate> After,
    List<SchemaRevisionAttribute> Attributes, SchemaRevisionIndexDiff? Index);

public sealed record SchemaRevisionPage(string SourceId, SchemaRevisionSelection Before, SchemaRevisionSelection After,
    bool ProfileChanged, bool SelectionChanged, SchemaRevisionOptions Options, int TotalKeys, int? NextOffset,
    List<SchemaRevisionRow> Rows, string ScopeStatement);
