namespace Rag.Core;

internal static partial class DataLineageProjection
{
    // A declaration depends on selected schema shape. It is never a row access,
    // field expansion, effective connection/alias binding, or execution proof.
    private static IEnumerable<(DataLineageNode Node, AblSchemaMapObject? Candidate)> LikeDeclarations(
        WorkspaceState state, AblDataMap data, AblSchemaMap schema, CancellationToken cancellation, bool expandFields = false)
    {
        var tables = schema.Objects.Where(o => o.Definition.Kind == "Table" && o.Definition.Database is not null)
            .ToLookup(o => o.Definition.Database + "." + o.Definition.Name, StringComparer.OrdinalIgnoreCase);
        var profile = state.Snapshots[data.SnapshotId].Profile;
        foreach (var unitId in data.UnitResultIds.Order(StringComparer.Ordinal))
        {
            var unit = state.DataUnits[unitId]; var structure = state.StructureUnits[unit.StructureResultId];
            var declarations = structure.Analysis.DataDeclarations ?? [];
            var names = declarations.Where(d => d.Kind == AblDataDeclarationKind.TempTable).ToLookup(d => d.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var d in declarations.Where(d => d.Kind == AblDataDeclarationKind.TempTable && d.Options?.Any(o => o.Kind == "LIKE") == true).OrderBy(d => d.Id, StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                var reasons = new List<string> { "SCHEMA_DEPENDENCY_ONLY_NO_ROW_ACCESS", expandFields ? "CATALOG_FIELD_EXPANSION_SEPARATE" : "INHERITED_FIELD_SET_NOT_EXPANDED", "NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF" };
                var like = d.Options!.Where(o => o.Kind == "LIKE").ToList();
                var target = like.Count == 1 ? like[0].Value : "?";
                var qualified = target.Split('.').Length == 2 && target.Split('.').All(AblDynamicAnalyzer.Simple);
                var knownScope = d.ScopeId == AblStructureAnalyzer.MainScope && d.DeclaringClass is null
                    && names[d.Name].Count() == 1 && structure.Analysis.Complete && unit.Analysis.Complete
                    && structure.Analysis.Routines.Count == 0
                    && structure.Analysis.Diagnostics.All(g => g.Code is "STRUCT_TYPED_DATA_CONTEXT" or "STRUCT_SCHEMA_UNRESOLVED")
                    && !structure.Analysis.Declarations.Any(g => g.Name.Equals(target.Split('.')[0], StringComparison.OrdinalIgnoreCase));
                var knownProfile = profile.Unknowns().Count == 0 && (profile.LanguageVersion == "11.7" || profile.LanguageVersion!.StartsWith("11.7.", StringComparison.Ordinal));
                var exactForm = d.Options!.Count == 1 && like.Count == 1 && like[0].ValueKind == "word";
                var candidates = qualified ? tables[target].ToList() : [];
                if (!qualified) reasons.Add("LIKE_UNQUALIFIED_OR_DYNAMIC_TARGET_UNRESOLVED");
                if (!knownScope) reasons.Add("LIKE_SCOPE_OR_DECLARATION_UNRESOLVED");
                if (!knownProfile) reasons.Add("LIKE_PROFILE_UNCONFIRMED");
                if (!exactForm) reasons.Add("LIKE_OPTIONS_OUTSIDE_SUBSET");
                if (candidates.Count != 1) reasons.Add(candidates.Count == 0 ? "LIKE_TARGET_NOT_IN_SELECTED_SCHEMA" : "LIKE_MULTIPLE_SCHEMA_CANDIDATES");
                var candidate = qualified && knownScope && knownProfile && exactForm && candidates.Count == 1 ? candidates[0] : null;
                var evidence = new List<string> { structure.EvidenceByItem[d.Id] };
                if (candidate is not null) evidence.Add(candidate.EvidenceId);
                yield return (new(Wire.Id("lineage-like-declaration", unit.Id, d.Id), "StaticDeclaration", d.Id,
                    candidate is null ? "UnresolvedSchemaDeclaration" : "TemporarySchemaDeclaration", unit.UnitPath,
                    d.Name + " LIKE " + target + " · esquema temporal", unit.SourceSha256, null, Ids(evidence), Ids(reasons)), candidate);
            }
        }
    }
}
