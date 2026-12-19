namespace Rag.Core;

internal sealed class DataLineageBudgetException(string message) : Exception(message);
internal static partial class DataLineageProjection
{
    internal const string Version = "data-lineage/6", Kind = "local.data-lineage.v6";
    internal const string TableIdentityVersion = "data-lineage/5", TableIdentityKind = "local.data-lineage.v5";
    internal const string TableCopyVersion = "data-lineage/4", TableCopyKind = "local.data-lineage.v4";
    internal const string BeforeTablesVersion = "data-lineage/3", BeforeTablesKind = "local.data-lineage.v3";
    internal const string PreviousVersion = "data-lineage/2", PreviousKind = "local.data-lineage.v2";
    internal const string LegacyVersion = "data-lineage/1", LegacyKind = "local.data-lineage.v1";
    internal const string Scope = "Rutas potenciales de esquema/accesos/expresiones/símbolos/parámetros en mapas seleccionados. "
        + "Contextos fusionados, ambigüedades y huecos explícitos; no reaching definitions, causalidad, valores o rutas ejecutadas. "
        + "No valida negocio, esquema desplegado, frescura física o fases.";
    internal static string ValueNode(string id) => Wire.Id("lineage-value", id);
    internal static string SchemaNode(string id) => Wire.Id("lineage-schema", id);
    internal static string AccessNode(string id) => Wire.Id("lineage-access", id);
    internal static List<string> Ids(IEnumerable<string> ids) => ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    internal static void Input(WorkspaceState s, string typesId, string modulesId, DataLineageSpec spec)
    {
        Wire.Require(spec is not null && HypothesisProjection.Key(spec.Key) && s.SchemaTypeResults.ContainsKey(typesId) && s.ModuleMaps.ContainsKey(modulesId), "Especificación/entradas del linaje desconocidas.");
        var tr = s.SchemaTypeResults[typesId]; var tp = s.SchemaTypePlans[tr.PlanId]; var modules = s.ModuleMaps[modulesId]; var values = s.ValueMaps[tp.ValueMapId];
        Wire.Require(modules.ValueMapId == values.Id && modules.SnapshotId == values.SnapshotId && modules.ProfileId == values.ProfileId && modules.Generation == values.Generation,
            "Linaje requiere tipos y módulos del mismo mapa simbólico/revisión/perfil/activación.");
    }
    internal static DataLineageReport Build(WorkspaceState s, DataLineagePlan p, DataLineageLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate(); Input(s, p.TypesResultId, p.ModuleMapId, p.Spec); cancellation.ThrowIfCancellationRequested();
        var tr = s.SchemaTypeResults[p.TypesResultId]; var tp = s.SchemaTypePlans[tr.PlanId]; var data = s.DataMaps[tp.DataMapId]; var values = s.ValueMaps[tp.ValueMapId];
        var schema = s.SchemaMaps[data.SchemaMapId]; var modules = s.ModuleMaps[p.ModuleMapId];
        var schemaObjects = schema.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        var copyContract = data.AdapterVersion is AblDataAnalyzer.BufferCopyVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion;
        var nodes = new Dictionary<string, DataLineageNode>(StringComparer.Ordinal); var edges = new Dictionary<string, DataLineageEdge>(StringComparer.Ordinal);
        var usedEvidence = new HashSet<string>(StringComparer.Ordinal);
        // The original-source viewer deliberately rejects derived evidence.
        // Keep relation provenance in the input maps, and expose only extracted
        // source ranges as citations in this capability version's graph.
        List<string> Citations(IEnumerable<string> ids) => Ids(copyContract ? ids.Where(id => s.Evidence[id].Support == Support.Extraido) : ids);
        void Evidence(IEnumerable<string> ids)
        { foreach (var id in ids) { Wire.Require(s.Evidence.ContainsKey(id), "Linaje refiere evidencia inexistente."); usedEvidence.Add(id); } if (usedEvidence.Count > limits.MaxEvidence) throw new DataLineageBudgetException("Presupuesto de evidencias agotado; sin grafo incompleto."); }
        void Node(DataLineageNode n)
        { cancellation.ThrowIfCancellationRequested(); if (nodes.Count >= limits.MaxNodes) throw new DataLineageBudgetException("Presupuesto de nodos agotado; sin grafo incompleto."); n = n with { EvidenceIds = Citations(n.EvidenceIds) }; Evidence(n.EvidenceIds); Wire.Require(nodes.TryAdd(n.Id, n), "Nodo de linaje duplicado."); }
        void Edge(string from, string to, string kind, string reference, IEnumerable<string> evidence, IEnumerable<string> uncertainties)
        {
            cancellation.ThrowIfCancellationRequested(); Wire.Require(nodes.ContainsKey(from) && nodes.ContainsKey(to), "Extremo de linaje ajeno al grafo.");
            var id = Wire.Id(from, to, kind, reference); if (edges.ContainsKey(id)) return;
            if (edges.Count >= limits.MaxEdges) throw new DataLineageBudgetException("Presupuesto de enlaces agotado; sin grafo incompleto.");
            var ev = Citations(evidence); Evidence(ev); edges.Add(id, new(id, from, to, kind, ev, Ids(uncertainties.Append("POTENTIAL_RELATION"))));
        }
        foreach (var n in values.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal))
        {
            var unit = s.Values[n.UnitResultId]; Node(new(ValueNode(n.Id), "Symbolic", n.Id, n.Kind, unit.UnitPath, n.Symbol ?? n.Kind, unit.SourceSha256,
                n.TypeName, n.EvidenceId is null ? [] : [n.EvidenceId], ["ABSTRACT_SYMBOLIC_CONTEXT"]));
        }
        foreach (var l in values.Links.OrderBy(l => l.Id, StringComparer.Ordinal)) Edge(ValueNode(l.From), ValueNode(l.To), "Symbolic:" + l.Kind, l.Id,
            l.PriorEvidenceId is null ? [l.EvidenceId] : [l.EvidenceId, l.PriorEvidenceId], l.ContextDependent ? ["CONTEXT_DEPENDENT"] : []);
        foreach (var b in modules.Bridges.OrderBy(b => b.Id, StringComparer.Ordinal)) Edge(ValueNode(b.From), ValueNode(b.To), "Module:" + b.Kind, b.Id,
            [b.SourceEvidenceId, b.TargetEvidenceId, b.EvidenceId], ["MERGED_CALL_CONTEXT", "RUNTIME_DISPATCH_PENDING"]);
        var byLocal = schema.Objects.ToDictionary(o => (o.UnitResultId, o.LocalId));
        if (copyContract)
            foreach (var table in schema.Objects.Where(o => o.Definition.Kind == "Table").OrderBy(o => o.Id, StringComparer.Ordinal))
            {
                var unit = s.Schemas[table.UnitResultId]; var d = table.Definition;
                Node(new(SchemaNode(table.Id), "SelectedSchema", table.Id, "SchemaTable", unit.UnitPath,
                    (d.Database is { } db ? db + "." : "") + d.Name, unit.SourceSha256, null,
                    [table.EvidenceId], ["SELECTED_SCHEMA_CANDIDATE_ONLY", "NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF"]));
            }
        foreach (var field in schema.Objects.Where(o => o.Definition.Kind == "Field").OrderBy(o => o.Id, StringComparer.Ordinal))
        {
            var definition = field.Definition; var table = definition.ParentId is { } parent ? byLocal[(field.UnitResultId, parent)].Definition.Name : "?";
            var label = (definition.Database is { } db ? db + "." : "") + table + "." + definition.Name; var unit = s.Schemas[field.UnitResultId];
            Node(new(SchemaNode(field.Id), "SelectedSchema", field.Id, "SchemaField", unit.UnitPath, label, unit.SourceSha256, definition.TypeName?.ToUpperInvariant(), [field.EvidenceId], ["SELECTED_SCHEMA_CANDIDATE_ONLY"]));
        }
        if (p.Version is Version or TableIdentityVersion or TableCopyVersion or BeforeTablesVersion or PreviousVersion)
            foreach (var (declaration, candidate) in LikeDeclarations(s, data, schema, cancellation, p.Version is Version or TableIdentityVersion or TableCopyVersion or BeforeTablesVersion))
            {
                Node(declaration);
                if (candidate is not null)
                    Edge(SchemaNode(candidate.Id), declaration.Id, "SchemaShapeDependencyCandidate", declaration.ReferenceId,
                        declaration.EvidenceIds.Append(candidate.EvidenceId), declaration.Uncertainties);
            }
        if (p.Version is Version or TableIdentityVersion or TableCopyVersion or BeforeTablesVersion or PreviousVersion)
            foreach (var (declaration, candidate) in FieldLikeDeclarations(s, data, schema, cancellation, p.Version == Version))
            {
                Node(declaration);
                if (candidate is not null)
                    Edge(SchemaNode(candidate.Id), declaration.Id, "FieldSchemaDependencyCandidate", declaration.ReferenceId,
                        declaration.EvidenceIds, declaration.Uncertainties);
            }
        if (p.Version is Version or TableIdentityVersion or TableCopyVersion or BeforeTablesVersion)
            foreach (var field in InheritedFields(s, data, schema, cancellation))
            {
                Node(field.Node);
                if (field.Source is not null)
                    Edge(SchemaNode(field.Source.Id), field.Node.Id, "InheritedFieldSchemaDependencyCandidate", field.Node.ReferenceId,
                        field.Node.EvidenceIds, field.Node.Uncertainties);
            }
        var rawBindings = data.Graph.Bindings.ToDictionary(b => b.Id, StringComparer.Ordinal);
        foreach (var f in tr.Report.Facts.OrderBy(f => f.BindingId, StringComparer.Ordinal))
        {
            var b = rawBindings[f.BindingId]; var unit = s.DataUnits[b.UnitResultId]; var uncertainty = new List<string> { "RUNTIME_BUFFER_STATE_UNKNOWN" };
            if (f.Status is "Ambiguous" or "ContextUnknown") uncertainty.Add("SCHEMA_" + f.Status.ToUpperInvariant());
            if (f.Shape != "ExplicitScalar") uncertainty.Add("SCALAR_SHAPE_PENDING");
            var temporary = copyContract && b.Status == "TemporaryTable";
            var label = temporary ? $"{f.Name} · temporal · {f.Role}" : f.Name ?? f.Role;
            var evidence = b.DeclarationEvidenceId is { } declaration ? Ids(f.EvidenceIds.Append(declaration)) : f.EvidenceIds;
            if (b.TargetDeclarationEvidenceId is { } targetDeclaration) evidence = Ids(evidence.Append(targetDeclaration));
            if (b.SourceContextEvidenceIds is { } include) evidence = Ids(evidence.Concat(include));
            if (copyContract) { uncertainty.AddRange(b.Reasons); uncertainty.AddRange(b.ContextReasons ?? []); }
            Node(new(AccessNode(f.BindingId), "DataAccess", f.BindingId, temporary ? "TemporaryDataAccess" : "DataAccess", f.UnitPath, label, unit.SourceSha256, f.TypeName, evidence, Ids(uncertainty)));
            foreach (var candidate in f.Candidates)
            {
                if (f.Role is "ReadField" or "ReadName") Edge(SchemaNode(candidate.SchemaObjectId), AccessNode(f.BindingId), "SchemaReadCandidate", candidate.SchemaObjectId, f.EvidenceIds, uncertainty);
                else if (f.Role is "WriteField" or "WriteName") Edge(AccessNode(f.BindingId), SchemaNode(candidate.SchemaObjectId), "SchemaWriteCandidate", candidate.SchemaObjectId, f.EvidenceIds, uncertainty);
            }
            if (copyContract)
                foreach (var candidate in b.CandidateIds.Select(id => schemaObjects[id]).Where(o => o.Definition.Kind == "Table"))
                {
                    if (b.Role == "ReadRecord") Edge(SchemaNode(candidate.Id), AccessNode(b.Id), "SchemaRecordReadCandidate", candidate.Id, evidence.Append(candidate.EvidenceId), uncertainty);
                    else if (b.Role is "WriteRecord" or "CreateRecord" or "DeleteRecord") Edge(AccessNode(b.Id), SchemaNode(candidate.Id), "SchemaRecordWriteCandidate", candidate.Id, evidence.Append(candidate.EvidenceId), uncertainty);
                }
        }
        if (copyContract)
            foreach (var copy in data.Graph.Dependencies.Where(d => d.Kind == "BufferCopyPotential"))
            {
                var from = rawBindings[copy.FromBindingId]; var to = rawBindings[copy.ToBindingId];
                var fields = CopyFields(s, data, from, to, schema, cancellation);
                foreach (var field in fields)
                {
                    var targetId = Wire.Id("lineage-copy-field", to.Id, field.Name);
                    var unit = s.DataUnits[to.UnitResultId];
                    Node(new(targetId, "DataAccess", to.Id, "TemporaryFieldCandidate", unit.UnitPath,
                        to.Name + "." + field.Name + " · temporal · candidato", unit.SourceSha256, field.Type,
                        field.Evidence, ["EXPLICIT_TEMPORARY_SCALAR_FIELD", "NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF"]));
                    Edge(SchemaNode(field.Source.Id), targetId, "BufferCopyFieldCandidate", copy.Id,
                        field.Evidence, ["SELECTED_SCHEMA_AND_STATIC_DECLARATION_ONLY", "FIELD_SET_MAY_BE_PARTIAL",
                            "NO_EFFECTIVE_DATABASE_OR_EXECUTION_PROOF", "NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF"]);
                }
                Edge(AccessNode(from.Id), AccessNode(to.Id), "BufferCopyPotential", copy.Id,
                    nodes[AccessNode(from.Id)].EvidenceIds.Concat(nodes[AccessNode(to.Id)].EvidenceIds).Append(copy.EvidenceId),
                    [fields.Count == 0 ? "RECORD_COPY_ONLY_NO_FIELD_EXPANSION" : "EXPLICIT_TEMP_SCALAR_FIELDS_ONLY",
                        "NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF"]);
            }
        if (data.AdapterVersion is AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion)
            foreach (var dependency in data.Graph.Dependencies.Where(d => d.Kind == "ExpressionDependency"))
            {
                var from = rawBindings[dependency.FromBindingId]; var to = rawBindings[dependency.ToBindingId];
                var unit = s.DataUnits[to.UnitResultId]; var statement = unit.Analysis.Statements.Single(st => st.Id == to.StatementId);
                if (statement.CopyAssignmentOf is not { } parent) continue;
                Edge(AccessNode(from.Id), AccessNode(to.Id), "CopyAssignmentDependencyCandidate", dependency.Id,
                    nodes[AccessNode(from.Id)].EvidenceIds.Concat(nodes[AccessNode(to.Id)].EvidenceIds).Append(unit.EvidenceByItem[parent]),
                    nodes[AccessNode(from.Id)].Uncertainties.Concat(nodes[AccessNode(to.Id)].Uncertainties)
                        .Append("EXPRESSION_NOT_EVALUATED").Append("NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF"));
            }
        if ((p.Version is Version or TableIdentityVersion) && data.AdapterVersion == AblDataAnalyzer.TableIdentityVersion
            || p.Version == TableCopyVersion && data.AdapterVersion == AblDataAnalyzer.TableReturnVersion)
            TableReturnOverlay(s, data, schema, Node, Edge, cancellation);
        var valueNodes = values.Nodes.ToDictionary(n => (n.UnitResultId, n.LocalId));
        var associated = new HashSet<string>(StringComparer.Ordinal);
        var expressions = values.UnitResultIds.SelectMany(id => s.Values[id].Analysis.Expressions.Where(e => e.Kind == "Unknown")
            .Select(e => (Unit: id, Expression: e))).GroupBy(x => (x.Unit, x.Expression.Location.ByteOffset, x.Expression.Location.ByteLength))
            .ToDictionary(g => g.Key, g => g.Select(x => x.Expression).ToList());
        var steps = values.UnitResultIds.ToDictionary(id => id, id => s.Values[id].Analysis.Steps.ToDictionary(st => st.Id, StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var a in tr.Report.Assignments)
        {
            cancellation.ThrowIfCancellationRequested(); var unit = s.Values[a.ValueResultId]; var step = steps[unit.Id][a.StepId]; var uncertainty = new List<string> { "RUNTIME_PENDING" };
            if (a.ContextDependent) uncertainty.Add("CONTEXT_DEPENDENT"); if (a.NominalTypeProof == AblComparison.Unknown) uncertainty.Add("NOMINAL_TYPE_UNKNOWN");
            foreach (var bindingId in a.Source.BindingIds)
            {
                var binding = rawBindings[bindingId]; var location = s.Evidence[binding.SourceEvidenceId].Location;
                var leaves = expressions.GetValueOrDefault((unit.Id, location.ByteOffset, location.ByteLength)) ?? [];
                if (leaves.Count != 1) continue;
                Edge(AccessNode(bindingId), ValueNode(valueNodes[(unit.Id, leaves[0].Id)].Id), "ReadAssociationCandidate", a.StepId + ":" + bindingId, a.EvidenceIds, uncertainty); associated.Add(bindingId);
            }
            foreach (var bindingId in a.Target.BindingIds)
            {
                Edge(ValueNode(valueNodes[(unit.Id, step.ExpressionId)].Id), AccessNode(bindingId), "WriteAssociationCandidate", a.StepId + ":" + bindingId, a.EvidenceIds, uncertainty); associated.Add(bindingId);
            }
        }
        var graph = nodes.Keys.ToDictionary(id => id, id => new WorkItem { Id = id }, StringComparer.Ordinal);
        foreach (var e in edges.Values) graph[e.From].DependsOn.Add(e.To);
        cancellation.ThrowIfCancellationRequested(); var cycles = DependencyGraph.Cycles(graph); cancellation.ThrowIfCancellationRequested();
        return new(nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal).ToList(), edges.Values.OrderBy(e => e.Id, StringComparer.Ordinal).ToList(), cycles,
            tr.Report.Facts.Where(f => !associated.Contains(f.BindingId)).Select(f => f.BindingId).Order(StringComparer.Ordinal).ToList(),
            modules.Checks.Where(c => c.Status != AblCallStatus.MatchedSubset).Select(c => c.Id).Order(StringComparer.Ordinal).ToList(), "PotentialLineageOnly");
    }
}
