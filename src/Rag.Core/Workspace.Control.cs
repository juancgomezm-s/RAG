namespace Rag.Core;

public sealed partial class Workspace
{
    public AblControlPlan PrepareControl(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var lexical = PrepareAbl(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation, "Cambió la activación al preparar control.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = lexical.UnitTaskIds.Select(id =>
            {
                var producer = state.Tasks[id];
                return Add(state, snapshot, AblControlAnalyzer.ExtractKind, producer.UnitPath!, "Control ABL textual acotado " + AblControlAnalyzer.Version,
                    producer.UnitPath, [id], 4, null).Id;
            }).ToList();
            var map = Add(state, snapshot, AblControlAnalyzer.MapKind, "inventario", "Mapa de control candidato; condiciones/efectos/despacho no ejecutados.",
                null, units.Append(lexical.GraphTaskId).ToList(), 1, null); return new AblControlPlan(lexical, units, map.Id);
        });
    }
    public AblControlRunReport RunControl(string sourceId, int maxTasks = 100, AblLimits? textLimits = null, AblControlLimits? limits = null,
        string owner = "control-local", int leaseSeconds = 300, CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto de tareas/lease fuera de rango.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareControl(sourceId, expectedSnapshotId, expectedGeneration); RecoverExpired();
        var ids = plan.Lexical.UnitTaskIds.Append(plan.Lexical.GraphTaskId).Concat(plan.UnitTaskIds).Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>(); var processed = 0;
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(x => ids.Contains(x.Task.Id) && x.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            var snapshot = GetSnapshot(claim.SnapshotId);
            switch (claim.Kind)
            {
                case AblAnalyzer.ExtractKind:
                    results.Add(CompleteAblUnit(claim.Id, claim.ClaimToken!, new AblAnalyzer().Analyze(snapshot, snapshot.Entries.Single(x => x.Path == claim.UnitPath), textLimits, cancellation)).Id); break;
                case AblAnalyzer.GraphKind:
                    if (CompleteAblGraph(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } lexical) results.Add(lexical.Id); break;
                case AblControlAnalyzer.ExtractKind:
                    results.Add(CompleteControl(claim.Id, claim.ClaimToken!, new AblControlAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), textLimits, limits, cancellation)).Id); break;
                case AblControlAnalyzer.MapKind:
                    if (CompleteControlMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks(); var remaining = tasks.Count(x => plan.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var mapState = tasks.Single(x => x.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, remaining, mapState, cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta", results,
            "Control textual y caminos candidatos del subconjunto; sin evaluar condiciones, rollback, despacho efectivo o aceptación F0/F1.");
    }
    internal static IEnumerable<(string Id, EvidenceLocation Location, Support Support, string Claim)> ControlItems(AblControlDraft draft)
    {
        foreach (var node in draft.Nodes)
        {
            if (node.Header is { } header) yield return (node.Id, header, node.Synthetic ? Support.Inferido : Support.Extraido,
                "Nodo de control " + node.Kind + "; " + (node.Synthetic ? "sintético, no sentencia ejecutada" : "observación textual"));
            if (node.Predicate is { } predicate) yield return ("guard:" + node.Id, predicate, Support.Extraido, "Condición textual opaca; sin valor calculado.");
            if (!node.Synthetic && node.Extent is { } extent && extent != node.Header) yield return ("extent:" + node.Id, extent, Support.Extraido, "Rango estructural de " + node.Kind + "; sin efecto demostrado.");
        }
        var nodes = draft.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var edge in draft.Edges) if (nodes[edge.EvidenceItemId].Header is { } location)
            yield return (edge.Id, location, Support.Inferido, "Relación estática " + edge.Kind + "; candidata/declarada, no ejecución.");
    }
    public AblControlResult CompleteControl(string id, string token, AblControlDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblControlAnalyzer.ExtractKind);
        var input = state.AblUnits.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentAbl(state, x.TaskId, x.Attempt) && x.Analysis.Complete);
        var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(x => x.Path == task.UnitPath); ValidateControlDraft(draft, unit);
        var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in ControlItems(draft)) evidence.Add(item.Id, AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location, item.Support,
            item.Claim, task.Id, AblControlAnalyzer.Version).Id);
        for (var i = 0; i < draft.Diagnostics.Count; i++)
            if (draft.Diagnostics[i].Location is { ByteLength: > 0 } location) evidence.Add("diagnostic:" + i, AddEvidenceInState(state, task.SnapshotId, unit.Path, location,
                Support.Extraido, draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, task.Id, AblControlAnalyzer.Version).Id);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), input.Id, Wire.Encode(draft));
        var result = new AblControlResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblControlAnalyzer.Version, input.Id, Now, draft, evidence); state.Controls.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i, draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message,
            unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial,
            $"{AblControlAnalyzer.Version}: {draft.Nodes.Count} nodos, {draft.Edges.Count} relaciones, {draft.RemainingTokens} tokens pendientes; {resultId}.", evidence.Values.ToList()); return result;
    });
    private static bool CurrentControl(WorkspaceState state, AblControlResult result) => result.AdapterVersion == AblControlAnalyzer.Version
        && CurrentAbl(state, result.TaskId, result.Attempt)
        && state.AblUnits.TryGetValue(result.LexicalResultId, out var input) && CurrentAbl(state, input.TaskId, input.Attempt);
    private static bool CurrentControlMap(WorkspaceState state, AblControlMap map) => map.AdapterVersion == AblControlAnalyzer.Version
        && CurrentAbl(state, map.TaskId, map.Attempt) && map.UnitResultIds.All(id => CurrentControl(state, state.Controls[id]));
    public List<AblResultView<AblControlResult>> ControlUnits(bool all = false) => _store.Read(state => state.Controls.Values.OrderBy(x => x.UnitPath, StringComparer.Ordinal)
        .ThenBy(x => x.CreatedUtc).Select(x => new AblResultView<AblControlResult>(x, CurrentControl(state, x))).Where(x => all || x.Current).ToList());
    public List<AblResultView<AblControlMap>> ControlMaps(bool all = false) => _store.Read(state => state.ControlMaps.Values.OrderBy(x => x.CreatedUtc)
        .Select(x => new AblResultView<AblControlMap>(x, CurrentControlMap(state, x))).Where(x => all || x.Current).ToList());

    public AblControlMap? CompleteControlMap(string id, string token, AblLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblControlAnalyzer.MapKind);
            var units = state.Controls.Values.Where(x => task.DependsOn.Contains(x.TaskId) && CurrentControl(state, x) && x.Analysis.Complete).OrderBy(x => x.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan salidas completas de control.");
            var map = state.AblGraphs.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentAbl(state, x.TaskId, x.Attempt)); return (Units: units, Map: map);
        });
        if (input.Units.Sum(x => (long)x.Analysis.Nodes.Count) > limits.MaxGraphNodes || input.Units.Sum(x => (long)x.Analysis.Edges.Count) > limits.MaxGraphEdges)
        { Finish(id, token, WorkState.Parcial, "Presupuesto del mapa de control agotado; unidades conservadas."); return null; }
        var nodes = new List<AblControlMapNode>(); var edges = new List<AblControlMapEdge>();
        try
        {
            foreach (var unit in input.Units)
            {
                foreach (var node in unit.Analysis.Nodes)
                {
                    cancellation.ThrowIfCancellationRequested(); nodes.Add(new(Wire.Id(unit.Id, node.Id), node.Id, unit.Id, node,
                        unit.EvidenceByItem.GetValueOrDefault(node.Id), unit.EvidenceByItem.GetValueOrDefault("guard:" + node.Id)));
                }
                foreach (var edge in unit.Analysis.Edges)
                {
                    cancellation.ThrowIfCancellationRequested(); edges.Add(new(Wire.Id(unit.Id, edge.Id), Wire.Id(unit.Id, edge.From), Wire.Id(unit.Id, edge.To),
                        edge.Kind, unit.Id, unit.EvidenceByItem.GetValueOrDefault(edge.Id)));
                }
            }
            var graph = nodes.ToDictionary(n => n.Id, n => new WorkItem { Id = n.Id }, StringComparer.Ordinal);
            foreach (var edge in edges.Where(e => e.Kind is not ("Contains" or "PolicyDeclared" or "CatchDeclared" or "FinallyDeclared"))) graph[edge.From].DependsOn.Add(edge.To);
            var cycles = DependencyGraph.Cycles(graph); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblControlAnalyzer.MapKind);
                Wire.Require(input.Units.All(x => CurrentControl(state, x)) && CurrentAbl(state, input.Map.TaskId, input.Map.Attempt), "Entradas de control cambiaron durante el mapa.");
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(nodes), Wire.Encode(edges));
                var result = new AblControlMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblControlAnalyzer.Version, Now, input.Map.Id,
                    input.Units.Select(x => x.Id).ToList(), nodes, edges, cycles, limits); state.ControlMaps.Add(result.Id, result);
                for (var i = 0; i < cycles.Count; i++) Add(state, state.Snapshots[task.SnapshotId], "abl.ciclo.v1", result.Id + ":" + i,
                    "Ciclo de control candidato de bucle/transferencia, no ejecución ni terminación demostrada.", null, [task.Id], 10, "Revisión de ciclo/límites/condiciones pendiente.");
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa de control {resultId}: {nodes.Count} nodos, {edges.Count} relaciones, {cycles.Count} ciclos candidatos.",
                    edges.Select(e => e.EvidenceId).OfType<string>().Distinct(StringComparer.Ordinal).ToList()); return result;
            });
        }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa de control cancelado; sin publicación completa."); return null; }
    }
    public AblControlContext ControlContext(string mapId, string unitPath, long offset, int maxParents = 128) => _store.Read(state => ControlContextInState(state, mapId, unitPath, offset, maxParents));
    internal static AblControlContext ControlContextInState(WorkspaceState state, string mapId, string unitPath, long offset, int maxParents, bool requireCurrent = true)
    {
        Wire.Require(maxParents is >= 1 and <= 512, "Profundidad de contexto inválida.");
        Wire.Require(state.ControlMaps.TryGetValue(mapId, out var map), "Mapa de control desconocido.");
        if (requireCurrent) Wire.Require(CurrentControlMap(state, map), "Mapa de control obsoleto; no se consulta como vigente.");
        var unit = map.UnitResultIds.Select(id => state.Controls[id]).SingleOrDefault(u => u.UnitPath == unitPath);
        Wire.Require(unit is not null, "Unidad no pertenece al mapa."); var entry = state.Snapshots[map.SnapshotId].Entries.Single(e => e.Path == unitPath);
        Wire.Require(offset >= 0 && (offset < entry.Bytes || offset == 0 && entry.Bytes == 0), "Offset de contexto fuera de bytes.");
        var nodes = map.Nodes.Where(n => n.UnitResultId == unit.Id).ToDictionary(n => n.LocalId, StringComparer.Ordinal);
        int Depth(AblControlMapNode node)
        {
            var depth = 0;
            while (node.Node.ParentId is not null) { node = nodes[node.Node.ParentId]; depth++; }
            return depth;
        }
        var selected = nodes.Values.Where(n => !n.Node.Synthetic && n.Node.Extent is { } l && offset >= l.ByteOffset && offset < l.ByteOffset + l.ByteLength)
            .OrderBy(n => n.Node.Extent!.ByteLength).ThenByDescending(Depth).ThenByDescending(n => n.Node.Header!.ByteOffset).FirstOrDefault();
        var ancestors = new List<AblControlMapNode>(); var current = selected;
        while (current is not null && ancestors.Count < maxParents)
        { ancestors.Add(current); current = current.Node.ParentId is null ? null : nodes[current.Node.ParentId]; }
        var guards = new List<AblGuardContext>();
        foreach (var node in ancestors)
        {
            if (node.Node.ParentId is not null && nodes[node.Node.ParentId].Node.Kind == "If" && node.Node.Role is "Then" or "Else")
            { var guard = nodes[node.Node.ParentId]; guards.Add(new(guard.Id, node.Node.Role, guard.GuardEvidenceId)); }
            if (node.Node.Kind == "If" && ReferenceEquals(node, selected)) guards.Add(new(node.Id, "Predicate", node.GuardEvidenceId));
        }
        var parentIds = ancestors.Select(n => n.LocalId).ToHashSet(StringComparer.Ordinal);
        var handlers = nodes.Values.Where(n => n.Node.ParentId is not null && parentIds.Contains(n.Node.ParentId) && n.Node.Kind is "Policy" or "Catch" or "Finally")
            .OrderBy(n => n.Node.Header!.ByteOffset).ToList();
        return new(map.Id, unitPath, offset, selected?.Id, ancestors, guards, ancestors.Where(n => n.Node.TransactionDeclared).ToList(), handlers,
            unit.Analysis.ContextUnknown || selected is null, current is not null, "Contexto textual y manejadores declarados; no evalúa guardas, transacciones, despacho/FINALLY, rollback o ejecución.");
    }
    public AblControlOverlay OverlayControl(string controlMapId, string valueMapId, string valueNodeId, int maxParents = 128) => _store.Read<AblControlOverlay>(state =>
    {
        Wire.Require(state.ControlMaps.TryGetValue(controlMapId, out var control) && CurrentControlMap(state, control), "Mapa de control desconocido/obsoleto.");
        Wire.Require(state.ValueMaps.TryGetValue(valueMapId, out var values) && values.AdapterVersion == AblValueAnalyzer.Version && CurrentAbl(state, values.TaskId, values.Attempt)
            && values.UnitResultIds.All(id => CurrentValue(state, state.Values[id])), "Mapa simbólico desconocido/obsoleto.");
        Wire.Require(control.SnapshotId == values.SnapshotId && control.ProfileId == values.ProfileId && control.Generation == values.Generation, "No se combinan revisiones/perfiles/activaciones distintos.");
        var node = values.Nodes.SingleOrDefault(n => n.Id == valueNodeId); Wire.Require(node?.EvidenceId is not null, "Nodo simbólico sin ubicación textual.");
        var evidence = state.Evidence[node.EvidenceId]; Wire.Require(!evidence.Obsolete, "Evidencia simbólica obsoleta.");
        return new(control.Id, values.Id, node.Id, evidence.Id, ControlContextInState(state, control.Id, evidence.UnitPath, evidence.Location.ByteOffset, maxParents));
    });

    internal static void ValidateControlDraft(AblControlDraft draft, InventoryEntry unit, bool objectScopes = true, bool eventScopes = true)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Nodes is not null && draft.Edges is not null && draft.Diagnostics is not null && draft.Nodes.Count <= draft.Limits.MaxNodes
            && draft.Edges.Count <= draft.Limits.MaxEdges && draft.RemainingTokens >= 0 && (!draft.Complete || draft.RemainingTokens == 0), "Modelo de control nulo/fuera de presupuesto/recorrido incompleto.");
        bool Valid(EvidenceLocation l) => l.ByteOffset >= 0 && l.ByteLength > 0 && l.ByteLength <= unit.Bytes && l.ByteOffset <= unit.Bytes - l.ByteLength;
        bool Contains(EvidenceLocation outer, EvidenceLocation inner) => inner.ByteOffset >= outer.ByteOffset && inner.ByteLength <= outer.ByteLength
            && inner.ByteOffset - outer.ByteOffset <= outer.ByteLength - inner.ByteLength;
        var nodes = draft.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
        var kinds = new[] { "Module", "ScopeExit", "ErrorDispatchUnknown", "OpaqueInclude", "If", "Join", "Procedure", "Function", "RoutineDeclaration", "Catch", "Finally", "Loop", "Block", "Policy", "Statement" };
        foreach (var node in draft.Nodes)
        {
            var objectScope = objectScopes && node.Kind is "Class" or "Method" or "Constructor";
            var eventScope = eventScopes && node.Kind == "EventRegion";
            Wire.Require((kinds.Contains(node.Kind) || objectScope || eventScope || objectScopes && node.Kind == "OpaqueDeclaration")
                && seen.Add(node.Id) && (node.ParentId is null ? node.Kind == "Module" : seen.Contains(node.ParentId) && node.ParentId != node.Id),
                "Nodo de control con tipo/padre/ciclo inválido.");
            if (eventScope)
                Wire.Require(node.ParentId is not null && node.Role == "Declaration" && (node.ScopeId == node.Id || !draft.Complete && node.ScopeId is null)
                    && node.Symbol == "CLOSE OF THIS-PROCEDURE" && !node.Synthetic && !node.TransactionDeclared
                    && !node.NoErrorObserved && node.Predicate is null && node.Effects is { Count: 0 } && node.Transfers is { Count: 0 }
                    && draft.ContextUnknown && draft.Diagnostics.Any(d => d.Code == "CONTROL_EVENT_ACTIVATION_UNKNOWN" && d.Location == node.Header),
                    "Region de evento sin procedencia o desconocimiento de activacion preservado.");
            if (objectScope)
                Wire.Require(node.ParentId is not null && nodes[node.ParentId].Kind == (node.Kind == "Class" ? "Module" : "Class")
                    && node.Role == "Declaration" && node.ScopeId == node.Id && node.Symbol is not null && !node.Synthetic,
                    "Ámbito OO sin declaración y contenedor propios.");
            Wire.Require(node.Header is null ? node.Synthetic || node.Kind == "Module" : Valid(node.Header), "Cabecera de control fuera de bytes.");
            Wire.Require(node.Extent is null || Valid(node.Extent), "Rango de control fuera de bytes.");
            Wire.Require(node.Header is null || node.Extent is not null && Contains(node.Extent, node.Header), "Cabecera fuera del alcance del nodo.");
            Wire.Require(node.Predicate is null || node.Header is not null && Valid(node.Predicate) && Contains(node.Header, node.Predicate), "Condición fuera de su cabecera.");
            Wire.Require(node.Kind != "If" || node.Predicate is not null, "IF sin condición textual.");
            Wire.Require(node.ScopeId is null || nodes.TryGetValue(node.ScopeId, out var scope)
                && (scope.Kind is "Module" or "Procedure" or "Function" || objectScopes && scope.Kind is "Class" or "Method" or "Constructor" || eventScopes && scope.Kind == "EventRegion"), "Ámbito de control inexistente.");
            if (objectScopes && node.ParentId is not null && !objectScope && !eventScope && node.Kind is not ("Procedure" or "Function"))
                Wire.Require(node.ScopeId == nodes[node.ParentId].ScopeId, "Nodo de control atribuido a un ámbito ajeno.");
            Wire.Require(!node.TransactionDeclared || node.Kind is "Block" or "Loop", "Transacción declarada fuera de cabecera de bloque.");
            Wire.Require(!node.NoErrorObserved || node.Kind == "Statement", "NO-ERROR asociado a nodo no textual.");
            var actions = new[] { "UNDO", "THROW", "RETRY", "LEAVE", "NEXT", "RETURN", "ERROR", "NO-APPLY", "STOP", "QUIT" };
            Wire.Require(node.Effects is not null && node.Transfers is not null && node.Effects.All(actions.Contains)
                && node.Transfers.All(t => actions.Contains(t.Action) && (t.Label is null || t.Label.Length is > 0 and <= 1024)), "Acciones/etiquetas de control no soportadas.");
            if (draft.Complete && node.ParentId is not null && node.Extent is not null && nodes[node.ParentId].Extent is { } parent)
                Wire.Require(Contains(parent, node.Extent), "Hijo de control fuera de su padre.");
        }
        Wire.Require(draft.Nodes.Count(n => n.Kind == "Module") <= 1 && (!draft.Complete || draft.Nodes.Count(n => n.Kind == "Module") == 1), "Raíz de control inconsistente.");
        var edgeKinds = new[] { "Contains", "EnterMainCandidate", "NormalExitCandidate", "FinallyDeclared", "CatchDeclared", "NextCandidate", "TrueCandidate", "FalseCandidate", "JoinCandidate", "EnterRoutineCandidate", "PolicyDeclared", "IterationCandidate", "EnterBlockCandidate", "EmptyBlockCandidate", "LoopBackCandidate", "BlockExitCandidate", "LoopExitCandidate", "ReturnCandidate", "ErrorDispatchUnknown", "LEAVETargetCandidate", "NEXTTargetCandidate", "RETRYTargetCandidate", "LeaveScopeCandidate", "TransferTargetUnknown" };
        Wire.Require(draft.Edges.Select(e => e.Id).Distinct().Count() == draft.Edges.Count, "Relaciones de control duplicadas.");
        foreach (var edge in draft.Edges)
        {
            Wire.Require(edgeKinds.Contains(edge.Kind) && nodes.ContainsKey(edge.From) && nodes.ContainsKey(edge.To) && nodes.ContainsKey(edge.EvidenceItemId), "Relación de control sin extremos/evidencia.");
            if (eventScopes && edge.Kind != "Contains")
                Wire.Require(nodes[edge.From].Kind != "EventRegion" && nodes[edge.To].Kind != "EventRegion",
                    "No se infiere entrada, dispatch ni caida normal de un evento.");
            if (objectScopes && edge.Kind != "Contains")
            {
                var from = nodes[edge.From]; var to = nodes[edge.To];
                Wire.Require(from.ScopeId == to.ScopeId && from.Kind is not ("Class" or "OpaqueDeclaration")
                    && to.Kind is not ("Class" or "Method" or "Constructor" or "OpaqueDeclaration")
                    && !(from.Kind == "OpaqueInclude" && from.Role == "Declaration")
                    && !(to.Kind == "OpaqueInclude" && to.Role == "Declaration"), "Relación ejecutable atraviesa una declaración o un ámbito.");
                if (edge.Kind == "EnterRoutineCandidate")
                    Wire.Require(from.Kind is "Procedure" or "Function" or "Method" or "Constructor" && to.ParentId == from.Id
                        && edge.EvidenceItemId == from.Id, "Entrada de rutina sin cuerpo propio.");
            }
            if (edge.Kind is "TrueCandidate" or "FalseCandidate")
            {
                var target = nodes[edge.To];
                Wire.Require(nodes[edge.From].Kind == "If" && edge.EvidenceItemId == edge.From && target.ParentId == edge.From
                    && (edge.Kind == "TrueCandidate" ? target.Role == "Then" : target.Role == "Else" || target.Kind == "Join" && target.Synthetic), "Rama sin IF/cuerpo de origen.");
            }
            if (edge.Kind == "Contains") Wire.Require(nodes[edge.To].ParentId == edge.From, "Contención de control alterada.");
            if (edge.Kind == "PolicyDeclared") Wire.Require(nodes[edge.To].Kind == "Policy" && nodes[edge.To].ParentId == edge.From, "Política sin bloque asociado.");
            if (edge.Kind is "CatchDeclared" or "FinallyDeclared") Wire.Require(nodes[edge.To].ParentId == edge.From
                && nodes[edge.To].Kind == (edge.Kind == "CatchDeclared" ? "Catch" : "Finally"), "Manejador final sin bloque asociado.");
            if (edge.Kind == "NextCandidate") Wire.Require(!nodes[edge.From].Effects.Any(e => e is "RETURN" or "THROW" or "STOP" or "QUIT" or "UNDO" or "LEAVE" or "NEXT"), "Transferencia explícita con caída normal inventada.");
        }
        Wire.Require(ControlItems(draft).Select(i => i.Id).Distinct().Count() == ControlItems(draft).Count(), "Evidencia de control duplicada.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Control parcial sin causa.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "Diagnóstico de control fuera de bytes.");
    }
}
