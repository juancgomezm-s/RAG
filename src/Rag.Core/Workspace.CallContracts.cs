namespace Rag.Core;

public sealed partial class Workspace
{
    public AblContractPlan PrepareContracts(string sourceId, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        var structure = PrepareStructure(sourceId, expectedSnapshotId, expectedGeneration);
        return _store.Update(state =>
        {
            var lexical = structure.Lexical;
            Wire.Require(state.Latest.GetValueOrDefault(sourceId) == lexical.SnapshotId && state.SourceGenerations[sourceId] == lexical.Generation,
                "Cambió la activación al preparar contratos.");
            var snapshot = state.Snapshots[lexical.SnapshotId];
            var units = structure.UnitTaskIds.Select(id =>
            {
                var producer = state.Tasks[id];
                return Add(state, snapshot, AblCallAnalyzer.ExtractKind, AnalysisDependencyKey([id]), "Contratos RUN locales acotados " + AblCallAnalyzer.Version,
                    producer.UnitPath, [id], 3, null).Id;
            }).ToList();
            var map = Add(state, snapshot, AblCallAnalyzer.MapKind, AnalysisDependencyKey(units.Append(structure.MapTaskId)), "Correspondencias posicionales con evidencia en ambos extremos; no ejecución.",
                null, units.Append(structure.MapTaskId).ToList(), 1, null);
            return new AblContractPlan(structure, units, map.Id);
        });
    }

    public AblContractRunReport RunContracts(string sourceId, int maxTasks = 100, AblLimits? textLimits = null,
        AblStructureLimits? structureLimits = null, AblCallLimits? limits = null, string owner = "contracts-local",
        int leaseSeconds = 300, CancellationToken cancellation = default,
        string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        textLimits ??= new(); structureLimits ??= new(); limits ??= new(); textLimits.Validate(); structureLimits.Validate(); limits.Validate();
        Wire.Require(maxTasks is >= 1 and <= 10000, "Presupuesto de tareas fuera de 1..10000."); Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease fuera de 1..86400 segundos.");
        if (expectedGeneration.HasValue) cancellation.ThrowIfCancellationRequested();
        var plan = PrepareContracts(sourceId, expectedSnapshotId, expectedGeneration); RecoverExpired();
        var ids = plan.Structure.Lexical.UnitTaskIds.Append(plan.Structure.Lexical.GraphTaskId).Concat(plan.Structure.UnitTaskIds)
            .Append(plan.Structure.MapTaskId).Concat(plan.UnitTaskIds).Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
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
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), textLimits, structureLimits, cancellation)).Id); break;
                case AblStructureAnalyzer.MapKind:
                    if (CompleteStructureMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } structureMap) results.Add(structureMap.Id); break;
                case AblCallAnalyzer.ExtractKind:
                    var structure = _store.Read(state => state.StructureUnits.Values.Single(x => claim.DependsOn.Contains(x.TaskId) && CurrentStructure(state, x) && x.Analysis.Complete));
                    results.Add(CompleteContracts(claim.Id, claim.ClaimToken!, new AblCallAnalyzer().Analyze(snapshot,
                        snapshot.Entries.Single(x => x.Path == claim.UnitPath), structure, textLimits, limits, cancellation)).Id); break;
                case AblCallAnalyzer.MapKind:
                    if (CompleteContractMap(claim.Id, claim.ClaimToken!, textLimits, cancellation) is { } map) results.Add(map.Id); break;
            }
            processed++;
        }
        var tasks = Tasks(); var remaining = tasks.Count(x => plan.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var mapState = tasks.Single(x => x.Task.Id == plan.MapTaskId).EffectiveState.ToString();
        return new(plan, processed, remaining, mapState, cancellation.IsCancellationRequested, processed == maxTasks && mapState != "Resuelta", results,
            "Coincidencia/contradicción/pendiente del subconjunto RUN escalar; no ejecución, validez ABL completa, flujo de valores ni política aprobada.");
    }

    public AblCallResult CompleteContracts(string id, string token, AblCallDraft draft) => _store.Update(state =>
    {
        var task = RequireAblClaim(state, id, token, AblCallAnalyzer.ExtractKind);
        var structure = state.StructureUnits.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentStructure(state, x) && x.Analysis.Complete);
        var snapshot = state.Snapshots[task.SnapshotId]; var unit = snapshot.Entries.Single(x => x.Path == task.UnitPath);
        ValidateCallDraft(draft, structure, unit);
        var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
        var calls = structure.Analysis.Calls.ToDictionary(x => x.Id, StringComparer.Ordinal);
        foreach (var check in draft.Checks)
        {
            evidence.Add(check.Id, AddEvidenceInState(state, task.SnapshotId, unit.Path, calls[check.CallId].Location, Support.Inferido,
                "Comparación determinista " + check.Status + "; subconjunto RUN, sin validación empresarial ni ejecución.", task.Id, AblCallAnalyzer.Version).Id);
            foreach (var actual in check.Arguments)
                evidence.Add(actual.Id, AddEvidenceInState(state, task.SnapshotId, unit.Path, actual.Location, Support.Extraido,
                    "Posición textual de argumento " + actual.Position + "; modo " + actual.Mode + "; " + actual.ValueKind + "; sin valor evaluado.", task.Id, AblCallAnalyzer.Version).Id);
        }
        for (var i = 0; i < draft.Diagnostics.Count; i++)
            if (draft.Diagnostics[i].Location is { ByteLength: > 0 } location)
                evidence.Add("diagnostic:" + i, AddEvidenceInState(state, task.SnapshotId, unit.Path, location, Support.Extraido,
                    draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message, task.Id, AblCallAnalyzer.Version).Id);
        var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), structure.Id, Wire.Encode(draft));
        var result = new AblCallResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, unit.Path, unit.Sha256!,
            AblCallAnalyzer.Version, structure.Id, Now, draft, evidence);
        state.CallContracts.Add(result.Id, result);
        for (var i = 0; i < draft.Diagnostics.Count; i++)
            Add(state, snapshot, "abl.hueco.v1", resultId + ":" + i, draft.Diagnostics[i].Code + ": " + draft.Diagnostics[i].Message,
                unit.Path, [task.Id], 10, draft.Diagnostics[i].Message);
        SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial,
            $"{AblCallAnalyzer.Version}: {draft.Checks.Count} comprobaciones, {draft.RemainingCalls} llamadas pendientes de recorrido; resultado {resultId}.", evidence.Values.ToList());
        return result;
    });

    private static bool CurrentContract(WorkspaceState state, AblCallResult result) => CurrentAbl(state, result.TaskId, result.Attempt)
        && state.StructureUnits.TryGetValue(result.StructureResultId, out var structure) && CurrentStructure(state, structure);
    public List<AblResultView<AblCallResult>> CallContracts(bool all = false) => _store.Read(state => state.CallContracts.Values.OrderBy(x => x.UnitPath, StringComparer.Ordinal)
        .ThenBy(x => x.CreatedUtc).Select(x => new AblResultView<AblCallResult>(x, CurrentContract(state, x))).Where(x => all || x.Current).ToList());
    public List<AblResultView<AblContractMap>> ContractMaps(bool all = false) => _store.Read(state => state.ContractMaps.Values.OrderBy(x => x.CreatedUtc)
        .Select(x => new AblResultView<AblContractMap>(x, CurrentAbl(state, x.TaskId, x.Attempt) && x.UnitResultIds.All(id => CurrentContract(state, state.CallContracts[id]))))
        .Where(x => all || x.Current).ToList());

    public AblContractMap? CompleteContractMap(string id, string token, AblLimits? limits = null, CancellationToken cancellation = default)
    {
        limits ??= new(); limits.Validate();
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblCallAnalyzer.MapKind);
            var units = state.CallContracts.Values.Where(x => task.DependsOn.Contains(x.TaskId) && CurrentContract(state, x) && x.Analysis.Complete)
                .OrderBy(x => x.UnitPath, StringComparer.Ordinal).ToList();
            Wire.Require(units.Count == task.DependsOn.Count - 1, "Faltan salidas completas de contratos.");
            var map = state.StructureMaps.Values.Single(x => task.DependsOn.Contains(x.TaskId) && CurrentAbl(state, x.TaskId, x.Attempt));
            return (Units: units, Map: map, Structures: units.ToDictionary(x => x.Id, x => state.StructureUnits[x.StructureResultId]));
        });
        var nodeCount = input.Units.Sum(x => (long)x.Analysis.Signatures.Count + x.Analysis.Checks.Sum(c => 1L + c.Arguments.Count));
        var rowCount = input.Units.Sum(x => x.Analysis.Checks.Sum(c => Math.Max(1L, c.Matches.Count)));
        if (nodeCount > limits.MaxGraphNodes || rowCount > limits.MaxGraphEdges)
        { Finish(id, token, WorkState.Parcial, "Presupuesto del mapa de contratos agotado; resultados por unidad conservados."); return null; }
        var relations = new List<AblContractRelation>();
        try
        {
            foreach (var unit in input.Units)
            {
                var structure = input.Structures[unit.Id];
                foreach (var check in unit.Analysis.Checks)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var actuals = check.Arguments.ToDictionary(x => x.Id, StringComparer.Ordinal);
                    var matches = check.Matches.Count == 0 ? new List<AblArgumentMatch> { new(0, null, null, AblComparison.NotRequired, AblComparison.NotRequired, AblComparison.NotRequired) } : check.Matches;
                    foreach (var match in matches)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var actual = match.ArgumentId is null ? null : actuals[match.ArgumentId];
                        relations.Add(new(unit.Id, check.Id, check.Status, match.Position, match.ArgumentId, match.ParameterId,
                            structure.EvidenceByItem[check.CallId], match.ArgumentId is null ? null : unit.EvidenceByItem[match.ArgumentId],
                            match.ParameterId is null ? null : structure.EvidenceByItem[match.ParameterId],
                            actual?.DeclarationId is null ? null : structure.EvidenceByItem[actual.DeclarationId],
                            check.RoutineId is null ? null : structure.EvidenceByItem[check.RoutineId],
                            check.RoutineId is null ? null : structure.EvidenceByItem.GetValueOrDefault("body:" + check.RoutineId), unit.EvidenceByItem[check.Id],
                            match.Mode, match.Type, match.Writable));
                    }
                }
            }
            cancellation.ThrowIfCancellationRequested();
            return _store.Update(state =>
            {
                var task = RequireAblClaim(state, id, token, AblCallAnalyzer.MapKind);
                Wire.Require(input.Units.All(x => CurrentContract(state, x)) && CurrentAbl(state, input.Map.TaskId, input.Map.Attempt), "Entradas del mapa de contratos cambiaron.");
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture), Wire.Encode(relations));
                var result = new AblContractMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId, task.Generation, AblCallAnalyzer.Version,
                    Now, input.Map.Id, input.Units.Select(x => x.Id).ToList(), input.Units.SelectMany(x => x.Analysis.Checks).GroupBy(x => x.Status).ToDictionary(x => x.Key, x => x.Count()), relations, limits);
                state.ContractMaps.Add(result.Id, result);
                SetAblOutcome(task, WorkState.Resuelta, $"Mapa de contratos {resultId}: {relations.Count} correspondencias/filas; sin ejecución ni aceptación empresarial.",
                    relations.SelectMany(x => new[] { x.CheckEvidenceId, x.ArgumentEvidenceId, x.ParameterEvidenceId, x.TypeDeclarationEvidenceId, x.SignatureEvidenceId, x.SignatureBodyEvidenceId })
                        .OfType<string>().Distinct(StringComparer.Ordinal).ToList());
                return result;
            });
        }
        catch (OperationCanceledException) { Finish(id, token, WorkState.Parcial, "Mapa de contratos cancelado; no publicado."); return null; }
    }

    internal static void ValidateCallDraft(AblCallDraft draft, AblStructureResult input, InventoryEntry unit)
    {
        draft.TextLimits.Validate(); draft.Limits.Validate();
        Wire.Require(draft.Signatures is not null && draft.Checks is not null && draft.Diagnostics is not null, "Contrato con colecciones nulas.");
        var source = input.Analysis; var calls = source.Calls.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var routines = source.Routines.ToDictionary(x => x.Id, StringComparer.Ordinal); var declarations = source.Declarations.ToDictionary(x => x.Id, StringComparer.Ordinal);
        Wire.Require(draft.Signatures.Select(x => x.RoutineId).Distinct().Count() == draft.Signatures.Count
            && draft.Signatures.Sum(x => (long)x.ParameterIds.Count) <= draft.Limits.MaxParameters, "Firmas duplicadas/fuera de presupuesto.");
        var parametersByScope = source.Declarations.Where(x => x.Kind == AblDeclarationKind.Parameter && x.ScopeId is not null)
            .GroupBy(x => x.ScopeId!).ToDictionary(x => x.Key, x => x.OrderBy(d => d.Location.ByteOffset).Select(d => d.Id).ToList());
        foreach (var signature in draft.Signatures)
        {
            Wire.Require(routines.TryGetValue(signature.RoutineId, out var routine) && routine is { Kind: AblRoutineKind.Procedure, IsDefinition: true, Closed: true }, "Firma sin procedimiento local cerrado.");
            Wire.Require(signature.ParameterIds.SequenceEqual(parametersByScope.GetValueOrDefault(signature.RoutineId) ?? []), "Orden de parámetros no corresponde a declaraciones.");
            Wire.Require(!signature.Supported || source.LocalBindingSafe && signature.ParameterIds.All(id => declarations[id].DetailsComplete && declarations[id].TypeName is not null)
                && signature.ParameterIds.Select(id => declarations[id].Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == signature.ParameterIds.Count, "Firma escalar no demostrada.");
        }
        var signatures = draft.Signatures.ToDictionary(x => x.RoutineId, StringComparer.Ordinal);
        bool Valid(EvidenceLocation location) => location.ByteOffset >= 0 && location.ByteLength > 0 && location.ByteLength <= unit.Bytes && location.ByteOffset <= unit.Bytes - location.ByteLength;
        Wire.Require(draft.Checks.Count <= draft.Limits.MaxChecks && draft.Checks.Select(x => x.CallId).Distinct().Count() == draft.Checks.Count
            && draft.RemainingCalls == calls.Values.Count(x => x.Kind == AblCallKind.Run) - draft.Checks.Count
            && draft.ExcludedCalls == calls.Values.Count(x => x.Kind != AblCallKind.Run) && draft.RemainingCalls >= 0 && (!draft.Complete || draft.RemainingCalls == 0)
            && draft.Checks.Sum(x => (long)x.Arguments.Count) <= draft.Limits.MaxArguments
            && draft.Checks.Sum(x => (long)x.Matches.Count) <= (long)draft.Limits.MaxArguments + draft.Limits.MaxParameters, "Comprobaciones fuera de presupuesto o recorrido inconsistente.");
        foreach (var check in draft.Checks)
        {
            Wire.Require(calls.TryGetValue(check.CallId, out var call) && call.Kind == AblCallKind.Run && check.Id == Wire.Id("contract", check.CallId), "Comprobación sin llamada RUN de origen.");
            var signature = check.RoutineId is null ? null : signatures.GetValueOrDefault(check.RoutineId);
            Wire.Require(check.RoutineId is null || call.RoutineId == check.RoutineId && signature is not null, "Destino de contrato de otra llamada/firma.");
            for (var i = 0; i < check.Arguments.Count; i++)
            {
                var actual = check.Arguments[i];
                Wire.Require(actual.Position == i + 1 && actual.Id == Wire.Id(check.CallId, "argument", (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture))
                    && Valid(actual.Location) && actual.Location.ByteOffset >= call.Location.ByteOffset
                    && actual.Location.ByteOffset + actual.Location.ByteLength <= call.Location.ByteOffset + call.Location.ByteLength, "Posición/localizador de argumento inválido.");
                Wire.Require(actual.Mode is "INPUT" or "OUTPUT" or "INPUT-OUTPUT" or "UNKNOWN", "Modo de argumento no soportado.");
                if (actual.DeclarationId is not null)
                {
                    Wire.Require(declarations.TryGetValue(actual.DeclarationId, out var declaration) && declaration.Kind is AblDeclarationKind.Variable or AblDeclarationKind.Parameter
                        && declaration.DetailsComplete && declaration.TypeName == actual.TypeName && declaration.Location.ByteOffset < call.Location.ByteOffset
                        && (declaration.ScopeId == call.ScopeId || declaration.ScopeId == AblStructureAnalyzer.MainScope)
                        && actual.ValueKind == "DeclaredScalar" && actual.Writable == true, "Tipo de argumento sin declaración escalar visible.");
                }
                else Wire.Require(actual.TypeName is null || actual.ValueKind == "CharacterLiteral" && actual.TypeName == "CHARACTER" && actual.Writable == false
                    || actual.ValueKind == "LogicalLiteral" && actual.TypeName == "LOGICAL" && actual.Writable == false, "Tipo literal no demostrado en el subconjunto.");
            }
            var supported = check.ArgumentsComplete && check.Arguments.All(x => x.SupportedForm) && call.Kind == AblCallKind.Run
                && call.Binding == AblLocalBinding.UniqueLocalDefinition && signature is { Supported: true };
            var expectedCount = supported ? check.Arguments.Count == signature!.ParameterIds.Count ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
            Wire.Require(check.Count == expectedCount && check.Matches.Count == Math.Max(check.Arguments.Count, signature?.ParameterIds.Count ?? 0), "Cantidad/correspondencias no concilian con firma.");
            for (var i = 0; i < check.Matches.Count; i++)
            {
                var match = check.Matches[i]; var actual = check.Arguments.ElementAtOrDefault(i);
                var parameter = signature is not null && i < signature.ParameterIds.Count ? declarations[signature.ParameterIds[i]] : null;
                var mode = supported && actual is not null && parameter is not null ? actual.Mode.Equals(parameter.Direction, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                var type = supported && actual?.TypeName is not null && parameter?.TypeName is not null ? actual.TypeName.Equals(parameter.TypeName, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                var writable = parameter?.Direction?.Equals("INPUT", StringComparison.OrdinalIgnoreCase) == true ? AblComparison.NotRequired
                    : actual?.Writable is null ? AblComparison.Unknown : actual.Writable.Value ? AblComparison.Same : AblComparison.Different;
                Wire.Require(match.Position == i + 1 && match.ArgumentId == actual?.Id && match.ParameterId == parameter?.Id
                    && match.Mode == mode && match.Type == type && match.Writable == writable, "Correspondencia/proof no pertenece a esos extremos.");
            }
            var status = AblCallAnalyzer.Status(supported, expectedCount, check.Matches);
            Wire.Require(check.Status == (draft.Complete ? status : status == AblCallStatus.MatchedSubset ? AblCallStatus.Pending : status), "Estado de contrato contradice las pruebas del subconjunto.");
        }
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0, "Parcialidad de contratos sin diagnóstico.");
        foreach (var diagnostic in draft.Diagnostics) Wire.Require(diagnostic.Location is null || Valid(diagnostic.Location), "Diagnóstico de contrato fuera de bytes.");
    }
}
