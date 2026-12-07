namespace Rag.Core;

internal static class RuleCandidateBuilder
{
    internal const string Version = "rule-candidates/5";
    internal const string FinalizationVersion = "rule-candidates/4";
    internal const string PreviousVersion = "rule-candidates/1";
    internal const string Version2 = "rule-candidates/2";
    internal const string MemberAssignmentVersion = "rule-candidates/3";

    internal sealed record BuildInput(RuleCandidateReport Report, string SourceId, string Root,
        List<string> CitationIds);

    private sealed record MemberAssignmentInput(AblMemberAssignment Assignment, AblMemberAssignmentResult Result,
        string UnitPath, List<string> CitationIds, AblControlMapNode? ControlAction);

    internal static BuildInput Build(WorkspaceState state, AblExploreResult result, RuleCandidateLimits limits,
        CancellationToken cancellation, bool historical = false) =>
        BuildCore(state, result, limits, cancellation, historical, Version, true, null);

    internal static BuildInput BuildPrevious(WorkspaceState state, AblExploreResult result, RuleCandidateLimits limits,
        CancellationToken cancellation, bool historical = false) =>
        BuildCore(state, result, limits, cancellation, historical, PreviousVersion, false, null);

    internal static BuildInput BuildVersion2(WorkspaceState state, AblExploreResult result, RuleCandidateLimits limits,
        CancellationToken cancellation, bool historical = false) =>
        BuildCore(state, result, limits, cancellation, historical, Version2, true, null);

    internal static BuildInput BuildVersion3(WorkspaceState state, AblExploreResult result, RuleCandidateLimits limits,
        string memberAssignmentMapId, CancellationToken cancellation, bool historical = false) =>
        BuildCore(state, result, limits, cancellation, historical, MemberAssignmentVersion, true, memberAssignmentMapId);

    internal static BuildInput BuildVersion4(WorkspaceState state, AblExploreResult result, RuleCandidateLimits limits,
        string? memberAssignmentMapId, CancellationToken cancellation, bool historical = false) =>
        BuildCore(state, result, limits, cancellation, historical, FinalizationVersion, true, memberAssignmentMapId);

    internal static BuildInput BuildWithMemberAssignments(WorkspaceState state, AblExploreResult result,
        RuleCandidateLimits limits, string memberAssignmentMapId, CancellationToken cancellation, bool historical = false) =>
        BuildCore(state, result, limits, cancellation, historical, Version, true, memberAssignmentMapId);

    private static BuildInput BuildCore(WorkspaceState state, AblExploreResult result, RuleCandidateLimits limits,
        CancellationToken cancellation, bool historical, string reportVersion, bool allowUnknownNominalDelete,
        string? memberAssignmentMapId)
    {
        limits.Validate();
        var graph = state.ExploreGraphs[result.GraphId];
        Wire.Require(state.DataMaps.TryGetValue(graph.DataMapId, out var data) && data is not null
            && (historical || Workspace.RuleCandidateDataMapCurrent(state, data)),
            "Mapa de datos desconocido/obsoleto para este recorrido.");
        Wire.Require(data.SnapshotId == graph.SnapshotId && data.ProfileId == graph.ProfileId && data.Generation == graph.Generation,
            "El mapa de datos no pertenece a la misma activación del recorrido.");
        Wire.Require(state.ControlMaps.TryGetValue(data.ControlMapId, out var control) && control is not null
            && (historical || Workspace.RuleCandidateControlMapCurrent(state, control))
            && control.SnapshotId == graph.SnapshotId && control.ProfileId == graph.ProfileId && control.Generation == graph.Generation,
            "Mapa de control desconocido/obsoleto o de otra activación.");
        AblMemberAssignmentMap? memberMap = null;
        if (memberAssignmentMapId is not null)
        {
            state.MemberAssignmentMaps.TryGetValue(memberAssignmentMapId, out var selectedMemberMap);
            Wire.Require(reportVersion is MemberAssignmentVersion or FinalizationVersion or Version
                && selectedMemberMap is not null
                && (historical || Workspace.CurrentMemberAssignmentMap(state, memberAssignmentMapId)),
                "Mapa de asignaciones a miembros desconocido u obsoleto; seleccione un ID explícito vigente.");
            var exactMemberMap = selectedMemberMap!;
            memberMap = exactMemberMap;
            Wire.Require(exactMemberMap.ControlMapId == control.Id && exactMemberMap.SnapshotId == graph.SnapshotId
                && exactMemberMap.ProfileId == graph.ProfileId && exactMemberMap.Generation == graph.Generation,
                "El mapa de asignaciones no pertenece al mapa de control/activación del recorrido.");
        }
        else Wire.Require(reportVersion != MemberAssignmentVersion,
            "La versión de candidatos v3 requiere el ID explícito de un mapa de asignaciones.");
        var snapshot = state.Snapshots[graph.SnapshotId];
        var visited = result.Analysis.Visits.Select(v => v.NodeId).ToHashSet(StringComparer.Ordinal);
        var paths = graph.Graph.Nodes.Where(n => n.Kind == "Unit" && visited.Contains(n.Id)).Select(n => n.UnitPath)
            .ToHashSet(StringComparer.Ordinal);
        var bindings = data.Graph.Bindings.Where(b => paths.Contains(state.DataUnits[b.UnitResultId].UnitPath))
            .OrderBy(b => state.DataUnits[b.UnitResultId].UnitPath, StringComparer.Ordinal)
            .ThenBy(b => state.Evidence[b.SourceEvidenceId].Location.ByteOffset).ThenBy(b => b.Id, StringComparer.Ordinal).ToList();
        var controlActions = control.Nodes.Where(n => paths.Contains(state.Controls[n.UnitResultId].UnitPath)
                && IsActionNode(n.Node))
            .OrderBy(n => state.Controls[n.UnitResultId].UnitPath, StringComparer.Ordinal)
            .ThenBy(n => n.Node.Header?.ByteOffset ?? long.MaxValue).ThenBy(n => n.Id, StringComparer.Ordinal).ToList();

        var skipped = new List<RuleCandidateSkip>();
        var memberInputs = new List<MemberAssignmentInput>();
        var memberMapComplete = true;
        if (memberMap is not null)
        {
            var assignmentResults = memberMap.UnitResultIds.Where(state.MemberAssignmentUnits.ContainsKey)
                .Select(id => state.MemberAssignmentUnits[id]).ToList();
            var byControlResult = assignmentResults.GroupBy(x => x.ControlUnitResultId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count() == 1 ? g.Single() : null, StringComparer.Ordinal);
            memberMapComplete = memberMap.UnitResultIds.Count == memberMap.ControlUnitResultIds.Count
                && memberMap.ControlUnitResultIds.Order(StringComparer.Ordinal).SequenceEqual(control.UnitResultIds.Order(StringComparer.Ordinal))
                && assignmentResults.Count == memberMap.UnitResultIds.Count
                && byControlResult.Count == memberMap.ControlUnitResultIds.Count
                && assignmentResults.All(x => x.Analysis.Complete);
            var linkedNodeIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var assignment in memberMap.Assignments)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!byControlResult.TryGetValue(assignment.ControlUnitResultId, out var assignmentResult) || assignmentResult is null)
                {
                    memberMapComplete = false;
                    continue;
                }
                if (!state.Controls.TryGetValue(assignment.ControlUnitResultId, out var controlUnit))
                {
                    memberMapComplete = false;
                    continue;
                }
                var unitPath = controlUnit.UnitPath;
                if (!paths.Contains(unitPath)) continue;
                if (assignmentResult.ControlMapId != control.Id || assignmentResult.SnapshotId != graph.SnapshotId
                    || assignmentResult.ProfileId != graph.ProfileId || assignmentResult.Generation != graph.Generation
                    || assignmentResult.UnitPath != unitPath)
                {
                    memberMapComplete = false;
                    skipped.Add(new(assignment.Id, unitPath, "MEMBER_ASSIGNMENT_INPUT_MISMATCH"));
                    continue;
                }
                var evidenceIds = new List<string>(4);
                var evidenceValid = true;
                foreach (var item in AblMemberAssignmentAnalyzer.EvidenceItems(assignment))
                {
                    if (!assignmentResult.EvidenceByItem.TryGetValue(item.Key, out var evidenceId)
                        || !state.Evidence.TryGetValue(evidenceId, out var evidence)
                        || evidence.Location != item.Location || evidence.UnitPath != unitPath
                        || evidence.SourceSha256 != assignmentResult.SourceSha256 || evidence.SnapshotId != graph.SnapshotId)
                    {
                        evidenceValid = false;
                        break;
                    }
                    evidenceIds.Add(evidenceId);
                }
                if (!evidenceValid || evidenceIds.Count != 4)
                {
                    memberMapComplete = false;
                    skipped.Add(new(assignment.Id, unitPath, "MEMBER_ASSIGNMENT_CITATION_UNAVAILABLE"));
                    continue;
                }
                var controlNode = control.Nodes.SingleOrDefault(x => x.Id == assignment.ControlNodeId
                    && x.UnitResultId == assignment.ControlUnitResultId);
                if (controlNode is null || control.Nodes.Any(x => x.Id == assignment.ControlNodeId
                    && x.UnitResultId != assignment.ControlUnitResultId))
                {
                    memberMapComplete = false;
                    skipped.Add(new(assignment.Id, unitPath, "MEMBER_ASSIGNMENT_CONTROL_NODE_AMBIGUOUS"));
                    continue;
                }
                var controlAction = IsActionNode(controlNode.Node) ? controlNode : null;
                if (controlAction is not null) linkedNodeIds.Add(controlAction.Id);
                memberInputs.Add(new(assignment, assignmentResult, unitPath, evidenceIds, controlAction));
            }
            controlActions = controlActions.Where(x => !linkedNodeIds.Contains(x.Id)).ToList();
        }
        var work = bindings.Where(IsPotentialDataAction).Select(b => (UnitPath: state.DataUnits[b.UnitResultId].UnitPath,
                Offset: state.Evidence[b.SourceEvidenceId].Location.ByteOffset, Binding: (AblDataBinding?)b, ControlAction: (AblControlMapNode?)null,
                MemberAssignment: (AblMemberAssignment?)null, MemberResult: (AblMemberAssignmentResult?)null, MemberCitationIds: (List<string>?)null))
            .Concat(controlActions.Select(n => (UnitPath: state.Controls[n.UnitResultId].UnitPath, Offset: n.Node.Header?.ByteOffset ?? 0,
                Binding: (AblDataBinding?)null, ControlAction: (AblControlMapNode?)n, MemberAssignment: (AblMemberAssignment?)null,
                MemberResult: (AblMemberAssignmentResult?)null, MemberCitationIds: (List<string>?)null)))
            .Concat(memberInputs.Select(x => (UnitPath: x.UnitPath, Offset: x.Assignment.Statement.ByteOffset,
                Binding: (AblDataBinding?)null, ControlAction: x.ControlAction, MemberAssignment: (AblMemberAssignment?)x.Assignment,
                MemberResult: (AblMemberAssignmentResult?)x.Result, MemberCitationIds: (List<string>?)x.CitationIds)))
            .OrderBy(x => x.UnitPath, StringComparer.Ordinal).ThenBy(x => x.Offset)
            .ThenBy(x => x.Binding?.Id ?? x.MemberAssignment?.Id ?? x.ControlAction!.Id, StringComparer.Ordinal).ToList();

        var candidates = new List<RuleCandidate>();
        var stopReasons = new List<string>();
        var reportWarnings = new List<string>();
        if (memberMap is not null)
        {
            reportWarnings.Add("MEMBER_ASSIGNMENT_MAP_EXPLICIT");
            reportWarnings.Add("MEMBER_ASSIGNMENTS_LEXICAL_ONLY_NOT_RUNTIME_EFFECTS");
            if (!memberMapComplete) stopReasons.Add("MEMBER_ASSIGNMENT_MAP_INCOMPLETE");
            foreach (var mapSkip in memberMap.Skipped)
            {
                var skippedNode = control.Nodes.SingleOrDefault(n => n.Id == mapSkip.ControlNodeId);
                if (skippedNode is null || !state.Controls.TryGetValue(skippedNode.UnitResultId, out var skippedControlUnit)
                    || !paths.Contains(skippedControlUnit.UnitPath)) continue;
                skipped.Add(new("control:" + mapSkip.ControlNodeId, skippedControlUnit.UnitPath,
                    "MEMBER_ASSIGNMENT_" + mapSkip.Reason));
            }
            foreach (var diagnostic in memberMap.Diagnostics)
                reportWarnings.Add("MEMBER_ASSIGNMENT_DIAGNOSTIC_" + diagnostic.Code);
        }
        // v5: a work item interrupted by a budget remains pending; v1-v4 replay stays unchanged.
        var examined = 0;
        long referenceCount = 0;
        foreach (var item in work)
        {
            if (cancellation.IsCancellationRequested) { stopReasons.Add("CANCELLED"); break; }
            if (examined >= limits.MaxBindings) { stopReasons.Add("BINDING_BUDGET"); break; }
            examined++;
            if (candidates.Count >= limits.MaxCandidates) { if (reportVersion == Version) examined--; stopReasons.Add("CANDIDATE_BUDGET"); break; }

            var nominalSchemaCandidates = item.Binding is { } potential && allowUnknownNominalDelete
                ? NominalSchemaCandidates(state, data, potential, state.DataUnits[potential.UnitResultId], control)
                : null;
            var hasNominalSchemaCandidate = nominalSchemaCandidates is { Count: > 0 };
            if (item.Binding is { } rejected && !IsDataAction(rejected, state.DataUnits[rejected.UnitResultId]) && !hasNominalSchemaCandidate)
            {
                var statement = state.DataUnits[rejected.UnitResultId].Analysis.Statements.Single(s => s.Id == rejected.StatementId);
                skipped.Add(new(rejected.Id, item.UnitPath, statement.FormUnknown ? "DATA_FORM_UNKNOWN"
                    : rejected.Status != "NominalCandidate" ? "SCHEMA_LINK_" + rejected.Status : "DATA_ACTION_UNSUPPORTED"));
                continue;
            }

            var context = Workspace.ControlContextInState(state, control.Id, item.UnitPath, item.Offset, limits.MaxParents, !historical);
            var actionIds = item.Binding is { } binding
                ? new[] { binding.SourceEvidenceId, binding.StatementEvidenceId }.Distinct(StringComparer.Ordinal).ToList()
                : item.MemberAssignment is not null
                    ? (item.MemberCitationIds ?? []).Concat(item.ControlAction?.EvidenceId is { } controlEvidence ? [controlEvidence] : [])
                        .Distinct(StringComparer.Ordinal).ToList()
                    : new[] { item.ControlAction!.EvidenceId }.OfType<string>().Distinct(StringComparer.Ordinal).ToList();
            var workId = item.Binding?.Id ?? item.MemberAssignment?.Id ?? item.ControlAction!.Id;
            if (actionIds.Count == 0)
            {
                skipped.Add(new(workId, item.UnitPath, "ACTION_EVIDENCE_MISSING"));
                continue;
            }
            var conditionIds = context.Guards.Select(g => g.EvidenceId).OfType<string>()
                .Concat(item.Binding?.PredicateEvidenceId is { } predicate ? [predicate] : [])
                .Distinct(StringComparer.Ordinal).ToList();
            if (conditionIds.Count == 0 && context.Guards.Any(g => g.Branch is "Then" or "Else"))
                conditionIds.AddRange(context.Guards.Where(g => g.Branch is "Then" or "Else").Select(g => g.EvidenceId).OfType<string>());
            conditionIds = conditionIds.Distinct(StringComparer.Ordinal).ToList();
            if (conditionIds.Count > 100) { if (reportVersion == Version) examined--; stopReasons.Add("ASPECT_REFERENCE_BUDGET"); break; }
            var alternatives = AlternativeFacts(state, control, context, item.UnitPath);
            var exceptions = ExceptionFacts(state, context, reportVersion);
            var finalizations = reportVersion is FinalizationVersion or Version ? FinalizationFacts(state, context) : [];
            var actionSummary = item.Binding is { } dataBinding
                ? DataActionSummary(state, dataBinding, dataBinding.Status == "ContextUnknown")
                : item.MemberAssignment is { } memberAssignment
                    ? MemberAssignmentSummary(memberAssignment, item.ControlAction?.Node)
                    : ControlActionSummary(item.ControlAction!.Node);
            var actionState = item.MemberAssignment is not null ? "Desconocido"
                : item.Binding is null ? "Extraido" : reportVersion == PreviousVersion ? "Inferido" : "Desconocido";
            var conditionState = conditionIds.Count > 0 && !context.ContextUnknown && !context.Truncated ? "Extraido" : "Desconocido";
            var assessment = reportVersion == Version
                ? RuleCandidateControlAssessmentBuilder.Build(state, control, context, actionIds, conditionIds, limits.MaxParents, historical)
                : null;
            if (assessment is { LocalConditionState: "TextuallyMapped" }) conditionState = "Extraido";
            var citations = actionIds.Concat(conditionIds)
                .Concat(nominalSchemaCandidates?.Select(x => x.Citation.EvidenceId) ?? [])
                .Concat(alternatives.SelectMany(f => f.Citations).Select(c => c.EvidenceId))
                .Concat(exceptions.SelectMany(f => f.Citations).Select(c => c.EvidenceId))
                .Concat(finalizations.SelectMany(f => f.Citations).Select(c => c.EvidenceId))
                .Distinct(StringComparer.Ordinal).ToList();
            if (citations.Any(id => !CanCite(state, snapshot, id, historical)))
            {
                skipped.Add(new(workId, item.UnitPath, "CITATION_RANGE_UNAVAILABLE"));
                continue;
            }
            var cost = citations.Count;
            if (referenceCount + cost > limits.MaxEvidenceReferences) { if (reportVersion == Version) examined--; stopReasons.Add("EVIDENCE_REFERENCE_BUDGET"); break; }
            referenceCount += cost;

            var keyInput = item.MemberAssignment is { } assignmentKey
                ? Wire.Encode(new { Version = reportVersion, Explore = result.Id, Data = data.Id, Control = control.Id,
                    MemberAssignmentMap = memberAssignmentMapId, Unit = item.UnitPath, Action = assignmentKey.Id })
                : Wire.Encode(new { Version = reportVersion, Explore = result.Id, Data = data.Id, Control = control.Id,
                    Unit = item.UnitPath, Action = item.Binding?.Id ?? item.ControlAction!.Id });
            var key = "rc_" + Wire.Hash(keyInput)[..24];
            var candidateWarnings = new List<string> { "NO_NEGOCIO_APROBADO", "NO_EJECUCION_RUNTIME_CONFIRMADA", "SCOPE_Y_VIGENCIA_DESCONOCIDOS" };
            if (context.ContextUnknown) candidateWarnings.Add("CONTROL_CONTEXT_UNKNOWN");
            if (context.Truncated) candidateWarnings.Add("CONTROL_CONTEXT_TRUNCATED");
            if (assessment is not null)
            {
                candidateWarnings.Add(assessment.LocalConditionState == "TextuallyMapped"
                    ? "CONTROL_LOCAL_TEXT_MAPPED_NOT_EFFECTIVE" : "CONTROL_LOCAL_CONDITION_UNKNOWN");
                if (assessment.GlobalContextUnknown) candidateWarnings.Add("CONTROL_GLOBAL_CONTEXT_UNKNOWN");
            }
            if (conditionIds.Count == 0) candidateWarnings.Add("CONDITION_UNKNOWN_NOT_UNCONDITIONAL");
            if (item.Binding is not null) candidateWarnings.Add("SCHEMA_ACCESS_IS_NOMINAL_CANDIDATE_NOT_CONFIRMED_EFFECT");
            if (item.MemberAssignment is not null)
            {
                candidateWarnings.Add("MEMBER_ASSIGNMENT_LEXICAL_ONLY");
                candidateWarnings.Add("MEMBER_ASSIGNMENT_RHS_OPAQUE_NOT_EVALUATED");
                candidateWarnings.Add("MEMBER_DISPATCH_VALUE_AND_EFFECT_UNCONFIRMED");
            }
            if (hasNominalSchemaCandidate)
            {
                candidateWarnings.Add(item.Binding!.Status == "ContextUnknown"
                    ? "SCHEMA_TARGET_NOMINAL_ONLY_BINDING_UNRESOLVED" : "SCHEMA_TARGET_NOMINAL_CANDIDATE_NOT_COMPILER_BINDING");
                candidateWarnings.Add("DATA_EFFECT_NOT_EXECUTED");
                foreach (var reason in item.Binding!.ContextReasons ?? []) candidateWarnings.Add("DATA_CONTEXT_" + reason);
            }
            if (item.ControlAction?.Node.Effects.Any(e => e is "UNDO" or "THROW" or "ERROR" or "RETRY") == true)
                candidateWarnings.Add("ERROR_OR_ROLLBACK_DISPATCH_NOT_CONFIRMED");

            var condition = new RuleCandidateFact(conditionState,
                conditionIds.Count > 0 ? "Guardas/predicados textuales en contexto; " +
                    string.Join("; ", context.Guards.Select(g => $"rama {g.Branch} de IF {g.IfNodeId}, evidencia {g.EvidenceId ?? "desconocida"}")) +
                    "; no se evalúan ni prueban camino ejecutado." : null,
                conditionIds.Select(id => Citation(state, id)).ToList());
            if (assessment is { LocalConditionState: "TextuallyMapped" })
                condition = condition with { Summary = "Condición textual ubicada en la fuente sin expandir. "
                    + "No acredita perfil efectivo, actividad del preprocesador, verdad del predicado ni ejecución. " + condition.Summary };
            var action = new RuleCandidateFact(actionState, actionSummary, actionIds.Select(id => Citation(state, id)).ToList());
            var candidateState = item.MemberAssignment is not null ? "Desconocido"
                : reportVersion == PreviousVersion
                    ? conditionState == "Extraido" ? "Inferido" : "Desconocido"
                    : item.Binding is not null || conditionState != "Extraido" ? "Desconocido" : "Inferido";
            if (assessment is { GlobalContextUnknown: true }) candidateState = "Desconocido";
            var candidateGuards = context.Guards.Select(g => new RuleCandidateGuard(g.IfNodeId, g.Branch, g.EvidenceId)).ToList();
            var candidate = new RuleCandidate(key, item.UnitPath, item.Binding?.Id, candidateState, condition, candidateGuards, action, alternatives, exceptions,
                new("Desconocido", null, []), new("Desconocido", null, []), candidateWarnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList());
            if (reportVersion is FinalizationVersion or Version) candidate = candidate with { Finalizations = finalizations };
            if (assessment is not null) candidate = candidate with { ControlAssessment = assessment };
            if (hasNominalSchemaCandidate) candidate = candidate with { NominalSchemaCandidates = nominalSchemaCandidates };
            if (item.MemberAssignment is { } member && item.MemberCitationIds is { Count: 4 } memberIds)
                candidate = candidate with { MemberAssignment = new(member.Receiver, member.Member, member.ExplicitAssign,
                    Citation(state, memberIds[0]), Citation(state, memberIds[1]), Citation(state, memberIds[2]), Citation(state, memberIds[3])) };
            candidates.Add(candidate);
        }

        var declarationBudget = Math.Max(0, limits.MaxEvidenceReferences - (int)referenceCount);
        var declarations = cancellation.IsCancellationRequested ? [] : BuildDeclarations(state, data, candidates, bindings, skipped, declarationBudget, historical, cancellation);
        if (cancellation.IsCancellationRequested && !stopReasons.Contains("CANCELLED", StringComparer.Ordinal)) stopReasons.Add("CANCELLED");
        if (skipped.Any(s => s.Reason == "DECLARATION_BUDGET")) stopReasons.Add("DECLARATION_BUDGET");
        // Candidate extraction can finish over the portion it was given while the underlying
        // Explore walk stopped at a frontier. Do not report that subset as a complete inventory.
        if (!result.Analysis.Complete)
        {
            stopReasons.Add("EXPLORE_INCOMPLETE");
            stopReasons.AddRange(result.Analysis.StopReasons.Select(reason => "EXPLORE_STOP:" + reason));
        }
        var allIds = candidates.SelectMany(CitationIds).Concat(declarations.Select(d => d.EvidenceId))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var incompleteUnits = data.UnitResultIds.Select(id => state.DataUnits[id]).Any(u => !u.Analysis.Complete);
        if (incompleteUnits) stopReasons.Add("INCOMPLETE_DATA_EXTRACTION");
        var schema = state.SchemaMaps[data.SchemaMapId];
        if (schema.SchemaResultIds.Select(id => state.Schemas[id]).Any(x => !AblSchemaAnalyzer.ExtractsValidationDeclarations(x.AdapterVersion)))
            reportWarnings.Add("SCHEMA_VALIDATION_DECLARATIONS_NOT_EXTRACTED");
        var scopeStatement = "Candidatos deterministas de relaciones estructurales y ocurrencias de control/datos; guardas y manejadores no se ejecutan. " +
            "No acredita reglas de negocio, valores, dispatch, alcance, vigencia, comportamiento AVM ni aceptación F0/F1/F2.";
        if (memberMap is not null)
            scopeStatement += " Asignaciones receiver:member son citas léxicas del RHS opaco; no confirman destino, valor, dispatch ni efecto.";
        var report = new RuleCandidateReport("", reportVersion, result.Id, control.Id, data.Id, graph.SnapshotId, graph.ProfileId,
            graph.Generation, limits, stopReasons.Count == 0 && examined == work.Count,
            examined, Math.Max(0, work.Count - examined), candidates, skipped, declarations,
            stopReasons.Distinct(StringComparer.Ordinal).ToList(), result.Analysis.NeedIds.Order(StringComparer.Ordinal).ToList(),
            reportWarnings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), scopeStatement)
        { MemberAssignmentMapId = memberAssignmentMapId };
        report = report with { Id = Wire.Hash(Wire.Encode(report)) };
        var currentSnapshot = state.Snapshots[graph.SnapshotId];
        return new(report, currentSnapshot.SourceId, currentSnapshot.Root, allIds);
    }

    internal static bool IsDataAction(AblDataBinding binding, AblDataResult unit)
    {
        if (binding.Status != "NominalCandidate" || binding.Name is null) return false;
        var statement = unit.Analysis.Statements.Single(s => s.Id == binding.StatementId);
        if (statement.FormUnknown) return false;
        return statement.Operation switch
        {
            "Assign" => binding.Role is "WriteField" or "WriteName",
            "Create" => binding.Role == "CreateRecord",
            "Delete" => binding.Role == "DeleteRecord",
            _ => false
        };
    }

    private static bool IsPotentialDataAction(AblDataBinding binding) =>
        binding.Role is "WriteField" or "WriteName" or "CreateRecord" or "DeleteRecord" or "Unknown";

    private static bool IsActionNode(AblControlNode node)
    {
        if (node.Kind is not ("Statement" or "Policy")) return false;
        if (node.Effects.Count > 0 || node.Transfers.Count > 0) return true;
        return node.Symbol is "RETURN" or "UNDO" or "THROW" or "ERROR" or "NO-APPLY" or "STOP" or "QUIT";
    }

    private static string DataActionSummary(WorkspaceState state, AblDataBinding binding, bool nominalUnknown = false)
    {
        var statement = state.DataUnits[binding.UnitResultId].Analysis.Statements.Single(s => s.Id == binding.StatementId);
        return $"Operación textual {statement.Operation}; acceso {binding.Role} a {binding.Name}; vínculo de esquema nominal candidato, no efecto de datos confirmado.";
    }

    private static List<RuleCandidateNominalSchemaCandidate>? NominalSchemaCandidates(WorkspaceState state,
        AblDataMap data, AblDataBinding binding, AblDataResult unit, AblControlMap control)
    {
        // Capability versions are pinned: advancing the current analyzer must not
        // silently change the reconstruction/hash of an already persisted report.
        var supportedDataVersion = data.AdapterVersion is "abl-data-access/3" or "abl-data-access/4" or "abl-data-access/5" or "abl-data-access/6" or "abl-data-access/7" or "abl-data-access/8" or "abl-data-access/9" or "abl-data-access/10" or "abl-data-access/11" or "abl-data-access/12";
        if (!supportedDataVersion || binding.Status is not ("NominalCandidate" or "ContextUnknown") || binding.Role != "DeleteRecord"
            || binding.Name is null || binding.CandidateIds.Count != 1) return null;
        var statement = unit.Analysis.Statements.Single(s => s.Id == binding.StatementId);
        if (statement.Operation != "Delete" || statement.FormUnknown || statement.ScopeId is null) return null;
        var blocked = new HashSet<string>(StringComparer.Ordinal)
        {
            "DATA_FORM_UNKNOWN", "STATEMENT_SCOPE_UNKNOWN", "CONTROL_HANDLER_SCOPE_UNKNOWN",
            "LOCAL_DECLARATION_AMBIGUOUS_OR_NOT_PRIOR", "LOCAL_DECLARATION_NOT_DATABASE_OBJECT",
            "LOCAL_INCLUDE_OR_PREPROCESSOR_SCOPE_UNEXPANDED", "LOCAL_BUFFER_ALIAS_NOT_PROMOTED",
            "BUFFER_TARGET_UNKNOWN", "UNQUALIFIED_ACCESS_NOT_SCHEMA_LINKED",
            "DATA_CONTEXT_UNCLASSIFIED"
        };
        if ((binding.ContextReasons ?? []).Any(blocked.Contains)) return null;
        var access = unit.Analysis.Accesses.Single(a => a.Id == binding.AccessId);
        if (control.Nodes.Any(n => state.Controls.TryGetValue(n.UnitResultId, out var controlUnit)
            && controlUnit.UnitPath == unit.UnitPath && (n.Node.Kind is "Catch" or "Finally")
            && n.Node.Extent is { } extent && access.Location.ByteOffset >= extent.ByteOffset
            && access.Location.ByteOffset < extent.ByteOffset + extent.ByteLength)) return null;
        if (!state.SchemaMaps.TryGetValue(data.SchemaMapId, out var schema)) return null;
        var target = schema.Objects.SingleOrDefault(o => o.Id == binding.CandidateIds[0] && o.Definition.Kind == "Table");
        if (target is null) return null;
        return [new RuleCandidateNominalSchemaCandidate(target.Id, target.Definition.Kind, target.Definition.Name,
            Citation(state, target.EvidenceId))];
    }

    private static string ControlActionSummary(AblControlNode node)
    {
        var effects = node.Effects.Count == 0 ? "sin efecto etiquetado" : string.Join(",", node.Effects);
        var transfers = node.Transfers.Count == 0 ? "sin transferencia etiquetada" : string.Join(",", node.Transfers.Select(t => t.Action));
        return $"Ocurrencia textual {node.Symbol ?? node.Kind}; efectos declarados [{effects}]; transferencias candidatas [{transfers}], sin ejecución ni dispatch confirmado.";
    }

    private static string MemberAssignmentSummary(AblMemberAssignment assignment, AblControlNode? controlNode)
    {
        var form = assignment.ExplicitAssign ? "ASSIGN " : "";
        var control = controlNode is null ? "" : $"; nodo de control {controlNode.Symbol ?? controlNode.Kind}";
        return $"Asignación léxica {form}{assignment.Receiver}:{assignment.Member} = RHS; el lado derecho es opaco y no se evalúa{control}. " +
            "No confirma despacho del receptor, valor, destino de datos ni efecto de negocio.";
    }

    private static List<RuleCandidateFact> AlternativeFacts(WorkspaceState state, AblControlMap control,
        AblControlContext context, string unitPath)
    {
        var facts = new List<RuleCandidateFact>();
        var byId = control.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var guard in context.Guards.Where(g => g.Branch is "Then" or "Else"))
        {
            if (!byId.TryGetValue(guard.IfNodeId, out var conditional) || conditional.UnitResultId != control.UnitResultIds
                    .Select(id => state.Controls[id]).Single(u => u.UnitPath == unitPath).Id) continue;
            var opposite = guard.Branch == "Then" ? "Else" : "Then";
            var sibling = control.Nodes.Where(n => n.UnitResultId == conditional.UnitResultId && n.Node.ParentId == conditional.LocalId
                    && n.Node.Role == opposite && n.Node.Kind != "Join")
                .OrderBy(n => n.Node.Header?.ByteOffset ?? long.MaxValue).FirstOrDefault();
            var evidenceId = sibling?.EvidenceId ?? sibling?.GuardEvidenceId;
            if (sibling is not null && evidenceId is not null)
                facts.Add(new("Extraido", $"Rama hermana {opposite} declarada; no se asume equivalencia ni resultado alternativo.", [Citation(state, evidenceId)]));
        }
        if (facts.Count == 0) facts.Add(new("Desconocido", "No se encontró una rama hermana citable en el alcance verificado.", []));
        return facts;
    }

    private static List<RuleCandidateFact> ExceptionFacts(WorkspaceState state, AblControlContext context, string reportVersion)
    {
        var handlers = context.DeclaredHandlers.Where(n => reportVersion is not (FinalizationVersion or Version) || n.Node.Kind != "Finally");
        var facts = handlers.Select(n => n.EvidenceId).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(id => new RuleCandidateFact("Extraido", "Manejador declarado; despacho/activación y efecto siguen desconocidos.",
                [Citation(state, id)])).ToList();
        if (facts.Count == 0) facts.Add(new("Desconocido", "No se encontró manejador declarado en el contexto citado.", []));
        return facts;
    }

    private static List<RuleCandidateFact> FinalizationFacts(WorkspaceState state, AblControlContext context)
    {
        var facts = context.DeclaredHandlers.Where(n => n.Node.Kind == "Finally")
            .Select(n => n.EvidenceId).OfType<string>().Distinct(StringComparer.Ordinal)
            .Select(id => new RuleCandidateFact("Extraido",
                "Bloque FINALLY declarado; finalización sintáctica, no captura ni manejo de excepción, despacho o ejecución confirmada.",
                [Citation(state, id)])).ToList();
        if (facts.Count == 0) facts.Add(new("Desconocido", "No se encontró bloque FINALLY declarado en el contexto citado.", []));
        return facts;
    }

    private static List<RuleCandidateDeclaration> BuildDeclarations(WorkspaceState state, AblDataMap data,
        List<RuleCandidate> candidates, List<AblDataBinding> bindings, List<RuleCandidateSkip> skipped,
        int maxDeclarations, bool historical, CancellationToken cancellation)
    {
        var schema = state.SchemaMaps[data.SchemaMapId];
        var byBinding = candidates.Where(c => c.DataBindingId is not null)
            .Join(bindings, c => c.DataBindingId, b => b.Id,
                (c, b) => (Candidate: c, Binding: b)).ToList();
        var result = new List<RuleCandidateDeclaration>();
        foreach (var schemaResultId in schema.SchemaResultIds)
        {
            if (cancellation.IsCancellationRequested) return result;
            if (!state.Schemas.TryGetValue(schemaResultId, out var schemaResult) || schemaResult.Analysis.ValidationDeclarations is not { } declarations) continue;
            foreach (var declaration in declarations)
            {
                if (cancellation.IsCancellationRequested) return result;
                if (result.Count >= maxDeclarations) { skipped.Add(new("schema:" + declaration.Id, schemaResult.UnitPath, "DECLARATION_BUDGET")); return result; }
                var evidenceId = schemaResult.EvidenceByItem.GetValueOrDefault(declaration.Id);
                if (evidenceId is null) continue;
                var snapshot = state.Snapshots[schemaResult.SnapshotId];
                if (!state.Evidence.TryGetValue(evidenceId, out var evidence) || evidence.Location.ByteLength is <= 0 or > 8192
                    || !CanCite(state, snapshot, evidenceId, historical))
                { skipped.Add(new("schema:" + declaration.Id, schemaResult.UnitPath, "DECLARATION_CITATION_RANGE_UNAVAILABLE")); continue; }
                var owner = schema.Objects.SingleOrDefault(o => o.UnitResultId == schemaResult.Id && o.LocalId == declaration.OwnerId);
                List<string> candidateKeys = owner is null ? [] : byBinding.Where(pair => pair.Binding.CandidateIds.Contains(owner.Id, StringComparer.Ordinal))
                    .Select(pair => pair.Candidate.Key).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                foreach (var key in candidateKeys.DefaultIfEmpty())
                {
                    if (result.Count >= maxDeclarations)
                    { skipped.Add(new("schema:" + declaration.Id, schemaResult.UnitPath, "DECLARATION_BUDGET")); return result; }
                    result.Add(new(declaration.Kind, declaration.OwnerId, declaration.Text, schemaResult.UnitPath, schemaResult.SourceSha256,
                        evidenceId, declaration.Location.ByteOffset, declaration.Location.ByteLength, "", key,
                        "Extraido", "DECLARATION_NOT_EVALUATED"));
                }
            }
        }
        return result.OrderBy(d => d.UnitPath, StringComparer.Ordinal).ThenBy(d => d.ByteOffset).ThenBy(d => d.EvidenceId, StringComparer.Ordinal).ToList();
    }

    private static RuleCandidateCitation Citation(WorkspaceState state, string evidenceId)
    {
        var evidence = state.Evidence[evidenceId];
        return new(evidence.Id, evidence.UnitPath, evidence.SourceSha256, evidence.Location.ByteOffset,
            evidence.Location.ByteLength, "", null);
    }

    internal static bool CanCite(WorkspaceState state, Snapshot snapshot, string evidenceId, bool historical = false)
    {
        if (!state.Evidence.TryGetValue(evidenceId, out var evidence) || evidence.SnapshotId != snapshot.Id || !historical && evidence.Obsolete
            || evidence.Location.ByteLength is <= 0 or > 8192) return false;
        var unit = snapshot.Entries.SingleOrDefault(e => e.Path == evidence.UnitPath);
        return unit is { State: EntryState.Incluida, Bytes: not null }
            && evidence.Location.ByteOffset >= 0 && evidence.Location.ByteOffset <= unit.Bytes.Value - evidence.Location.ByteLength
            && evidence.SourceSha256 == unit.Sha256;
    }

    internal static IEnumerable<string> CitationIds(RuleCandidate candidate) =>
        candidate.Condition.Citations.Concat(candidate.Action.Citations).Concat(candidate.Alternatives.SelectMany(x => x.Citations))
            .Concat(candidate.Exceptions.SelectMany(x => x.Citations)).Concat(candidate.Finalizations?.SelectMany(x => x.Citations) ?? [])
            .Concat(candidate.Scope.Citations).Concat(candidate.Validity.Citations)
            .Concat(candidate.NominalSchemaCandidates?.Select(x => x.Citation) ?? [])
            .Concat(candidate.MemberAssignment is { } assignment
                ? [assignment.Statement, assignment.Lhs, assignment.Operator, assignment.Rhs]
                : [])
            .Select(c => c.EvidenceId);

    internal static HypothesisSpec ToHypothesisSpec(RuleCandidateReport report, IEnumerable<string> selectedKeys)
    {
        var keys = selectedKeys.ToList();
        Wire.Require(report.Complete && keys.Count > 0 && keys.Distinct(StringComparer.Ordinal).Count() == keys.Count
            && keys.All(key => report.Candidates.Any(candidate => candidate.Key == key)),
            "Reporte incompleto o selección de candidatos inválida.");
        static List<string> Ids(RuleCandidateFact fact) => fact.Citations.Select(c => c.EvidenceId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        static string? Proposal(RuleCandidateFact fact) => fact.State == "Desconocido" || fact.Summary is null
            ? null : fact.State + ": " + fact.Summary;
        var proposals = report.Candidates.Where(c => keys.Contains(c.Key, StringComparer.Ordinal)).OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(candidate =>
            {
                var nominalSchemaEvidence = candidate.NominalSchemaCandidates?.Select(x => x.Citation.EvidenceId)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList() ?? [];
                var aspects = new List<HypothesisAspect>
                {
                    new("condition", "Condition", Proposal(candidate.Condition), Ids(candidate.Condition)),
                    new("effect", "Effect", Proposal(candidate.Action), Ids(candidate.Action)),
                    new("scope", "Scope", null, nominalSchemaEvidence), new("validity", "Validity", null, [])
                };
                List<RuleCandidateFact> alternatives = candidate.Alternatives.Count == 0
                    ? [new RuleCandidateFact("Desconocido", "No se generó descripción de rama alternativa.", [])]
                    : candidate.Alternatives;
                for (var i = 0; i < alternatives.Count; i++)
                    aspects.Add(new("alternative_" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "Alternative",
                        Proposal(alternatives[i]), Ids(alternatives[i])));
                List<RuleCandidateFact> exceptions = candidate.Exceptions.Count == 0
                    ? [new RuleCandidateFact("Desconocido", "No se generó descripción de manejadores.", [])]
                    : candidate.Exceptions;
                for (var i = 0; i < exceptions.Count; i++)
                    aspects.Add(new("exception_" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "Exception",
                        Proposal(exceptions[i]), Ids(exceptions[i])));
                if (candidate.Finalizations is { } finalizations)
                    for (var i = 0; i < finalizations.Count; i++)
                        aspects.Add(new("finalization_" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), "Finalization",
                            Proposal(finalizations[i]), Ids(finalizations[i])));
                var summary = "Candidato técnico estructurado, sin semántica de negocio aprobada; reporte " + report.Id;
                return new HypothesisProposal(candidate.Key, "Regla técnica candidata " + candidate.Key, [], summary, aspects, []);
            }).ToList();
        return new(proposals);
    }

    internal static RuleCandidateReport AttachEvidence(RuleCandidateReport report, IReadOnlyDictionary<string, AblEvidenceExcerpt> excerpts)
    {
        RuleCandidateCitation AttachCitation(RuleCandidateCitation citation) => excerpts.TryGetValue(citation.EvidenceId, out var excerpt)
            ? citation with { RangeSha256 = excerpt.RangeSha256, Text = excerpt.Text }
            : citation;
        RuleCandidateFact AttachFact(RuleCandidateFact fact) => fact with { Citations = fact.Citations.Select(AttachCitation).ToList() };
        var candidates = report.Candidates.Select(candidate => candidate with
        {
            Condition = AttachFact(candidate.Condition), Action = AttachFact(candidate.Action),
            Alternatives = candidate.Alternatives.Select(AttachFact).ToList(), Exceptions = candidate.Exceptions.Select(AttachFact).ToList(),
            Finalizations = candidate.Finalizations?.Select(AttachFact).ToList(),
            Scope = AttachFact(candidate.Scope), Validity = AttachFact(candidate.Validity),
            NominalSchemaCandidates = candidate.NominalSchemaCandidates?.Select(x => x with { Citation = AttachCitation(x.Citation) }).ToList(),
            MemberAssignment = candidate.MemberAssignment is { } assignment ? assignment with
            {
                Statement = AttachCitation(assignment.Statement), Lhs = AttachCitation(assignment.Lhs),
                Operator = AttachCitation(assignment.Operator), Rhs = AttachCitation(assignment.Rhs)
            } : null
        }).ToList();
        var declarations = report.Declarations.Select(d => excerpts.TryGetValue(d.EvidenceId, out var excerpt)
            ? d with { RangeSha256 = excerpt.RangeSha256 }
            : d).ToList();
        return report with { Candidates = candidates, Declarations = declarations };
    }
}


