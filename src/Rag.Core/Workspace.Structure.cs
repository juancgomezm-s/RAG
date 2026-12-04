namespace Rag.Core;

public sealed partial class Workspace
{
    public AblStructurePlan PrepareStructure(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var lexical = PrepareAbl(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation,
                "CambiÃ³ la activaciÃ³n mientras se preparaba estructura.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = lexical.UnitTaskIds.Select(id =>
            {
                var producer = state.Tasks[id];
                return Add(state, snapshot, AblStructureAnalyzer.ExtractKind, producer.UnitPath!,
                    "Estructura local acotada " + AblStructureAnalyzer.Version, producer.UnitPath, [id], 4, null).Id;
            }).ToList();
            var map = Add(state, snapshot, AblStructureAnalyzer.MapKind, "inventario", "Mapa local de sÃ­mbolos y referencias; no esquema ni flujo ejecutado.",
                null, units.Append(lexical.GraphTaskId).ToList(), 1, null);
            return new AblStructurePlan(lexical, units, map.Id);
        });
    }

    public AblStructureRunReport RunStructure(string sourceId, int maxTasks = 100, AblLimits? textLimits = null,
        AblStructureLimits? limits = null, string owner = "structure-local", int leaseSeconds = 300, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Wire.Require(maxTasks is >= 1 and <= 10000, "Presupuesto de tareas fuera de 1..10000."); Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease fuera de 1..86400 segundos.");
        var plan = PrepareStructure(sourceId); RecoverExpired();
        var ids = plan.Lexical.UnitTaskIds.Append(plan.Lexical.GraphTaskId).Concat(plan.UnitTaskIds).Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>(); var processed = 0;
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(x => ids.Contains(x.Task.Id) && x.EffectiveState == WorkState.Pendiente);
            if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id);
            if (claim is null) continue;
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
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), textLimits, limits, cancellation)).Id); break;
                case AblStructureAnalyzer.MapKind:
                    if (CompleteStructureMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks();
        var lexicalRemaining = tasks.Count(x => plan.Lexical.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var remaining = tasks.Count(x => plan.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var mapState = tasks.Single(x => x.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, lexicalRemaining, remaining, mapState, cancellation.IsCancellationRequested,
            processed == maxTasks && mapState != "Resuelta", results, "Estructura local del subconjunto; no resoluciÃ³n de esquema, evaluaciÃ³n de reglas ni aceptaciÃ³n F0/F1.");
    }

    internal static IEnumerable<(string Id, EvidenceLocation Location, string Claim)> StructureItems(AblStructureDraft draft)
    {
        foreach (var d in draft.DataDeclarations ?? []) yield return (d.Id, d.Location, "Datos tipados sin binding: " + d.Kind + ": " + d.Name);
        foreach (var r in draft.Routines) yield return (r.Id, r.Header, "Cabecera textual " + r.Kind + ": " + r.Name);
        foreach (var d in draft.Declarations) yield return (d.Id, d.Location, "DeclaraciÃ³n textual " + d.Kind + ": " + d.Name);
        foreach (var c in draft.Calls) yield return (c.Id, c.Location, "Llamada candidata " + c.Kind + ": " + (c.Name ?? "desconocida"));
        foreach (var d in draft.DataReferences) yield return (d.Id, d.Location, "Referencia textual " + d.Operation + ": " + (d.TargetName ?? "desconocida") + "; esquema sin resolver");
    }

    public AblStructureResult CompleteStructureUnit(string id, string token, AblStructureDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblStructureAnalyzer.ExtractKind);
        var lexical = state.AblUnits.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentAbl(state, x.TaskId, x.Attempt) && x.Analysis.Complete);
        var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(x => x.Path == task.UnitPath);
        ValidateStructureDraft(draft, unit);
        var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in StructureItems(draft))
            evidence.Add(item.Id, AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location, Support.Extraido, item.Claim,
                task.Id, AblStructureAnalyzer.Version + "; estructura textual acotada; no actividad runtime ni polÃ­tica aprobada").Id);
        for (var i = 0; i < draft.Routines.Count; i++)
            if (draft.Routines[i].Body is { ByteLength: > 0 } body)
                evidence.Add("body:" + draft.Routines[i].Id, AddEvidenceInState(state, task.SnapshotId, unit.Path, body, Support.Extraido,
                    "Rango de cuerpo textual de " + draft.Routines[i].Name, task.Id, AblStructureAnalyzer.Version + "; delimitaciÃ³n de cuerpo").Id);
        for (var i = 0; i < draft.Diagnostics.Count; i++)
        {
            var diagnostic = draft.Diagnostics[i];
            if (diagnostic.Location is { ByteLength: > 0 } location)
                evidence.Add("diagnostic:" + i, AddEvidenceInState(state, task.SnapshotId, unit.Path, location, Support.Extraido,
                    diagnostic.Code + ": " + diagnostic.Message, task.Id, AblStructureAnalyzer.Version + "; diagnÃ³stico").Id);
        }
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(draft), lexical.Id);
        var result = new AblStructureResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation,
            unit.Path, unit.Sha256!, AblStructureAnalyzer.Version, lexical.Id, Now, draft, evidence);
        state.StructureUnits.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++)
            Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i, draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message,
                unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial,
            $"{AblStructureAnalyzer.Version}: {draft.Routines.Count} rutinas; {draft.Declarations.Count} declaraciones; {draft.Calls.Count} llamadas; {draft.DataReferences.Count} referencias de datos. {result.Id}", evidence.Values.ToList());
        return result;
    });

    private static bool CurrentStructure(WorkspaceState state, AblStructureResult result) => result.AdapterVersion == AblStructureAnalyzer.Version
        && CurrentAbl(state, result.TaskId, result.Attempt)
        && state.AblUnits.TryGetValue(result.LexicalResultId, out var lexical) && CurrentAbl(state, lexical.TaskId, lexical.Attempt);
    public List<AblResultView<AblStructureResult>> StructureUnits(bool all = false) => _store.Read(state => state.StructureUnits.Values
        .OrderBy(x => x.UnitPath, StringComparer.Ordinal).ThenBy(x => x.CreatedUtc).Select(x => new AblResultView<AblStructureResult>(x, CurrentStructure(state, x)))
        .Where(x => all || x.Current).ToList());
    public List<AblResultView<AblStructureMap>> StructureMaps(bool all = false) => _store.Read(state => state.StructureMaps.Values.OrderBy(x => x.CreatedUtc)
        .Select(x => new AblResultView<AblStructureMap>(x, CurrentStructureMap(state, x))).Where(x => all || x.Current).ToList());

    private static bool CurrentStructureMap(WorkspaceState state, AblStructureMap map) =>
        map.AdapterVersion == AblStructureAnalyzer.Version && CurrentAbl(state, map.TaskId, map.Attempt)
        && map.UnitResultIds.All(id => CurrentStructure(state, state.StructureUnits[id]));

    public static string StructureNodeId(AblStructureResult unit, string localId) => Wire.Id(unit.Id, localId);

    private static IEnumerable<AblStructureNode> StructureNodes(AblStructureResult unit)
    {
        foreach (var d in unit.Analysis.DataDeclarations ?? [])
            yield return new(StructureNodeId(unit, d.Id), "DataDeclaration:" + d.Kind, d.Name, unit.Id, d.Id, unit.EvidenceByItem[d.Id]);
        var main = AblStructureAnalyzer.MainScope;
        yield return new(StructureNodeId(unit, main), "Main", unit.UnitPath, unit.Id, main, null);
        foreach (var routine in unit.Analysis.Routines)
            yield return new(StructureNodeId(unit, routine.Id), routine.Kind.ToString(), routine.Name, unit.Id, routine.Id, unit.EvidenceByItem[routine.Id]);
        foreach (var declaration in unit.Analysis.Declarations)
            yield return new(StructureNodeId(unit, declaration.Id), declaration.Kind.ToString(), declaration.Name, unit.Id, declaration.Id, unit.EvidenceByItem[declaration.Id]);
    }

    public AblStructureMap? CompleteStructureMap(string id, string token, AblLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblStructureAnalyzer.MapKind);
            var units = state.StructureUnits.Values.Where(x => task.DependsOn.Contains(x.TaskId) && CurrentStructure(state, x) && x.Analysis.Complete)
                .OrderBy(x => x.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan salidas estructurales completas de las dependencias.");
            var graph = state.AblGraphs.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentAbl(state, x.TaskId, x.Attempt));
            return (Task: task, Units: units, Graph: graph, Snapshot: state.Snapshots[task.SnapshotId]);
        });
        var nodeCount = input.Units.Sum(x => 1L + x.Analysis.Routines.Count + x.Analysis.Declarations.Count + (x.Analysis.DataDeclarations?.Count ?? 0));
        var edgeCount = input.Units.Sum(x => (long)x.Analysis.Routines.Count + x.Analysis.Declarations.Count + x.Analysis.Calls.Count + x.Analysis.DataReferences.Count + (x.Analysis.DataDeclarations?.Sum(d => 1L + d.TargetNames.Count) ?? 0));
        if (nodeCount > limits.MaxGraphNodes || edgeCount > limits.MaxGraphEdges)
        { Finish(id, token, WorkState.Parcial, "Presupuesto del mapa estructural agotado; unidades conservadas."); return null; }
        var nodes = new List<AblStructureNode>(); var edges = new List<AblStructureEdge>();
        try
        {
            foreach (var unit in input.Units)
            {
                cancellation.ThrowIfCancellationRequested();
                string? Scope(string? scope) => scope is null ? null : StructureNodeId(unit, scope);
                void Edge(string? from, string? to, string kind, string? target, string item, EvidenceLocation location)
                    => edges.Add(new(from, to, kind, target, unit.Id, item, unit.EvidenceByItem[item], location));
                nodes.AddRange(StructureNodes(unit));
                foreach (var d in unit.Analysis.DataDeclarations ?? [])
                {
                    cancellation.ThrowIfCancellationRequested();
                    Edge(Scope(d.ParentId ?? d.ScopeId), StructureNodeId(unit, d.Id), d.ParentId is null ? "DeclaresDataSyntax" : d.Kind==AblDataDeclarationKind.Field?"ContainsField":"ContainsTypedClause", d.Name, d.Id, d.Location);
                    foreach (var target in d.TargetNames)
                        Edge(StructureNodeId(unit, d.Id), null, "UnresolvedDataTarget", target, d.Id, d.Location);
                }
                foreach (var routine in unit.Analysis.Routines)
                {
                    cancellation.ThrowIfCancellationRequested();
                    Edge(Scope(AblStructureAnalyzer.MainScope), StructureNodeId(unit, routine.Id), "Contains", routine.Name, routine.Id, routine.Header);
                }
                foreach (var declaration in unit.Analysis.Declarations)
                {
                    Edge(Scope(declaration.ScopeId), StructureNodeId(unit, declaration.Id), "Declares", declaration.Name, declaration.Id, declaration.Location);
                }
                foreach (var call in unit.Analysis.Calls)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string? to = call.RoutineId is null ? null : StructureNodeId(unit, call.RoutineId);
                    var kind = "Call:" + call.Binding;
                    if (call.Binding == AblLocalBinding.External)
                    {
                        var candidate = input.Graph.Edges.SingleOrDefault(x => x.From == unit.UnitPath && x.Location == call.Location && x.Binding == AblBinding.CandidateInInventory);
                        var target = input.Units.SingleOrDefault(x => x.UnitPath == candidate?.To);
                        if (target is not null) { to = StructureNodeId(target, AblStructureAnalyzer.MainScope); kind = "ExternalCandidate"; }
                    }
                    Edge(Scope(call.ScopeId), to, kind, call.Name, call.Id, call.Location);
                }
                foreach (var data in unit.Analysis.DataReferences)
                    Edge(Scope(data.ScopeId), data.BufferDeclarationId is null ? null : StructureNodeId(unit, data.BufferDeclarationId), "Data:" + data.Operation,
                        data.TargetName, data.Id, data.Location);
            }
            var graph = nodes.ToDictionary(x => x.Id, x => new WorkItem { Id = x.Id }, StringComparer.Ordinal);
            foreach (var edge in edges.Where(x => x.Kind == "Call:UniqueLocalDefinition" && x.From is not null && x.To is not null)) graph[edge.From!].DependsOn.Add(edge.To!);
            var cycles = DependencyGraph.Cycles(graph);
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblStructureAnalyzer.MapKind);
                Wire.Require(input.Units.All(x => CurrentStructure(state, x)) && CurrentAbl(state, input.Graph.TaskId, input.Graph.Attempt), "Entradas del mapa estructural cambiaron durante la construcciÃ³n.");
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(nodes), Wire.Encode(edges));
                var result = new AblStructureMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation,
                    AblStructureAnalyzer.Version, Now, input.Graph.Id, input.Units.Select(x => x.Id).ToList(), nodes, edges, cycles, limits);
                state.StructureMaps.Add(result.Id, result);
                for (var i = 0; i < cycles.Count; i++)
                    Add(state, input.Snapshot, "abl.ciclo.v1", resultId + ":" + i, "Ciclo de coincidencias locales de llamada; no ejecuciÃ³n demostrada.",
                        null, [task.Id], 10, "Revisar ciclo local; sin propagaciÃ³n semÃ¡ntica implementada.");
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa estructural {resultId}: {nodes.Count} nodos, {edges.Count} relaciones, {cycles.Count} ciclos locales.",
                    edges.Select(x => x.EvidenceId).Distinct(StringComparer.Ordinal).ToList());
                return result;
            });
        }
        catch (OperationCanceledException)
        { Finish(id, token, WorkState.Parcial, "Mapa estructural cancelado; no se publica como completo."); return null; }
    }

    internal static void ValidateStructureDraft(AblStructureDraft draft, InventoryEntry unit)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Routines is not null && draft.Declarations is not null && draft.Calls is not null && draft.DataReferences is not null
            && draft.Diagnostics is not null, "Colecciones estructurales nulas.");
        bool Valid(EvidenceLocation loc) => loc.ByteOffset >= 0 && loc.ByteLength > 0 && loc.ByteLength <= unit.Bytes && loc.ByteOffset <= unit.Bytes - loc.ByteLength;
        var items = StructureItems(draft).ToList();
        Wire.Require(items.Count <= draft.Limits.MaxItems && items.Select(x => x.Id).Distinct().Count() == items.Count
            && draft.Tokens >= 0 && draft.Tokens <= draft.TextLimits.MaxTokens, "Entidades estructurales duplicadas o fuera de presupuesto.");
        Wire.Require(items.All(x => !string.IsNullOrWhiteSpace(x.Id) && Valid(x.Location)), "Localizador estructural fuera de bytes inventariados.");
        var routines = draft.Routines.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var declarations = draft.Declarations.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var definitionCounts = draft.Routines.Where(x => x.IsDefinition && x.Closed).GroupBy(x => x.Kind + ":" + x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.Count(), StringComparer.OrdinalIgnoreCase);
        bool Scope(string? scope) => scope is null || scope == AblStructureAnalyzer.MainScope || routines.ContainsKey(scope);
        var typed = (draft.DataDeclarations ?? []).ToDictionary(d => d.Id, StringComparer.Ordinal);
        foreach (var d in typed.Values)
        {
            Wire.Require(Enum.IsDefined(d.Kind) && Scope(d.ScopeId) && !string.IsNullOrWhiteSpace(d.Name) && d.TargetNames is not null
                && d.TargetNames.All(t => !string.IsNullOrWhiteSpace(t)) && !draft.LocalBindingSafe, "Invalid typed data or unsafe binding promotion.");
            var childKind=d.Kind is AblDataDeclarationKind.Field or AblDataDeclarationKind.BeforeTable or AblDataDeclarationKind.Index or AblDataDeclarationKind.DataRelation;
            Wire.Require(childKind ? d.ParentId is not null && typed.TryGetValue(d.ParentId, out var parent)
                && parent.Kind == (d.Kind==AblDataDeclarationKind.DataRelation?AblDataDeclarationKind.Dataset:AblDataDeclarationKind.TempTable) && d.ScopeId is null && (d.Kind!=AblDataDeclarationKind.Field||d.TypeName is not null)
                && d.Location.ByteOffset >= parent.Location.ByteOffset && d.Location.ByteOffset + d.Location.ByteLength <= parent.Location.ByteOffset + parent.Location.ByteLength
                : d.ParentId is null, "Typed field lacks its exact containing table.");
            bool Inside(EvidenceLocation location)=>Valid(location)&&ContainsTypedRange(d.Location,location);
            Wire.Require(d.Options is null||d.Options.Count<=4&&d.Options.All(o=>!string.IsNullOrWhiteSpace(o.Kind)&&Inside(o.Location)),"Invalid typed option range/count.");
            Wire.Require(d.Kind==AblDataDeclarationKind.Index?d.IndexFields is {Count:>0}&&d.IndexFields.Count<=draft.Limits.MaxItems&&d.IndexFields.All(f=>Inside(f.Location))
                &&d.TargetNames.SequenceEqual(d.IndexFields.Select(f=>f.Name)):d.IndexFields is null,"Invalid typed index fields.");
            Wire.Require(d.Kind==AblDataDeclarationKind.DataRelation?d.RelationFields is {Count:>0}&&d.RelationFields.Count<=draft.Limits.MaxItems&&d.RelationFields.All(f=>Inside(f.Location))&&d.TargetNames.Count==2:d.RelationFields is null,"Invalid typed relation fields.");
        }
        foreach (var routine in draft.Routines)
        {
            Wire.Text(routine.Name, "nombre de rutina");
            Wire.Require(routine.Body is null || Valid(routine.Body) && routine.Body.ByteOffset >= routine.Header.ByteOffset + routine.Header.ByteLength,
                "Cuerpo de rutina fuera de rango.");
            Wire.Require(!routine.Closed || !routine.IsDefinition || routine.Body is not null, "DefiniciÃ³n cerrada sin cuerpo.");
        }
        foreach (var declaration in draft.Declarations) Wire.Require(Scope(declaration.ScopeId), "DeclaraciÃ³n con Ã¡mbito inexistente.");
        foreach (var declaration in draft.Declarations.Where(d => d.DeclaringClass is not null))
            Wire.Require(declaration.Kind == AblDeclarationKind.Variable && declaration.ScopeId is null
                && !string.IsNullOrWhiteSpace(declaration.DeclaringClass) && declaration.DeclaringClass.Length <= 3074
                && !draft.LocalBindingSafe && draft.Diagnostics.Any(d => d.Code == "STRUCT_CLASS_MEMBER_SCOPE" && d.Location == declaration.Location),
                "Class member requires nominal provenance; global binding prohibited.");
        foreach (var declaration in draft.Declarations.Where(d => d.TargetKind is not null))
            Wire.Require(declaration.TargetKind == "TemporaryTable" && declaration.Kind == AblDeclarationKind.Buffer
                && (declaration.TargetName is null || AblDynamicAnalyzer.Simple(declaration.TargetName)), "Invalid explicit temporal buffer target.");
        foreach (var field in typed.Values.Where(d => d.TypeName == "LIKE"))
            Wire.Require(field.Kind == AblDataDeclarationKind.Field && field.TargetNames.Count == 1 && AblDataAnalyzer.Name(field.TargetNames[0])
                && field.Options?.Count(o => o.Kind == "LIKE" && o.ValueKind == "word" && o.Value == field.TargetNames[0]) == 1,
                "FIELD LIKE requires nominal syntax provenance; LIKE is not its effective type.");
        foreach (var call in draft.Calls)
        {
            Wire.Require(Scope(call.ScopeId), "Llamada con Ã¡mbito inexistente.");
            var target = call.RoutineId is null ? null : routines.GetValueOrDefault(call.RoutineId);
            Wire.Require(call.Binding != AblLocalBinding.UniqueLocalDefinition || draft.Complete && draft.LocalBindingSafe && call.ScopeId is not null
                && target is { IsDefinition: true, Closed: true } && target.Name.Equals(call.Name, StringComparison.OrdinalIgnoreCase)
                && target.Kind == (call.Kind == AblCallKind.Run ? AblRoutineKind.Procedure : AblRoutineKind.Function)
                && definitionCounts.GetValueOrDefault(target.Kind + ":" + target.Name) == 1, "Coincidencia local sin definiciÃ³n inequÃ­voca.");
            Wire.Require(call.Binding == AblLocalBinding.UniqueLocalDefinition || call.RoutineId is null, "Llamada no resuelta con destino inventado.");
        }
        foreach (var data in draft.DataReferences)
            Wire.Require(Scope(data.ScopeId) && (data.BufferDeclarationId is null || draft.LocalBindingSafe
                && declarations.TryGetValue(data.BufferDeclarationId, out var buffer) && buffer.Kind == AblDeclarationKind.Buffer && buffer.DetailsComplete
                && buffer.Name.Equals(data.TargetName?.Split('.')[0], StringComparison.OrdinalIgnoreCase)
                && (buffer.ScopeId == data.ScopeId || buffer.ScopeId == AblStructureAnalyzer.MainScope)), "AsociaciÃ³n de buffer sin declaraciÃ³n textual.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "DiagnÃ³stico estructural fuera de bytes.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Parcialidad estructural sin diagnÃ³stico.");
    }
}
