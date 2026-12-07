namespace Rag.Core;

// One physical declaration shared by caller/callee, not general ABL preprocessing
// or an ordinal/name-based guess between independently declared tables.
internal sealed class AblTableReturnResolver
{
    internal sealed record Table(AblStructureResult Owner, AblDataDeclaration Declaration, List<string> Evidence, long At);
    internal sealed record Root(bool Complete, List<Table> Tables, List<string> Reasons);
    internal sealed record Field(string Name, string Type, int Extent);
    internal sealed record Shape(List<Field> Fields, List<string> Evidence, string Fingerprint);
    private readonly WorkspaceState _state;
    private readonly AblSchemaMap _schema;
    private readonly Dictionary<string, AblDataResult> _units;
    private readonly AblGraphResult _lexical;
    private readonly AnalysisProfile _profile;
    private readonly Dictionary<string, Root> _roots = new(StringComparer.Ordinal);
    private readonly Dictionary<(string, string), Shape?> _shapes = [];
    internal AblTableReturnResolver(WorkspaceState state, List<AblDataResult> units, AblSchemaMap schema)
    {
        _state = state; _schema = schema; _units = units.ToDictionary(u => u.UnitPath, StringComparer.Ordinal);
        _lexical = state.AblGraphs[state.StructureMaps[schema.StructureMapId].LexicalGraphId];
        _profile = state.Snapshots[schema.SnapshotId].Profile;
    }
    internal Root Resolve(string path)
    {
        if (_roots.TryGetValue(path, out var saved)) return saved;
        var unit = _units[path]; var structure = _state.StructureUnits[unit.StructureResultId];
        var tables = new List<Table>(); var reasons = new List<string>();
        var syntax = unit.Analysis.TableInterface;
        if (unit.AdapterVersion is not (AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion) || !unit.Analysis.Complete || syntax is null
            || _profile.Unknowns().Count > 0 || _profile.Defines?.Count > 0
            || !(_profile.LanguageVersion == "11.7" || _profile.LanguageVersion?.StartsWith("11.7.", StringComparison.Ordinal) == true)) reasons.Add("TABLE_PROFILE_OR_SYNTAX_UNCONFIRMED");
        var diagnostics = structure.Analysis.Diagnostics;
        if (!structure.Analysis.Complete || structure.Analysis.Routines.Count != 0
            || (structure.Analysis.DataDeclarations ?? []).Any(d => d.DeclaringClass is not null)
            || diagnostics.Any(d => d.Code is not ("STRUCT_INCLUDE" or "STRUCT_TYPED_DATA_CONTEXT" or "STRUCT_SCHEMA_UNRESOLVED" or "STRUCT_CALL_CONTEXTDEPENDENT")
                && !(d.Code == "STRUCT_DECLARATION_TYPE" && syntax?.Formals.Any(f => f.Supported && f.Kind == "Table" && f.Location == d.Location) == true)))
            reasons.Add("TABLE_SCOPE_UNCONFIRMED");
        if (structure.Analysis.Declarations.Where(d => d.Kind == AblDeclarationKind.Parameter)
            .Any(d => syntax?.Formals.Any(f => f.Location == d.Location) != true)) reasons.Add("TABLE_FORMAL_DECLARATION_NOT_ACCOUNTED");
        if (structure.Analysis.Declarations.Any(d => d.Kind == AblDeclarationKind.Buffer
            || _schema.Objects.Any(o => o.Definition.Database is { } db && d.Name.Equals(db, StringComparison.OrdinalIgnoreCase))))
            reasons.Add("TABLE_BUFFER_OR_SCHEMA_QUALIFIER_SCOPE_UNCONFIRMED");
        void Local(AblStructureResult owner, List<string> invocations, long at)
        {
            foreach (var d in (owner.Analysis.DataDeclarations ?? []).Where(d => d.Kind == AblDataDeclarationKind.TempTable))
            {
                if (d.ScopeId != AblStructureAnalyzer.MainScope || d.DeclaringClass is not null) { reasons.Add("TABLE_DECLARATION_SCOPE_UNKNOWN"); continue; }
                tables.Add(new(owner, d, invocations.Append(owner.EvidenceByItem[d.Id]).Distinct(StringComparer.Ordinal).ToList(), at < 0 ? d.Location.ByteOffset + d.Location.ByteLength : at));
            }
        }
        Local(structure, [], -1);
        foreach (var edge in _lexical.Edges.Where(e => e.From == path && e.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor))
        {
            if (edge.Kind != AblReferenceKind.Include || edge.Binding != AblBinding.CandidateInInventory || edge.ContextDependent
                || edge.To is null || !_units.TryGetValue(edge.To, out var include) || !include.Analysis.Complete
                || include.AdapterVersion is not (AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion) || include.Analysis.TableInterface?.DeclarationOnly != true
                || _lexical.Edges.Any(e => e.From == edge.To && e.Kind is AblReferenceKind.Include or AblReferenceKind.Preprocessor))
            { reasons.Add("TABLE_INCLUDE_NOT_PHYSICAL_DECLARATION_ONLY"); continue; }
            var owner = _state.StructureUnits[include.StructureResultId];
            if (owner.Analysis.Diagnostics.Any(d => d.Code is not "STRUCT_TYPED_DATA_CONTEXT")
                || owner.Analysis.Declarations.Count != 0 || owner.Analysis.Routines.Count != 0 || owner.Analysis.Calls.Count != 0)
            { reasons.Add("TABLE_INCLUDE_SCOPE_UNSUPPORTED"); continue; }
            // Lexical graph occurrence range/evidence is pinned to the same revision/profile.
            Local(owner, [edge.EvidenceId], edge.Location.ByteOffset + edge.Location.ByteLength);
        }
        if (tables.GroupBy(t => t.Declaration.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != 1)) reasons.Add("TABLE_DECLARATION_COLLISION");
        if (tables.Any(t => structure.Analysis.Declarations.Any(d => d.Name.Equals(t.Declaration.Name, StringComparison.OrdinalIgnoreCase)))) reasons.Add("TABLE_NAME_SHADOWED");
        return _roots[path] = new(reasons.Count == 0, tables, reasons.Distinct(StringComparer.Ordinal).ToList());
    }
    internal Table? Find(string root, string name, long before)
    {
        var scope = Resolve(root); if (!scope.Complete) return null;
        var tables = scope.Tables.Where(t => t.At <= before && t.Declaration.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return tables.Count == 1 ? tables[0] : null;
    }
    internal Shape? ShapeOf(Table table)
    {
        var key = (table.Owner.Id, table.Declaration.Id);
        if (_shapes.TryGetValue(key, out var saved)) return saved;
        return _shapes[key] = BuildShape(table);
    }
    private Shape? BuildShape(Table table)
    {
        var declaration = table.Declaration; var proof = new List<string> { table.Owner.EvidenceByItem[declaration.Id] }; var fields = new List<Field>();
        var like = declaration.Options?.Where(o => o.Kind == "LIKE").ToList() ?? [];
        bool Catalog(AblSchemaMapObject o) => _state.Schemas[o.UnitResultId] is { Analysis.Complete: true } unit && unit.DeclaredSchemaVersion == _profile.SchemaVersion;
        if (_profile.SchemaVersion is null || _schema.Objects.Count == 0 || _schema.Objects.Any(o => !Catalog(o))) return null;
        if (declaration.Options?.Any(o => o.Kind != "LIKE") == true || like.Count > 1) return null;
        if (like.Count == 1)
        {
            if (like[0].ValueKind != "word" || like[0].Value.Split('.').Length != 2) return null;
            var candidates = _schema.Objects.Where(o => o.Definition.Kind == "Table"
                && string.Equals(o.Definition.Database + "." + o.Definition.Name, like[0].Value, StringComparison.OrdinalIgnoreCase)).ToList();
            if (candidates.Count != 1) return null; var parent = candidates[0]; proof.Add(parent.EvidenceId);
            foreach (var f in _schema.Objects.Where(o => o.UnitResultId == parent.UnitResultId && o.Definition.ParentId == parent.LocalId && o.Definition.Kind == "Field"))
            {
                if (fields.Count == 256) return null;
                if (f.Definition.TypeName is null || !AblSchemaAnalyzer.Types.Contains(f.Definition.TypeName) || f.Definition.Extent is not (>= 0 and <= 10000)) return null;
                fields.Add(new(f.Definition.Name, f.Definition.TypeName.ToUpperInvariant(), f.Definition.Extent.Value)); proof.Add(f.EvidenceId);
            }
            if (fields.Count == 0) return null;
        }
        foreach (var local in (table.Owner.Analysis.DataDeclarations ?? []).Where(d => d.ParentId == declaration.Id))
        {
            if (fields.Count == 256) return null;
            if (local.Kind != AblDataDeclarationKind.Field || local.TypeName is null) return null;
            string type;
            if (local.TypeName == "LIKE")
            {
                if (local.Options is not { Count: 1 } || local.TargetNames.Count != 1 || local.TargetNames[0].Split('.').Length != 3) return null;
                var candidates = _schema.Objects.Where(o => o.Definition.Kind == "Field" && _schema.Objects.Any(parent => parent.UnitResultId == o.UnitResultId
                    && parent.LocalId == o.Definition.ParentId && string.Equals(parent.Definition.Database + "." + parent.Definition.Name + "." + o.Definition.Name, local.TargetNames[0], StringComparison.OrdinalIgnoreCase))).ToList();
                if (candidates.Count != 1 || candidates[0].Definition.TypeName is null || candidates[0].Definition.Extent != 0) return null;
                type = candidates[0].Definition.TypeName!.ToUpperInvariant(); proof.Add(candidates[0].EvidenceId);
            }
            else
            { if (local.Options is { Count: > 0 } || !AblSchemaAnalyzer.Types.Contains(local.TypeName)) return null; type = local.TypeName.ToUpperInvariant(); }
            fields.Add(new(local.Name, type, 0)); proof.Add(table.Owner.EvidenceByItem[local.Id]);
        }
        if (fields.Count is 0 or > 256 || fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != fields.Count) return null;
        // Sorted set for comparison/presentation only. Shared declaration identity below
        // is additionally required: this never asserts ordinals for independent shapes.
        fields = fields.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return new(fields, proof.Distinct(StringComparer.Ordinal).ToList(), Wire.Hash(Wire.Encode(fields)));
    }
    internal AblEdge? Destination(string source, AblTableRun call)
    {
        var edges = _lexical.Edges.Where(e => e.From == source && e.Kind == AblReferenceKind.RunExternal && e.Location == call.Location
            && e.Binding == AblBinding.CandidateInInventory && !e.ContextDependent).ToList();
        return edges.Count == 1 ? edges[0] : null;
    }
    internal (string? Type, string? Evidence) ScalarType(AblDataResult source, AblTableActual argument, long before)
    {
        if (argument.TypeName is not null) return (argument.TypeName, null);
        var structure = _state.StructureUnits[source.StructureResultId];
        var declarations = structure.Analysis.Declarations.Where(d => d.Kind == AblDeclarationKind.Variable
            && d.ScopeId == AblStructureAnalyzer.MainScope && d.DetailsComplete && d.Location.ByteOffset < before
            && string.Equals(d.Name, argument.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        return declarations.Count == 1 ? (declarations[0].TypeName?.ToUpperInvariant(), structure.EvidenceByItem[declarations[0].Id]) : (null, null);
    }
}
