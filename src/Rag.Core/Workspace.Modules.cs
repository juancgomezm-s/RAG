namespace Rag.Core;

public sealed partial class Workspace
{
    public AblModulePlan PrepareModules(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var values = PrepareValues(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            var lexical = values.Contracts.Structure.Lexical;
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation, "Cambió la activación al preparar módulos.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = values.UnitTaskIds.Select(id => Add(state, snapshot, AblModuleAnalyzer.ExtractKind, AnalysisDependencyKey([id]),
                "Firma de entrada y llamadas entre módulos " + AblModuleAnalyzer.Version, state.Tasks[id].UnitPath, [id], 2, null).Id).ToList();
            var map = Add(state, snapshot, AblModuleAnalyzer.MapKind, AnalysisDependencyKey(units.Append(values.MapTaskId)), "Contratos y puentes potenciales entre módulos; sin flujo ejecutado.", null,
                units.Append(values.MapTaskId).ToList(), 1, null); return new AblModulePlan(values, units, map.Id);
        });
    }
    public AblModuleRunReport RunModules(string sourceId, int maxTasks = 100, AblLimits? textLimits = null, AblStructureLimits? structureLimits = null,
        AblCallLimits? callLimits = null, AblValueLimits? valueLimits = null, AblModuleLimits? limits = null, string owner = "modules-local",
        int leaseSeconds = 300, CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); structureLimits ??= new(); callLimits ??= new(); valueLimits ??= new(); limits ??= new();
        textLimits.Validate(); structureLimits.Validate(); callLimits.Validate(); valueLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto/lease de módulos inválido.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareModules(sourceId, expectedSnapshotId, expectedGeneration);
        var upstream = RunValues(sourceId, maxTasks, textLimits, structureLimits, callLimits, valueLimits, owner, leaseSeconds, cancellation, expectedSnapshotId, expectedGeneration);
        Wire.Require(upstream.Plan.Contracts.Structure.Lexical.SnapshotId == plan.Values.Contracts.Structure.Lexical.SnapshotId
            && upstream.Plan.Contracts.Structure.Lexical.Generation == plan.Values.Contracts.Structure.Lexical.Generation, "Cambió la activación durante las dependencias de módulos.");
        var processed = upstream.Processed; var results = upstream.Results.ToList(); var ids = plan.UnitTaskIds.Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            if (claim.Kind == AblModuleAnalyzer.ExtractKind)
            {
                var input = _store.Read(state =>
                {
                    var value = state.Values.Values.Single(v => claim.DependsOn.Contains(v.TaskId) && CurrentValue(state, v) && v.Analysis.Complete);
                    var contract = state.CallContracts[value.ContractResultId]; return (Value: value, Contract: contract, Structure: state.StructureUnits[contract.StructureResultId]);
                });
                var snapshot = GetSnapshot(claim.SnapshotId);
                results.Add(CompleteModule(claim.Id, claim.ClaimToken!, new AblModuleAnalyzer().Analyze(snapshot, snapshot.Entries.Single(e => e.Path == claim.UnitPath),
                    input.Structure, input.Contract, input.Value, textLimits, limits, cancellation)).Id);
            }
            else if (CompleteModuleMap(claim.Id, claim.ClaimToken!, limits, cancellation) is { } map) results.Add(map.Id);
            processed++;
        }
        var tasks = Tasks(); var mapState = tasks.Single(t => t.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, tasks.Count(t => plan.UnitTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta), mapState,
            cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta", results,
            "Contratos nominales de entradas candidatas y grafo potencial entre módulos; sin valores, reaching definitions, contexto de invocación o aceptación F0/F1/F2.");
    }
    internal static IEnumerable<(string Id, EvidenceLocation Location)> ModuleItems(AblModuleDraft draft, AblStructureResult structure, AblCallResult contract)
    {
        var declarations = structure.Analysis.Declarations.ToDictionary(d => d.Id, StringComparer.Ordinal);
        var calls = structure.Analysis.Calls.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var checks = contract.Analysis.Checks.ToDictionary(c => c.Id, StringComparer.Ordinal);
        if (draft.EntryLocation is { } entry) yield return ("entry", entry);
        foreach (var id in draft.ParameterIds) yield return (id, declarations[id].Location);
        foreach (var id in draft.CallCheckIds) yield return (id, calls[checks[id].CallId].Location);
    }
    public AblModuleResult CompleteModule(string id, string token, AblModuleDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblModuleAnalyzer.ExtractKind);
        var value = state.Values.Values.Single(v => task.DependsOn.Contains(v.TaskId) && CurrentValue(state, v) && v.Analysis.Complete);
        var contract = state.CallContracts[value.ContractResultId]; var structure = state.StructureUnits[contract.StructureResultId];
        var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(e => e.Path == task.UnitPath); ValidateModuleDraft(draft, structure, contract, unit);
        var evidence = ModuleItems(draft, structure, contract).ToDictionary(item => item.Id, item => AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location,
            Support.Extraido, "Entrada o llamada textual del módulo; no ejecución o flujo confirmado.", task.Id, AblModuleAnalyzer.Version).Id, StringComparer.Ordinal);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), value.Id, Wire.Encode(draft));
        var result = new AblModuleResult(resultId, task.Id, task.Attempts, snapshot.Id, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblModuleAnalyzer.Version, value.Id, Now, draft, evidence); state.ModuleUnits.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i,
            draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial, $"{AblModuleAnalyzer.Version}: {draft.ParameterIds.Count} parámetros y {draft.CallCheckIds.Count} llamadas; {resultId}.", evidence.Values.ToList()); return result;
    });
    private static bool CurrentModule(WorkspaceState state, AblModuleResult result) => CurrentAbl(state, result.TaskId, result.Attempt)
        && state.Values.TryGetValue(result.ValueResultId, out var value) && CurrentValue(state, value);
    private static bool CurrentModuleMap(WorkspaceState state, AblModuleMap map) => CurrentAbl(state, map.TaskId, map.Attempt)
        && map.UnitResultIds.All(id => CurrentModule(state, state.ModuleUnits[id])) && state.ValueMaps.TryGetValue(map.ValueMapId, out var value)
        && value.AdapterVersion == AblValueAnalyzer.Version && CurrentAbl(state, value.TaskId, value.Attempt) && value.UnitResultIds.All(id => CurrentValue(state, state.Values[id]));
    public List<AblResultView<AblModuleResult>> ModuleUnits(bool all = false) => _store.Read(state => state.ModuleUnits.Values.OrderBy(r => r.UnitPath, StringComparer.Ordinal).ThenBy(r => r.CreatedUtc)
        .Select(r => new AblResultView<AblModuleResult>(r, CurrentModule(state, r))).Where(r => all || r.Current).ToList());
    public List<AblResultView<AblModuleMap>> ModuleMaps(bool all = false) => _store.Read(state => state.ModuleMaps.Values.OrderBy(r => r.CreatedUtc)
        .Select(r => new AblResultView<AblModuleMap>(r, CurrentModuleMap(state, r))).Where(r => all || r.Current).ToList());
    public AblModuleMap? CompleteModuleMap(string id, string token, AblModuleLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblModuleAnalyzer.MapKind);
            var units = state.ModuleUnits.Values.Where(u => task.DependsOn.Contains(u.TaskId) && CurrentModule(state, u) && u.Analysis.Complete).OrderBy(u => u.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan entradas completas entre módulos.");
            var values = state.ValueMaps.Values.Single(v => task.DependsOn.Contains(v.TaskId) && CurrentAbl(state, v.TaskId, v.Attempt));
            return (State: state, Units: units, Values: values);
        });
        try
        {
            var graph = AblModuleGraph.Build(input.State, input.Units, input.Values, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblModuleAnalyzer.MapKind);
                Wire.Require(input.Units.All(u => CurrentModule(state, u)) && CurrentAbl(state, input.Values.TaskId, input.Values.Attempt)
                    && input.Values.UnitResultIds.All(valueId => CurrentValue(state, state.Values[valueId])), "Entradas de módulos cambiaron durante el mapa.");
                var checks = graph.Checks.Select(c =>
                {
                    var source = state.Evidence[c.CallEvidenceId]; return c with { EvidenceId = AddEvidenceInState(state, task.SnapshotId, source.UnitPath, source.Location,
                        Support.Inferido, "Contrato externo candidato " + c.Id + ": " + c.Status + "; " + c.Reason, task.Id, AblModuleAnalyzer.Version).Id };
                }).ToList();
                var byCheck = checks.ToDictionary(c => c.Id, StringComparer.Ordinal);
                var bridges = graph.Bridges.Select(b =>
                {
                    var call = state.Evidence[byCheck[b.CheckId].CallEvidenceId]; return b with { EvidenceId = AddEvidenceInState(state, task.SnapshotId, call.UnitPath, call.Location,
                        Support.Inferido, "Puente potencial " + b.Id + " " + b.Kind + "; sin valores/caminos/contextos ejecutados.", task.Id, AblModuleAnalyzer.Version).Id };
                }).ToList();
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), input.Values.Id, Wire.Encode(checks), Wire.Encode(bridges));
                var result = new AblModuleMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblModuleAnalyzer.Version, Now,
                    input.Values.Id, input.Units.Select(u => u.Id).ToList(), checks, bridges, graph.Cycles, limits); state.ModuleMaps.Add(result.Id, result);
                foreach (var check in checks.Where(c => c.Status != AblCallStatus.MatchedSubset)) Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id + ":" + check.Id,
                    check.Reason, state.ModuleUnits[check.UnitResultId].UnitPath, [task.Id], 10, check.Reason);
                for (var i = 0; i < graph.Cycles.Count; i++) Add(state, state.Snapshots[task.SnapshotId], "abl.ciclo.v1", result.Id + ":" + i,
                    "Ciclo potencial del grafo agregado de módulos; contextos fusionados, sin ejecución/estabilización demostrada.", null, [task.Id], 10, "Revisar contexto, guardas y flujo efectivo.");
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa entre módulos {resultId}: {checks.Count} contratos, {bridges.Count} puentes potenciales.",
                    checks.Select(c => c.EvidenceId).Concat(bridges.Select(b => b.EvidenceId)).ToList()); return result;
            });
        }
        catch (AblModuleBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Entradas conservadas; mapa sin publicación."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa entre módulos cancelado; sin publicación completa."); return null; }
    }
    private static AblModuleMap RequireModuleMap(WorkspaceState state, string mapId)
    { Wire.Require(state.ModuleMaps.TryGetValue(mapId, out var map) && CurrentModuleMap(state, map), "Mapa de módulos desconocido/obsoleto."); return map; }
    public List<AblModuleCheck> ModuleChecks(string mapId, string? unitPath = null) => _store.Read(state =>
    {
        var map = RequireModuleMap(state, mapId);
        if (unitPath is not null) Wire.Require(map.UnitResultIds.Any(id => state.ModuleUnits[id].UnitPath == unitPath), "Unidad fuera del mapa entre módulos.");
        return map.Checks.Where(c => unitPath is null || state.ModuleUnits[c.UnitResultId].UnitPath == unitPath).ToList();
    });
    public AblModuleTrace TraceModules(string mapId, string nodeId, string direction = "incoming", int maxDepth = 20, int maxLinks = 200) => _store.Read<AblModuleTrace>(state =>
    {
        Wire.Require(direction is "incoming" or "outgoing" && maxDepth is >= 0 and <= 256 && maxLinks is >= 1 and <= 10000, "Dirección/presupuesto de traza entre módulos inválido.");
        var map = RequireModuleMap(state, mapId); var values = state.ValueMaps[map.ValueMapId]; var nodes = values.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        Wire.Require(nodes.ContainsKey(nodeId), "Nodo no pertenece al mapa simbólico base.");
        var links = values.Links.Select(l => new AblModuleTraceLink(l.Id, l.From, l.To, l.Kind, l.EvidenceId, l.ContextDependent))
            .Concat(map.Bridges.Select(b => new AblModuleTraceLink(b.Id, b.From, b.To, b.Kind, b.EvidenceId, true))).ToList();
        var index = links.GroupBy(l => direction == "incoming" ? l.To : l.From).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal) { nodeId }; var included = new Dictionary<string, AblModuleTraceLink>(StringComparer.Ordinal);
        var reasons = new HashSet<string>(StringComparer.Ordinal); var queue = new Queue<(string Id, int Depth)>(); queue.Enqueue((nodeId, 0));
        while (queue.TryDequeue(out var next))
        {
            var candidates = index.GetValueOrDefault(next.Id) ?? [];
            if (next.Depth >= maxDepth && candidates.Count > 0) { reasons.Add("profundidad agotada"); continue; }
            foreach (var link in candidates)
            {
                if (included.ContainsKey(link.Id)) continue;
                if (included.Count >= maxLinks) { reasons.Add("enlaces agotados"); break; }
                included.Add(link.Id, link); var other = direction == "incoming" ? link.From : link.To;
                if (seen.Add(other)) queue.Enqueue((other, next.Depth + 1));
            }
        }
        return new(map.Id, values.Id, nodeId, direction, seen.Order(StringComparer.Ordinal).Select(id => nodes[id]).ToList(), included.Values.OrderBy(l => l.Id, StringComparer.Ordinal).ToList(),
            reasons.Count > 0, reasons.Order(StringComparer.Ordinal).ToList(), map.Cycles.SelectMany(c => c).Where(seen.Contains).Distinct().Order(StringComparer.Ordinal).ToList(),
            "Traza del grafo potencial conocido entre módulos; contextos fusionados, sin valores, reaching definitions o caminos ejecutados.");
    });
}
