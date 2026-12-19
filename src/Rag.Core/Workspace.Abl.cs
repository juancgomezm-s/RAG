namespace Rag.Core;

public sealed partial class Workspace
{
    public AblPlan PrepareAbl(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null) => _store.Update(state =>
    {
        Wire.Require(state.Latest.ContainsKey(sourceId), "Fuente no inventariada.");
        RequireSourceActivation(state, sourceId, expectedSnapshotId, expectedGeneration);
        var snapshot = state.Snapshots[state.Latest[sourceId]];
        var units = snapshot.Entries.Where(x => x.State == EntryState.Incluida && AblAnalyzer.Supports(x.Path))
            .OrderBy(x => x.Path, StringComparer.Ordinal).Select(unit => Add(state, snapshot, AblAnalyzer.ExtractKind, unit.Path,
                "Extracción ABL textual acotada " + AblAnalyzer.Version, unit.Path, [], 5, null).Id).ToList();
        var graph = Add(state, snapshot, AblAnalyzer.GraphKind, "inventario", "Mapa de referencias textuales; no flujo ejecutable ni preprocesado.",
            null, units, 1, null);
        return new AblPlan(sourceId, snapshot.Id, state.SourceGenerations[sourceId], units, graph.Id);
    });

    public AblRunReport RunAbl(string sourceId, int maxTasks = 100, AblLimits? limits = null,
        string owner = "abl-local", int leaseSeconds = 300, CancellationToken cancellation = default,
        string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        Wire.Require(maxTasks is >= 1 and <= 10000, "Presupuesto de tareas fuera de 1..10000.");
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease fuera de 1..86400 segundos.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareAbl(sourceId, expectedSnapshotId, expectedGeneration);
        RecoverExpired();
        var ids = plan.UnitTaskIds.Append(plan.GraphTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>(); var processed = 0;
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(x => ids.Contains(x.Task.Id) && x.EffectiveState == WorkState.Pendiente);
            if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id);
            if (claim is null) continue;
            if (claim.Kind == AblAnalyzer.ExtractKind)
            {
                var snapshot = GetSnapshot(claim.SnapshotId);
                var unit = snapshot.Entries.Single(x => x.Path == claim.UnitPath);
                var draft = new AblAnalyzer().Analyze(snapshot, unit, limits, cancellation);
                results.Add(CompleteAblUnit(claim.Id, claim.ClaimToken!, draft).Id);
            }
            else if (CompleteAblGraph(claim.Id, claim.ClaimToken!, limits, cancellation) is { } graph) results.Add(graph.Id);
            processed++;
        }
        var tasks = Tasks();
        var remaining = tasks.Count(x => plan.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var graphState = tasks.Single(x => x.Task.Id == plan.GraphTaskId).EffectiveState;
        return new(plan, processed, cancellation.IsCancellationRequested,
            processed == maxTasks && (remaining > 0 || graphState != WorkState.Resuelta), remaining, graphState.ToString(), results,
            "Solo extracción léxica y candidatos del inventario; diagnósticos y revisión integral quedan abiertos. No acredita ejecución, reglas ni F0/F1.");
    }

    private WorkItem RequireAblClaim(WorkspaceState state, string id, string token, string kind)
    {
        var task = TaskById(state, id);
        Wire.Require(task.Kind == kind && task.State == WorkState.EnCurso && task.ClaimToken == token && task.LeaseUntilUtc > Now
            && state.Latest.GetValueOrDefault(task.SourceId) == task.SnapshotId && state.SourceGenerations[task.SourceId] == task.Generation
            && Blockers(state, task).Count == 0, "Claim ABL vencido, obsoleto, bloqueado o de otro tipo; se rechaza la salida.");
        return task;
    }

    public AblUnitResult CompleteAblUnit(string id, string token, AblDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblAnalyzer.ExtractKind);
        var snapshot = SnapshotById(state, task.SnapshotId);
        var unit = snapshot.Entries.Single(x => x.Path == task.UnitPath && x.State == EntryState.Incluida);
        Wire.Require(AblAnalyzer.Supports(unit.Path), "Unidad no soportada por el adaptador.");
        ValidateAblDraft(draft, unit);
        var evidence = new List<string>();
        foreach (var reference in draft.References)
            evidence.Add(AddEvidenceInState(state, snapshot.Id, unit.Path, reference.Location, Support.Extraido,
                "Referencia textual " + reference.Kind + ": " + (reference.Target ?? "destino desconocido"), task.Id,
                AblAnalyzer.Version + "; bytes verificados contra inventario; no acredita actividad ni política de negocio").Id);
        foreach (var diagnostic in draft.Diagnostics)
        {
            if (diagnostic.Location is { ByteLength: > 0 } location)
                evidence.Add(AddEvidenceInState(state, snapshot.Id, unit.Path, location, Support.Extraido,
                    "Diagnóstico " + diagnostic.Code + ": " + diagnostic.Message, task.Id, AblAnalyzer.Version + "; diagnóstico textual").Id);
        }
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(draft));
        var result = new AblUnitResult(resultId, task.Id, task.Attempts, snapshot.Id, task.ProfileId, task.Generation,
            unit.Path, unit.Sha256!, AblAnalyzer.Version, Now, draft, evidence);
        state.AblUnits.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++)
        {
            var diagnostic = draft.Diagnostics[i];
            Add(state, snapshot, "abl.hueco.v1", result.Id + ":" + i, diagnostic.Code + ": " + diagnostic.Message,
                unit.Path, [task.Id], 10, diagnostic.Message);
        }
        var outcome = draft.Complete ? WorkState.Resuelta : WorkState.Parcial;
        SetAblOutcome(task, outcome, $"{AblAnalyzer.Version}: {draft.References.Count} referencias textuales; {draft.Diagnostics.Count} diagnósticos. Resultado {result.Id}.", evidence);
        return result;
    });

    internal static void ValidateAblDraft(AblDraft draft, InventoryEntry unit)
    {
        draft.Limits.Validate();
        Wire.Require(draft.Tokens >= 0 && draft.Tokens <= draft.Limits.MaxTokens && draft.References.Count <= draft.Limits.MaxReferences,
            "Salida ABL excede su contrato de presupuesto.");
        bool Valid(EvidenceLocation location) => location.ByteOffset >= 0 && location.ByteLength > 0 && location.ByteLength <= unit.Bytes
            && location.ByteOffset <= unit.Bytes - location.ByteLength;
        foreach (var reference in draft.References)
            Wire.Require(Valid(reference.Location) && (reference.Target?.Length ?? 0) <= 4096, "Referencia ABL fuera de los bytes inventariados.");
        foreach (var diagnostic in draft.Diagnostics)
        {
            Wire.Text(diagnostic.Code, "código de diagnóstico"); Wire.Text(diagnostic.Message, "diagnóstico");
            Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "Diagnóstico ABL fuera de los bytes inventariados.");
        }
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Salida parcial ABL sin motivo.");
    }

    private void SetAblOutcome(WorkItem task, WorkState outcome, string result, List<string> evidence)
    {
        task.State = outcome; task.Result = result; task.EvidenceIds = evidence.Distinct(StringComparer.Ordinal).ToList();
        task.History.Add(new(Now, "resultado-adaptador", outcome + ": " + result)); ClearClaim(task);
    }

    private static bool CurrentAbl(WorkspaceState state, string taskId, int attempt)
    {
        var task = state.Tasks[taskId];
        return task.Attempts == attempt && (task.State is WorkState.Resuelta or WorkState.Parcial)
            && state.Latest.GetValueOrDefault(task.SourceId) == task.SnapshotId && state.SourceGenerations[task.SourceId] == task.Generation;
    }

    public List<AblResultView<AblUnitResult>> AblUnits(bool all = false) => _store.Read(state => state.AblUnits.Values
        .OrderBy(x => x.UnitPath, StringComparer.Ordinal).ThenBy(x => x.CreatedUtc).Select(x => new AblResultView<AblUnitResult>(x, CurrentAbl(state, x.TaskId, x.Attempt)))
        .Where(x => all || x.Current).ToList());

    public List<AblResultView<AblGraphResult>> AblGraphs(bool all = false) => _store.Read(state => state.AblGraphs.Values
        .OrderBy(x => x.CreatedUtc).Select(x => new AblResultView<AblGraphResult>(x, CurrentAbl(state, x.TaskId, x.Attempt)))
        .Where(x => all || x.Current).ToList());

    public AblGraphResult? CompleteAblGraph(string id, string token, AblLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        // La construcción ocurre fuera del bloqueo de almacenamiento; el commit vuelve a comprobar dependencias y token.
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblAnalyzer.GraphKind);
            var units = task.DependsOn.Select(dependency => state.AblUnits.Values.Single(x => x.TaskId == dependency
                && CurrentAbl(state, x.TaskId, x.Attempt) && x.Analysis.Complete)).OrderBy(x => x.UnitPath, StringComparer.Ordinal).ToList();
            return (Snapshot: state.Snapshots[task.SnapshotId], Units: units);
        });
        var edges = new List<AblEdge>();
        var nodes = input.Units.Select(x => x.UnitPath).ToList();
        if (nodes.Count > limits.MaxGraphNodes || input.Units.Sum(x => (long)x.Analysis.References.Count) > limits.MaxGraphEdges)
        { Finish(id, token, WorkState.Parcial, "Presupuesto del mapa agotado; salidas de unidades conservadas, mapa sin publicar."); return null; }
        var graph = nodes.ToDictionary(x => x, x => new WorkItem { Id = x }, StringComparer.Ordinal);
        try
        {
            foreach (var unit in input.Units)
            for (var i = 0; i < unit.Analysis.References.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var reference = unit.Analysis.References[i];
                var (target, binding) = Bind(input.Snapshot, reference, graph.Keys);
                edges.Add(new(unit.UnitPath, target, reference.Kind, reference.Target, binding, reference.Location,
                    unit.Id, unit.EvidenceIds[i], reference.ContextDependent));
                if (target is not null) graph[unit.UnitPath].DependsOn.Add(target);
            }
        }
        catch (OperationCanceledException)
        {
            Finish(id, token, WorkState.Parcial, "Construcción del mapa cancelada; no se publica como completo."); return null;
        }
        var cycles = DependencyGraph.Cycles(graph);
        if (cancellation.IsCancellationRequested)
        { Finish(id, token, WorkState.Parcial, "Construcción del mapa cancelada; no se publica como completo."); return null; }
        return _store.Update(state =>
        {
            var task = RequireAblClaim(state, id, token, AblAnalyzer.GraphKind);
            Wire.Require(input.Units.All(x => CurrentAbl(state, x.TaskId, x.Attempt)), "Cambió una salida ABL durante la construcción del mapa.");
            var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(edges));
            var result = new AblGraphResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation,
                AblAnalyzer.Version, Now, input.Units.Select(x => x.Id).ToList(), nodes, edges, cycles, limits);
            state.AblGraphs.Add(result.Id, result);
            for (var i = 0; i < edges.Count; i++)
                if (edges[i].Binding != AblBinding.CandidateInInventory)
                    Add(state, input.Snapshot, "abl.hueco.v1", result.Id + ":edge:" + i,
                        "Referencia sin enlazar: " + edges[i].Binding, edges[i].From, [task.Id], 10,
                        "Solo se consultó el inventario; destino o configuración no resueltos.");
            for (var i = 0; i < cycles.Count; i++)
                Add(state, input.Snapshot, "abl.ciclo.v1", result.Id + ":cycle:" + i,
                    "Ciclo de referencias textuales entre unidades; no demuestra recursión ejecutada.", null, [task.Id], 10,
                    "Requiere revisión del ciclo; no se expande indefinidamente.");
            foreach (var unit in input.Snapshot.Entries.Where(x => x.State == EntryState.Incluida && !AblAnalyzer.Supports(x.Path)))
                Add(state, input.Snapshot, "abl.hueco.v1", result.Id + ":unsupported:" + unit.Path,
                    "Extensión fuera del adaptador ABL textual.", unit.Path, [task.Id], 10, "Unidad inventariada sin análisis estructural soportado.");
            SetAblOutcome(task, WorkState.Resuelta, $"Mapa textual {result.Id}: {nodes.Count} unidades; {edges.Count} referencias; {cycles.Count} ciclos conocidos.",
                edges.Select(x => x.EvidenceId).Distinct(StringComparer.Ordinal).ToList());
            return result;
        });
    }

    internal static (string? Target, AblBinding Binding) Bind(Snapshot snapshot, AblReference reference, IEnumerable<string> nodes)
    {
        if (reference.Kind is AblReferenceKind.Dynamic or AblReferenceKind.Preprocessor) return (null, AblBinding.Dynamic);
        if (reference.Kind == AblReferenceKind.RunUnbound || reference.Target is null) return (null, AblBinding.Unsupported);
        if (snapshot.Profile.ProPath is null) return (null, AblBinding.UnknownProPath);
        var target = reference.Target.Replace('\\', '/');
        if (!Paths.SafeRelative(target) || target.Contains(':')) return (null, AblBinding.OutsideScope);
        AblIncludePathPolicy.Validate(snapshot.Profile.IncludePathComparison);
        var windowsInclude = reference.Kind == AblReferenceKind.Include
            && snapshot.Profile.IncludePathComparison == AblIncludePathPolicy.WindowsAsciiIgnoreCase;
        if (windowsInclude && !target.All(char.IsAscii)) return (null, AblBinding.Unsupported);
        foreach (var item in snapshot.Profile.ProPath)
        {
            var prefix = item.Replace('\\', '/').TrimEnd('/');
            if (prefix is "." or "") prefix = "";
            if (prefix.Length > 0 && (!Paths.SafeRelative(prefix) || prefix.Contains(':'))) return (null, AblBinding.OutsideScope);
            var candidate = prefix.Length == 0 ? target : prefix + "/" + target;
            if (windowsInclude)
            {
                if (!prefix.All(char.IsAscii)) return (null, AblBinding.Unsupported);
                // Include excluded/inaccessible entries in the shadowing decision.
                // Do not prefer an exact spelling when the declared policy collides.
                var matches = snapshot.Entries.Where(e => e.Path.Equals(candidate, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
                if (matches.Count > 1) return (null, AblBinding.Ambiguous);
                if (matches.Count == 0) continue;
                var path = matches[0].Path;
                if (!path.All(char.IsAscii) || matches[0].State != EntryState.Incluida
                    || matches[0].IsDirectory || !nodes.Contains(path, StringComparer.Ordinal)) return (null, AblBinding.Unsupported);
                return (path, AblBinding.CandidateInInventory);
            }
            if (nodes.Contains(candidate, StringComparer.Ordinal)) return (candidate, AblBinding.CandidateInInventory);
            // Una entrada excluida/inaccesible anterior no permite saltar a otra con el mismo nombre.
            if (snapshot.Entries.Any(x => x.Path == candidate)) return (null, AblBinding.Unsupported);
        }
        return (null, AblBinding.Missing);
    }
}
