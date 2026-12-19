namespace Rag.Core;

internal static partial class DataLineageProjection
{
    private static IEnumerable<(DataLineageNode Node, AblSchemaMapObject? Candidate)> FieldLikeDeclarations(
        WorkspaceState state, AblDataMap data, AblSchemaMap schema, CancellationToken cancellation, bool extendedScalarTypes = false)
    {
        var byLocal = schema.Objects.ToDictionary(o => (o.UnitResultId, o.LocalId));
        var fields = schema.Objects.Where(o => o.Definition.Kind == "Field" && o.Definition.Database is not null
            && o.Definition.ParentId is { } parent && byLocal.TryGetValue((o.UnitResultId, parent), out var table) && table.Definition.Kind == "Table")
            .ToLookup(o => o.Definition.Database + "." + byLocal[(o.UnitResultId, o.Definition.ParentId!)].Definition.Name + "." + o.Definition.Name, StringComparer.OrdinalIgnoreCase);
        var profile = state.Snapshots[data.SnapshotId].Profile;
        foreach (var unitId in data.UnitResultIds.Order(StringComparer.Ordinal))
        {
            var unit = state.DataUnits[unitId]; var structure = state.StructureUnits[unit.StructureResultId];
            // /8 and earlier never emitted this syntax; keep their saved /2 graphs exact.
            if (structure.AdapterVersion is not (AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.Version)) continue;
            var declarations = structure.Analysis.DataDeclarations ?? [];
            var byId = declarations.ToDictionary(d => d.Id, StringComparer.Ordinal);
            foreach (var d in declarations.Where(d => d.Kind == AblDataDeclarationKind.Field && d.TypeName == "LIKE").OrderBy(d => d.Id, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                var reasons = new List<string> { "SCHEMA_DEPENDENCY_ONLY_NO_ROW_ACCESS", "CATALOG_TYPE_CANDIDATE_NOT_EFFECTIVE", "FIELD_FORMAT_DEFAULTS_NOT_IMPORTED", "NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF" };
                var target = d.TargetNames.Single(); var parts = target.Split('.');
                var qualified = parts.Length == 3 && parts.All(AblDynamicAnalyzer.Simple);
                var table = byId[d.ParentId!];
                var knownScope = table.Kind == AblDataDeclarationKind.TempTable && table.ScopeId == AblStructureAnalyzer.MainScope && table.DeclaringClass is null
                    && declarations.Count(t => t.Kind == AblDataDeclarationKind.TempTable && t.Name.Equals(table.Name, StringComparison.OrdinalIgnoreCase)) == 1
                    && table.Options is not { Count: > 0 } && structure.Analysis.Routines.Count == 0 && unit.Analysis.Complete && structure.Analysis.Complete
                    && structure.Analysis.Diagnostics.All(g => g.Code is "STRUCT_TYPED_DATA_CONTEXT" or "STRUCT_SCHEMA_UNRESOLVED")
                    && !structure.Analysis.Declarations.Any(g => g.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
                var knownProfile = profile.Unknowns().Count == 0 && (profile.LanguageVersion == "11.7" || profile.LanguageVersion!.StartsWith("11.7.", StringComparison.Ordinal));
                var exactForm = d.Options is { Count: 1 } && d.Options[0].Kind == "LIKE";
                var candidates = qualified ? fields[target].ToList() : [];
                var source = candidates.Count == 1 ? candidates[0] : null;
                var type = source?.Definition.TypeName?.ToUpperInvariant();
                // /1-/5 retain their exact saved projection. /6 adds only the
                // scalar catalog types independently contrasted with AVM 11.7.
                var knownType = (type is "INTEGER" or "CHARACTER" || extendedScalarTypes && (type is "DECIMAL" or "DATE"))
                    && source!.Definition.Extent == 0;
                if (!qualified) reasons.Add("LIKE_FIELD_QUALIFICATION_UNRESOLVED");
                if (!knownScope) reasons.Add("LIKE_FIELD_SCOPE_UNRESOLVED");
                if (!knownProfile) reasons.Add("LIKE_FIELD_PROFILE_UNCONFIRMED");
                if (!exactForm) reasons.Add("LIKE_FIELD_OVERRIDES_OUTSIDE_SUBSET");
                if (candidates.Count != 1) reasons.Add(candidates.Count == 0 ? "LIKE_FIELD_NOT_IN_SELECTED_SCHEMA" : "LIKE_FIELD_MULTIPLE_SCHEMA_CANDIDATES");
                if (source is not null && !knownType) reasons.Add("LIKE_FIELD_TYPE_OR_EXTENT_UNCONFIRMED");
                var candidate = qualified && knownScope && knownProfile && exactForm && knownType ? source : null;
                var evidence = new List<string> { structure.EvidenceByItem[d.Id], structure.EvidenceByItem[table.Id] };
                if (candidate is not null) evidence.Add(candidate.EvidenceId);
                yield return (new(Wire.Id("lineage-field-like-declaration", unit.Id, d.Id), "StaticDeclaration", d.Id,
                    candidate is null ? "UnresolvedFieldSchemaDeclaration" : "TemporaryFieldSchemaDeclaration", unit.UnitPath,
                    table.Name + "." + d.Name + " LIKE " + target + (candidate is null ? " · tipo sin verificar" : " · " + type + " (catálogo)"),
                    unit.SourceSha256, candidate is null ? null : type, Ids(evidence), Ids(reasons)), candidate);
            }
        }
    }
}
