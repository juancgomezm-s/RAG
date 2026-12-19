namespace Rag.Core;

internal sealed class AblDataBudgetException(string message) : Exception(message);
internal static class AblDataGraphBuilder
{
    internal static AblDataGraph Build(WorkspaceState state, List<AblDataResult> units, AblSchemaMap schema, AblDataLimits limits,
        CancellationToken cancellation = default) => BuildCore(state, units, schema, null, limits, false, cancellation);

    internal static AblDataGraph BuildV3(WorkspaceState state, List<AblDataResult> units, AblSchemaMap schema, AblControlMap control,
        AblDataLimits limits, CancellationToken cancellation = default) => BuildCore(state, units, schema, control, limits, true, cancellation);

    private static AblDataGraph BuildCore(WorkspaceState state, List<AblDataResult> units, AblSchemaMap schema, AblControlMap? control,
        AblDataLimits limits, bool splitContext, CancellationToken cancellation)
    {
        limits.Validate();
        if (units.Sum(u => (long)u.Analysis.Statements.Count + (u.Analysis.TableInterface is { } syntax
                ? syntax.Formals.Count + syntax.Runs.Sum(c => 1L + c.Arguments.Count) : 0)) > limits.MaxStatements
            || units.Sum(u => (long)u.Analysis.Accesses.Count + u.Analysis.Statements.Sum(s => (long)(s.CopySelection?.Fields.Count ?? 0))) > limits.MaxAccesses)
            throw new AblDataBudgetException("Presupuesto agregado de sentencias/accesos agotado.");
        var tables = schema.Objects.Where(o => o.Definition.Kind == "Table").ToList();
        var fields = schema.Objects.Where(o => o.Definition.Kind == "Field").ToList();
        var unqualifiedTableNames = tables.Select(o => o.Definition.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tableNames = tables.SelectMany(o => new[] { o.Definition.Name, (o.Definition.Database is null ? "" : o.Definition.Database + ".") + o.Definition.Name }
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(name => (Name: name, Table: o))).ToLookup(p => p.Name, p => p.Table, StringComparer.OrdinalIgnoreCase);
        var fieldNames = fields.ToLookup(o => o.Definition.ParentId + "|" + o.UnitResultId, StringComparer.Ordinal);
        List<AblSchemaMapObject> Tables(string name) => tableNames[name].ToList();
        var bindings = new List<AblDataBinding>(); var dependencies = new List<AblDataDependency>(); var used = 0;
        var tableReturns = units.All(u => u.AdapterVersion is AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion) ? new AblTableReturnResolver(state, units, schema) : null;
        foreach (var unit in units)
        {
            var structure = state.StructureUnits[unit.StructureResultId];
            var statements = unit.Analysis.Statements.ToDictionary(s => s.Id, StringComparer.Ordinal);
            var structureCodes = structure.Analysis.Diagnostics.Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
            var profileUnknown = state.Snapshots[unit.SnapshotId].Profile.Unknowns().Count > 0;
            var temporaryNames = (structure.Analysis.DataDeclarations ?? []).Where(d => d.Kind == AblDataDeclarationKind.TempTable)
                .ToLookup(d => d.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var access in unit.Analysis.Accesses)
            {
                cancellation.ThrowIfCancellationRequested(); var s = statements[access.StatementId]; var name = access.Name; var status = "Unknown";
                var reasons = new List<string> { "RUNTIME_EFFECTS_ORDER_AND_BUFFER_STATE_UNKNOWN" }; var candidates = new List<AblSchemaMapObject>();
                var unknown = unit.Analysis.ContextUnknown || s.FormUnknown || s.ScopeId is null;
                string? declarationEvidence = null;
                string? targetDeclarationEvidence = null;
                List<string>? includeEvidence = null;
                var copyContract = unit.AdapterVersion is AblDataAnalyzer.BufferCopyVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion;
                var aliasContract = unit.AdapterVersion is AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion;
                var databaseAlias = false;
                var bufferAlias = false;
                var contextReasons = splitContext ? new SortedSet<string>(StringComparer.Ordinal) : null;
                if (splitContext)
                {
                    if (profileUnknown) contextReasons!.Add("PROFILE_INCOMPLETE");
                    if (!structure.Analysis.LocalBindingSafe) contextReasons!.Add("STRUCTURE_BINDING_OR_DISPATCH_UNRESOLVED");
                    if (structureCodes.Contains("STRUCT_INCLUDE") || structureCodes.Contains("STRUCT_INCLUDE_UNCLOSED") || structureCodes.Contains("STRUCT_PREPROCESSOR"))
                        contextReasons!.Add("INCLUDE_OR_PREPROCESSOR_SCOPE_UNEXPANDED");
                    if (structureCodes.Contains("STRUCT_CLASS_DECLARED") || structureCodes.Contains("STRUCT_OBJECT_DISPATCH"))
                        contextReasons!.Add("CLASS_INHERITANCE_OR_DISPATCH_UNRESOLVED");
                    if (structureCodes.Contains("STRUCT_ANNOTATION") || structureCodes.Contains("STRUCT_USING"))
                        contextReasons!.Add("ANNOTATION_OR_USING_UNRESOLVED");
                    if (unit.Analysis.ContextUnknown && !profileUnknown && structure.Analysis.LocalBindingSafe && structureCodes.Count == 0)
                        contextReasons!.Add("DATA_CONTEXT_UNCLASSIFIED");
                    if (s.FormUnknown) contextReasons!.Add(s.Operation is "AssignTarget" or "FindTarget" ? "TARGET_ONLY_DYNAMIC_EXPRESSION" : "DATA_FORM_UNKNOWN");
                    if (s.ScopeId is null) contextReasons!.Add("STATEMENT_SCOPE_UNKNOWN");
                    var localRoutine = structure.Analysis.Routines.Where(r => r.Closed && r.Body is { } body
                            && access.Location.ByteOffset >= body.ByteOffset && access.Location.ByteOffset < body.ByteOffset + body.ByteLength)
                        .OrderBy(r => r.Body!.ByteLength).FirstOrDefault();
                    if (localRoutine?.Body is { } routineBody && structure.Analysis.Diagnostics.Any(d =>
                            (d.Code is "STRUCT_INCLUDE" or "STRUCT_INCLUDE_UNCLOSED" or "STRUCT_PREPROCESSOR")
                            && d.Location is { } location && location.ByteOffset >= routineBody.ByteOffset
                            && location.ByteOffset < routineBody.ByteOffset + routineBody.ByteLength
                            && location.ByteOffset <= access.Location.ByteOffset))
                    {
                        unknown = true;
                        contextReasons!.Add("LOCAL_INCLUDE_OR_PREPROCESSOR_SCOPE_UNEXPANDED");
                    }
                    if (control is not null && control.Nodes.Any(n => state.Controls.TryGetValue(n.UnitResultId, out var controlUnit)
                            && controlUnit.UnitPath == unit.UnitPath && (n.Node.Kind is "Catch" or "Finally")
                            && n.Node.Extent is { } extent && access.Location.ByteOffset >= extent.ByteOffset
                            && access.Location.ByteOffset < extent.ByteOffset + extent.ByteLength))
                    {
                        unknown = true;
                        contextReasons!.Add("CONTROL_HANDLER_SCOPE_UNKNOWN");
                    }
                }
                if (access.Role == "Unknown" || name is null) reasons.Add("ACCESS_FORM_UNKNOWN");
                else
                {
                    var parts = name.Split('.');
                    var named = structure.Analysis.Declarations.Where(d => d.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase) && d.ScopeId == s.ScopeId).ToList();
                    if (named.Count == 0 && s.ScopeId != AblStructureAnalyzer.MainScope) named = structure.Analysis.Declarations.Where(d => d.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase) && d.ScopeId == AblStructureAnalyzer.MainScope).ToList();
                    if (named.Count > 0)
                    {
                        if (aliasContract && named.Count == 1 && named[0].Kind == AblDeclarationKind.Buffer)
                            declarationEvidence = structure.EvidenceByItem.GetValueOrDefault(named[0].Id);
                        if (named.Count != 1 || !named[0].DetailsComplete || named[0].Location.ByteOffset >= access.Location.ByteOffset)
                        { unknown = true; reasons.Add("DECLARATION_AMBIGUOUS_OR_NOT_PRIOR"); contextReasons?.Add("LOCAL_DECLARATION_AMBIGUOUS_OR_NOT_PRIOR"); if(aliasContract)name=null; }
                        else if (named[0].Kind != AblDeclarationKind.Buffer)
                        { status = parts.Length == 1 ? "LocalDeclaration" : "ContextUnknown"; reasons.Add("LOCAL_NAME_IS_NOT_DATABASE_OBJECT"); contextReasons?.Add("LOCAL_DECLARATION_NOT_DATABASE_OBJECT"); name = null; }
                        else if (named[0].TargetKind == "TemporaryTable")
                        {
                            // Closed /8 structure syntax, not a physical schema lookup or a runtime handle.
                            // Only unit-global declarations with known lexical scope are certified here.
                            var alias = named[0];
                            var targets = temporaryNames[alias.TargetName ?? ""].Where(d => d.ScopeId == AblStructureAnalyzer.MainScope && d.DeclaringClass is null).ToList();
                            var knownScope = structure.Analysis.Complete && alias.ScopeId == AblStructureAnalyzer.MainScope
                                && !structure.Analysis.Routines.Any(r => r.Body is { } body && access.Location.ByteOffset >= body.ByteOffset && access.Location.ByteOffset < body.ByteOffset + body.ByteLength)
                                && structureCodes.All(code => code is "STRUCT_TYPED_DATA_CONTEXT" or "STRUCT_SCHEMA_UNRESOLVED");
                            var prior = unit.AdapterVersion is AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion
                                && structure.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version && knownScope && targets.Count == 1
                                && targets[0].Location.ByteOffset + targets[0].Location.ByteLength <= alias.Location.ByteOffset;
                            var record = access.Role is "ReadRecord" or "WriteRecord" or "CreateRecord" or "DeleteRecord";
                            var field = !record && parts.Length == 2 && targets.Count == 1
                                && (structure.Analysis.DataDeclarations ?? []).Any(d => d.Kind == AblDataDeclarationKind.Field && d.ParentId == targets[0].Id && d.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase));
                            status = prior && (record ? parts.Length == 1 : field) ? "TemporaryTable" : "ContextUnknown";
                            reasons.Add("EXPLICIT_TEMP_TABLE_BUFFER_ALIAS");
                            if (status == "TemporaryTable") targetDeclarationEvidence = structure.EvidenceByItem[targets[0].Id];
                            else { reasons.Add("TEMP_ALIAS_TARGET_SCOPE_OR_FIELD_UNCONFIRMED"); contextReasons?.Add("TEMP_ALIAS_TARGET_SCOPE_OR_FIELD_UNCONFIRMED"); }
                            if (alias.TargetName is { } temp && unqualifiedTableNames.Contains(temp)) reasons.Add("TEMP_TABLE_SCHEMA_HOMONYM_NOT_PROMOTED");
                            name = null;
                        }
                        else if (named[0].TargetName is { } target)
                        {
                            bufferAlias = true;
                            name = target + (parts.Length > 1 ? "." + string.Join('.', parts.Skip(1)) : "");
                            // DEFINE BUFFER FOR table (without TEMP-TABLE) prefers a physical table
                            // over a homonymous local temp-table in the native 11.7 contrast.
                            // These remain selected-schema candidates, never an effective DB binding.
                            databaseAlias = aliasContract && Tables(target).Count > 0;
                            if(databaseAlias)reasons.Add("BUFFER_FOR_DATABASE_CANDIDATE_PRECEDENCE");
                            if (splitContext && !structure.Analysis.LocalBindingSafe)
                            {
                                unknown = true;
                                contextReasons?.Add("LOCAL_BUFFER_ALIAS_NOT_PROMOTED");
                                reasons.Add("BUFFER_ALIAS_TARGET_NOT_CONFIRMED");
                            }
                        }
                        else { unknown = true; name = null; reasons.Add("BUFFER_TARGET_UNKNOWN"); contextReasons?.Add("BUFFER_TARGET_UNKNOWN"); }
                    }
                    if (copyContract && name is not null && !databaseAlias)
                    {
                        if (tableReturns is not null && access.Name is { } originalName && originalName.Split('.') is { Length: 1 or 2 } partsOfTemp
                            && tableReturns.Find(unit.UnitPath, partsOfTemp[0], access.Location.ByteOffset) is { } included)
                        {
                            status = "TemporaryTable"; name = null;
                            declarationEvidence = included.Owner.EvidenceByItem[included.Declaration.Id]; includeEvidence = included.Evidence;
                            reasons.Add("PROFILE_BOUND_TEMPORARY_DECLARATION_ONLY");
                        }
                        // Explicit local data syntax is never promoted to a physical
                        // schema object by a homonym or by SERIALIZE-NAME/LIKE.
                        var names = (name ?? access.Name!).Split('.'); var localName = names[0];
                        var record = access.Role is "ReadRecord" or "WriteRecord" or "CreateRecord" or "DeleteRecord";
                        var temporaries = temporaryNames[localName].Where(d => (record ? names.Length == 1 : names.Length == 2)
                            && (d.ScopeId == s.ScopeId || d.ScopeId == AblStructureAnalyzer.MainScope || d.DeclaringClass is not null)).ToList();
                        if (name is not null && temporaries.Count > 0)
                        {
                            var prior = temporaries.Count == 1 && temporaries[0].Location.ByteOffset + temporaries[0].Location.ByteLength <= access.Location.ByteOffset;
                            status = prior ? "TemporaryTable" : "ContextUnknown";
                            if(aliasContract && bufferAlias)
                            { status="ContextUnknown"; reasons.Add("BUFFER_ALIAS_TEMP_TARGET_NOT_CONFIRMED_BY_SELECTED_SCHEMA"); contextReasons?.Add("BUFFER_ALIAS_TARGET_SCOPE_UNCONFIRMED"); }
                            else if (prior) declarationEvidence = structure.EvidenceByItem[temporaries[0].Id];
                            reasons.Add(aliasContract && bufferAlias ? "LOCAL_TEMP_TABLE_PRESENT_NOT_ALIAS_BINDING" : prior ? "EXPLICIT_TEMP_TABLE_SYNTAX_NOT_PERSISTENT" : "TEMP_TABLE_AMBIGUOUS_OR_NOT_PRIOR");
                            if (unqualifiedTableNames.Contains(localName)) reasons.Add("TEMP_TABLE_SCHEMA_HOMONYM_NOT_PROMOTED");
                            name = null;
                        }
                    }
                    if (name is not null)
                    {
                        parts = name.Split('.');
                        if (access.Role is "ReadRecord" or "CreateRecord" or "DeleteRecord" or "WriteRecord") candidates = Tables(name);
                        else if (parts.Length is 2 or 3)
                        {
                            var tableIds = Tables(string.Join('.', parts[..^1])).Select(o => o.LocalId + "|" + o.UnitResultId).ToHashSet(StringComparer.Ordinal);
                            candidates = tableIds.SelectMany(tableId => fieldNames[tableId]).Where(o => o.Definition.Name.Equals(parts[^1], StringComparison.OrdinalIgnoreCase)).ToList();
                        }
                        else { status = "UnqualifiedUnknown"; reasons.Add("UNQUALIFIED_FIELD_NOT_RESOLVED"); contextReasons?.Add("UNQUALIFIED_ACCESS_NOT_SCHEMA_LINKED"); }
                        if (status == "Unknown") status = candidates.Count switch { 0 => "MissingInSelection", 1 => "NominalCandidate", _ => "Ambiguous" };
                    }
                }
                if (tableReturns is not null && structureCodes.Contains("STRUCT_INCLUDE") && !tableReturns.Resolve(unit.UnitPath).Complete
                    && (access.Name?.Split('.').Length == 1 && access.Role is "WriteRecord" or "CreateRecord" or "DeleteRecord"
                        || access.Name?.Split('.').Length == 2 && access.Role == "WriteField"))
                { candidates.Clear(); status = "ContextUnknown"; unknown = true; reasons.Add("TABLE_INCLUDE_SCOPE_UNCONFIRMED_NO_WRITE_ATTRIBUTION"); }
                if (unknown) { if (status != "TemporaryTable") status = "ContextUnknown"; reasons.Add("PROFILE_SCOPE_OR_SOURCE_CONTEXT_UNKNOWN"); }
                if (splitContext && status == "ContextUnknown" && contextReasons!.Count == 0)
                    contextReasons.Add("ACCESS_CONTEXT_UNRESOLVED");
                if (status == "MissingInSelection") reasons.Add("OBJECT_NOT_IN_SELECTED_SCHEMA");
                if (status == "Ambiguous") reasons.Add("MULTIPLE_SCHEMA_CANDIDATES");
                used += 1 + candidates.Count; if (used > limits.MaxBindings) throw new AblDataBudgetException("Presupuesto agregado de relaciones/candidatos de datos agotado.");
                var evidence = candidates.Select(o => o.EvidenceId).Distinct().Order(StringComparer.Ordinal).ToList();
                var binding = new AblDataBinding(Wire.Id(unit.Id, access.Id), unit.Id, access.Id, s.Id, access.Role, access.Name, status,
                    candidates.Select(o => o.Id).Distinct().Order(StringComparer.Ordinal).ToList(), reasons.Order(StringComparer.Ordinal).ToList(), unit.EvidenceByItem[access.Id],
                    unit.EvidenceByItem[s.Id], unit.EvidenceByItem.GetValueOrDefault("predicate:" + s.Id), unit.EvidenceByItem.GetValueOrDefault("ordering:" + s.Id), evidence, "");
                if (splitContext && contextReasons!.Count > 0) binding = binding with { ContextReasons = contextReasons.ToList() };
                if (declarationEvidence is not null) binding = binding with { DeclarationEvidenceId = declarationEvidence };
                if (targetDeclarationEvidence is not null) binding = binding with { TargetDeclarationEvidenceId = targetDeclarationEvidence };
                if (includeEvidence is not null) binding = binding with { SourceContextEvidenceIds = includeEvidence };
                bindings.Add(binding);
            }
            foreach (var group in bindings.Where(b => b.UnitResultId == unit.Id).GroupBy(b => b.StatementId))
            {
                var copy = statements[group.Key];
                if (unit.AdapterVersion is AblDataAnalyzer.BufferCopyVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion && copy.Operation == "BufferCopy" && !copy.FormUnknown)
                {
                    var input = group.Single(b => b.Role == "ReadRecord"); var target = group.Single(b => b.Role == "WriteRecord");
                    if (dependencies.Count >= limits.MaxDependencies) throw new AblDataBudgetException("Presupuesto de copias agotado.");
                    dependencies.Add(new(Wire.Id(input.Id, target.Id, "BufferCopyPotential"), input.Id, target.Id, "BufferCopyPotential", ""));
                }
                var statement = statements[group.Key]; if (statement.Operation != "Assign" || statement.FormUnknown) continue;
                foreach (var target in group.Where(b => b.Role is "WriteField" or "WriteName")) foreach (var input in group.Where(b => b.Role is "ReadField" or "ReadName"))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (dependencies.Count >= limits.MaxDependencies) throw new AblDataBudgetException("Presupuesto de dependencias de expresión agotado.");
                    dependencies.Add(new(Wire.Id(input.Id, target.Id, "ExpressionDependency"), input.Id, target.Id, "ExpressionDependency", ""));
                }
            }
        }
        return new(bindings, dependencies);
    }
}
