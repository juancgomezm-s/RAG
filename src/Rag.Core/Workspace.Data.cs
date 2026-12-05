namespace Rag.Core;

public sealed partial class Workspace
{
    public AblDataPlan PrepareData(string sourceId, IEnumerable<string> schemaUnits, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var schema = PrepareSchema(sourceId, schemaUnits, expectedSnapshotId, expectedGeneration); var control = PrepareControl(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            var lexical = schema.Structure.Lexical;
            Wire.Require(lexical.SnapshotId == control.Lexical.SnapshotId && lexical.Generation == control.Lexical.Generation
                && state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation, "Cambió activación al preparar accesos a datos.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = schema.Structure.UnitTaskIds.Select(id => Add(state, snapshot, AblDataAnalyzer.ExtractKind, AnalysisDependencyKey([id]),
                "Accesos textuales de datos " + AblDataAnalyzer.Version, state.Tasks[id].UnitPath, [id], 2, null).Id).ToList();
            var dependencies = units.Concat([schema.MapTaskId, control.MapTaskId]).ToList();
            var map = Add(state, snapshot, AblDataAnalyzer.MapKind, AnalysisDependencyKey(dependencies),
                "Accesos/candidatos de datos y dependencias de expresión; contexto textual, sin efectos ejecutados.", null,
                dependencies, 1, null); return new AblDataPlan(schema, control, units, map.Id);
        });
    }
    public AblDataRunReport RunData(string sourceId, IEnumerable<string> schemaUnits, int maxTasks = 100, AblLimits? textLimits = null,
        AblStructureLimits? structureLimits = null, AblSchemaLimits? schemaLimits = null, AblControlLimits? controlLimits = null,
        AblDataLimits? limits = null, string owner = "data-local", int leaseSeconds = 300, CancellationToken cancellation = default, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); structureLimits ??= new(); schemaLimits ??= new(); controlLimits ??= new(); limits ??= new();
        textLimits.Validate(); structureLimits.Validate(); schemaLimits.Validate(); controlLimits.Validate(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(maxTasks is >= 1 and <= 10000 && leaseSeconds is >= 1 and <= 86400, "Presupuesto/lease de accesos inválido.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareData(sourceId, schemaUnits, expectedSnapshotId, expectedGeneration); var upstream = RunSchema(sourceId, plan.Schema.SchemaUnitPaths, maxTasks, textLimits, structureLimits, schemaLimits, owner, leaseSeconds, cancellation, expectedSnapshotId, expectedGeneration);
        Wire.Require(upstream.Plan.Structure.Lexical.SnapshotId == plan.Schema.Structure.Lexical.SnapshotId && upstream.Plan.Structure.Lexical.Generation == plan.Schema.Structure.Lexical.Generation, "Cambió activación durante esquema de datos.");
        var processed = upstream.Processed; var results = upstream.Results.ToList();
        if (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var control = RunControl(sourceId, maxTasks - processed, textLimits, controlLimits, owner, leaseSeconds, cancellation, expectedSnapshotId, expectedGeneration);
            Wire.Require(control.Plan.Lexical.SnapshotId == plan.Control.Lexical.SnapshotId && control.Plan.Lexical.Generation == plan.Control.Lexical.Generation, "Cambió activación durante control de datos.");
            processed += control.Processed; results.AddRange(control.Results);
        }
        var ids = plan.UnitTaskIds.Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(t => ids.Contains(t.Task.Id) && t.EffectiveState == WorkState.Pendiente); if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id); if (claim is null) continue;
            if (claim.Kind == AblDataAnalyzer.ExtractKind)
            {
                var structure = _store.Read(state => state.StructureUnits.Values.Single(u => claim.DependsOn.Contains(u.TaskId) && CurrentStructure(state, u) && u.Analysis.Complete));
                var snapshot = GetSnapshot(claim.SnapshotId); var unit = snapshot.Entries.Single(e => e.Path == claim.UnitPath);
                results.Add(CompleteData(claim.Id, claim.ClaimToken!, new AblDataAnalyzer().Analyze(snapshot, unit, structure, textLimits, limits, cancellation)).Id);
            }
            else if (CompleteDataMap(claim.Id, claim.ClaimToken!, limits, cancellation) is { } map) results.Add(map.Id);
            processed++;
        }
        var tasks = Tasks(); var mapState = tasks.Single(t => t.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, tasks.Count(t => plan.UnitTaskIds.Contains(t.Task.Id) && t.EffectiveState != WorkState.Resuelta), mapState,
            cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta", results,
            "Accesos textuales, candidatos de esquema y dependencias de expresión; no valores/guardas evaluados, reaching definitions, efectos de BD o aceptación F0/F1/F2.");
    }
    internal static IEnumerable<(string Id, EvidenceLocation Location)> DataItems(AblDataDraft draft)
    {
        if (draft.TableInterface is { } syntax)
        {
            foreach (var f in syntax.Formals) yield return (f.Id, f.Location);
            foreach (var call in syntax.Runs)
            { yield return (call.Id, call.Location); foreach (var a in call.Arguments) yield return (a.Id, a.Location); }
        }
        foreach (var statement in draft.Statements)
        {
            yield return (statement.Id, statement.Location);
            foreach (var field in statement.CopySelection?.Fields ?? []) yield return (field.Id, field.Location);
            if (statement.Predicate is { } predicate) yield return ("predicate:" + statement.Id, predicate);
            if (statement.Ordering is { } ordering) yield return ("ordering:" + statement.Id, ordering);
        }
        foreach (var access in draft.Accesses) yield return (access.Id, access.Location);
    }
    public AblDataResult CompleteData(string id, string token, AblDataDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblDataAnalyzer.ExtractKind);
        var structure = state.StructureUnits.Values.Single(u => task.DependsOn.Contains(u.TaskId) && CurrentStructure(state, u) && u.Analysis.Complete);
        var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(e => e.Path == task.UnitPath);
        ValidateDataDraft(draft, unit, structure);
        var evidence = DataItems(draft).ToDictionary(item => item.Id, item => AddEvidenceInState(state, task.SnapshotId, unit.Path, item.Location, Support.Extraido,
            "Ocurrencia textual de acceso/predicado/ordenación; sin valor ni efecto ejecutado.", task.Id, AblDataAnalyzer.Version).Id, StringComparer.Ordinal);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), structure.Id, Wire.Encode(draft));
        var result = new AblDataResult(resultId, task.Id, task.Attempts, snapshot.Id, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblDataAnalyzer.Version, structure.Id, Now, draft, evidence); state.DataUnits.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++) Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i,
            draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial, $"{AblDataAnalyzer.Version}: {draft.Statements.Count} sentencias, {draft.Accesses.Count} accesos; {resultId}.", evidence.Values.ToList()); return result;
    });
    private static bool CurrentData(WorkspaceState state, AblDataResult result) =>
        (result.AdapterVersion == AblDataAnalyzer.Version && state.Tasks.TryGetValue(result.TaskId, out var currentTask)
            && currentTask.Kind == AblDataAnalyzer.ExtractKind
)
        && CurrentAbl(state, result.TaskId, result.Attempt)
        && state.StructureUnits.TryGetValue(result.StructureResultId, out var structure) && CurrentStructure(state, structure);
    private static bool CurrentDataMap(WorkspaceState state, AblDataMap map) =>
        (map.AdapterVersion == AblDataAnalyzer.Version && state.Tasks.TryGetValue(map.TaskId, out var currentTask)
            && currentTask.Kind == AblDataAnalyzer.MapKind
)
        && CurrentAbl(state, map.TaskId, map.Attempt)
        && map.UnitResultIds.All(id => CurrentData(state, state.DataUnits[id])) && CurrentSchemaMap(state, state.SchemaMaps[map.SchemaMapId])
        && CurrentControlMap(state, state.ControlMaps[map.ControlMapId]);
    public List<AblResultView<AblDataResult>> DataUnits(bool all = false) => _store.Read(state => state.DataUnits.Values.OrderBy(u => u.UnitPath, StringComparer.Ordinal).ThenBy(u => u.CreatedUtc)
        .Select(u => new AblResultView<AblDataResult>(u, CurrentData(state, u))).Where(u => all || u.Current).ToList());
    public List<AblResultView<AblDataMap>> DataMaps(bool all = false) => _store.Read(state => state.DataMaps.Values.OrderBy(m => m.CreatedUtc)
        .Select(m => new AblResultView<AblDataMap>(m, CurrentDataMap(state, m))).Where(m => all || m.Current).ToList());
    public AblDataMap? CompleteDataMap(string id, string token, AblDataLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblDataAnalyzer.MapKind);
            var units = state.DataUnits.Values.Where(u => task.DependsOn.Contains(u.TaskId) && CurrentData(state, u) && u.Analysis.Complete).OrderBy(u => u.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 2, "Faltan extracciones completas de accesos.");
            var schema = state.SchemaMaps.Values.Single(m => task.DependsOn.Contains(m.TaskId) && CurrentSchemaMap(state, m));
            var control = state.ControlMaps.Values.Single(m => task.DependsOn.Contains(m.TaskId) && CurrentControlMap(state, m)); return (State: state, Units: units, Schema: schema, Control: control);
        });
        try
        {
            var graph = AblDataGraphBuilder.BuildV3(input.State, input.Units, input.Schema, input.Control, limits, cancellation); cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblDataAnalyzer.MapKind);
                Wire.Require(input.Units.All(u => CurrentData(state, u)) && CurrentSchemaMap(state, input.Schema) && CurrentControlMap(state, input.Control), "Entradas de datos cambiaron durante mapa.");
                var bindings = graph.Bindings.Select(binding => binding with { EvidenceId = AddEvidenceInState(state, task.SnapshotId, state.Evidence[binding.SourceEvidenceId].UnitPath,
                    state.Evidence[binding.SourceEvidenceId].Location, Support.Inferido, "Acceso nominal candidato " + binding.Id + ": " + binding.Status + "; no efecto ejecutado.", task.Id, AblDataAnalyzer.Version).Id }).ToList();
                var byId = bindings.ToDictionary(b => b.Id, StringComparer.Ordinal);
                graph = new(bindings, graph.Dependencies.Select(dependency => dependency with { EvidenceId = AddEvidenceInState(state, task.SnapshotId,
                    state.Evidence[byId[dependency.ToBindingId].SourceEvidenceId].UnitPath, state.Evidence[byId[dependency.ToBindingId].SourceEvidenceId].Location,
                    Support.Inferido, "Dependencia textual de expresión " + dependency.Id + "; sin valor, conversión u orden efectivo.", task.Id, AblDataAnalyzer.Version).Id }).ToList());
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), input.Schema.Id, input.Control.Id, Wire.Encode(graph));
                var result = new AblDataMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblDataAnalyzer.Version, Now,
                    input.Schema.Id, input.Control.Id, input.Units.Select(u => u.Id).ToList(), graph, limits); state.DataMaps.Add(result.Id, result);
                foreach (var binding in bindings.Where(b => b.Status != "LocalDeclaration")) Add(state, state.Snapshots[task.SnapshotId], "abl.hueco.v1", result.Id + ":" + binding.Id,
                    "Acceso de datos " + binding.Status + ": " + string.Join(", ", binding.Reasons), state.DataUnits[binding.UnitResultId].UnitPath, [task.Id], 10,
                    "Confirmar esquema/contexto/estado de buffer y efectos sin ejecutar reglas inferidas.");
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa de datos {resultId}: {bindings.Count} accesos, {graph.Dependencies.Count} dependencias potenciales.",
                    bindings.Select(b => b.EvidenceId).Concat(graph.Dependencies.Select(d => d.EvidenceId)).ToList()); return result;
            });
        }
        catch (AblDataBudgetException ex) { Finish(id, token, WorkState.Parcial, ex.Message + " Entradas conservadas; sin publicar mapa parcial."); return null; }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa de datos cancelado; no publica salida interrumpida."); return null; }
    }
    private static AblDataMap RequireDataMap(WorkspaceState state, string mapId)
    { Wire.Require(state.DataMaps.TryGetValue(mapId, out var map) && CurrentDataMap(state, map), "Mapa de datos desconocido/obsoleto."); return map; }
    public List<AblDataBinding> DataAccesses(string mapId, string? unitPath = null) => _store.Read(state =>
    {
        var map = RequireDataMap(state, mapId); if (unitPath is not null) Wire.Require(map.UnitResultIds.Any(id => state.DataUnits[id].UnitPath == unitPath), "Unidad fuera del mapa de datos.");
        return map.Graph.Bindings.Where(b => unitPath is null || state.DataUnits[b.UnitResultId].UnitPath == unitPath).ToList();
    });
    public AblDataLookup DataLookup(string mapId, string kind, string name) => _store.Read(state =>
    {
        Wire.Require(kind is "Table" or "Field" && AblDataAnalyzer.Name(name), "Consulta de objeto de datos inválida.");
        var map = RequireDataMap(state, mapId); var schema = state.SchemaMaps[map.SchemaMapId];
        var tableNames = schema.Objects.Where(o => o.Definition.Kind == "Table").ToDictionary(o => o.UnitResultId + "|" + o.LocalId,
            o => (o.Definition.Database is null ? "" : o.Definition.Database + ".") + o.Definition.Name, StringComparer.Ordinal);
        var objects = schema.Objects.Where(o => o.Definition.Kind == kind && (o.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || (kind == "Table" ? (o.Definition.Database is null ? "" : o.Definition.Database + ".") + o.Definition.Name
                : tableNames[o.UnitResultId + "|" + o.Definition.ParentId] + "." + o.Definition.Name).Equals(name, StringComparison.OrdinalIgnoreCase)
            || kind == "Field" && (tableNames[o.UnitResultId + "|" + o.Definition.ParentId].Split('.').Last() + "." + o.Definition.Name).Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        var ids = objects.Select(o => o.Id).ToHashSet(StringComparer.Ordinal);
        return new AblDataLookup(map.Id, objects, map.Graph.Bindings.Where(b => b.CandidateIds.Any(ids.Contains)).ToList(), "Usos nominales candidatos del esquema seleccionado; sin esquema desplegado o efectos ejecutados.");
    });
    public AblDataContext DataContext(string mapId, string accessId, int maxParents = 128) => _store.Read(state =>
    {
        var map = RequireDataMap(state, mapId); var binding = map.Graph.Bindings.SingleOrDefault(b => b.Id == accessId); Wire.Require(binding is not null, "Acceso ajeno al mapa de datos.");
        var unit = state.DataUnits[binding.UnitResultId]; var access = unit.Analysis.Accesses.Single(a => a.Id == binding.AccessId); var statement = unit.Analysis.Statements.Single(s => s.Id == binding.StatementId);
        return new AblDataContext(map.Id, binding, statement, ControlContextInState(state, map.ControlMapId, unit.UnitPath, access.Location.ByteOffset, maxParents),
            map.Graph.Dependencies.Where(d => d.FromBindingId == binding.Id || d.ToBindingId == binding.Id).ToList(), "Contexto textual de acceso; no predicados evaluados, transacción/rollback efectivos, locks adquiridos o ejecución AVM.");
    });
}
