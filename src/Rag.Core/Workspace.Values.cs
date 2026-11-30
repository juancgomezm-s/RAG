namespace Rag.Core;

public sealed partial class Workspace
{
    internal static string ValueDependencyKey(IEnumerable<string> producers) => Wire.Id(AblValueAnalyzer.Version, AnalysisDependencyKey(producers));
    internal static bool ValueDependencyIdentity(WorkItem task, IEnumerable<string> expected, string version, bool legacyStructure, string legacyKey)
    {
        if (version == AblValueAnalyzer.LegacyVersion) return DependencyIdentity(task, expected, legacyStructure, legacyKey);
        var producers = expected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        return version == AblValueAnalyzer.Version && task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(producers)
            && task.Key == ValueDependencyKey(producers);
    }
    public AblValuePlan PrepareValues(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var contracts = PrepareContracts(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            var lexical = contracts.Structure.Lexical;
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation,
                "Cambió la activación al preparar el modelo simbólico.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = contracts.UnitTaskIds.Select(id =>
            {
                var producer = state.Tasks[id];
                return Add(state, snapshot, AblValueAnalyzer.ExtractKind, ValueDependencyKey([id]), "Funciones y modelo simbólico acotado " + AblValueAnalyzer.Version,
                    producer.UnitPath, [id], 2, null).Id;
            }).ToList();
            var map = Add(state, snapshot, AblValueAnalyzer.MapKind, ValueDependencyKey(units.Append(contracts.MapTaskId)), "Dependencias simbólicas potenciales; sin ejecución ni evaluación.",
                null, units.Append(contracts.MapTaskId).ToList(), 1, null);
            return new AblValuePlan(contracts, units, map.Id);
        });
    }

    public AblValueRunReport RunValues(string sourceId, int maxTasks = 100, AblLimits? textLimits = null,
        AblStructureLimits? structureLimits = null, AblCallLimits? callLimits = null, AblValueLimits? limits = null,
        string owner = "values-local", int leaseSeconds = 300, CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); structureLimits ??= new(); callLimits ??= new(); limits ??= new();
        textLimits.Validate(); structureLimits.Validate(); callLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto de tareas/lease fuera de rango.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareValues(sourceId, expectedSnapshotId, expectedGeneration); RecoverExpired();
        var cp = plan.Contracts; var sp = cp.Structure; var lp = sp.Lexical;
        var ids = lp.UnitTaskIds.Append(lp.GraphTaskId).Concat(sp.UnitTaskIds).Append(sp.MapTaskId).Concat(cp.UnitTaskIds)
            .Append(cp.MapTaskId).Concat(plan.UnitTaskIds).Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>(); var processed = 0;
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(x => ids.Contains(x.Task.Id) && x.EffectiveState == WorkState.Pendiente);
            if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            var snapshot = GetSnapshot(claim.SnapshotId);
            switch (claim.Kind)
            {
                case AblAnalyzer.ExtractKind:
                    results.Add(CompleteAblUnit(claim.Id, claim.ClaimToken!, new AblAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), textLimits, cancellation)).Id); break;
                case AblAnalyzer.GraphKind:
                    if (CompleteAblGraph(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } graph) results.Add(graph.Id); break;
                case AblStructureAnalyzer.ExtractKind:
                    results.Add(CompleteStructureUnit(claim.Id, claim.ClaimToken!, new AblStructureAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), textLimits, structureLimits, cancellation)).Id); break;
                case AblStructureAnalyzer.MapKind:
                    if (CompleteStructureMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } sm) results.Add(sm.Id); break;
                case AblCallAnalyzer.ExtractKind:
                    var structure = _store.Read(state => state.StructureUnits.Values.Single(x => claim.DependsOn.Contains(x.TaskId) && CurrentStructure(state, x) && x.Analysis.Complete));
                    results.Add(CompleteContracts(claim.Id, claim.ClaimToken!, new AblCallAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), structure, textLimits, callLimits, cancellation)).Id); break;
                case AblCallAnalyzer.MapKind:
                    if (CompleteContractMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } cm) results.Add(cm.Id); break;
                case AblValueAnalyzer.ExtractKind:
                    var input = _store.Read(state =>
                    {
                        var c = state.CallContracts.Values.Single(x => claim.DependsOn.Contains(x.TaskId) && CurrentContract(state, x) && x.Analysis.Complete);
                        return (Contract: c, Structure: state.StructureUnits[c.StructureResultId]);
                    });
                    results.Add(CompleteValues(claim.Id, claim.ClaimToken!, new AblValueAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), input.Structure, input.Contract, textLimits, limits, cancellation)).Id); break;
                case AblValueAnalyzer.MapKind:
                    if (CompleteValueMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks(); var remaining = tasks.Count(x => plan.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var mapState = tasks.Single(x => x.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, remaining, mapState, cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta", results,
            "Grafo simbólico y contratos nominales de funciones; sin valores calculados, ejecución, reaching definitions o aceptación empresarial.");
    }

    internal static IEnumerable<(string Id, EvidenceLocation Location, Support Support, string Claim)> ValueItems(AblValueDraft draft)
    {
        foreach (var e in draft.Expressions) yield return (e.Id, e.Location, Support.Extraido, "Expresión simbólica " + e.Kind + "; sin valor literal/evaluación.");
        foreach (var s in draft.Steps) yield return (s.Id, s.Location, Support.Extraido, "Paso textual " + s.Kind + "; orden/efecto ejecutado desconocido.");
        var expressions = draft.Expressions.ToDictionary(e => e.Id, StringComparer.Ordinal);
        foreach (var c in draft.Checks) yield return (c.Id, expressions[c.ExpressionId].Location, Support.Inferido, "Contrato nominal de función " + c.Status + "; subconjunto, no AVM completo.");
        var locations = draft.Expressions.Select(e => (e.Id, e.Location)).Concat(draft.Steps.Select(s => (s.Id, s.Location))).ToDictionary(x => x.Id, x => x.Location, StringComparer.Ordinal);
        foreach (var l in draft.Links) yield return (l.Id, locations[l.EvidenceItemId], Support.Inferido, "Dependencia simbólica " + l.Kind + "; candidata, no ejecución.");
    }

    public AblValueResult CompleteValues(string id, string token, AblValueDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblValueAnalyzer.ExtractKind);
        var contract = state.CallContracts.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentContract(state, x) && x.Analysis.Complete);
        var structure = state.StructureUnits[contract.StructureResultId]; var snapshot = state.Snapshots[task.SnapshotId];
        var unit = snapshot.Entries.Single(x => x.Path == task.UnitPath); ValidateValueDraft(draft, structure, contract, unit);
        var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in ValueItems(draft)) evidence.Add(item.Id, AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location, item.Support,
            item.Claim, task.Id, AblValueAnalyzer.Version).Id);
        for (var i = 0; i < draft.Diagnostics.Count; i++)
            if (draft.Diagnostics[i].Location is { ByteLength: > 0 } location) evidence.Add("diagnostic:" + i,
                AddEvidenceInState(state, task.SnapshotId, unit.Path, location, Support.Extraido, draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, task.Id, AblValueAnalyzer.Version).Id);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), contract.Id, Wire.Encode(draft));
        var result = new AblValueResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblValueAnalyzer.Version, contract.Id, Now, draft, evidence); state.Values.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i,
            draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial,
            $"{AblValueAnalyzer.Version}: {draft.Expressions.Count} expresiones; {draft.Checks.Count} contratos; {draft.Steps.Count} pasos; {draft.Links.Count} enlaces potenciales. {resultId}", evidence.Values.ToList());
        return result;
    });
    private static bool CurrentValue(WorkspaceState state, AblValueResult result) => result.AdapterVersion == AblValueAnalyzer.Version && CurrentAbl(state, result.TaskId, result.Attempt)
        && state.CallContracts.TryGetValue(result.ContractResultId, out var input) && CurrentContract(state, input);
    public List<AblResultView<AblValueResult>> ValueUnits(bool all = false) => _store.Read(state => state.Values.Values.OrderBy(x => x.UnitPath, StringComparer.Ordinal)
        .ThenBy(x => x.CreatedUtc).Select(x => new AblResultView<AblValueResult>(x, CurrentValue(state, x))).Where(x => all || x.Current).ToList());
    public List<AblResultView<AblValueMap>> ValueMaps(bool all = false) => _store.Read(state => state.ValueMaps.Values.OrderBy(x => x.CreatedUtc)
        .Select(x => new AblResultView<AblValueMap>(x, x.AdapterVersion == AblValueAnalyzer.Version && CurrentAbl(state, x.TaskId, x.Attempt) && x.UnitResultIds.All(id => CurrentValue(state, state.Values[id]))))
        .Where(x => all || x.Current).ToList());

    public AblValueMap? CompleteValueMap(string id, string token, AblLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblValueAnalyzer.MapKind);
            var units = state.Values.Values.Where(x => task.DependsOn.Contains(x.TaskId) && CurrentValue(state, x) && x.Analysis.Complete).OrderBy(x => x.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan salidas simbólicas completas.");
            var map = state.ContractMaps.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentAbl(state, x.TaskId, x.Attempt));
            return (Units: units, Map: map, Structures: units.ToDictionary(x => x.Id, x => state.StructureUnits[state.CallContracts[x.ContractResultId].StructureResultId]));
        });
        var count = input.Units.Sum(x => 1L + x.Analysis.Expressions.Count + input.Structures[x.Id].Analysis.Declarations.Count + input.Structures[x.Id].Analysis.Routines.Count);
        if (count > limits.MaxGraphNodes || input.Units.Sum(x => (long)x.Analysis.Links.Count) > limits.MaxGraphEdges)
        { Finish(id, token, WorkState.Parcial, "Presupuesto del mapa simbólico agotado; resultados por unidad conservados."); return null; }
        var nodes = new List<AblValueGraphNode>(); var links = new List<AblValueGraphLink>();
        try
        {
            foreach (var unit in input.Units)
            {
                cancellation.ThrowIfCancellationRequested(); var structure = input.Structures[unit.Id];
                string Node(string local) => Wire.Id(unit.Id, local);
                nodes.Add(new(Node(AblStructureAnalyzer.MainScope), AblStructureAnalyzer.MainScope, unit.Id, "Main", unit.UnitPath, null, null));
                foreach (var d in structure.Analysis.Declarations) nodes.Add(new(Node(d.Id), d.Id, unit.Id, d.Kind.ToString(), d.Name, d.DetailsComplete ? d.TypeName : null, structure.EvidenceByItem[d.Id]));
                foreach (var r in structure.Analysis.Routines) nodes.Add(new(Node(r.Id), r.Id, unit.Id, r.Kind.ToString(), r.Name, r.ReturnType, structure.EvidenceByItem[r.Id]));
                foreach (var e in unit.Analysis.Expressions) nodes.Add(new(Node(e.Id), e.Id, unit.Id, e.Kind, e.Symbol, e.TypeName, unit.EvidenceByItem[e.Id]));
                foreach (var l in unit.Analysis.Links)
                {
                    cancellation.ThrowIfCancellationRequested();
                    links.Add(new(Wire.Id(unit.Id, l.Id), Node(l.From), Node(l.To), l.Kind, unit.Id, unit.EvidenceByItem[l.Id], l.PriorEvidenceId, l.ContractStatus, l.ContextDependent));
                }
            }
            var graph = nodes.ToDictionary(n => n.Id, n => new WorkItem { Id = n.Id }, StringComparer.Ordinal);
            foreach (var link in links) graph[link.From].DependsOn.Add(link.To);
            var cycles = DependencyGraph.Cycles(graph); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblValueAnalyzer.MapKind);
                Wire.Require(input.Units.All(x => CurrentValue(state, x)) && CurrentAbl(state, input.Map.TaskId, input.Map.Attempt), "Entradas simbólicas cambiaron durante el mapa.");
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(nodes), Wire.Encode(links));
                var result = new AblValueMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblValueAnalyzer.Version,
                    Now, input.Map.Id, input.Units.Select(x => x.Id).ToList(), nodes, links, cycles, limits); state.ValueMaps.Add(result.Id, result);
                for (var i = 0; i < cycles.Count; i++) Add(state, state.Snapshots[task.SnapshotId], "abl.ciclo.v1", result.Id + ":" + i,
                    "Ciclo de dependencias potenciales de símbolos; no recursión ejecutada.", null, [task.Id], 10, "Grafo abstracto con ámbitos fusionados; requiere análisis de contexto/flujo.");
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa simbólico {resultId}: {nodes.Count} nodos, {links.Count} enlaces, {cycles.Count} ciclos potenciales.",
                    links.Select(x => x.EvidenceId).Distinct(StringComparer.Ordinal).ToList()); return result;
            });
        }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa simbólico cancelado; sin publicación completa."); return null; }
    }

    public AblValueTrace TraceValues(string mapId, string nodeId, int maxDepth = 20, int maxLinks = 200) => _store.Read<AblValueTrace>(state =>
    {
        Wire.Require(maxDepth is >= 0 and <= 256 && maxLinks is >= 1 and <= 10000, "Presupuesto de traza fuera de rango.");
        Wire.Require(state.ValueMaps.TryGetValue(mapId, out var map) && map.AdapterVersion == AblValueAnalyzer.Version && CurrentAbl(state, map.TaskId, map.Attempt)
            && map.UnitResultIds.All(id => CurrentValue(state, state.Values[id])), "Mapa simbólico desconocido u obsoleto para trazar.");
        var nodes = map.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal); Wire.Require(nodes.ContainsKey(nodeId), "Nodo no pertenece al mapa.");
        var incoming = map.Links.GroupBy(l => l.To).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Id, StringComparer.Ordinal).ToList());
        var seen = new HashSet<string>(StringComparer.Ordinal) { nodeId }; var edges = new Dictionary<string, AblValueGraphLink>(StringComparer.Ordinal);
        var queue = new Queue<(string Id, int Depth)>(); queue.Enqueue((nodeId, 0)); var reasons = new HashSet<string>(StringComparer.Ordinal);
        while (queue.TryDequeue(out var next))
        {
            var candidates = incoming.GetValueOrDefault(next.Id) ?? [];
            if (next.Depth >= maxDepth && candidates.Count > 0) { reasons.Add("profundidad agotada"); continue; }
            foreach (var edge in candidates)
            {
                if (edges.ContainsKey(edge.Id)) continue;
                if (edges.Count >= maxLinks) { reasons.Add("enlaces agotados"); break; }
                edges.Add(edge.Id, edge); if (seen.Add(edge.From)) queue.Enqueue((edge.From, next.Depth + 1));
            }
        }
        var cycleNodes = map.Cycles.SelectMany(x => x).Where(seen.Contains).Distinct().Order(StringComparer.Ordinal).ToList();
        return new(map.Id, nodeId, seen.Order(StringComparer.Ordinal).Select(id => nodes[id]).ToList(), edges.Values.OrderBy(e => e.Id, StringComparer.Ordinal).ToList(), reasons.Count > 0,
            reasons.Order(StringComparer.Ordinal).ToList(), cycleNodes, "Traza inversa del grafo potencial conocido; no valores, reaching definitions, ejecución o completitud empresarial.");
    });

    internal static void ValidateValueDraft(AblValueDraft draft, AblStructureResult source, AblCallResult contracts, InventoryEntry unit)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Signatures is not null && draft.Expressions is not null && draft.Checks is not null && draft.Steps is not null && draft.Links is not null
            && draft.Diagnostics is not null, "Modelo simbólico con colecciones nulas.");
        Wire.Require(draft.Expressions.Count <= draft.Limits.MaxNodes && draft.Steps.Count <= draft.Limits.MaxNodes && draft.Checks.Count <= draft.Limits.MaxChecks
            && draft.Links.Count <= draft.Limits.MaxLinks, "Modelo simbólico fuera de presupuesto.");
        var declarations = source.Analysis.Declarations.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var routines = source.Analysis.Routines.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var expressions = draft.Expressions.ToDictionary(x => x.Id, StringComparer.Ordinal); var steps = draft.Steps.ToDictionary(x => x.Id, StringComparer.Ordinal);
        bool Valid(EvidenceLocation l) => l.ByteOffset >= 0 && l.ByteLength > 0 && l.ByteLength <= unit.Bytes && l.ByteOffset <= unit.Bytes - l.ByteLength;
        bool Scope(string? scope) => scope is null || scope == AblStructureAnalyzer.MainScope || routines.ContainsKey(scope);
        var parameters = source.Analysis.Declarations.Where(d => d.Kind == AblDeclarationKind.Parameter && d.ScopeId is not null)
            .GroupBy(d => d.ScopeId!).ToDictionary(g => g.Key, g => g.OrderBy(d => d.Location.ByteOffset).Select(d => d.Id).ToList());
        Wire.Require(draft.Signatures.Select(s => s.RoutineId).Distinct().Count() == draft.Signatures.Count, "Firmas de función duplicadas.");
        foreach (var signature in draft.Signatures)
        {
            Wire.Require(routines.TryGetValue(signature.RoutineId, out var routine) && routine is { Kind: AblRoutineKind.Function, IsDefinition: true, Closed: true }
                && routine.ReturnType == signature.ReturnType && signature.ParameterIds.SequenceEqual(parameters.GetValueOrDefault(routine.Id) ?? []), "Firma de función sin definición/orden válido.");
            Wire.Require(signature.ForwardIds.Distinct().Count() == signature.ForwardIds.Count && signature.ForwardIds.All(id => routines.TryGetValue(id, out var f)
                && f.Kind == AblRoutineKind.FunctionForward && f.Name.Equals(routine.Name, StringComparison.OrdinalIgnoreCase)), "Prototipos de otra función.");
            Wire.Require(!signature.Supported || source.Analysis.LocalBindingSafe && signature.PrototypesAgree && signature.ReturnType is not null
                && signature.ParameterIds.All(id => declarations[id].DetailsComplete && declarations[id].TypeName is not null)
                && source.Analysis.Routines.Count(r => r.Kind == AblRoutineKind.Function && r.IsDefinition && r.Name.Equals(routine.Name, StringComparison.OrdinalIgnoreCase)) == 1,
                "Firma de función no inequívoca.");
        }
        var signatures = draft.Signatures.ToDictionary(s => s.RoutineId, StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var expression in draft.Expressions)
        {
            Wire.Require(Valid(expression.Location) && Scope(expression.ScopeId) && seen.Add(expression.Id) && expression.Children.All(seen.Contains)
                && !expression.Children.Contains(expression.Id), "Expresión con rango/ámbito/ciclo de hijos inválido.");
            Wire.Require(expression.Kind is "CharacterLiteral" or "LogicalLiteral" or "Name" or "Unknown" or "Group" or "Unary" or "Binary" or "Function", "Tipo de expresión no soportado.");
            if (expression.Kind is "CharacterLiteral" or "LogicalLiteral") Wire.Require(expression.Symbol is null && expression.Children.Count == 0 && expression.DeclarationId is null
                && expression.Writable == false && expression.TypeName == (expression.Kind == "CharacterLiteral" ? "CHARACTER" : "LOGICAL"), "Literal simbólico inválido/valor almacenado.");
            if (expression.Kind == "Unknown") Wire.Require(expression.Symbol is null && expression.TypeName is null && expression.DeclarationId is null, "Expresión desconocida con dato inventado.");
            if (expression.Kind == "Name") Wire.Require(expression.DeclarationId is not null && declarations.TryGetValue(expression.DeclarationId, out var d)
                && d.DetailsComplete && d.Name == expression.Symbol && d.TypeName == expression.TypeName && d.Location.ByteOffset < expression.Location.ByteOffset
                && (d.ScopeId == expression.ScopeId || d.ScopeId == AblStructureAnalyzer.MainScope) && source.Analysis.LocalBindingSafe, "Referencia de nombre/tipo sin declaración visible.");
            else Wire.Require(expression.DeclarationId is null, "Declaración asociada a expresión no nominal.");
            if (expression.Kind is "Unary" or "Binary") Wire.Require(expression.TypeName is null && expression.Children.Count == (expression.Kind == "Unary" ? 1 : 2)
                && new[] { "+", "-", "*", "/", "=", "<>", "AND", "OR", "NOT" }.Contains(expression.Symbol), "Operador evaluado o forma desconocida.");
            if (expression.Kind == "Group") Wire.Require(expression.Children.Count == 1 && expression.TypeName == expressions[expression.Children[0]].TypeName, "Grupo con tipo no sustentado.");
        }
        Wire.Require(draft.Checks.Select(c => c.ExpressionId).Distinct().Count() == draft.Checks.Count, "Contrato de función duplicado.");
        foreach (var check in draft.Checks)
        {
            Wire.Require(expressions.TryGetValue(check.ExpressionId, out var expression) && expression.Kind == "Function" && check.Id == Wire.Id("function-check", expression.Id), "Contrato sin expresión de función.");
            var signature = check.RoutineId is null ? null : signatures.GetValueOrDefault(check.RoutineId);
            Wire.Require(check.RoutineId is null || signature is not null && routines[check.RoutineId].Name.Equals(expression.Symbol, StringComparison.OrdinalIgnoreCase), "Contrato de otra función.");
            var available = signature is not null && (routines[signature.RoutineId].Header.ByteOffset < expression.Location.ByteOffset
                || signature.ForwardIds.Any(id => routines[id].Header.ByteOffset < expression.Location.ByteOffset));
            Wire.Require(check.AvailableBeforeCall == available && check.Arguments.Count == expression.Children.Count, "Disponibilidad/argumentos de función inconsistentes.");
            var supported = signature is { Supported: true } && available && expression.ScopeId is not null && expression.Children.All(id => expressions[id].Kind != "Unknown");
            var count = supported ? check.Arguments.Count == signature!.ParameterIds.Count ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
            Wire.Require(check.Count == count, "Cantidad de función no demostrada.");
            foreach (var (a, i) in check.Arguments.Select((a, i) => (a, i)))
            {
                var formal = signature is not null && i < signature.ParameterIds.Count ? declarations[signature.ParameterIds[i]] : null; var actual = expressions[a.ExpressionId];
                Wire.Require(a.Position == i + 1 && expression.Children[i] == a.ExpressionId && a.ParameterId == formal?.Id
                    && a.Mode is "INPUT" or "OUTPUT" or "INPUT-OUTPUT" or "UNKNOWN", "Correspondencia de función alterada.");
                var mode = supported && formal is not null ? string.Equals(a.Mode, formal.Direction, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                var type = supported && formal is not null && actual.TypeName is not null && formal.TypeName is not null ? actual.TypeName.Equals(formal.TypeName, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                var writable = formal?.Direction?.Equals("INPUT", StringComparison.OrdinalIgnoreCase) == true ? AblComparison.NotRequired : actual.Writable is null ? AblComparison.Unknown : actual.Writable.Value ? AblComparison.Same : AblComparison.Different;
                Wire.Require(a.ModeProof == mode && a.TypeProof == type && a.WritableProof == writable, "Pruebas de extremos de función alteradas.");
            }
            var expected = AblCallAnalyzer.Status(supported, count, check.Arguments.Select(a => new AblArgumentMatch(a.Position, a.ExpressionId, a.ParameterId, a.ModeProof, a.TypeProof, a.WritableProof)).ToList());
            Wire.Require(check.Status == (draft.Complete ? expected : expected == AblCallStatus.MatchedSubset ? AblCallStatus.Pending : expected), "Estado de contrato de función no concilia.");
            Wire.Require(expression.TypeName is null || signature is not null && expression.TypeName == signature.ReturnType
                && (check.Status == AblCallStatus.MatchedSubset || !draft.Complete), "Tipo de retorno de llamada no sustentado.");
        }
        foreach (var step in draft.Steps) Wire.Require(Scope(step.ScopeId) && Valid(step.Location) && expressions.ContainsKey(step.ExpressionId)
            && (step.DeclarationId is null || declarations.ContainsKey(step.DeclarationId)), "Paso sin ámbito/expresión/extremo.");
        var localIds = expressions.Keys.Concat(declarations.Keys).Concat(routines.Keys).Append(AblStructureAnalyzer.MainScope).ToHashSet(StringComparer.Ordinal);
        var items = expressions.Keys.Concat(steps.Keys).ToHashSet(StringComparer.Ordinal); var prior = source.EvidenceByItem.Values.Concat(contracts.EvidenceByItem.Values).ToHashSet(StringComparer.Ordinal);
        Wire.Require(draft.Links.Select(l => l.Id).Distinct().Count() == draft.Links.Count, "Dependencia simbólica duplicada.");
        foreach (var link in draft.Links) Wire.Require(new[] { "ExpressionOperand", "DeclarationReference", "AssignmentCandidate", "ReturnCandidate", "RunArgumentCandidate", "FunctionArgumentCandidate", "FunctionReturnCandidate" }.Contains(link.Kind)
            && localIds.Contains(link.From) && localIds.Contains(link.To) && items.Contains(link.EvidenceItemId)
            && (link.PriorEvidenceId is null || prior.Contains(link.PriorEvidenceId)) && (draft.Complete || link.ContractStatus != AblCallStatus.MatchedSubset), "Enlace simbólico sin extremos/evidencia vigentes.");
        Wire.Require(ValueItems(draft).Select(i => i.Id).Distinct().Count() == ValueItems(draft).Count(), "IDs simbólicos duplicados.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Parcialidad simbólica sin diagnóstico.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "Diagnóstico simbólico fuera de bytes.");
    }
}
