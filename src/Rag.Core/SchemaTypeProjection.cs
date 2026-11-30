namespace Rag.Core;

internal sealed class SchemaTypeBudgetException(string message) : Exception(message);
internal static class SchemaTypeProjection
{
    internal const string Version = "schema-type-overlay/1", Kind = "local.schema-types.v1";
    internal const string Scope = "Tipos nominales candidatos de la selección textual .df y asignaciones directas materializadas. "
        + "No calcula valores, propaga tipos por variables asignadas, evalúa operadores/conversiones o resuelve buffers/runtime. "
        + "No modifica mapas previos, acepta reglas de negocio, esquema desplegado o fases.";
    internal static void Input(WorkspaceState s, string dataId, string valueId, SchemaTypeSpec spec, string? discovery, string? checkpoint)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.Key) && s.DataMaps.ContainsKey(dataId) && s.ValueMaps.ContainsKey(valueId), "Especificación o mapas de tipos desconocidos.");
        var d = s.DataMaps[dataId]; var v = s.ValueMaps[valueId];
        Wire.Require(d.SnapshotId == v.SnapshotId && d.ProfileId == v.ProfileId && d.Generation == v.Generation
            && s.SchemaMaps[d.SchemaMapId].StructureMapId == s.ContractMaps[v.ContractMapId].StructureMapId, "Tipos requieren mapas de la misma revisión/perfil/activación/estructura.");
        Wire.Require(d.UnitResultIds.Select(id => s.DataUnits[id].UnitPath).Order(StringComparer.Ordinal)
            .SequenceEqual(v.UnitResultIds.Select(id => s.Values[id].UnitPath).Order(StringComparer.Ordinal)), "Los mapas no contienen el mismo conjunto de unidades.");
        Wire.Require((discovery is null) == (checkpoint is null), "Origen de recorrido incompleto.");
        if (discovery is not null)
        {
            Wire.Require(s.DiscoveryPlans.TryGetValue(discovery, out var p) && s.DiscoveryCheckpoints.TryGetValue(checkpoint!, out var c)
                && c.PlanId == p.Id && c.CompletedStages >= 3 && c.Outputs.DataMapId == dataId && c.Outputs.DynamicMapId is not null
                && s.ModuleMaps[s.DynamicMaps[c.Outputs.DynamicMapId].ModuleMapId].ValueMapId == valueId, "Checkpoint ajeno o sin mapas de datos/valores confirmados.");
        }
    }
    internal static string PlanId(string data, string values, string? discovery, string? checkpoint, string hash)
        => Wire.Id(Version, data, values, discovery ?? "", checkpoint ?? "", hash);
    private static bool SameRange(EvidenceLocation a, EvidenceLocation b) => a.ByteOffset == b.ByteOffset && a.ByteLength == b.ByteLength;
    private static List<string> Ids(IEnumerable<string> ids) => ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    internal static SchemaTypeReport Build(WorkspaceState s, SchemaTypePlan p, SchemaTypeLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate(); Input(s, p.DataMapId, p.ValueMapId, p.Spec, p.DiscoveryPlanId, p.DiscoveryCheckpointId); cancellation.ThrowIfCancellationRequested();
        var data = s.DataMaps[p.DataMapId]; var values = s.ValueMaps[p.ValueMapId]; var schema = s.SchemaMaps[data.SchemaMapId];
        var objects = schema.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal); var unknowns = s.Snapshots[data.SnapshotId].Profile.Unknowns();
        var steps = values.UnitResultIds.SelectMany(id => s.Values[id].Analysis.Steps.Where(step => step.Kind == "Assign").Select(step => (Unit: s.Values[id], Step: step))).ToList();
        if (data.Graph.Bindings.Count > limits.MaxBindings || steps.Count > limits.MaxAssignments) throw new SchemaTypeBudgetException("Presupuesto de accesos/asignaciones agotado; sin informe incompleto.");
        var facts = new List<SchemaTypeFact>();
        foreach (var b in data.Graph.Bindings.OrderBy(b => b.Id, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested(); var candidates = b.CandidateIds.Select(id => objects[id]).Where(o => o.Definition.Kind == "Field")
                .OrderBy(o => o.Id, StringComparer.Ordinal).Select(o => new SchemaTypeCandidate(o.Id, o.EvidenceId, o.Definition.TypeName?.ToUpperInvariant(), o.Definition.Extent)).ToList();
            var reasons = b.Reasons.ToList(); string? type = null; var shape = "Unknown"; var status = b.Status;
            if (b.Role is not ("ReadField" or "WriteField" or "ReadName" or "WriteName")) status = "NotAFieldAccess";
            else if (unknowns.Count > 0) { status = "ContextUnknown"; reasons.Add("PROFILE_UNKNOWN"); }
            else if (b.Status == "NominalCandidate" && b.CandidateIds.Count == 1 && candidates.Count == 1)
            {
                var c = candidates[0]; type = c.TypeName is not null && AblSchemaAnalyzer.Types.Contains(c.TypeName) ? c.TypeName : null;
                status = type is null ? "TypeUnknown" : "UniqueNominalTypeCandidate";
                shape = c.Extent is null ? "ExtentUnspecified" : c.Extent == 0 ? "ExplicitScalar" : "ExplicitArray";
                if (shape != "ExplicitScalar") reasons.Add("SCALAR_SHAPE_NOT_EXPLICIT");
            }
            var evidence = Ids(new[] { b.SourceEvidenceId, b.StatementEvidenceId, b.EvidenceId }.Concat(candidates.Select(c => c.SchemaEvidenceId)));
            facts.Add(new(b.Id, s.DataUnits[b.UnitResultId].UnitPath, b.Role, b.Name, b.Status, status, type, shape, candidates, evidence, Ids(reasons)));
        }
        var factByBinding = facts.ToDictionary(f => f.BindingId, StringComparer.Ordinal);
        var bindingsByStatement = data.Graph.Bindings.GroupBy(b => (s.DataUnits[b.UnitResultId].UnitPath, b.StatementId)).ToDictionary(g => g.Key, g => g.ToList());
        var dataStatements = data.UnitResultIds.SelectMany(id => s.DataUnits[id].Analysis.Statements.Where(st => st.Operation == "Assign")
            .Select(st => (Path: s.DataUnits[id].UnitPath, Statement: st))).GroupBy(x => (x.Path, x.Statement.Location.ByteOffset, x.Statement.ScopeId))
            .ToDictionary(g => g.Key, g => g.Select(x => x.Statement).ToList());
        var expressionIndexes = values.UnitResultIds.ToDictionary(id => id, id => s.Values[id].Analysis.Expressions.ToDictionary(e => e.Id, StringComparer.Ordinal), StringComparer.Ordinal);
        var structures = values.UnitResultIds.ToDictionary(id => id, id => s.StructureUnits[s.CallContracts[s.Values[id].ContractResultId].StructureResultId], StringComparer.Ordinal);
        var declarationIndexes = structures.ToDictionary(x => x.Key, x => x.Value.Analysis.Declarations.ToDictionary(d => d.Id, StringComparer.Ordinal), StringComparer.Ordinal);
        var assignments = new List<SchemaTypeAssignment>();
        SchemaTypeValue Unknown(string reason, IEnumerable<string>? evidence = null) => new(null, false, "Unknown", reason, [], Ids(evidence ?? []));
        SchemaTypeValue FieldValue(AblDataBinding b)
        {
            var f = factByBinding[b.Id]; return new(f.TypeName, f.Status == "UniqueNominalTypeCandidate" && f.Shape == "ExplicitScalar", "SelectedSchemaCandidate", f.Status + ":" + f.Shape, [b.Id], f.EvidenceIds);
        }
        foreach (var item in steps.OrderBy(x => x.Unit.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Step.Location.ByteOffset))
        {
            cancellation.ThrowIfCancellationRequested(); var unit = item.Unit; var step = item.Step; var structure = structures[unit.Id];
            var expressions = expressionIndexes[unit.Id]; var declarations = declarationIndexes[unit.Id];
            var sourceEvidence = new List<string> { unit.EvidenceByItem[step.Id] }; var reasons = new List<string> { "RUNTIME_ORDER_CONVERSIONS_AND_BUFFER_STATE_UNKNOWN" };
            var statements = (dataStatements.GetValueOrDefault((unit.UnitPath, step.Location.ByteOffset, step.ScopeId)) ?? []).Where(st => st.Location.ByteLength <= step.Location.ByteLength).ToList();
            var statement = statements.Count == 1 ? statements[0] : null;
            var selected = statement is null ? new List<AblDataBinding>() : bindingsByStatement.GetValueOrDefault((unit.UnitPath, statement.Id)) ?? [];
            SchemaTypeValue Source()
            {
                var expr = expressions[step.ExpressionId]; var count = 0;
                while (expr.Kind == "Group" && expr.Children.Count == 1)
                {
                    cancellation.ThrowIfCancellationRequested(); if (++count > limits.MaxDepth) throw new SchemaTypeBudgetException("Presupuesto de grupos de expresión agotado; sin informe incompleto.");
                    sourceEvidence.Add(unit.EvidenceByItem[expr.Id]); expr = expressions[expr.Children[0]];
                }
                var evidence = new List<string> { unit.EvidenceByItem[expr.Id] };
                if (expr.Kind == "Name" && expr.DeclarationId is { } id && declarations.TryGetValue(id, out var decl) && decl.DetailsComplete && decl.TypeName is not null)
                    return new(decl.TypeName.ToUpperInvariant(), true, "DeclaredScalar", "DeclaredType", [], Ids(evidence.Append(structure.EvidenceByItem[id])));
                if (expr.Kind is "CharacterLiteral" or "LogicalLiteral" && expr.TypeName is not null)
                    return new(expr.TypeName.ToUpperInvariant(), true, "LiteralLabel", "LiteralType", [], evidence);
                if (expr.Kind != "Unknown") return Unknown("EXPRESSION_FORM_NOT_SUPPORTED", evidence);
                var fields = selected.Where(b => b.Role is "ReadField" or "ReadName" && SameRange(s.Evidence[b.SourceEvidenceId].Location, expr.Location)).ToList();
                if (fields.Count != 1) return Unknown("NO_UNIQUE_EXACT_ACCESS", evidence);
                var fact = FieldValue(fields[0]); return fact with { EvidenceIds = Ids(fact.EvidenceIds.Concat(evidence)) };
            }
            SchemaTypeValue Target()
            {
                if (step.DeclarationId is { } id && declarations.TryGetValue(id, out var decl) && decl.DetailsComplete && decl.TypeName is not null)
                    return new(decl.TypeName.ToUpperInvariant(), true, "DeclaredScalar", "DeclaredType", [], [structure.EvidenceByItem[id]]);
                var fields = selected.Where(b => b.Role is "WriteField" or "WriteName").ToList();
                return fields.Count == 1 ? FieldValue(fields[0]) : Unknown("NO_UNIQUE_TARGET_ACCESS");
            }
            var source = statement is null || statement.FormUnknown || unknowns.Count > 0 ? Unknown("ASSIGNMENT_CONTEXT_UNKNOWN") : Source();
            var target = statement is null || statement.FormUnknown || unknowns.Count > 0 ? Unknown("ASSIGNMENT_CONTEXT_UNKNOWN") : Target();
            var proof = source.Scalar && target.Scalar && source.TypeName is not null && target.TypeName is not null
                ? source.TypeName.Equals(target.TypeName, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
            if (proof == AblComparison.Unknown) reasons.Add("NOMINAL_OR_SCALAR_PROOF_PENDING");
            var allEvidence = Ids(sourceEvidence.Concat(source.EvidenceIds).Concat(target.EvidenceIds));
            assignments.Add(new(unit.UnitPath, unit.Id, step.Id, statement?.Id, source, target, step.TypeProof, proof, step.ContextDependent, "Pending", allEvidence, reasons));
        }
        if (facts.SelectMany(f => f.EvidenceIds).Concat(assignments.SelectMany(a => a.EvidenceIds)).Distinct(StringComparer.Ordinal).LongCount() > limits.MaxEvidence)
            throw new SchemaTypeBudgetException("Presupuesto de evidencias agotado; sin informe incompleto.");
        return new(facts, assignments, unknowns, ["SELECTED_TEXT_SCHEMA_ONLY", "NO_RUNTIME_BUFFER_OR_CONVERSIONS", "NO_REACHING_DEFINITIONS_OR_VALUE_EXECUTION", "PRIOR_MAPS_UNCHANGED"], "ConditionalNominalLabelsOnly");
    }
}
