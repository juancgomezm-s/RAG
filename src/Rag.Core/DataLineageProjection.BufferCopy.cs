namespace Rag.Core;

internal static partial class DataLineageProjection
{
    private sealed record CopyField(AblSchemaMapObject Source, string Name, string Type, List<string> Evidence);

    // v7 only. A deliberately small nominal overlay, not an effective DB/schema
    // binding or an import of execution proof. v6 results keep their exact graph.
    private static List<CopyField> CopyFields(WorkspaceState state, AblDataMap data, AblDataBinding from,
        AblDataBinding to, AblSchemaMap schema, CancellationToken cancellation)
    {
        if (data.AdapterVersion is not (AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion) || from.CandidateIds.Count != 1
            || to.Status != "TemporaryTable" || from.Name is null || to.Name is null) return [];
        var unit = state.DataUnits[from.UnitResultId]; var structure = state.StructureUnits[unit.StructureResultId];
        var profile = state.Snapshots[data.SnapshotId].Profile;
        // Native contrast for this increment is 11.7. No inferred profile or
        // scope expansion through classes, routines, includes or directives.
        if (profile.Unknowns().Count != 0 || !(profile.LanguageVersion == "11.7" || profile.LanguageVersion!.StartsWith("11.7.", StringComparison.Ordinal))
            || !unit.Analysis.Complete || structure.Analysis.Routines.Count != 0
            || structure.Analysis.Diagnostics.Any(d => d.Code is not ("STRUCT_TYPED_DATA_CONTEXT" or "STRUCT_SCHEMA_UNRESOLVED")
                // An opaque assignment changes values, which this overlay never
                // propagates. It does not supply or confirm a buffer binding.
                && !(d.Code is "STRUCT_ASSIGN_COMPLEX" or "STRUCT_DATA_TARGET" && d.Location is { } at
                    && unit.Analysis.Statements.Any(s => s.Operation is "Assign" or "AssignTarget"
                        && s.Location.ByteOffset == at.ByteOffset && at.ByteLength >= s.Location.ByteLength
                        && at.ByteLength - s.Location.ByteLength <= 1)))
            || structure.Analysis.Declarations.Any(d => d.Name.Equals(from.Name.Split('.')[0], StringComparison.OrdinalIgnoreCase)
                || d.Name.Equals(to.Name, StringComparison.OrdinalIgnoreCase))) return [];
        var table = schema.Objects.Single(o => o.Id == from.CandidateIds[0]);
        if (table.Definition.Kind != "Table" || !(from.Name.Equals(table.Definition.Name, StringComparison.OrdinalIgnoreCase)
            || table.Definition.Database is { } database && from.Name.Equals(database + "." + table.Definition.Name, StringComparison.OrdinalIgnoreCase))) return [];
        var declarations = structure.Analysis.DataDeclarations ?? [];
        var targets = declarations.Where(d => d.Kind == AblDataDeclarationKind.TempTable && d.Name.Equals(to.Name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (targets.Count != 1 || targets[0].DeclaringClass is not null || targets[0].Options?.Any(o => o.Kind == "LIKE") == true
            || !structure.EvidenceByItem.TryGetValue(targets[0].Id, out var targetDeclaration)) return [];
        var statement = unit.Analysis.Statements.Single(s => s.Id == to.StatementId);
        if (targets[0].Location.ByteOffset + targets[0].Location.ByteLength > statement.Location.ByteOffset) return [];
        var targetFields = declarations.Where(d => d.ParentId == targets[0].Id && d.Kind == AblDataDeclarationKind.Field).ToList();
        if (targetFields.Count is 0 or > 256 || targetFields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != targetFields.Count
            || targetFields.Any(f => f.Options is { Count: > 0 })) return [];
        var sourceFields = schema.Objects.Where(o => o.UnitResultId == table.UnitResultId && o.Definition.Kind == "Field"
            && o.Definition.ParentId == table.LocalId).ToLookup(o => o.Definition.Name, StringComparer.OrdinalIgnoreCase);
        var selection = statement.CopySelection;
        if (selection?.Fields.Any(f => sourceFields[f.Name].Count() != 1) == true) return [];
        var selected = selection?.Fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var overrides = unit.Analysis.Statements.Where(s => s.CopyAssignmentOf == statement.Id).Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
        var assigned = unit.Analysis.Accesses.Where(a => overrides.Contains(a.StatementId) && a.Role == "WriteField")
            .Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var proof = new[] { from.SourceEvidenceId, to.SourceEvidenceId, from.StatementEvidenceId, targetDeclaration }
            .Concat(selection?.Fields.Select(f => unit.EvidenceByItem[f.Id]) ?? []);
        var result = new List<CopyField>();
        foreach (var target in targetFields.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            // An explicit ASSIGN overrides this target. Do not present a copied
            // field candidate as provenance of the returned final value.
            if (assigned.Contains(to.Name + "." + target.Name)) continue;
            if (selected is not null && (selection!.Mode == "USING" ? !selected.Contains(target.Name) : selected.Contains(target.Name))) continue;
            var candidates = sourceFields[target.Name].ToList();
            if (candidates.Count != 1) continue; // no guessed rename or missing schema field
            var source = candidates[0];
            if (source.Definition.Extent != 0 || source.Definition.TypeName is null || target.TypeName is null
                || target.TypeName.ToUpperInvariant() is not ("INTEGER" or "CHARACTER")
                || !source.Definition.TypeName.Equals(target.TypeName, StringComparison.OrdinalIgnoreCase)) return [];
            result.Add(new(source, target.Name, target.TypeName.ToUpperInvariant(),
                Ids(proof.Append(source.EvidenceId).Append(structure.EvidenceByItem[target.Id]))));
        }
        return result;
    }
}
