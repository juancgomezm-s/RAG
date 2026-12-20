namespace Rag.Core;

public sealed partial class Workspace
{
    internal static HashSet<string> DynamicRoutineNames(WorkspaceState state, AblModuleMap modules) => modules.UnitResultIds.Select(id => state.ModuleUnits[id])
        .SelectMany(u => state.StructureUnits[state.CallContracts[state.Values[u.ValueResultId].ContractResultId].StructureResultId].Analysis.Routines)
        .Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
    public AblDynamicPlan PrepareDynamic(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var modules = PrepareModules(sourceId, expectedSnapshotId, expectedGeneration);
        var includes=PrepareIncludesProfile(sourceId,expectedSnapshotId,expectedGeneration);
        return _store.Update(state =>
        {
            var lexical = modules.Values.Contracts.Structure.Lexical;
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation, "Cambió la activación al preparar dinámica.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = modules.UnitTaskIds.Select(id => Add(state, snapshot, AblDynamicAnalyzer.ExtractKind, AnalysisDependencyKey([id, modules.MapTaskId,includes.MapTaskId]),
                "Expresiones/orígenes de llamada dinámica " + AblDynamicAnalyzer.Version, state.Tasks[id].UnitPath, [id, modules.MapTaskId,includes.MapTaskId], 2, null).Id).ToList();
            var map = Add(state, snapshot, AblDynamicAnalyzer.MapKind, AnalysisDependencyKey(units.Append(modules.MapTaskId)), "Orígenes y destinos candidatos dinámicos; sin evaluar ni ejecutar nombres/receptores.",
                null, units.Append(modules.MapTaskId).ToList(), 1, null); return new AblDynamicPlan(modules, units, map.Id);
        });
    }
    public AblDynamicRunReport RunDynamic(string sourceId, int maxTasks = 100, AblLimits? textLimits = null, AblStructureLimits? structureLimits = null,
        AblCallLimits? callLimits = null, AblValueLimits? valueLimits = null, AblModuleLimits? moduleLimits = null, AblDynamicLimits? limits = null,
        string owner = "dynamic-local", int leaseSeconds = 300, CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); structureLimits ??= new(); callLimits ??= new(); valueLimits ??= new(); moduleLimits ??= new(); limits ??= new();
        textLimits.Validate(); structureLimits.Validate(); callLimits.Validate(); valueLimits.Validate(); moduleLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto/lease de dinámica inválido.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareDynamic(sourceId, expectedSnapshotId, expectedGeneration);
        var includeRun=RunIncludesProfile(sourceId,maxTasks,textLimits,owner:owner,leaseSeconds:leaseSeconds,cancellation:cancellation,expectedSnapshotId:expectedSnapshotId,expectedGeneration:expectedGeneration);
        var processed=includeRun.Processed;var results=includeRun.Results.ToList();
        if(processed<maxTasks&&!cancellation.IsCancellationRequested){var upstream=RunModules(sourceId,maxTasks-processed,textLimits,structureLimits,callLimits,valueLimits,moduleLimits,owner,leaseSeconds,cancellation,expectedSnapshotId,expectedGeneration);processed+=upstream.Processed;results.AddRange(upstream.Results);}
        var ids = plan.UnitTaskIds.Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            if (claim.Kind == AblDynamicAnalyzer.ExtractKind)
            {
                var input = _store.Read(state =>
                {
                    var module = state.ModuleUnits.Values.Single(u => claim.DependsOn.Contains(u.TaskId) && CurrentModule(state, u) && u.Analysis.Complete);
                    var map = state.ModuleMaps.Values.Single(m => claim.DependsOn.Contains(m.TaskId) && CurrentModuleMap(state, m));
                    var include=state.IncludeProfilePreprocessing!.Maps.Values.Single(m=>claim.DependsOn.Contains(m.TaskId)&&CurrentProfileIncludeMap(state,m));
                    var value = state.Values[module.ValueResultId]; return (Value: value, Structure: state.StructureUnits[state.CallContracts[value.ContractResultId].StructureResultId], Names: DynamicRoutineNames(state, map),Include:include);
                });
                var snapshot = GetSnapshot(claim.SnapshotId);
                AblReceiverScopeInput scopes;
                try{scopes=ReadReceiverScopes(input.Include.Id,input.Structure,cancellation);}
                catch(OperationCanceledException){Finish(claim.Id,claim.ClaimToken!,WorkState.Parcial,"Ambito de receptor cancelado; sin publicar vinculacion.");break;}
                results.Add(CompleteDynamic(claim.Id, claim.ClaimToken!, new AblDynamicAnalyzer().Analyze(snapshot, snapshot.Entries.Single(e => e.Path == claim.UnitPath), input.Structure, input.Value,
                    input.Names, textLimits, limits, cancellation,receiverScopes:scopes)).Id);
            }
            else if (CompleteDynamicMap(claim.Id, claim.ClaimToken!, limits, cancellation) is { } map) results.Add(map.Id);
            processed++;
        }
        var tasks = Tasks(); var mapState = tasks.Single(t => t.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, tasks.Count(t => plan.UnitTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta), mapState, cancellation.IsCancellationRequested,
            processed == maxTasks && mapState != "Resuelta", results, "Orígenes potenciales y candidatos de nombres dinámicos, sin evaluar valores/concatenación, despachar handles, ejecutar ABL o aceptar F0/F1/F2.");
    }
    internal static IEnumerable<(string Id, EvidenceLocation Location)> DynamicItems(AblDynamicDraft draft)
    {
        foreach (var expression in draft.Expressions) yield return (expression.Id, expression.Location);
        foreach (var hint in draft.Hints) yield return (hint.Id, hint.Location);
        foreach (var call in draft.Calls) yield return (call.Id, call.Location);
        foreach (var fact in draft.InstanceHandleFlow?.Facts ?? [])
        {
            yield return (fact.Id + ":declaration",fact.DeclarationLocation);
            yield return (fact.Id + ":creation",fact.CreationLocation);
            for(var i=0;i<fact.InvocationPath.Count;i++) yield return (fact.Id + ":hop:" + i,fact.InvocationPath[i].Location);
        }
    }
    public AblDynamicResult CompleteDynamic(string id, string token, AblDynamicDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblDynamicAnalyzer.ExtractKind);
        var module = state.ModuleUnits.Values.Single(u => task.DependsOn.Contains(u.TaskId) && CurrentModule(state, u) && u.Analysis.Complete);
        var map = state.ModuleMaps.Values.Single(m => task.DependsOn.Contains(m.TaskId) && CurrentModuleMap(state, m)); var value = state.Values[module.ValueResultId];
        var structure = state.StructureUnits[state.CallContracts[value.ContractResultId].StructureResultId]; var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(e => e.Path == task.UnitPath);
        Wire.Require(draft.ReceiverScopes is {} scopes && state.IncludeProfilePreprocessing!.Maps.TryGetValue(scopes.IncludeMapId,out var include)&&task.DependsOn.Contains(include.TaskId)&&CurrentProfileIncludeMap(state,include),"Falta mapa perfilado vigente del receptor.");
        ValidateDynamicDraft(draft, snapshot, unit, structure, value, DynamicRoutineNames(state, map));
        var evidence = DynamicItems(draft).ToDictionary(item => item.Id, item => AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location, Support.Extraido,
            "Expresión/indicio/ocurrencia textual de dinámica; sin valor evaluado ni destino ejecutado.", task.Id, AblDynamicAnalyzer.Version).Id, StringComparer.Ordinal);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), module.Id, map.Id, Wire.Encode(draft));
        var result = new AblDynamicResult(resultId, task.Id, task.Attempts, snapshot.Id, task.ProfileId, task.Generation, unit.Path, unit.Sha256!, AblDynamicAnalyzer.Version,
            module.Id, map.Id, Now, draft, evidence); state.DynamicUnits.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i, draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message,
            unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial, $"{AblDynamicAnalyzer.Version}: {draft.Calls.Count} llamadas, {draft.Expressions.Count} expresiones; {resultId}.", evidence.Values.ToList()); return result;
    });
    private static bool CurrentDynamic(WorkspaceState state, AblDynamicResult result) => result.AdapterVersion == AblDynamicAnalyzer.Version && CurrentAbl(state, result.TaskId, result.Attempt)
        && result.Analysis.ReceiverScopes is {} scopes&&state.IncludeProfilePreprocessing is {} includes&&includes.Maps.TryGetValue(scopes.IncludeMapId,out var include)&&CurrentProfileIncludeMap(state,include)
        && state.ModuleUnits.TryGetValue(result.ModuleResultId, out var unit) && CurrentModule(state, unit)
        && state.ModuleMaps.TryGetValue(result.ModuleMapId, out var map) && CurrentModuleMap(state, map);
    private static bool CurrentDynamicMap(WorkspaceState state, AblDynamicMap map) => map.AdapterVersion == AblDynamicAnalyzer.Version && CurrentAbl(state, map.TaskId, map.Attempt)
        && map.UnitResultIds.All(id => CurrentDynamic(state, state.DynamicUnits[id])) && state.ModuleMaps.TryGetValue(map.ModuleMapId, out var modules) && CurrentModuleMap(state, modules);
    public List<AblResultView<AblDynamicResult>> DynamicUnits(bool all = false) => _store.Read(state => state.DynamicUnits.Values.OrderBy(u => u.UnitPath, StringComparer.Ordinal).ThenBy(u => u.CreatedUtc)
        .Select(u => new AblResultView<AblDynamicResult>(u, CurrentDynamic(state, u))).Where(u => all || u.Current).ToList());
    public List<AblResultView<AblDynamicMap>> DynamicMaps(bool all = false) => _store.Read(state => state.DynamicMaps.Values.OrderBy(m => m.CreatedUtc)
        .Select(m => new AblResultView<AblDynamicMap>(m, CurrentDynamicMap(state, m))).Where(m => all || m.Current).ToList());
    public AblDynamicMap? CompleteDynamicMap(string id, string token, AblDynamicLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblDynamicAnalyzer.MapKind);
            var units = state.DynamicUnits.Values.Where(u => task.DependsOn.Contains(u.TaskId) && CurrentDynamic(state, u) && u.Analysis.Complete).OrderBy(u => u.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan entradas completas de dinámica.");
            var modules = state.ModuleMaps.Values.Single(m => task.DependsOn.Contains(m.TaskId) && CurrentModuleMap(state, m)); return (State: state, Units: units, Modules: modules);
        });
        try
        {
            var graph = AblDynamicGraph.Build(input.State, input.Units, input.Modules, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblDynamicAnalyzer.MapKind);
                Wire.Require(input.Units.All(u => CurrentDynamic(state, u)) && CurrentModuleMap(state, input.Modules), "Entradas dinámicas cambiaron durante el mapa.");
                var byUnit = input.Units.ToDictionary(u => u.Id, StringComparer.Ordinal);
                var links = graph.Links.Select(link =>
                {
                    if (link.UnitResultId is null) return link;
                    var unit = byUnit[link.UnitResultId]; var source = state.Evidence[unit.EvidenceByItem[link.AnchorExpressionId!]];
                    return link with { EvidenceId = AddEvidenceInState(state, task.SnapshotId, source.UnitPath, source.Location, Support.Inferido,
                        "Dependencia de origen " + link.Id + ": " + link.Kind + "; potencial, sin valor propagado.", task.Id, AblDynamicAnalyzer.Version).Id };
                }).ToList();
                var resolutions = graph.Resolutions.Select(resolution =>
                {
                    var call = state.Evidence[resolution.CallEvidenceId];
                    var candidates = resolution.Candidates.Select(candidate => candidate with { EvidenceId = AddEvidenceInState(state, task.SnapshotId, call.UnitPath, call.Location,
                        Support.Inferido, "Destino dinámico candidato " + candidate.Id + ": " + candidate.Binding + "; no resuelto/ejecutado.", task.Id, AblDynamicAnalyzer.Version).Id }).ToList();
                    return resolution with { Candidates = candidates, EvidenceId = AddEvidenceInState(state, task.SnapshotId, call.UnitPath, call.Location, Support.Inferido,
                        "Recorrido dinámico " + resolution.Id + ": " + resolution.State + "; contexto/orden/runtime pendientes.", task.Id, AblDynamicAnalyzer.Version).Id };
                }).ToList();
                graph = graph with { Links = links, Resolutions = resolutions };
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), input.Modules.Id, Wire.Encode(graph));
                var result = new AblDynamicMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblDynamicAnalyzer.Version, Now,
                    input.Modules.Id, input.Units.Select(u => u.Id).ToList(), graph, limits); state.DynamicMaps.Add(result.Id, result);
                foreach (var resolution in resolutions) Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id + ":" + resolution.Id,
                    "Dinámica " + resolution.State + ": " + string.Join(", ", resolution.UnresolvedReasons), byUnit[resolution.UnitResultId].UnitPath, [task.Id], 10,
                    "Confirmar contexto/handle, nombre efectivo, caminos y parámetros sin ejecutar reglas inferidas.");
                SetAblOutcome(task, graph.Complete ? WorkState.Resuelta : WorkState.Parcial, $"Mapa de dinámica {resultId}: {resolutions.Count} llamadas, {resolutions.Sum(r => r.Candidates.Count)} candidatos; sin resolución AVM.",
                    links.Where(l => l.UnitResultId is not null).Select(l => l.EvidenceId).Concat(resolutions.Select(r => r.EvidenceId)).Concat(resolutions.SelectMany(r => r.Candidates).Select(c => c.EvidenceId)).ToList()); return result;
            });
        }
        catch (AblDynamicBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Entradas conservadas; mapa sin publicar."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa dinámico cancelado; sin publicar recorrido interrumpido."); return null; }
    }
    private static AblDynamicMap RequireDynamicMap(WorkspaceState state, string mapId)
    { Wire.Require(state.DynamicMaps.TryGetValue(mapId, out var map) && CurrentDynamicMap(state, map), "Mapa dinámico desconocido/obsoleto."); return map; }
    public List<AblDynamicResolution> DynamicCalls(string mapId, string? unitPath = null) => _store.Read(state =>
    {
        var map = RequireDynamicMap(state, mapId);
        if (unitPath is not null) Wire.Require(map.UnitResultIds.Any(id => state.DynamicUnits[id].UnitPath == unitPath), "Unidad fuera del mapa dinámico.");
        return map.Graph.Resolutions.Where(r => unitPath is null || state.DynamicUnits[r.UnitResultId].UnitPath == unitPath).ToList();
    });
    public AblDynamicTrace TraceDynamic(string mapId, string resolutionId, string role = "target", int maxDepth = 20, int maxVisits = 200) => _store.Read<AblDynamicTrace>(state =>
    {
        Wire.Require(role is "target" or "receiver" && maxDepth is >= 0 and <= 256 && maxVisits is >= 1 and <= 10000, "Rol/presupuesto de traza dinámica inválido.");
        var map = RequireDynamicMap(state, mapId); var resolution = map.Graph.Resolutions.SingleOrDefault(r => r.Id == resolutionId); Wire.Require(resolution is not null, "Llamada fuera del mapa dinámico.");
        var root = role == "target" ? resolution.TargetNodeId : resolution.ReceiverNodeId; Wire.Require(root is not null, "Llamada sin receptor registrado.");
        var context = AblDynamicGraph.ContextFor(state, map.UnitResultIds.Select(id => state.DynamicUnits[id]).ToList(), state.ModuleMaps[map.ModuleMapId]);
        context = new(map.Graph.Nodes, map.Graph.Links, context.References, context.CycleNodes);
        var walk = AblDynamicGraph.Walk(context, root, role == "target", maxDepth, maxVisits);
        var reasons=role=="receiver" ? walk.Reasons.Concat(resolution.UnresolvedReasons.Where(r=>r.StartsWith("HANDLE_",StringComparison.Ordinal)||r is "RECEIVER_DECLARATION_SCOPE_PROJECTED" or "EFFECTIVE_EXPANSION_AND_RUNTIME_IDENTITY_UNVERIFIED")).Distinct().Order(StringComparer.Ordinal).ToList() : walk.Reasons;
        return new(map.Id, resolution.Id, role, walk.NodeIds.Select(id => context.NodeIndex[id]).ToList(), walk.Links, walk.Origins, walk.Truncated, reasons,
            "Dependencias potenciales y orígenes con elegibilidad nominal; sin valores, concatenación evaluada, reaching definitions, despacho de handles o contextos de invocación exactos.");
    });
}
