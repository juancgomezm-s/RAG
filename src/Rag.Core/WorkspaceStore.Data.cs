namespace Rag.Core;

public sealed partial class Workspace
{
    internal static void ValidateDataDraft(AblDataDraft draft, InventoryEntry unit, AblStructureResult structure, string version = AblDataAnalyzer.Version)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Statements is not null && draft.Accesses is not null && draft.Diagnostics is not null && draft.RemainingTokens >= 0
            && draft.Statements.Count <= draft.Limits.MaxStatements
            && (long)draft.Accesses.Count + draft.Statements.Sum(s => (long)(s.CopySelection?.Fields.Count ?? 0)) <= draft.Limits.MaxAccesses
            && (!draft.Complete || draft.RemainingTokens == 0), "Accesos incompletos/fuera de presupuesto.");
        bool Valid(EvidenceLocation l) => l.ByteOffset >= 0 && l.ByteLength > 0 && l.ByteLength <= unit.Bytes && l.ByteOffset <= unit.Bytes - l.ByteLength;
        bool Contains(EvidenceLocation a, EvidenceLocation b) => b.ByteOffset >= a.ByteOffset && b.ByteLength <= a.ByteLength && b.ByteOffset - a.ByteOffset <= a.ByteLength - b.ByteLength;
        var routines = structure.Analysis.Routines.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var statements = draft.Statements.ToDictionary(s => s.Id, StringComparer.Ordinal);
        Wire.Require(version is not (AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion) || !draft.Complete || draft.TableInterface is not null,
            "Extracción completa sin interfaz de tabla versionada.");
        if (draft.TableInterface is { } syntax)
        {
            var identity = version == AblDataAnalyzer.TableIdentityVersion;
            Wire.Require(version is AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion && syntax.Formals is not null && syntax.Runs is not null
                && (long)syntax.Formals.Count + syntax.Runs.Sum(c => 1L + c.Arguments.Count) <= draft.Limits.MaxStatements,
                "Interfaz de tabla sin contrato o fuera de presupuesto.");
            Wire.Require(syntax.Formals.All(f => (identity || f.Passing is null) && (f.Passing is null || f.Passing.Length <= 512))
                && syntax.Runs.All(c => (identity ? c.Invocation is "LocalLiteralSyntax" or "Unconfirmed" : c.Invocation is null)
                    && c.Arguments.All(a => (identity || a.Passing is null) && (a.Passing is null || a.Passing.Length <= 512))), "Modalidad fuera del contrato versionado.");
            Wire.Require(syntax.Formals.Select(f => f.Position).SequenceEqual(Enumerable.Range(1, syntax.Formals.Count))
                && syntax.Formals.All(f => Valid(f.Location) && f.Kind is "Table" or "Scalar" && (!f.Supported
                    || f.Name is not null && AblDynamicAnalyzer.Simple(f.Name) && (f.Kind == "Table" ? f.TypeName is null && (f.Mode == "OUTPUT" && f.Passing is null
                        || identity && f.Mode == "INPUT-OUTPUT" && f.Passing is null or "BY-VALUE")
                        : f.Mode == "INPUT" && f.Passing is null && f.TypeName is not null && (AblSchemaAnalyzer.Types.Contains(f.TypeName) || identity && f.TypeName == "HANDLE")))), "Firma de tabla sin modo/posición/forma coherente.");
            foreach (var call in syntax.Runs)
                Wire.Require(Valid(call.Location) && call.Arguments.Select(a => a.Position).SequenceEqual(Enumerable.Range(1, call.Arguments.Count))
                    && call.Arguments.All(a => Valid(a.Location) && Contains(call.Location, a.Location) && a.Kind is "Table" or "Scalar"
                        && (!a.Supported || (a.Kind == "Table" ? a.Name is not null && AblDynamicAnalyzer.Simple(a.Name) && (a.Mode == "OUTPUT" && a.Passing is null
                            || identity && a.Mode == "INPUT-OUTPUT" && a.Passing == "BY-REFERENCE")
                            : a.Mode == "INPUT" && (a.Name is not null && AblDynamicAnalyzer.Simple(a.Name) || a.TypeName is "INTEGER" or "CHARACTER"))))
                    && (!call.Supported || (!identity || call.Invocation == "LocalLiteralSyntax") && call.Target is not null && Paths.SafeRelative(call.Target.Replace('\\', '/'))
                        && call.Arguments.Count > 0 && call.Arguments.All(a => a.Supported)), "RUN de tabla sin argumentos/rangos/forma coherentes.");
        }
        foreach (var a in draft.Statements.Where(s => s.CopyAssignmentOf is not null))
            Wire.Require(version is AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion && a.Operation == "Assign" && !a.FormUnknown
                && statements.TryGetValue(a.CopyAssignmentOf!, out var parent) && parent.Operation == "BufferCopy" && !parent.FormUnknown
                && parent.Location.ByteOffset + parent.Location.ByteLength <= a.Location.ByteOffset
                && a.ScopeId == parent.ScopeId, "Asignación de copia sin contrato, padre o rango coherente.");
        foreach (var s in draft.Statements)
            Wire.Require(s.Operation is "Find" or "For" or "Assign" or "Create" or "Delete" or "OpaqueData" or "AssignTarget" or "FindTarget" or "BufferCopy" && Valid(s.Location)
                && (s.ScopeId is null || s.ScopeId == AblStructureAnalyzer.MainScope || routines.Contains(s.ScopeId))
                && (s.Predicate is null || Valid(s.Predicate) && Contains(s.Location, s.Predicate)) && (s.Ordering is null || Valid(s.Ordering) && Contains(s.Location, s.Ordering))
                && s.Flags.Distinct(StringComparer.Ordinal).Count() == s.Flags.Count && s.Flags.All(AblDataAnalyzer.Flags.Contains)
                && (s.Operation != "OpaqueData" || s.FormUnknown), "Sentencia de datos sin forma/ámbito/rango coherente.");
        foreach (var s in draft.Statements.Where(s => s.CopySelection is not null))
        {
            var selection = s.CopySelection!;
            Wire.Require(version is AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.TableIdentityVersion && s.Operation == "BufferCopy" && !s.FormUnknown
                && selection.Mode is "EXCEPT" or "USING" && selection.Fields is { Count: > 0 and <= 256 }
                && selection.Fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == selection.Fields.Count
                && selection.Fields.All(f => AblDynamicAnalyzer.Simple(f.Name) && Valid(f.Location) && Contains(s.Location, f.Location)),
                "Selector BUFFER-COPY sin contrato, nombres o rangos validos.");
        }
        foreach (var a in draft.Accesses)
        {
            Wire.Require(statements.TryGetValue(a.StatementId, out var s) && Valid(a.Location) && Contains(s.Location, a.Location)
                && a.Role is "ReadRecord" or "CreateRecord" or "DeleteRecord" or "ReadField" or "ReadName" or "WriteField" or "WriteName" or "WriteRecord" or "Unknown", "Acceso sin sentencia/rango/rol válido.");
            Wire.Require(a.Role == "Unknown" ? a.Name is null : a.Name is not null && AblDataAnalyzer.Name(a.Name), "Nombre de acceso no nominal o valor arbitrario.");
            Wire.Require(!s.FormUnknown || a.Role == "Unknown" || (version is AblDataAnalyzer.Version or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferCopyVersion or AblDataAnalyzer.PreCopyVersion or AblDataAnalyzer.TargetOnlyVersion) && (s.Operation == "AssignTarget" && a.Role is "WriteName" or "WriteField" || s.Operation == "FindTarget" && a.Role == "ReadRecord"), "Forma desconocida promovida a acceso tipado.");
            Wire.Require(a.Role is not ("WriteField" or "WriteName") || s.Operation is "Assign" or "AssignTarget", "Escritura sin asignación.");
            Wire.Require(a.Role != "CreateRecord" || s.Operation == "Create", "Alta sin CREATE.");
            Wire.Require(a.Role != "DeleteRecord" || s.Operation == "Delete", "Baja sin DELETE.");
            Wire.Require(a.Role != "WriteRecord" || (version is AblDataAnalyzer.Version or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferCopyVersion) && s.Operation == "BufferCopy" && !s.FormUnknown, "Copia sin contrato nominal de registro.");
        }
        foreach (var s in draft.Statements.Where(s => s.Operation is "AssignTarget" or "FindTarget"))
            Wire.Require((version is AblDataAnalyzer.Version or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferCopyVersion or AblDataAnalyzer.PreCopyVersion or AblDataAnalyzer.TargetOnlyVersion) && s.FormUnknown && draft.Accesses.Count(a => a.StatementId == s.Id) == 1
                && draft.Accesses.Single(a => a.StatementId == s.Id).Role != "Unknown"
                && draft.Diagnostics.Any(d => d.Code == "DATA_EXPRESSION_UNKNOWN" && d.Location == s.Location), "Destino parcial sin versión, incertidumbre o único extremo nominal.");
        foreach (var s in draft.Statements.Where(s => s.Operation == "BufferCopy"))
        {
            var accesses = draft.Accesses.Where(a => a.StatementId == s.Id).ToList();
            Wire.Require((version is AblDataAnalyzer.Version or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferCopyVersion) && s.Predicate is null && s.Ordering is null
                && (s.FormUnknown ? accesses.Count == 1 && accesses[0].Role == "Unknown" && draft.Diagnostics.Any(d => d.Code == "DATA_BUFFER_COPY_UNSUPPORTED" && d.Location == s.Location)
                    : accesses.Count == 2 && accesses.Count(a => a.Role == "ReadRecord") == 1 && accesses.Count(a => a.Role == "WriteRecord") == 1), "BUFFER-COPY sin extremos o limite explicito.");
        }
        var items = DataItems(draft).ToList(); Wire.Require(items.Select(i => i.Id).Distinct().Count() == items.Count, "Elemento de datos duplicado.");
        Wire.Require(!draft.Complete || draft.Statements.All(s => draft.Accesses.Any(a => a.StatementId == s.Id)), "Sentencia completa sin acceso/ocurrencia desconocida.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Extracción de datos parcial sin causa.");
        foreach (var d in draft.Diagnostics) Wire.Require(d.Location is null || Valid(d.Location), "Diagnóstico de datos fuera de bytes.");
    }
}
public sealed partial class WorkspaceStore
{
    private static void ValidateDataState(WorkspaceState state)
    {
        foreach (var (id, result) in state.DataUnits)
        {
            Wire.Require(id == result.Id && state.Tasks.TryGetValue(result.TaskId, out _), "Datos sin identidad/productor."); var task = state.Tasks[result.TaskId];
            Wire.Require(state.StructureUnits.TryGetValue(result.StructureResultId, out var structure), "Datos sin estructura base.");
            var legacy = result.AdapterVersion == AblDataAnalyzer.LegacyVersion;
            var prior = result.AdapterVersion == AblDataAnalyzer.PriorVersion;
            var previous = result.AdapterVersion == AblDataAnalyzer.PreviousVersion;
            Wire.Require((legacy ? task.Kind == AblDataAnalyzer.LegacyExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.TableReturnVersion ? task.Kind == AblDataAnalyzer.TableReturnExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.CopyAssignVersion ? task.Kind == AblDataAnalyzer.CopyAssignExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.ExplicitTempBufferVersion ? task.Kind == AblDataAnalyzer.ExplicitTempBufferExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.BufferAliasVersion ? task.Kind == AblDataAnalyzer.BufferAliasExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.FieldCopyVersion ? task.Kind == AblDataAnalyzer.FieldCopyExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.BufferCopyVersion ? task.Kind == AblDataAnalyzer.RecordCopyExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.PreCopyVersion ? task.Kind == AblDataAnalyzer.PreCopyExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.TargetOnlyVersion ? task.Kind == AblDataAnalyzer.TargetOnlyExtractKind
                    : prior ? task.Kind == AblDataAnalyzer.PriorExtractKind
                    : previous ? task.Kind == AblDataAnalyzer.PreviousExtractKind
                    : result.AdapterVersion == AblDataAnalyzer.Version && task.Kind == AblDataAnalyzer.ExtractKind)
                && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId && task.Generation == result.Generation
                && task.UnitPath == result.UnitPath && result.Attempt >= 1 && result.Attempt <= task.Attempts
                && Workspace.DependencyIdentity(task, [structure.TaskId], legacy && structure.AdapterVersion == AblStructureAnalyzer.LegacyVersion, result.UnitPath)
                && (legacy || structure.AdapterVersion is AblStructureAnalyzer.Version or AblStructureAnalyzer.LikeFieldsVersion or AblStructureAnalyzer.FieldLikeVersion or AblStructureAnalyzer.PreviousV8Version or AblStructureAnalyzer.PreviousV7Version or AblStructureAnalyzer.PreviousV6Version or AblStructureAnalyzer.PreviousV5Version or AblStructureAnalyzer.PreviousV4Version or AblStructureAnalyzer.PreviousV3Version or AblStructureAnalyzer.PreviousVersion)
                && structure.SnapshotId == result.SnapshotId && structure.ProfileId == result.ProfileId
                && structure.Generation == result.Generation && structure.UnitPath == result.UnitPath && structure.SourceSha256 == result.SourceSha256 && structure.Analysis.Complete, "Datos mezclan procedencia/intento/estructura parcial.");
            var unit = state.Snapshots[result.SnapshotId].Entries.Single(e => e.Path == result.UnitPath); Workspace.ValidateDataDraft(result.Analysis, unit, structure, result.AdapterVersion);
            Wire.Require(result.Id == Wire.Id(task.Id, result.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), structure.Id, Wire.Encode(result.Analysis)), "Contenido de datos no conserva su identidad.");
            var items = Workspace.DataItems(result.Analysis).ToList(); Wire.Require(items.Count == result.EvidenceByItem.Count, "Evidencia de datos adicional/faltante.");
            foreach (var item in items)
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId) && state.Evidence.TryGetValue(evidenceId, out _), "Elemento de datos sin evidencia."); var evidence = state.Evidence[evidenceId];
                Wire.Require(evidence.Location == item.Location && evidence.UnitPath == result.UnitPath && evidence.Support == Support.Extraido
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == result.Attempt, "Evidencia de datos mezcla localizador/soporte/productor.");
            }
        }
        foreach (var (id, map) in state.DataMaps)
        {
            Wire.Require(id == map.Id && state.Tasks.TryGetValue(map.TaskId, out _), "Mapa de datos sin identidad/productor."); var task = state.Tasks[map.TaskId];
            Wire.Require(state.SchemaMaps.TryGetValue(map.SchemaMapId, out var schema) && state.ControlMaps.TryGetValue(map.ControlMapId, out _), "Mapa de datos sin esquema/control."); var control = state.ControlMaps[map.ControlMapId]; map.Limits.Validate();
            Wire.Require(map.UnitResultIds is not null && map.UnitResultIds.All(state.DataUnits.ContainsKey), "Mapa de datos referencia unidades inexistentes.");
            Wire.Require(state.StructureMaps.TryGetValue(schema.StructureMapId, out var structureMap), "Mapa de datos referencia estructura inexistente.");
            var expectedDependencies = map.UnitResultIds.Select(unitId => state.DataUnits[unitId].TaskId).Append(schema.TaskId).Append(control.TaskId).ToArray();
            var legacy = map.AdapterVersion == AblDataAnalyzer.LegacyVersion;
            var prior = map.AdapterVersion == AblDataAnalyzer.PriorVersion;
            var previous = map.AdapterVersion == AblDataAnalyzer.PreviousVersion;
            var expectedKey = legacy ? Wire.Id("schema-analysis", schema.TaskId) : Workspace.AnalysisDependencyKey(expectedDependencies);
            var legacyKey = legacy && structureMap.AdapterVersion == AblStructureAnalyzer.LegacyVersion
                && task.Key == Wire.Hash(Wire.Encode(schema.SchemaUnitPaths));
            var exactDependencies = task.DependsOn.Count == expectedDependencies.Length
                && task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(expectedDependencies.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            Wire.Require((legacy ? task.Kind == AblDataAnalyzer.LegacyMapKind
                    : map.AdapterVersion == AblDataAnalyzer.TableReturnVersion ? task.Kind == AblDataAnalyzer.TableReturnMapKind
                    : map.AdapterVersion == AblDataAnalyzer.CopyAssignVersion ? task.Kind == AblDataAnalyzer.CopyAssignMapKind
                    : map.AdapterVersion == AblDataAnalyzer.ExplicitTempBufferVersion ? task.Kind == AblDataAnalyzer.ExplicitTempBufferMapKind
                    : map.AdapterVersion == AblDataAnalyzer.BufferAliasVersion ? task.Kind == AblDataAnalyzer.BufferAliasMapKind
                    : map.AdapterVersion == AblDataAnalyzer.FieldCopyVersion ? task.Kind == AblDataAnalyzer.FieldCopyMapKind
                    : map.AdapterVersion == AblDataAnalyzer.BufferCopyVersion ? task.Kind == AblDataAnalyzer.RecordCopyMapKind
                    : map.AdapterVersion == AblDataAnalyzer.PreCopyVersion ? task.Kind == AblDataAnalyzer.PreCopyMapKind
                    : map.AdapterVersion == AblDataAnalyzer.TargetOnlyVersion ? task.Kind == AblDataAnalyzer.TargetOnlyMapKind
                    : prior ? task.Kind == AblDataAnalyzer.PriorMapKind
                    : previous ? task.Kind == AblDataAnalyzer.PreviousMapKind
                    : map.AdapterVersion == AblDataAnalyzer.Version && task.Kind == AblDataAnalyzer.MapKind)
                && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts
                && schema.SnapshotId == map.SnapshotId && schema.ProfileId == map.ProfileId && schema.Generation == map.Generation
                && control.SnapshotId == map.SnapshotId && control.ProfileId == map.ProfileId && control.Generation == map.Generation
                && (legacy ? control.AdapterVersion == AblControlAnalyzer.LegacyVersion
                    : control.AdapterVersion is AblControlAnalyzer.ObjectScopesVersion or AblControlAnalyzer.Version)
                && exactDependencies && (task.Key == expectedKey || legacyKey)
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count, "Mapa de datos mezcla procedencia/entradas.");
            var units = map.UnitResultIds.Select(unitId => state.DataUnits[unitId]).ToList();
            Wire.Require(units.All(u => u.Analysis.Complete && u.AdapterVersion == map.AdapterVersion && task.DependsOn.Contains(u.TaskId)
                    && u.SnapshotId == map.SnapshotId && u.ProfileId == map.ProfileId && u.Generation == map.Generation)
                && units.Select(u => u.StructureResultId).Order(StringComparer.Ordinal).SequenceEqual(structureMap.UnitResultIds.Order(StringComparer.Ordinal))
                && units.Select(u => u.UnitPath).Order(StringComparer.Ordinal).SequenceEqual(control.UnitResultIds.Select(unitId => state.Controls[unitId].UnitPath).Order(StringComparer.Ordinal)), "Mapa de datos incompleto o con unidades ajenas.");
            var expected = map.AdapterVersion is AblDataAnalyzer.Version or AblDataAnalyzer.TableReturnVersion or AblDataAnalyzer.CopyAssignVersion or AblDataAnalyzer.ExplicitTempBufferVersion or AblDataAnalyzer.BufferAliasVersion or AblDataAnalyzer.FieldCopyVersion or AblDataAnalyzer.BufferCopyVersion or AblDataAnalyzer.PreCopyVersion or AblDataAnalyzer.TargetOnlyVersion or AblDataAnalyzer.PriorVersion
                ? AblDataGraphBuilder.BuildV3(state, units, schema, control, map.Limits)
                : AblDataGraphBuilder.Build(state, units, schema, map.Limits);
            var normalized = map.Graph with { Bindings = map.Graph.Bindings.Select(b => b with { EvidenceId = "" }).ToList(), Dependencies = map.Graph.Dependencies.Select(d => d with { EvidenceId = "" }).ToList() };
            Wire.Require(Wire.Encode(expected) == Wire.Encode(normalized), "Relaciones, candidatos o dependencias de datos alterados.");
            Wire.Require(map.Id == Wire.Id(task.Id, map.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), schema.Id, control.Id, Wire.Encode(map.Graph)), "Mapa de datos no conserva identidad de contenido.");
            var bindings = map.Graph.Bindings.ToDictionary(b => b.Id, StringComparer.Ordinal);
            void Relation(string evidenceId, string sourceEvidenceId)
            {
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var e), "Relación de datos sin evidencia."); var source = state.Evidence[sourceEvidenceId];
                Wire.Require(e.Support == Support.Inferido && e.UnitPath == source.UnitPath && e.Location == source.Location && e.ProducerTaskId == task.Id && e.ProducerAttempt == map.Attempt, "Relación de datos mezcla rango/soporte/productor.");
            }
            foreach (var b in map.Graph.Bindings) Relation(b.EvidenceId, b.SourceEvidenceId);
            foreach (var d in map.Graph.Dependencies) Relation(d.EvidenceId, bindings[d.ToBindingId].SourceEvidenceId);
        }
    }
}

