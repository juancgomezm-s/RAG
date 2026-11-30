namespace Rag.Core;

internal sealed record AblMemberAssignmentUnitTaskKey(string ControlMapId, string ControlUnitResultId, AblMemberAssignmentLimits Limits);
internal sealed record AblMemberAssignmentMapTaskKey(string ControlMapId, AblMemberAssignmentLimits Limits);

public sealed partial class Workspace
{
    private const string MemberAssignmentScope = "Asignación textual receiver:member = RHS, bajo Control v2; no resuelve valores, binding, despacho ni ejecución.";
    private const string MemberAssignmentEvidenceOrigin = AblMemberAssignmentAnalyzer.Version + "; bytes verificados contra inventario; RHS opaco.";

    public AblMemberAssignmentPlan PrepareMemberAssignments(string sourceId, string controlMapId,
        AblMemberAssignmentLimits? limits = null, string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        Wire.Text(sourceId, "identificador de fuente");
        Wire.Text(controlMapId, "mapa de control seleccionado");
        limits ??= new(); limits.Validate();
        return _store.Update(state =>
        {
            Wire.Require(state.Latest.ContainsKey(sourceId), "Fuente no inventariada.");
            RequireSourceActivation(state, sourceId, expectedSnapshotId, expectedGeneration);
            var selection = RequireMemberAssignmentControlSelection(state, sourceId, controlMapId);
            var snapshot = state.Snapshots[selection.Map.SnapshotId];
            var unitTaskIds = new List<string>();
            foreach (var controlId in selection.Map.UnitResultIds)
            {
                var control = state.Controls[controlId];
                var key = new AblMemberAssignmentUnitTaskKey(selection.Map.Id, control.Id, limits);
                var task = Add(state, snapshot, AblMemberAssignmentAnalyzer.ExtractKind, Wire.Encode(key),
                    "Asignaciones textuales de un miembro en " + control.UnitPath + "; RHS no evaluado.", control.UnitPath,
                    [selection.Map.TaskId, control.TaskId], 4, null);
                unitTaskIds.Add(task.Id);
            }
            var mapKey = new AblMemberAssignmentMapTaskKey(selection.Map.Id, limits);
            var mapTask = Add(state, snapshot, AblMemberAssignmentAnalyzer.MapKind, Wire.Encode(mapKey),
                "Mapa de asignaciones receiver:member; agregado acotado y no ejecutado.", null,
                unitTaskIds.Append(selection.Map.TaskId).ToList(), 1, null);
            var lexicalMap = state.AblGraphs[selection.Map.LexicalMapId];
            var lexicalTask = state.Tasks[lexicalMap.TaskId];
            var lexicalPlan = new AblPlan(sourceId, selection.Map.SnapshotId, selection.Map.Generation,
                lexicalTask.DependsOn.ToList(), lexicalTask.Id);
            var controlPlan = new AblControlPlan(lexicalPlan,
                selection.Map.UnitResultIds.Select(id => state.Controls[id].TaskId).ToList(), selection.Map.TaskId);
            return new AblMemberAssignmentPlan(controlPlan, selection.Map.Id, unitTaskIds, mapTask.Id);
        });
    }

    public AblMemberAssignmentRunReport RunMemberAssignments(string sourceId, string controlMapId,
        int maxTasks = 100, AblMemberAssignmentLimits? limits = null, string owner = "member-assignment-local",
        int leaseSeconds = 300, CancellationToken cancellation = default,
        string? expectedSnapshotId = null, long? expectedGeneration = null)
    {
        Wire.Require(maxTasks is >= 1 and <= 10000, "Presupuesto de tareas fuera de 1..10000.");
        limits ??= new(); limits.Validate(); Wire.Text(owner, "propietario");
        Wire.Require(leaseSeconds is >= 1 and <= 86400, "Lease fuera de 1..86400 segundos.");
        cancellation.ThrowIfCancellationRequested();
        var plan = PrepareMemberAssignments(sourceId, controlMapId, limits, expectedSnapshotId, expectedGeneration);
        RecoverExpired();
        var taskIds = plan.UnitTaskIds.Append(plan.MapTaskId).ToHashSet(StringComparer.Ordinal);
        var results = new List<string>();
        var processed = 0;
        while (processed < maxTasks && !cancellation.IsCancellationRequested)
        {
            var next = Tasks().FirstOrDefault(x => taskIds.Contains(x.Task.Id) && x.EffectiveState == WorkState.Pendiente);
            if (next is null) break;
            var claim = Claim(owner, leaseSeconds, next.Task.Kind, sourceId, next.Task.Id);
            if (claim is null) break;
            try
            {
                if (claim.Kind == AblMemberAssignmentAnalyzer.ExtractKind)
                {
                    var input = _store.Read(state => RequireMemberAssignmentUnitInput(state, claim));
                    var draft = AblMemberAssignmentAnalyzer.Analyze(input.Snapshot, input.Entry, input.ControlUnit,
                        input.ControlMap, limits, cancellation);
                    results.Add(CompleteMemberAssignmentUnit(claim.Id, claim.ClaimToken!, draft).Id);
                }
                else if (claim.Kind == AblMemberAssignmentAnalyzer.MapKind)
                {
                    if (CompleteMemberAssignmentMap(claim.Id, claim.ClaimToken!, cancellation) is { } map)
                        results.Add(map.Id);
                }
                else
                {
                    Finish(claim.Id, claim.ClaimToken!, WorkState.Parcial,
                        "MEMBER_ASSIGNMENT_TASK_KIND: tarea desconocida; no se publica salida.");
                }
                processed++;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                Finish(claim.Id, claim.ClaimToken!, WorkState.Parcial,
                    "MEMBER_ASSIGNMENT_CANCELLED: análisis cancelado; sin afirmar salida completa.");
                processed++;
                break;
            }
        }

        var views = Tasks().Where(x => taskIds.Contains(x.Task.Id)).ToList();
        var mapView = views.Single(x => x.Task.Id == plan.MapTaskId);
        var remaining = views.Count(x => plan.UnitTaskIds.Contains(x.Task.Id) && x.EffectiveState != WorkState.Resuelta);
        var diagnostics = _store.Read(state =>
        {
            var list = new List<AblDiagnostic>();
            foreach (var id in plan.UnitTaskIds)
            {
                var unitTask = state.Tasks[id];
                var unitResults = state.MemberAssignmentUnits.Values.Where(x => x.TaskId == id && x.Attempt == unitTask.Attempts)
                    .OrderBy(x => x.CreatedUtc).ToList();
                foreach (var result in unitResults) list.AddRange(result.Analysis.Diagnostics);
            }
            if (state.Tasks[plan.MapTaskId].Result?.StartsWith("MEMBER_ASSIGNMENT_MAP_BUDGET:", StringComparison.Ordinal) == true)
                list.Add(new("MEMBER_ASSIGNMENT_MAP_BUDGET",
                    "Se agotó el presupuesto agregado; se conserva el trabajo por unidad y no se publica un mapa truncado."));
            return list.GroupBy(x => (x.Code, x.Message, Offset: x.Location?.ByteOffset))
                .Select(x => x.First()).ToList();
        });
        var mapBudget = diagnostics.Any(x => x.Code == "MEMBER_ASSIGNMENT_MAP_BUDGET");
        var budgetExhausted = mapBudget || diagnostics.Any(x => x.Code.Contains("BUDGET", StringComparison.Ordinal))
            || processed == maxTasks && (remaining > 0 || mapView.EffectiveState != WorkState.Resuelta);
        return new(plan, processed, remaining, mapView.EffectiveState.ToString(), cancellation.IsCancellationRequested,
            budgetExhausted, results, MemberAssignmentScope, diagnostics);
    }

    private static (AblControlMap Map, List<AblControlResult> Units) RequireMemberAssignmentControlSelection(
        WorkspaceState state, string sourceId, string controlMapId)
    {
        Wire.Require(state.ControlMaps.TryGetValue(controlMapId, out var map) && CurrentControlMap(state, map),
            "El mapa de control seleccionado no existe o ya no está vigente.");
        var snapshot = state.Snapshots[map.SnapshotId];
        Wire.Require(snapshot.SourceId == sourceId && state.Latest.GetValueOrDefault(sourceId) == map.SnapshotId
            && state.SourceGenerations.GetValueOrDefault(sourceId) == map.Generation
            && map.ProfileId == snapshot.Profile.Fingerprint,
            "El mapa de control pertenece a otra fuente, perfil o activación.");
        Wire.Require(state.Tasks.TryGetValue(map.TaskId, out var mapTask)
            && mapTask.Kind == AblControlAnalyzer.MapKind && mapTask.State == WorkState.Resuelta
            && mapTask.SnapshotId == map.SnapshotId && mapTask.ProfileId == map.ProfileId && mapTask.Generation == map.Generation,
            "El mapa de control no está completo.");
        Wire.Require(state.AblGraphs.TryGetValue(map.LexicalMapId, out var lexicalMap)
            && state.Tasks.TryGetValue(lexicalMap.TaskId, out var lexicalTask)
            && lexicalTask.State == WorkState.Resuelta && mapTask.DependsOn.Contains(lexicalTask.Id),
            "El mapa de control no conserva su mapa léxico completo.");
        var units = map.UnitResultIds.Select(id => state.Controls[id]).OrderBy(x => x.UnitPath, StringComparer.Ordinal).ToList();
        Wire.Require(units.Count == map.UnitResultIds.Count && units.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == units.Count
            && mapTask.DependsOn.Count == units.Count + 1
            && units.All(x => state.Tasks[x.TaskId].State == WorkState.Resuelta && x.Analysis.Complete
                && mapTask.DependsOn.Contains(x.TaskId) && x.SnapshotId == map.SnapshotId && x.ProfileId == map.ProfileId
                && x.Generation == map.Generation),
            "El mapa de control contiene unidades incompletas o dependencias ajenas.");
        return (map, units);
    }

    private static (Snapshot Snapshot, InventoryEntry Entry, AblControlResult ControlUnit, AblControlMap ControlMap)
        RequireMemberAssignmentUnitInput(WorkspaceState state, WorkItem task)
    {
        Wire.Require(task.Kind == AblMemberAssignmentAnalyzer.ExtractKind,
            "La tarea reclamada no es una unidad de asignación miembro.");
        var key = Wire.Decode<AblMemberAssignmentUnitTaskKey>(task.Key);
        Wire.Require(key is not null && Wire.Encode(key) == task.Key, "Clave de unidad de asignación inválida.");
        var (map, _) = RequireMemberAssignmentControlSelection(state, task.SourceId, key.ControlMapId);
        Wire.Require(task.SnapshotId == map.SnapshotId && task.ProfileId == map.ProfileId && task.Generation == map.Generation,
            "La unidad de asignación no comparte la activación del mapa de control.");
        var control = state.Controls.GetValueOrDefault(key.ControlUnitResultId);
        Wire.Require(map.UnitResultIds.Contains(key.ControlUnitResultId, StringComparer.Ordinal)
            && control is not null
            && control.Analysis.Complete && control.AdapterVersion == AblControlAnalyzer.Version
            && task.DependsOn.Order(StringComparer.Ordinal).SequenceEqual(new[] { map.TaskId, control.TaskId }.Order(StringComparer.Ordinal)),
            "La unidad de asignación no depende del Control v2 seleccionado.");
        key.Limits.Validate();
        var snapshot = state.Snapshots[map.SnapshotId];
        var entry = snapshot.Entries.SingleOrDefault(x => x.Path == control.UnitPath && x.State == EntryState.Incluida
            && !x.IsDirectory && x.Sha256 == control.SourceSha256);
        Wire.Require(entry is not null && AblMemberAssignmentAnalyzer.Supports(entry.Path),
            "Unidad fuente distinta o no admitida por el extractor.");
        return (snapshot, entry!, control, map);
    }

    public AblMemberAssignmentResult CompleteMemberAssignmentUnit(string id, string token, AblMemberAssignmentDraft draft)
        => _store.Update(state =>
        {
            var task = RequireAblClaim(state, id, token, AblMemberAssignmentAnalyzer.ExtractKind);
            var input = RequireMemberAssignmentUnitInput(state, task);
            var key = Wire.Decode<AblMemberAssignmentUnitTaskKey>(task.Key);
            ValidateMemberAssignmentDraft(draft, input.Entry, input.ControlUnit, input.ControlMap, key.Limits);
            var evidence = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var assignment in draft.Assignments)
            foreach (var item in AblMemberAssignmentAnalyzer.EvidenceItems(assignment))
            {
                var record = AddEvidenceInState(state, task.SnapshotId, input.Entry.Path, item.Location, Support.Extraido,
                    MemberAssignmentEvidenceClaim(item.Key), task.Id, MemberAssignmentEvidenceOrigin);
                evidence.Add(item.Key, record.Id);
            }
            var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                input.ControlUnit.Id, Wire.Encode(draft));
            var result = new AblMemberAssignmentResult(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId,
                task.Generation, input.Entry.Path, input.Entry.Sha256!, AblMemberAssignmentAnalyzer.Version, input.ControlMap.Id,
                input.ControlUnit.Id, Now, draft, evidence);
            state.MemberAssignmentUnits.Add(result.Id, result);
            SetAblOutcome(task, draft.Complete ? WorkState.Resuelta : WorkState.Parcial,
                $"{AblMemberAssignmentAnalyzer.Version}: {draft.Assignments.Count} candidatos textuales, "
                + $"{draft.Skipped.Count} formas omitidas, {draft.RemainingTokens} tokens pendientes; resultado {result.Id}.",
                evidence.Values.ToList());
            return result;
        });

    internal static string MemberAssignmentEvidenceClaim(string key)
    {
        if (key.EndsWith(":statement", StringComparison.Ordinal))
            return "Sentencia candidata de asignación a miembro; forma textual bajo Control v2, no ejecución.";
        if (key.EndsWith(":lhs", StringComparison.Ordinal))
            return "LHS textual receiver:member; identidad/binding del receiver no resuelta.";
        if (key.EndsWith(":operator", StringComparison.Ordinal))
            return "Operador de asignación textual; efecto runtime no comprobado.";
        if (key.EndsWith(":rhs", StringComparison.Ordinal))
            return "RHS textual opaco; no se evalúa ni se interpreta como valor.";
        throw new InvalidOperationException("Clave de evidencia de asignación no admitida.");
    }

    internal static void ValidateMemberAssignmentDraft(AblMemberAssignmentDraft draft, InventoryEntry entry,
        AblControlResult controlUnit, AblControlMap controlMap, AblMemberAssignmentLimits expectedLimits)
    {
        Wire.Require(draft is not null && draft.Assignments is not null && draft.Skipped is not null && draft.Diagnostics is not null
            && draft.TextLimits is not null && draft.Limits is not null, "Salida de asignación nula.");
        draft.TextLimits.Validate(); draft.Limits.Validate(); expectedLimits.Validate();
        Wire.Require(draft.Limits == expectedLimits && draft.TextLimits == controlUnit.Analysis.TextLimits
            && draft.RemainingTokens >= 0 && draft.RemainingTokens <= draft.TextLimits.MaxTokens
            && (!draft.Complete || draft.RemainingTokens == 0)
            && draft.Assignments.Count <= draft.Limits.MaxAssignments
            && draft.Assignments.Count + draft.Skipped.Count <= draft.Limits.MaxStatements,
            "Salida de asignación fuera del presupuesto congelado.");
        Wire.Require(!draft.Complete || controlUnit.Analysis.Complete,
            "No se declara completo sobre Control v2 parcial.");
        Wire.Require(draft.Complete || draft.Diagnostics.Count > 0 || draft.Skipped.Count > 0,
            "Salida parcial de asignación sin diagnóstico ni forma omitida.");
        var nodes = controlMap.Nodes.Where(n => n.UnitResultId == controlUnit.Id && n.Node.Kind == "Statement"
            && (n.Node.Symbol is "OPAQUE" or "ASSIGN")).ToDictionary(n => n.Id, StringComparer.Ordinal);
        bool ValidRange(EvidenceLocation location) => entry.Bytes is { } bytes && location.ByteOffset >= 0
            && location.ByteLength > 0 && location.ByteOffset <= bytes - location.ByteLength
            && location.PdfPage is null && location.Docx is null && location.Csv is null && location.Symbol is null;
        bool Contains(EvidenceLocation outer, EvidenceLocation inner) => inner.ByteOffset >= outer.ByteOffset
            && inner.ByteLength <= outer.ByteLength && inner.ByteOffset - outer.ByteOffset <= outer.ByteLength - inner.ByteLength;
        bool Identifier(string value) => value.Length is > 0 and <= 512 && (char.IsLetter(value[0]) || value[0] == '_')
            && value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
        bool Receiver(string value) => value.Length is > 0 and <= 8192
            && System.Text.Encoding.UTF8.GetByteCount(value) <= 8192
            && value.Split(':').Length is >= 1 and <= 15 && value.Split(':').All(Identifier);
        var seenAssignments = new HashSet<string>(StringComparer.Ordinal);
        var seenNodes = new HashSet<string>(StringComparer.Ordinal);
        long previousOffset = -1;
        foreach (var assignment in draft.Assignments)
        {
            Wire.Text(assignment.Id, "identificador de asignación");
            var node = nodes.GetValueOrDefault(assignment.ControlNodeId);
            Wire.Require(seenAssignments.Add(assignment.Id) && seenNodes.Add(assignment.ControlNodeId)
                && node is not null
                && assignment.ControlUnitResultId == controlUnit.Id && assignment.ScopeId == node.Node.ScopeId
                && assignment.Receiver.Length <= 8192 && Receiver(assignment.Receiver) && Identifier(assignment.Member)
                && node.Node.Header is { } header && assignment.Statement == header
                && ValidRange(assignment.Statement) && ValidRange(assignment.Lhs) && ValidRange(assignment.Operator) && ValidRange(assignment.Rhs)
                && Contains(assignment.Statement, assignment.Lhs) && Contains(assignment.Statement, assignment.Operator)
                && Contains(assignment.Statement, assignment.Rhs)
                && assignment.Lhs.ByteOffset + assignment.Lhs.ByteLength <= assignment.Operator.ByteOffset
                && assignment.Operator.ByteLength == 1
                && assignment.Operator.ByteOffset + assignment.Operator.ByteLength <= assignment.Rhs.ByteOffset
                && assignment.Statement.ByteOffset >= previousOffset,
                "Asignación con nodo, identidad, sintaxis o rangos inconsistentes.");
            previousOffset = assignment.Statement.ByteOffset;
            var expectedId = Wire.Id("member-assignment", controlMap.Id, controlUnit.Id, node.Id,
                assignment.Lhs.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),
                assignment.Lhs.ByteLength.ToString(System.Globalization.CultureInfo.InvariantCulture),
                assignment.Rhs.ByteOffset.ToString(System.Globalization.CultureInfo.InvariantCulture),
                assignment.Rhs.ByteLength.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Wire.Require(assignment.Id == expectedId, "Identidad de asignación no corresponde al mapa/control/rangos.");
        }
        var skipReasons = new HashSet<string>(StringComparer.Ordinal)
        {
            "STATEMENT_RANGE_UNAVAILABLE", "STATEMENT_TOKENS_UNAVAILABLE", "BUFFER_FIELD_DELEGATED", "LHS_FORM_UNSUPPORTED",
            "RHS_EMPTY", "MULTI_TARGET", "ASSIGNMENT_SHAPE_AMBIGUOUS", "TRAILING_CLAUSE_UNSUPPORTED", "RHS_FORM_UNKNOWN",
            "EVIDENCE_RANGE_UNAVAILABLE", "ASSIGNMENT_BUDGET", "MULTI_TARGET_FORM_UNSUPPORTED", "LHS_CHAIN_BUDGET"
        };
        foreach (var skipped in draft.Skipped)
            Wire.Require(nodes.ContainsKey(skipped.ControlNodeId) && skipReasons.Contains(skipped.Reason)
                && (skipped.Location is null || ValidRange(skipped.Location)
                    && skipped.Location == nodes[skipped.ControlNodeId].Node.Header),
                "Omisión de asignación sin razón/localizador reconocido.");
        foreach (var diagnostic in draft.Diagnostics)
            Wire.Require(diagnostic.Code is { Length: > 0 and <= 128 } && diagnostic.Message is { Length: > 0 and <= 4096 }
                && (diagnostic.Location is null || ValidRange(diagnostic.Location)), "Diagnóstico de asignación inválido.");
    }

    public List<AblResultView<AblMemberAssignmentResult>> MemberAssignmentUnits(bool all = false)
        => _store.Read(state => state.MemberAssignmentUnits.Values.OrderBy(x => x.UnitPath, StringComparer.Ordinal)
            .ThenBy(x => x.CreatedUtc).Select(x => new AblResultView<AblMemberAssignmentResult>(x,
                CurrentMemberAssignment(state, x))).Where(x => all || x.Current).ToList());

    public List<AblResultView<AblMemberAssignmentMap>> MemberAssignmentMaps(bool all = false)
        => _store.Read(state => state.MemberAssignmentMaps.Values.OrderBy(x => x.CreatedUtc)
            .Select(x => new AblResultView<AblMemberAssignmentMap>(x, CurrentMemberAssignmentMap(state, x.Id)))
            .Where(x => all || x.Current).ToList());

    private static bool CurrentMemberAssignment(WorkspaceState state, AblMemberAssignmentResult result)
        => result.AdapterVersion == AblMemberAssignmentAnalyzer.Version
            && CurrentAbl(state, result.TaskId, result.Attempt)
            && state.ControlMaps.TryGetValue(result.ControlMapId, out var map) && CurrentControlMap(state, map)
            && map.UnitResultIds.Contains(result.ControlUnitResultId, StringComparer.Ordinal)
            && state.Controls.TryGetValue(result.ControlUnitResultId, out var control)
            && CurrentControl(state, control) && control.UnitPath == result.UnitPath
            && result.SnapshotId == map.SnapshotId && result.ProfileId == map.ProfileId && result.Generation == map.Generation;

    internal static bool CurrentMemberAssignmentMap(WorkspaceState state, string mapId)
    {
        if (!state.MemberAssignmentMaps.TryGetValue(mapId, out var map)
            || map.AdapterVersion != AblMemberAssignmentAnalyzer.Version
            || !CurrentAbl(state, map.TaskId, map.Attempt)
            || !state.ControlMaps.TryGetValue(map.ControlMapId, out var controlMap)
            || !CurrentControlMap(state, controlMap)) return false;
        return map.UnitResultIds.All(id => state.MemberAssignmentUnits.TryGetValue(id, out var result)
            && result.Analysis.Complete && CurrentMemberAssignment(state, result)
            && result.ControlMapId == controlMap.Id)
            && map.SnapshotId == controlMap.SnapshotId && map.ProfileId == controlMap.ProfileId
            && map.Generation == controlMap.Generation;
    }

    public AblMemberAssignmentMap? CompleteMemberAssignmentMap(string id, string token,
        CancellationToken cancellation = default)
    {
        var input = _store.Read(state =>
        {
            var task = RequireAblClaim(state, id, token, AblMemberAssignmentAnalyzer.MapKind);
            var key = Wire.Decode<AblMemberAssignmentMapTaskKey>(task.Key);
            Wire.Require(key is not null && Wire.Encode(key) == task.Key, "Clave de mapa de asignación inválida.");
            key.Limits.Validate();
            var (controlMap, _) = RequireMemberAssignmentControlSelection(state, task.SourceId, key.ControlMapId);
            Wire.Require(task.SnapshotId == controlMap.SnapshotId && task.ProfileId == controlMap.ProfileId
                && task.Generation == controlMap.Generation && task.DependsOn.Contains(controlMap.TaskId)
                && task.DependsOn.Count == controlMap.UnitResultIds.Count + 1,
                "Mapa de asignación de otra activación/control.");
            var units = task.DependsOn.Where(dependency => dependency != controlMap.TaskId)
                .Select(dependency => state.MemberAssignmentUnits.Values.SingleOrDefault(x => x.TaskId == dependency
                    && x.Attempt == state.Tasks[dependency].Attempts && CurrentMemberAssignment(state, x)
                    && x.Analysis.Complete)).ToList();
            Wire.Require(units.All(x => x is not null) && units.Count == task.DependsOn.Count - 1,
                "Faltan resultados completos de unidades para publicar el mapa.");
            Wire.Require(task.DependsOn.Count == units.Count + 1, "Mapa con dependencias ajenas o duplicadas.");
            var orderedUnits = units.Select(x => x!).OrderBy(x => x.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal).ToList();
            Wire.Require(orderedUnits.Count == controlMap.UnitResultIds.Count
                && orderedUnits.Select(x => x.ControlUnitResultId).ToHashSet(StringComparer.Ordinal).SetEquals(controlMap.UnitResultIds)
                && orderedUnits.All(x => x.Analysis.Limits == key.Limits),
                "Mapa de asignación omite una unidad Control o mezcla presupuestos.");
            return (Task: task, Key: key, ControlMap: controlMap, Units: orderedUnits);
        });

        long total = 0;
        try
        {
            foreach (var unit in input.Units)
            {
                cancellation.ThrowIfCancellationRequested();
                total = checked(total + unit.Analysis.Assignments.Count);
            }
        }
        catch (OperationCanceledException)
        {
            Finish(id, token, WorkState.Parcial, "MEMBER_ASSIGNMENT_CANCELLED: agregado cancelado; salidas por unidad conservadas.");
            return null;
        }
        if (total > input.Key.Limits.MaxMapAssignments)
        {
            Finish(id, token, WorkState.Parcial,
                "MEMBER_ASSIGNMENT_MAP_BUDGET: presupuesto agregado agotado; unidades conservadas y mapa no publicado.");
            return null;
        }

        var assignments = new List<AblMemberAssignment>();
        var skipped = new List<AblMemberAssignmentSkip>();
        var diagnostics = new List<AblDiagnostic>();
        try
        {
            foreach (var unit in input.Units)
            {
                cancellation.ThrowIfCancellationRequested();
                assignments.AddRange(unit.Analysis.Assignments);
                skipped.AddRange(unit.Analysis.Skipped);
                diagnostics.AddRange(unit.Analysis.Diagnostics);
            }
            Wire.Require(assignments.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() == assignments.Count,
                "Asignaciones duplicadas entre unidades; no se publica mapa ambiguo.");
            cancellation.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            Finish(id, token, WorkState.Parcial, "MEMBER_ASSIGNMENT_CANCELLED: mapa cancelado; salidas por unidad conservadas.");
            return null;
        }

        try
        {
            return _store.Update(state =>
            {
                cancellation.ThrowIfCancellationRequested();
                var task = RequireAblClaim(state, id, token, AblMemberAssignmentAnalyzer.MapKind);
                var (controlMap, _) = RequireMemberAssignmentControlSelection(state, task.SourceId, input.Key.ControlMapId);
                Wire.Require(controlMap.Id == input.ControlMap.Id && input.Units.All(x => CurrentMemberAssignment(state, x))
                    && input.Units.All(x => state.MemberAssignmentUnits[x.Id].Analysis.Complete),
                    "Cambió Control v2 o una unidad durante el agregado.");
                var resultId = Wire.Id(task.Id, task.Attempts.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    controlMap.Id, Wire.Encode(input.Units.Select(x => x.Id).ToList()), Wire.Encode(assignments),
                    Wire.Encode(skipped), Wire.Encode(diagnostics), Wire.Encode(input.Key.Limits));
                var result = new AblMemberAssignmentMap(resultId, task.Id, task.Attempts, task.SnapshotId, task.ProfileId,
                    task.Generation, AblMemberAssignmentAnalyzer.Version, controlMap.Id, Now,
                    input.Units.Select(x => x.ControlUnitResultId).ToList(), input.Units.Select(x => x.Id).ToList(),
                    assignments, skipped, diagnostics, input.Key.Limits);
                state.MemberAssignmentMaps.Add(result.Id, result);
                var evidence = input.Units.SelectMany(x => x.EvidenceByItem.Values).Distinct(StringComparer.Ordinal).ToList();
                SetAblOutcome(task, WorkState.Resuelta,
                    $"Mapa textual {result.Id}: {assignments.Count} asignaciones candidatas; "
                    + $"{skipped.Count} formas omitidas; no representa binding ni ejecución.", evidence);
                return result;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Finish(id, token, WorkState.Parcial, "MEMBER_ASSIGNMENT_CANCELLED: mapa cancelado antes del commit; salidas por unidad conservadas.");
            return null;
        }
    }
}
