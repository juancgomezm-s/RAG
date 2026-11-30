using System.Globalization;

namespace Rag.Core;

public sealed partial class Workspace
{
    public SchemaRevisionPage CompareSchemaRevisions(string beforeMapId, string afterMapId,
        SchemaRevisionOptions? options = null, CancellationToken cancellation = default)
    {
        options ??= new();
        Wire.Require(options.Kind is null or "Database" or "Table" or "Field" or "Index"
            && options.Offset >= 0 && options.MaxItems is >= 1 and <= 200 && options.MaxDetails is >= 1 and <= 100,
            "Filtro o presupuesto de comparación de esquema inválido.");
        cancellation.ThrowIfCancellationRequested();
        var input = _store.Read(state =>
        {
            Wire.Require(state.SchemaMaps.TryGetValue(beforeMapId, out var before), "Mapa anterior de esquema desconocido.");
            Wire.Require(state.SchemaMaps.TryGetValue(afterMapId, out var after), "Mapa posterior de esquema desconocido.");
            var sourceId = state.Snapshots[before.SnapshotId].SourceId;
            Wire.Require(sourceId == state.Snapshots[after.SnapshotId].SourceId && before.Generation < after.Generation,
                "Seleccione mapas de la misma fuente en activaciones distintas y orden ascendente.");
            var profileChanged = before.ProfileId != after.ProfileId;
            var selectionChanged = !before.SchemaUnitPaths.SequenceEqual(after.SchemaUnitPaths, StringComparer.Ordinal);
            Wire.Require(!profileChanged || options.AllowProfileChange, "Cambio de perfil de esquema requiere aceptación explícita.");
            Wire.Require(!selectionChanged || options.AllowSelectionChange, "Cambio de selección .df requiere aceptación explícita.");
            SchemaRevisionSelection Selection(AblSchemaMap map) => new(map.Id, map.SnapshotId, map.ProfileId, map.Generation,
                CurrentSchemaMap(state, map), map.DeclaredSchemaVersion, map.SchemaUnitPaths);
            return (State: state, SourceId: sourceId, Before: before, After: after, BeforeSelection: Selection(before),
                AfterSelection: Selection(after), ProfileChanged: profileChanged, SelectionChanged: selectionChanged);
        });
        var left = new SchemaRevisionSide(input.State, input.Before, cancellation);
        var right = new SchemaRevisionSide(input.State, input.After, cancellation);
        var keys = left.Groups.Keys.Union(right.Groups.Keys, SchemaKeyComparer.Instance)
            .Where(key => options.Kind is null || key.Kind == options.Kind)
            .OrderBy(key => key.Kind, StringComparer.Ordinal)
            .ThenBy(key => key.Database, StringComparer.OrdinalIgnoreCase)
            .ThenBy(key => key.Table, StringComparer.OrdinalIgnoreCase)
            .ThenBy(key => key.Name, StringComparer.OrdinalIgnoreCase).ToList();
        Wire.Require(options.Offset <= keys.Count, "Desplazamiento fuera de las claves seleccionadas.");
        var rows = new List<SchemaRevisionRow>();
        foreach (var key in keys.Skip(options.Offset).Take(options.MaxItems))
        {
            cancellation.ThrowIfCancellationRequested();
            var before = left.Groups.GetValueOrDefault(key) ?? [];
            var after = right.Groups.GetValueOrDefault(key) ?? [];
            var parent = new SchemaRevisionKey("Table", key.Database, null, key.Table ?? "");
            var ambiguousParent = key.Table is not null &&
                ((left.Groups.GetValueOrDefault(parent)?.Count ?? 0) > 1 || (right.Groups.GetValueOrDefault(parent)?.Count ?? 0) > 1);
            var match = (before.Count, after.Count) switch
            {
                _ when ambiguousParent => SchemaRevisionMatch.Ambiguous,
                (1, 1) => SchemaRevisionMatch.Paired,
                (1, 0) => SchemaRevisionMatch.OnlyBefore,
                (0, 1) => SchemaRevisionMatch.OnlyAfter,
                _ => SchemaRevisionMatch.Ambiguous
            };
            var attributes = new List<SchemaRevisionAttribute>();
            SchemaRevisionIndexDiff? index = null;
            if (match == SchemaRevisionMatch.Paired)
            {
                var a = before[0].Definition;
                var b = after[0].Definition;
                if (key.Kind == "Field")
                {
                    attributes.Add(CompareAttribute("TypeName", a.TypeName, b.TypeName));
                    attributes.Add(CompareAttribute("Extent", a.Extent?.ToString(CultureInfo.InvariantCulture), b.Extent?.ToString(CultureInfo.InvariantCulture)));
                    attributes.Add(CompareAttribute("Mandatory", Flag(a.Mandatory), Flag(b.Mandatory)));
                }
                if (key.Kind == "Index")
                {
                    attributes.Add(CompareAttribute("Unique", Flag(a.Unique), Flag(b.Unique)));
                    attributes.Add(CompareAttribute("Primary", Flag(a.Primary), Flag(b.Primary)));
                    attributes.Add(CompareAttribute("Inactive", Flag(a.Inactive), Flag(b.Inactive)));
                    attributes.Add(CompareAttribute("WordIndex", Flag(a.WordIndex), Flag(b.WordIndex)));
                    index = CompareIndex(left, before[0], right, after[0], options.MaxDetails, cancellation);
                }
            }
            rows.Add(new(key, match, ambiguousParent, before.Count, after.Count, left.Candidates(before, options.MaxDetails),
                right.Candidates(after, options.MaxDetails), attributes, index));
        }
        cancellation.ThrowIfCancellationRequested();
        var next = options.Offset + rows.Count;
        return new(input.SourceId, input.BeforeSelection, input.AfterSelection, input.ProfileChanged, input.SelectionChanged,
            options, keys.Count, next < keys.Count ? next : null, rows,
            "Comparación nominal de selecciones .df registradas. Una clave exclusiva solo pertenece a uno de los mapas elegidos. "
            + "Se comparan atributos retenidos por el adaptador y posiciones de índice declaradas. Migraciones, efectos, "
            + "renombres y esquema desplegado quedan fuera del alcance.");
    }

    private static string? Flag(bool? value) => value switch { true => "true", false => "false", null => null };

    private static SchemaRevisionAttribute CompareAttribute(string name, string? before, string? after) => new(name, before, after,
        before is null || after is null ? SchemaRevisionProof.Unknown
            : before == after ? SchemaRevisionProof.SameRecordedValue : SchemaRevisionProof.Different);

    private static SchemaRevisionIndexDiff CompareIndex(SchemaRevisionSide left, AblSchemaMapObject before,
        SchemaRevisionSide right, AblSchemaMapObject after, int maxDetails, CancellationToken cancellation)
    {
        var a = IndexMembers(before);
        var b = IndexMembers(after);
        var changes = new List<SchemaRevisionIndexChange>();
        var count = 0;
        foreach (var name in a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            cancellation.ThrowIfCancellationRequested();
            var (oldField, oldPosition) = a.GetValueOrDefault(name);
            var (newField, newPosition) = b.GetValueOrDefault(name);
            if (oldField is not null && newField is not null && oldPosition == newPosition && oldField.Direction == newField.Direction
                && oldField.Abbreviated == newField.Abbreviated)
                continue;
            count++;
            if (changes.Count >= maxDetails) continue;
            changes.Add(new(name, oldField is null ? null : left.IndexMember(before, oldField, oldPosition),
                newField is null ? null : right.IndexMember(after, newField, newPosition)));
        }
        return new(count, changes);
    }

    private static Dictionary<string, (AblSchemaIndexField Field, int Position)> IndexMembers(AblSchemaMapObject index) =>
        index.Definition.IndexFields.Select((field, offset) => (Field: field, Position: offset + 1))
            .ToDictionary(item => item.Field.Name, StringComparer.OrdinalIgnoreCase);

    private sealed class SchemaKeyComparer : IEqualityComparer<SchemaRevisionKey>
    {
        public static SchemaKeyComparer Instance { get; } = new();
        private static StringComparer Names => StringComparer.OrdinalIgnoreCase;

        public bool Equals(SchemaRevisionKey? x, SchemaRevisionKey? y) => x is null || y is null ? x == y
            : x.Kind == y.Kind && Names.Equals(x.Database, y.Database) && Names.Equals(x.Table, y.Table) && Names.Equals(x.Name, y.Name);

        public int GetHashCode(SchemaRevisionKey key)
        {
            var hash = new HashCode();
            hash.Add(key.Kind, StringComparer.Ordinal);
            hash.Add(key.Database, Names);
            hash.Add(key.Table, Names);
            hash.Add(key.Name, Names);
            return hash.ToHashCode();
        }
    }

    private sealed class SchemaRevisionSide
    {
        private readonly WorkspaceState _state;
        private readonly Dictionary<(string UnitId, string LocalId), AblSchemaMapObject> _objects;
        public Dictionary<SchemaRevisionKey, List<AblSchemaMapObject>> Groups { get; } = new(SchemaKeyComparer.Instance);

        public SchemaRevisionSide(WorkspaceState state, AblSchemaMap map, CancellationToken cancellation)
        {
            _state = state;
            _objects = map.Objects.ToDictionary(o => (o.UnitResultId, o.LocalId));
            foreach (var obj in map.Objects)
            {
                cancellation.ThrowIfCancellationRequested();
                var d = obj.Definition;
                var parent = Parent(obj);
                var key = new SchemaRevisionKey(d.Kind, parent is null ? d.Database : parent.Definition.Database,
                    parent?.Definition.Name, d.Name);
                if (!Groups.TryGetValue(key, out var group)) Groups.Add(key, group = []);
                group.Add(obj);
            }
        }

        private AblSchemaMapObject? Parent(AblSchemaMapObject obj) =>
            obj.Definition.ParentId is { } parentId ? _objects[(obj.UnitResultId, parentId)] : null;

        public List<SchemaRevisionCandidate> Candidates(List<AblSchemaMapObject> group, int maxDetails) => group.Take(maxDetails)
            .Select(o => new SchemaRevisionCandidate(o.Id, o.Definition.Name, Parent(o)?.Id, _state.Evidence[o.EvidenceId])).ToList();

        public SchemaRevisionIndexMember IndexMember(AblSchemaMapObject index, AblSchemaIndexField field, int position) =>
            new(position, field.Direction, _objects[(index.UnitResultId, field.FieldId)].Id,
                _state.Evidence[_state.Schemas[index.UnitResultId].EvidenceByItem[field.Id]]) { Abbreviated = field.Abbreviated };
    }
}
