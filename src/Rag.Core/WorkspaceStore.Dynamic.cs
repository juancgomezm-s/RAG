namespace Rag.Core;

public sealed partial class Workspace
{
    internal static void ValidateDynamicDraft(AblDynamicDraft draft, Snapshot snapshot, InventoryEntry unit, AblStructureResult structure,
        AblValueResult values, IReadOnlySet<string> names)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Expressions is not null && draft.Hints is not null && draft.Calls is not null && draft.Diagnostics is not null
            && draft.Expressions.Count <= draft.Limits.MaxExpressions && draft.Hints.Count <= draft.Limits.MaxHints && draft.Calls.Count <= draft.Limits.MaxCalls
            && draft.RemainingCalls >= 0 && (!draft.Complete || draft.RemainingCalls == 0), "Salida dinámica incompleta/fuera de presupuesto.");
        bool Valid(EvidenceLocation l) => l.ByteOffset >= 0 && l.ByteLength > 0 && l.ByteLength <= unit.Bytes && l.ByteOffset <= unit.Bytes - l.ByteLength;
        bool Contains(EvidenceLocation outer, EvidenceLocation inner) => inner.ByteOffset >= outer.ByteOffset && inner.ByteLength <= outer.ByteLength
            && inner.ByteOffset - outer.ByteOffset <= outer.ByteLength - inner.ByteLength;
        var declarations = structure.Analysis.Declarations.ToDictionary(d => d.Id, StringComparer.Ordinal); var routines = structure.Analysis.Routines.Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        var baseExpressions = values.Analysis.Expressions.ToDictionary(e => e.Id, StringComparer.Ordinal); var expressions = draft.Expressions.ToDictionary(e => e.Id, StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var expression in draft.Expressions)
        {
            Wire.Require(expression.Kind is "Opaque" or "Group" or "Literal" or "Name" or "Symbol" or "Constructed" && Valid(expression.Location)
                && (expression.ScopeId is null || expression.ScopeId == AblStructureAnalyzer.MainScope || routines.Contains(expression.ScopeId)), "Expresión dinámica con tipo/ámbito/rango inválido.");
            Wire.Require(expression.Children.All(id => seen.Contains(id) && Contains(expression.Location, expressions[id].Location))
                && expression.Children.Count == (expression.Kind == "Group" ? 1 : expression.Kind == "Constructed" ? 2 : 0), "Expresión dinámica sin hijos anteriores/forma coherente.");
            Wire.Require(expression.DeclarationId is null || expression.Kind == "Name" && declarations.TryGetValue(expression.DeclarationId, out var declaration)
                && declaration.DetailsComplete && declaration.Location.ByteOffset < expression.Location.ByteOffset && declaration.Name.Equals(expression.Symbol, StringComparison.OrdinalIgnoreCase)
                && (declaration.ScopeId == expression.ScopeId || declaration.ScopeId == AblStructureAnalyzer.MainScope) && structure.Analysis.LocalBindingSafe, "Origen de nombre sin declaración sustentada.");
            Wire.Require(expression.BaseExpressionId is null || baseExpressions.TryGetValue(expression.BaseExpressionId, out var baseExpression) && baseExpression.Location == expression.Location, "Expresión base de otro rango.");
            if (expression.Kind is "Name" or "Symbol") Wire.Require(expression.Symbol is not null && AblDynamicAnalyzer.Simple(expression.Symbol), "Identificador dinámico inválido.");
            if (expression.ReferenceKind is not null)
            {
                Wire.Require(expression.Symbol is not null && expression.Kind is "Literal" or "Symbol", "Referencia literal sin nombre/tipo.");
                var reference = AblDynamicAnalyzer.Reference(snapshot, names, expression.Symbol);
                Wire.Require(expression.Kind == "Symbol" ? expression.ReferenceKind == "Routine" : reference.Name == expression.Symbol && reference.Kind == expression.ReferenceKind, "Referencia no limitada a nombres de código inventariados/conocidos.");
            }
            else Wire.Require(expression.Kind == "Name" || expression.Symbol is null, "Valor literal almacenado fuera de referencias admitidas.");
            Wire.Require(seen.Add(expression.Id), "Expresión dinámica duplicada.");
        }
        foreach (var hint in draft.Hints)
        {
            Wire.Require(baseExpressions.TryGetValue(hint.ValueExpressionId, out var source) && source.Kind == "CharacterLiteral" && source.Location == hint.Location, "Indicio sin literal base exacto.");
            var reference = AblDynamicAnalyzer.Reference(snapshot, names, hint.ReferenceName);
            Wire.Require(reference.Name == hint.ReferenceName && reference.Kind == hint.ReferenceKind, "Indicio no limitado a referencia inventariada/conocida.");
        }
        foreach (var call in draft.Calls) Wire.Require(call.Kind is "RunValue" or "RunValueHandle" or "RunHandle" or "DynamicFunction" or "UnsupportedDynamicRun"
            && Valid(call.Location) && expressions.ContainsKey(call.TargetExpressionId) && Contains(call.Location, expressions[call.TargetExpressionId].Location)
            && (call.ReceiverExpressionId is null || expressions.ContainsKey(call.ReceiverExpressionId) && Contains(call.Location, expressions[call.ReceiverExpressionId].Location)), "Llamada dinámica sin expresiones/rangos propios.");
        if(draft.InstanceHandleFlow is { } flow)
        {
            Wire.Require(flow.Version==AblInstanceHandleFlowAnalyzer.Version && !flow.RuntimeVerified && flow.Steps is >=0 and <=257
                && flow.Facts is not null && flow.Diagnostics is not null && flow.Facts.Count<=64
                && (flow.ScanComplete || flow.Facts.Count==0 && flow.Diagnostics.Count>0),"Propagacion de handle sin frontera segura.");
            foreach(var diagnostic in flow.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location),"Diagnostico de handle fuera de bytes.");
            foreach(var fact in flow.Facts)
            {
                var use=draft.Calls.SingleOrDefault(c=>c.Id==fact.CallId);
                var creation=structure.Analysis.Calls.SingleOrDefault(c=>c.Id==fact.CreationCallId);
                Wire.Require(structure.Analysis.LocalBindingSafe && snapshot.Profile.Unknowns().Count==0 && use is {Kind:"RunHandle"}
                    && use.ReceiverExpressionId==fact.ReceiverExpressionId && expressions.TryGetValue(fact.ReceiverExpressionId,out var receiver)
                    && receiver.DeclarationId==fact.DeclarationId && declarations.TryGetValue(fact.DeclarationId,out var decl)
                    && decl.ScopeId==AblStructureAnalyzer.MainScope && decl.Location==fact.DeclarationLocation && decl.Kind==AblDeclarationKind.Variable
                    && decl.TypeName?.Equals("HANDLE",StringComparison.OrdinalIgnoreCase)==true && decl.DetailsComplete
                    && structure.Analysis.Declarations.Count(d=>d.Name.Equals(decl.Name,StringComparison.OrdinalIgnoreCase))==1
                    && creation is {Kind:AblCallKind.Run,ScopeId:AblStructureAnalyzer.MainScope}
                    && creation.Location==fact.CreationLocation && creation.Name==fact.ReferenceName
                    && AblDynamicAnalyzer.Reference(snapshot,names,fact.ReferenceName).Kind=="File"
                    && fact.InvocationPath is not null && fact.InvocationPath.Count<=8
                    && fact.Id==Wire.Id(flow.Version,use.Id,creation.Id,Wire.Encode(fact.InvocationPath)),"Origen de handle sin declaracion, creacion o receptor propios.");
                var scope=AblStructureAnalyzer.MainScope;var prior=fact.CreationLocation.ByteOffset;
                foreach(var hop in fact.InvocationPath)
                {
                    var call=structure.Analysis.Calls.SingleOrDefault(c=>c.Id==hop.CallId);
                    Wire.Require(call is {Kind:AblCallKind.Run,Binding:AblLocalBinding.UniqueLocalDefinition} && call.ScopeId==scope
                        && call.RoutineId==hop.RoutineId && call.Location==hop.Location && Valid(hop.Location)
                        && (scope!=AblStructureAnalyzer.MainScope || hop.Location.ByteOffset>prior),"Salto local sin recorrido sustentado.");
                    scope=hop.RoutineId;
                }
                Wire.Require(expressions[fact.ReceiverExpressionId].ScopeId==scope,"Receptor fuera del recorrido local.");
            }
        }
        var items = DynamicItems(draft).ToList(); Wire.Require(items.Select(i => i.Id).Distinct().Count() == items.Count, "Evidencia dinámica duplicada.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Dinámica parcial sin causa.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "Diagnóstico dinámico fuera de bytes.");
    }
}

public sealed partial class WorkspaceStore
{
    private static void ValidateDynamicState(WorkspaceState state)
    {
        foreach (var (id, result) in state.DynamicUnits)
        {
            Wire.Require(id == result.Id, "Identidad dinámica alterada."); Wire.Require(state.Tasks.TryGetValue(result.TaskId, out var task), "Dinámica sin productor.");
            Wire.Require(state.ModuleUnits.TryGetValue(result.ModuleResultId, out var module), "Dinámica sin módulo base."); Wire.Require(state.ModuleMaps.TryGetValue(result.ModuleMapId, out var map), "Dinámica sin mapa base.");
            var valueInput = state.Values[module.ValueResultId]; var callInput = state.CallContracts[valueInput.ContractResultId];
            var structure = state.StructureUnits[callInput.StructureResultId];
            var legacy=result.AdapterVersion==AblDynamicAnalyzer.LegacyVersion;
            Wire.Require(task.Kind == (legacy?AblDynamicAnalyzer.LegacyExtractKind:AblDynamicAnalyzer.ExtractKind) && task.SnapshotId == result.SnapshotId && task.ProfileId == result.ProfileId && task.Generation == result.Generation
                && task.UnitPath == result.UnitPath && result.Attempt >= 1 && result.Attempt <= task.Attempts && result.AdapterVersion is AblDynamicAnalyzer.Version or AblDynamicAnalyzer.LegacyVersion
                && (!legacy || result.Analysis.InstanceHandleFlow is null)
                && Workspace.DependencyIdentity(task, [module.TaskId, map.TaskId], structure.AdapterVersion == AblStructureAnalyzer.LegacyVersion, result.UnitPath)
                && map.UnitResultIds.Contains(module.Id) && map.SnapshotId == result.SnapshotId && map.ProfileId == result.ProfileId && map.Generation == result.Generation
                && module.UnitPath == result.UnitPath && module.SourceSha256 == result.SourceSha256 && module.Analysis.Complete, "Dinámica mezcla procedencia/intento/entradas parciales.");
            var snapshot = state.Snapshots[result.SnapshotId]; var unit = snapshot.Entries.Single(e => e.Path == result.UnitPath);
            Workspace.ValidateDynamicDraft(result.Analysis, snapshot, unit, structure, valueInput, Workspace.DynamicRoutineNames(state, map));
            Wire.Require(result.Id == Wire.Id(task.Id, result.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture), module.Id, map.Id, Wire.Encode(result.Analysis)), "Identidad de análisis dinámico no conserva su contenido.");
            var items = Workspace.DynamicItems(result.Analysis).ToList(); Wire.Require(items.Count == result.EvidenceByItem.Count, "Evidencia dinámica adicional/faltante.");
            foreach (var item in items)
            {
                Wire.Require(result.EvidenceByItem.TryGetValue(item.Id, out var evidenceId), "Elemento dinámico sin evidencia."); Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Evidencia dinámica inexistente.");
                Wire.Require(evidence.Location == item.Location && evidence.UnitPath == result.UnitPath && evidence.Support == Support.Extraido
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == result.Attempt, "Evidencia dinámica mezcla rango/soporte/productor.");
            }
        }
        foreach (var (id, map) in state.DynamicMaps)
        {
            Wire.Require(id == map.Id, "Identidad del mapa dinámico alterada."); Wire.Require(state.Tasks.TryGetValue(map.TaskId, out var task), "Mapa dinámico sin productor.");
            Wire.Require(state.ModuleMaps.TryGetValue(map.ModuleMapId, out var modules), "Mapa dinámico sin módulos base."); map.Limits.Validate();
            Wire.Require(map.UnitResultIds is not null && map.UnitResultIds.All(state.DynamicUnits.ContainsKey), "Mapa dinámico referencia unidades inexistentes.");
            Wire.Require(state.ValueMaps.ContainsKey(modules.ValueMapId), "Mapa de módulos sin valores base.");
            var valueMap = state.ValueMaps[modules.ValueMapId];
            Wire.Require(state.ContractMaps.ContainsKey(valueMap.ContractMapId), "Mapa de valores sin contratos base.");
            var contractMap = state.ContractMaps[valueMap.ContractMapId];
            var structureMap = state.StructureMaps[contractMap.StructureMapId];
            var expectedDependencies = map.UnitResultIds.Select(unitId => state.DynamicUnits[unitId].TaskId).Append(modules.TaskId).ToArray();
            Wire.Require(task.Kind == (map.AdapterVersion==AblDynamicAnalyzer.LegacyVersion?AblDynamicAnalyzer.LegacyMapKind:AblDynamicAnalyzer.MapKind) && task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation
                && map.Attempt >= 1 && map.Attempt <= task.Attempts && map.AdapterVersion is AblDynamicAnalyzer.Version or AblDynamicAnalyzer.LegacyVersion
                && Workspace.DependencyIdentity(task, expectedDependencies, structureMap.AdapterVersion == AblStructureAnalyzer.LegacyVersion, "inventario")
                && modules.SnapshotId == map.SnapshotId && modules.ProfileId == map.ProfileId && modules.Generation == map.Generation
                && map.UnitResultIds.Distinct().Count() == map.UnitResultIds.Count && task.DependsOn.Count == map.UnitResultIds.Count + 1, "Mapa dinámico mezcla procedencia o entradas.");
            var units = map.UnitResultIds.Select(unitId => state.DynamicUnits[unitId]).ToList();
            Wire.Require(units.All(u => u.AdapterVersion==map.AdapterVersion && u.Analysis.Complete && u.ModuleMapId == modules.Id && task.DependsOn.Contains(u.TaskId))
                && units.Select(u => u.ModuleResultId).Order(StringComparer.Ordinal).SequenceEqual(modules.UnitResultIds.Order(StringComparer.Ordinal)), "Mapa dinámico con entradas incompletas/ajenas.");
            var expected = AblDynamicGraph.Build(state, units, modules, map.Limits);
            var normalized = map.Graph with { Links = map.Graph.Links.Select(l => l.UnitResultId is null ? l : l with { EvidenceId = "" }).ToList(),
                Resolutions = map.Graph.Resolutions.Select(r => r with { EvidenceId = "", Candidates = r.Candidates.Select(c => c with { EvidenceId = "" }).ToList() }).ToList() };
            Wire.Require(Wire.Encode(expected) == Wire.Encode(normalized), "Orígenes, candidatos, elegibilidad, enlaces o parcialidad dinámicos alterados.");
            if (task.Attempts == map.Attempt && task.State is WorkState.Resuelta or WorkState.Parcial) Wire.Require(task.State == (map.Graph.Complete ? WorkState.Resuelta : WorkState.Parcial), "Estado oculta recorrido dinámico truncado.");
            void Relation(string evidenceId, EvidenceRecord anchor)
            {
                Wire.Require(state.Evidence.TryGetValue(evidenceId, out var evidence), "Relación dinámica sin evidencia.");
                Wire.Require(evidence.Support == Support.Inferido && evidence.UnitPath == anchor.UnitPath && evidence.Location == anchor.Location
                    && evidence.ProducerTaskId == task.Id && evidence.ProducerAttempt == map.Attempt, "Relación dinámica promueve soporte o mezcla procedencia.");
            }
            foreach (var link in map.Graph.Links.Where(l => l.UnitResultId is not null)) Relation(link.EvidenceId, state.Evidence[state.DynamicUnits[link.UnitResultId!].EvidenceByItem[link.AnchorExpressionId!]]);
            foreach (var resolution in map.Graph.Resolutions)
            { var anchor = state.Evidence[resolution.CallEvidenceId]; Relation(resolution.EvidenceId, anchor); foreach (var candidate in resolution.Candidates) Relation(candidate.EvidenceId, anchor); }
        }
    }
}
