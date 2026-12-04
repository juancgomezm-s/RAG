namespace Rag.Core;

internal static partial class DataLineageProjection
{
    private static IEnumerable<(DataLineageNode Node, AblSchemaMapObject? Source)> InheritedFields(
        WorkspaceState state, AblDataMap data, AblSchemaMap schema, CancellationToken cancellation)
    {
        // Expand the entire selected field set or none. This is a pinned catalog
        // projection, never proof that this catalog equals the deployed database.
        foreach (var (tableNode, candidate) in LikeDeclarations(state, data, schema, cancellation, true))
        {
            if (candidate is null) continue;
            var unit = state.DataUnits.Values.Single(u => data.UnitResultIds.Contains(u.Id)
                && Wire.Id("lineage-like-declaration", u.Id, tableNode.ReferenceId) == tableNode.Id);
            var structure = state.StructureUnits[unit.StructureResultId];
            var declarations = structure.Analysis.DataDeclarations!;
            var table = declarations.Single(d => d.Id == tableNode.ReferenceId);
            var locals = declarations.Where(d => d.ParentId == table.Id).ToList();
            var fields = schema.Objects.Where(f => f.UnitResultId == candidate.UnitResultId
                && f.Definition.Kind == "Field" && f.Definition.ParentId == candidate.LocalId).ToList();
            var sourceUnit = state.Schemas[candidate.UnitResultId];
            var profile = state.Snapshots[data.SnapshotId].Profile;
            var compatible = sourceUnit.Analysis.Complete && sourceUnit.DeclaredSchemaVersion == profile.SchemaVersion
                && fields.Count > 0 && fields.All(f => f.Definition.Extent is >= 0 and <= 10000
                    && AblSchemaAnalyzer.Types.Contains(f.Definition.TypeName!))
                && fields.Select(f => f.Definition.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == fields.Count
                && locals.All(f => f.Kind == AblDataDeclarationKind.Field && f.TypeName != "LIKE" && f.Options is null)
                && !locals.Any(f => fields.Any(g => g.Definition.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)));
            var warnings = new[] { "SCHEMA_DEPENDENCY_ONLY_NO_ROW_ACCESS", "SELECTED_CATALOG_FIELDS_ONLY",
                "NO_FORMAT_DEFAULT_INDEX_OR_RUNTIME_PROOF", "NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF" };
            if (!compatible)
            {
                yield return (new(Wire.Id("lineage-like-fields-unresolved", unit.Id, table.Id), "StaticDeclaration", table.Id,
                    "UnresolvedInheritedFieldSet", unit.UnitPath, table.Name + " — campos heredados sin verificar", unit.SourceSha256,
                    null, tableNode.EvidenceIds, Ids(warnings.Append("LIKE_CATALOG_OR_LOCAL_FIELDS_INCOMPATIBLE"))), null);
                continue;
            }
            foreach (var field in fields.OrderBy(f => f.Definition.Name, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                var d = field.Definition; var type = d.TypeName!.ToUpperInvariant();
                yield return (new(Wire.Id("lineage-inherited-field", unit.Id, table.Id, field.Id), "StaticDeclaration", table.Id,
                    "InheritedTemporarySchemaField", unit.UnitPath,
                    table.Name + "." + d.Name + " — " + type + " EXTENT " + d.Extent + " (catálogo seleccionado)",
                    unit.SourceSha256, type, Ids(tableNode.EvidenceIds.Append(field.EvidenceId)), warnings.ToList()), field);
            }
            foreach (var field in locals.OrderBy(f => f.Id, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                yield return (new(Wire.Id("lineage-local-like-field", unit.Id, field.Id), "StaticDeclaration", field.Id,
                    "LocalTemporarySchemaField", unit.UnitPath, table.Name + "." + field.Name + " — " + field.TypeName + " (declarado local)",
                    unit.SourceSha256, field.TypeName!.ToUpperInvariant(), [structure.EvidenceByItem[field.Id], structure.EvidenceByItem[table.Id]],
                    ["EXPLICIT_LOCAL_FIELD_NOT_INHERITED", "SCHEMA_DEPENDENCY_ONLY_NO_ROW_ACCESS", "NO_EXECUTION_PROOF"]), null);
            }
        }
    }
}
