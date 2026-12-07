namespace Rag.Core;

internal static partial class DataLineageProjection
{
    private static void TableReturnOverlay(WorkspaceState state, AblDataMap data, AblSchemaMap schema,
        Action<DataLineageNode> node, Action<string, string, string, string, IEnumerable<string>, IEnumerable<string>> edge, CancellationToken cancellation)
    {
        var units = data.UnitResultIds.Select(id => state.DataUnits[id]).ToList();
        var byPath = units.ToDictionary(u => u.UnitPath, StringComparer.Ordinal);
        var resolver = new AblTableReturnResolver(state, units, schema);
        var warnings = new[] { "STATIC_TABLE_COPY_CONTRACT_ONLY", "NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF",
            "SELECTED_SCHEMA_NOT_EFFECTIVE_DATABASE", "MERGED_CALL_CONTEXT", "NO_REACHING_DEFINITIONS_OR_VALUE_PROOF" };
        foreach (var caller in units.OrderBy(u => u.UnitPath, StringComparer.Ordinal))
        foreach (var call in caller.Analysis.TableInterface?.Runs ?? [])
        {
            cancellation.ThrowIfCancellationRequested();
            var destination = resolver.Destination(caller.UnitPath, call);
            var callee = destination?.To is { } path ? byPath.GetValueOrDefault(path) : null;
            var formals = callee?.Analysis.TableInterface?.Formals ?? [];
            if (!call.Arguments.Any(a => a.Kind == "Table") && !formals.Any(f => f.Kind == "Table")) continue;
            var instanceRequest = data.AdapterVersion == AblDataAnalyzer.TableIdentityVersion
                && (call.Arguments.Any(a => a.Kind == "Table" && a.Mode == "INPUT-OUTPUT") || formals.Any(f => f.Kind == "Table" && f.Mode == "INPUT-OUTPUT"));
            var reasons = new List<string>();
            var proof = new List<string> { caller.EvidenceByItem[call.Id] };
            if (callee is null) reasons.Add("TABLE_RUN_DESTINATION_UNRESOLVED");
            if (!call.Supported || formals.Count == 0 || formals.Any(f => !f.Supported)
                || formals.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != formals.Count) reasons.Add("TABLE_SIGNATURE_FORM_UNSUPPORTED");
            if (formals.Count != call.Arguments.Count) reasons.Add("TABLE_SIGNATURE_COUNT_MISMATCH");
            if (!resolver.Resolve(caller.UnitPath).Complete || callee is not null && !resolver.Resolve(callee.UnitPath).Complete) reasons.Add("TABLE_ROOT_SCOPE_OR_INCLUDE_UNCONFIRMED");
            var pairs = new List<(AblTableFormal Formal, AblTableActual Actual, AblTableReturnResolver.Shape Shape)>();
            for (var i = 0; i < Math.Min(formals.Count, call.Arguments.Count); i++)
            {
                var f = formals[i]; var a = call.Arguments[i];
                proof.Add(callee!.EvidenceByItem[f.Id]); proof.Add(caller.EvidenceByItem[a.Id]);
                if (!f.Supported || !a.Supported || f.Mode != a.Mode || f.Kind != a.Kind) { reasons.Add("TABLE_SIGNATURE_POSITION_OR_MODE_MISMATCH"); continue; }
                if (f.Kind == "Scalar")
                {
                    var scalar = resolver.ScalarType(caller, a, call.Location.ByteOffset);
                    if (scalar.Evidence is { } evidence) proof.Add(evidence);
                    if (f.TypeName is null || f.TypeName != scalar.Type) reasons.Add("TABLE_SIGNATURE_SCALAR_TYPE_UNCONFIRMED");
                    continue;
                }
                var formalTable = resolver.Find(callee.UnitPath, f.Name!, f.Location.ByteOffset);
                var actualTable = resolver.Find(caller.UnitPath, a.Name!, call.Location.ByteOffset);
                if (formalTable is null || actualTable is null) { reasons.Add("TABLE_DECLARATION_OCCURRENCE_MISSING"); continue; }
                var formalShape = resolver.ShapeOf(formalTable); var actualShape = resolver.ShapeOf(actualTable);
                proof.AddRange(formalTable.Evidence); proof.AddRange(actualTable.Evidence);
                if (formalShape is null || actualShape is null) { reasons.Add("TABLE_SCHEMA_OR_SHAPE_UNCONFIRMED"); continue; }
                proof.AddRange(formalShape.Evidence); proof.AddRange(actualShape.Evidence);
                if (formalShape.Fingerprint != actualShape.Fingerprint) { reasons.Add("TABLE_FIELDS_TYPES_OR_EXTENTS_DIFFER"); continue; }
                if (formalTable.Owner.Id != actualTable.Owner.Id || formalTable.Declaration.Id != actualTable.Declaration.Id)
                { reasons.Add("TABLE_DISTINCT_DECLARATIONS_NOT_PROVEN_COMPATIBLE"); continue; }
                pairs.Add((f, a, formalShape));
            }
            if (pairs.Count == 0) reasons.Add(instanceRequest ? "TABLE_INSTANCE_PAIR_NOT_PROVEN" : "TABLE_COPY_PAIR_NOT_PROVEN");
            var matched = reasons.Count == 0;
            var identity = data.AdapterVersion == AblDataAnalyzer.TableIdentityVersion && pairs.Any(p => p.Formal.Mode == "INPUT-OUTPUT");
            if (identity && call.Invocation != "LocalLiteralSyntax") { reasons.Add("TABLE_LOCAL_INVOCATION_NOT_PROVEN"); matched = false; }
            var checkId = Wire.Id("lineage-table-return-check", caller.Id, call.Id);
            node(new(checkId, "StaticTableContract", call.Id, "TableReturnCheck", caller.UnitPath,
                "RUN " + (call.Target ?? "?") + (matched ? identity ? " - contrato local de instancia candidato" : " - retorno de tabla candidato por copia" : " - retorno de tabla Pending"), caller.SourceSha256,
                null, Ids(proof), Ids((instanceRequest ? new[] { "STATIC_TABLE_INSTANCE_CONTRACT_ONLY", "LOCALITY_AND_INSTANCE_NOT_OBSERVED", "NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF", "NO_VALUE_OR_REACHING_DEFINITION_PROOF" } : warnings).Concat(reasons))));
            if (!matched) continue;
            foreach (var (formal, actual, shape) in pairs)
            {
                var from = Wire.Id("lineage-table-formal", callee!.Id, formal.Id, caller.Id, call.Id);
                var to = Wire.Id("lineage-table-actual", caller.Id, call.Id, actual.Id);
                var ev = Ids(proof);
                if (formal.Mode == "INPUT-OUTPUT")
                {
                    var copy = formal.Passing == "BY-VALUE";
                    var mode = copy ? "copia impuesta por formal BY-VALUE" : "instancia compartida durante llamada local BY-REFERENCE";
                    var uncertainty = new[] { "STATIC_TABLE_INSTANCE_CONTRACT_ONLY", "LOCAL_LITERAL_INVOCATION_SYNTAX_ONLY", "NO_EXECUTION_OR_PERSISTENT_WRITE_PROOF",
                        "NO_VALUE_OR_REACHING_DEFINITION_PROOF", "NO_REMOTE_OR_CROSS_PROCESS_IDENTITY" };
                    node(new(from, "StaticTableContract", formal.Id, "TableInstanceFormal", callee!.UnitPath,
                        formal.Name + " - INPUT-OUTPUT PARAMETER TABLE FOR - " + mode + " (candidato)", callee.SourceSha256, "TABLE", ev, uncertainty.ToList()));
                    node(new(to, "StaticTableContract", actual.Id, "TableInstanceActual", caller.UnitPath,
                        actual.Name + " - INPUT-OUTPUT TABLE BY-REFERENCE - " + mode + " (candidato)", caller.SourceSha256, "TABLE", ev, uncertainty.ToList()));
                    edge(to, from, copy ? "TableFormalValueCopyCandidate" : "TableLocalSharedInstanceCandidate", call.Id + ":" + actual.Position + ":in", ev, uncertainty);
                    edge(from, to, copy ? "TableFormalValueCopyCandidate" : "TableLocalSharedInstanceCandidate", call.Id + ":" + actual.Position + ":out", ev, uncertainty);
                    continue;
                }
                node(new(from, "StaticTableContract", formal.Id, "TableOutputFormal", callee.UnitPath,
                    formal.Name + " - OUTPUT PARAMETER TABLE FOR - copia candidata", callee.SourceSha256, "TABLE", ev, warnings.ToList()));
                node(new(to, "StaticTableContract", actual.Id, "TableOutputActual", caller.UnitPath,
                    actual.Name + " - OUTPUT TABLE - copia candidata (" + shape.Fields.Count + " campos)", caller.SourceSha256, "TABLE", ev, warnings.ToList()));
                edge(from, to, "TableReturnCopyCandidate", call.Id + ":" + actual.Position, ev, warnings);
                foreach (var b in data.Graph.Bindings.Where(b => b.UnitResultId == callee.Id && b.Status == "TemporaryTable"
                    && (b.Role is "WriteRecord" or "CreateRecord" && string.Equals(b.Name, formal.Name, StringComparison.OrdinalIgnoreCase)
                        || b.Role == "WriteField" && b.Name?.Split('.') is { Length: 2 } name && name[0].Equals(formal.Name, StringComparison.OrdinalIgnoreCase)
                            && shape.Fields.Any(f => f.Name.Equals(name[1], StringComparison.OrdinalIgnoreCase)))))
                    edge(AccessNode(b.Id), from, "TableOutputBufferCandidate", b.Id + ":" + call.Id, ev.Append(b.SourceEvidenceId).Append(b.StatementEvidenceId), warnings);
            }
        }
    }
}
