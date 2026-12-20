namespace Rag.Core;

internal sealed class AblDynamicBudgetException(string message) : Exception(message);

internal static class AblDynamicGraph
{
    internal sealed class Context(List<AblDynamicNode> nodes, List<AblDynamicLink> links,
        Dictionary<string, (string Name, string Kind)> references, HashSet<string> cycleNodes)
    {
        public List<AblDynamicNode> Nodes { get; } = nodes;
        public List<AblDynamicLink> Links { get; } = links;
        public Dictionary<string, (string Name, string Kind)> References { get; } = references;
        public HashSet<string> CycleNodes { get; } = cycleNodes;
        public Dictionary<string, AblDynamicNode> NodeIndex { get; } = nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        public Dictionary<string, List<AblDynamicLink>> Incoming { get; } = links.GroupBy(l => l.To).ToDictionary(g => g.Key, g => g.OrderBy(l => l.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
    }
    internal static Context ContextFor(WorkspaceState state, List<AblDynamicResult> units, AblModuleMap modules)
    {
        var values = state.ValueMaps[modules.ValueMapId];
        var valuePaths = modules.UnitResultIds.Select(id => state.ModuleUnits[id]).ToDictionary(u => u.ValueResultId, u => u.UnitPath, StringComparer.Ordinal);
        var nodes = values.Nodes.Select(n => new AblDynamicNode(n.Id, n.Kind, n.Symbol, valuePaths[n.UnitResultId], n.EvidenceId)).ToList();
        var links = values.Links.Select(l => new AblDynamicLink(l.Id, l.From, l.To, l.Kind, l.EvidenceId, NameTransfer: l.ContractStatus is null or AblCallStatus.MatchedSubset))
            .Concat(modules.Bridges.Select(b => new AblDynamicLink(b.Id, b.From, b.To, b.Kind, b.EvidenceId))).ToList();
        var references = new Dictionary<string, (string Name, string Kind)>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            var module = state.ModuleUnits[unit.ModuleResultId];
            string Node(string local) => Wire.Id(unit.Id, local);
            foreach (var hint in unit.Analysis.Hints) references[Wire.Id(module.ValueResultId, hint.ValueExpressionId)] = (hint.ReferenceName, hint.ReferenceKind);
            foreach (var expression in unit.Analysis.Expressions)
            {
                var id = Node(expression.Id); nodes.Add(new(id, expression.Kind, expression.Symbol, unit.UnitPath, unit.EvidenceByItem[expression.Id]));
                if (expression.ReferenceKind is not null && expression.Symbol is not null) references[id] = (expression.Symbol, expression.ReferenceKind);
                void Link(string from, string kind) => links.Add(new(Wire.Id(unit.Id, from, id, kind), from, id, kind, "", expression.Id, unit.Id));
                foreach (var child in expression.Children) Link(Node(child), "DynamicOperand");
                if (expression.DeclarationId is not null) Link(Wire.Id(module.ValueResultId, expression.DeclarationId), "DynamicDeclarationOrigin");
                if (expression.BaseExpressionId is not null) Link(Wire.Id(module.ValueResultId, expression.BaseExpressionId), "DynamicBaseExpressionOrigin");
            }
            foreach(var fact in unit.Analysis.InstanceHandleFlow?.Facts ?? [])
            {
                var creation=Node(fact.Id+":creation");
                nodes.Add(new(creation,"PersistentProcedureCreation",fact.ReferenceName,unit.UnitPath,unit.EvidenceByItem[fact.Id+":creation"]));
                references[creation]=(fact.ReferenceName,"ProcedureCreation");
                var declaration=Node(fact.Id+":declaration");
                nodes.Add(new(declaration,"InstanceHandleDeclaration",null,unit.UnitPath,unit.EvidenceByItem[fact.Id+":declaration"]));
                void FlowLink(string from,string to,string kind,string anchor) => links.Add(new(Wire.Id(unit.Id,fact.Id,from,to,kind),from,to,kind,"",anchor,unit.Id,NameTransfer:false));
                FlowLink(declaration,creation,"InstanceHandleStorage",fact.Id+":creation");
                var prior=creation;
                for(var i=0;i<fact.InvocationPath.Count;i++)
                {
                    var local=fact.Id+":hop:"+i;var hop=Node(local);
                    nodes.Add(new(hop,"ConditionalLocalInvocation",null,unit.UnitPath,unit.EvidenceByItem[local]));
                    FlowLink(prior,hop,"ConditionalInstanceContext",local); prior=hop;
                }
                FlowLink(prior,Node(fact.ReceiverExpressionId),"PotentialInstanceHandleOrigin",fact.Id+":creation");
            }
        }
        return new(nodes, links, references, modules.Cycles.SelectMany(c => c).ToHashSet(StringComparer.Ordinal));
    }
    internal static AblDynamicWalk Walk(Context context, string root, bool eligibleAsName, int maxDepth, int maxVisits, CancellationToken cancellation = default)
    {
        Wire.Require(maxDepth is >= 0 and <= 256 && maxVisits is >= 1 and <= 400000, "Presupuesto de recorrido dinámico inválido.");
        var nodes = context.NodeIndex; Wire.Require(nodes.ContainsKey(root), "Expresión raíz fuera del grafo dinámico."); var incoming = context.Incoming;
        var seen = new HashSet<(string, bool)>(); var included = new Dictionary<string, AblDynamicLink>(StringComparer.Ordinal); var visited = new HashSet<string>(StringComparer.Ordinal);
        var origins = new List<AblDynamicOrigin>(); var reasons = new HashSet<string>(StringComparer.Ordinal); var queue = new Queue<(string Id, bool Eligible, int Depth)>(); queue.Enqueue((root, eligibleAsName, 0));
        var truncated = false;
        while (queue.TryDequeue(out var next))
        {
            cancellation.ThrowIfCancellationRequested(); if (seen.Contains((next.Id, next.Eligible))) continue;
            if (seen.Count >= maxVisits) { truncated = true; reasons.Add("ORIGIN_VISITS_EXHAUSTED"); break; }
            seen.Add((next.Id, next.Eligible)); visited.Add(next.Id); var node = nodes[next.Id]; var pass = next.Eligible;
            if (node.Kind is "Constructed" or "Binary" or "Unary" or "Unknown" or "Opaque") { pass = false; reasons.Add("CONSTRUCTION_OR_EXPRESSION_NOT_EVALUATED"); }
            if(node.Kind == "PersistentProcedureCreation") {pass=false;reasons.Add("PROCEDURE_INSTANCE_IDENTITY_UNVERIFIED");}
            if (context.CycleNodes.Contains(next.Id)) reasons.Add("POTENTIAL_GRAPH_CYCLE");
            var prior = incoming.GetValueOrDefault(next.Id) ?? [];
            if (context.References.TryGetValue(next.Id, out var reference)) origins.Add(new(next.Id, pass, reference.Name, reference.Kind, node.UnitPath, node.EvidenceId));
            else if (prior.Count == 0) { origins.Add(new(next.Id, false, null, null, node.UnitPath, node.EvidenceId)); reasons.Add("ORIGIN_VALUE_OR_REFERENCE_UNKNOWN"); }
            if (next.Depth >= maxDepth && prior.Count > 0) { truncated = true; reasons.Add("ORIGIN_DEPTH_EXHAUSTED"); continue; }
            foreach (var link in prior)
            {
                // Un argumento de una función no es su retorno. Los enlaces explícitos de retorno siguen candidatos.
                var operandOnly = link.Kind == "ExpressionOperand" && node.Kind == "Function";
                if (!link.NameTransfer) reasons.Add("CONTRACT_TRANSFER_UNKNOWN");
                included.TryAdd(link.Id, link); queue.Enqueue((link.From, pass && !operandOnly && link.NameTransfer, next.Depth + 1));
            }
        }
        return new(seen.Count, visited.Order(StringComparer.Ordinal).ToList(), included.Values.OrderBy(l => l.Id, StringComparer.Ordinal).ToList(),
            origins.OrderBy(o => o.NodeId, StringComparer.Ordinal).ThenBy(o => o.EligibleAsName).ToList(), truncated, reasons.Order(StringComparer.Ordinal).ToList());
    }
    internal static AblDynamicGraphDraft Build(WorkspaceState state, List<AblDynamicResult> units, AblModuleMap modules, AblDynamicLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate();
        if (units.Sum(u => (long)u.Analysis.Calls.Count) > limits.MaxCalls || units.Sum(u => (long)u.Analysis.Expressions.Count) > limits.MaxExpressions
            || units.Sum(u => (long)u.Analysis.Hints.Count) > limits.MaxHints
            || units.Sum(u => (long)u.Analysis.Expressions.Count + (u.Analysis.InstanceHandleFlow?.Facts.Sum(f => (long)f.InvocationPath.Count+2) ?? 0)) > limits.MaxExpressions)
            throw new AblDynamicBudgetException("Presupuesto agregado de dinámica agotado.");
        var context = ContextFor(state, units, modules); var resolutions = new List<AblDynamicResolution>(); var visits = 0; var candidateCount = 0;
        var moduleUnits = modules.UnitResultIds.Select(id => state.ModuleUnits[id]).ToList(); var moduleByPath = moduleUnits.ToDictionary(u => u.UnitPath, StringComparer.Ordinal);
        var routines = moduleUnits.SelectMany(u => state.StructureUnits[state.CallContracts[state.Values[u.ValueResultId].ContractResultId].StructureResultId]
            .Analysis.Routines.Where(r => r.IsDefinition && r.Closed).Select(r => (Module: u, Routine: r))).ToList();
        foreach (var unit in units) foreach (var call in unit.Analysis.Calls)
        {
            cancellation.ThrowIfCancellationRequested(); var id = Wire.Id(unit.Id, call.Id); var root = Wire.Id(unit.Id, call.TargetExpressionId); var receiver = call.ReceiverExpressionId is null ? null : Wire.Id(unit.Id, call.ReceiverExpressionId);
            if (visits >= limits.MaxVisits) throw new AblDynamicBudgetException("Presupuesto agregado de visitas de origen agotado.");
            var targetWalk = Walk(context, root, true, limits.MaxDepth, limits.MaxVisits - visits, cancellation); visits += targetWalk.Visits;
            if (targetWalk.Reasons.Contains("ORIGIN_VISITS_EXHAUSTED")) throw new AblDynamicBudgetException("Presupuesto agregado de visitas de origen agotado.");
            AblDynamicWalk? receiverWalk = null;
            if (receiver is not null)
            {
                if (visits >= limits.MaxVisits) throw new AblDynamicBudgetException("Presupuesto agregado de visitas de receptor agotado.");
                receiverWalk = Walk(context, receiver, false, limits.MaxDepth, limits.MaxVisits - visits, cancellation); visits += receiverWalk.Visits;
                if (receiverWalk.Reasons.Contains("ORIGIN_VISITS_EXHAUSTED")) throw new AblDynamicBudgetException("Presupuesto agregado de visitas de receptor agotado.");
            }
            var candidates = new List<AblDynamicCandidate>(); var reasons = targetWalk.Reasons.Concat(receiverWalk?.Reasons ?? []).ToHashSet(StringComparer.Ordinal);
            reasons.Add("RUNTIME_PATHS_ORDER_AND_CONTEXT_UNKNOWN"); reasons.Add("DYNAMIC_PARAMETERS_NOT_CHECKED");
            if (call.ContextUnknown) reasons.Add("SOURCE_CONTEXT_UNKNOWN"); if (receiver is not null) reasons.Add("RECEIVER_DISPATCH_UNKNOWN");
            var receiverExpression=call.ReceiverExpressionId is null?null:unit.Analysis.Expressions.Single(e=>e.Id==call.ReceiverExpressionId);
            var mappedScope=receiverExpression?.DeclarationId is not null&&unit.Analysis.ReceiverScopes?.Bindings.Any(b=>b.DeclarationId==receiverExpression.DeclarationId&&b.UseLocation.ByteOffset==receiverExpression.Location.ByteOffset&&b.UseLocation.ByteLength==receiverExpression.Location.ByteLength)==true;
            if(mappedScope){reasons.Add("RECEIVER_DECLARATION_SCOPE_PROJECTED");reasons.Add("EFFECTIVE_EXPANSION_AND_RUNTIME_IDENTITY_UNVERIFIED");}
            if(receiver is not null && unit.Analysis.InstanceHandleFlow is { } flow)
                foreach(var diagnostic in flow.Diagnostics) reasons.Add(mappedScope&&diagnostic.Code=="HANDLE_FLOW_SCOPE_OR_PREPROCESSOR_UNPROVEN"?"HANDLE_WHOLE_UNIT_ORDER_EFFECTS_OR_INSTANCE_UNPROVEN":diagnostic.Code);
            if (call.Kind == "UnsupportedDynamicRun") reasons.Add("CALL_FORM_UNKNOWN");
            foreach (var group in targetWalk.Origins.Where(o => call.Kind != "UnsupportedDynamicRun" && o.EligibleAsName && o.ReferenceName is not null).GroupBy(o => (o.ReferenceName!, o.ReferenceKind!)))
            {
                void Candidate(string? path, string? symbolId, string binding, string? targetEvidence)
                {
                    if (candidateCount++ >= limits.MaxCandidates) throw new AblDynamicBudgetException("Presupuesto de destinos candidatos agotado.");
                    candidates.Add(new(Wire.Id(id, group.Key.Item1, group.Key.Item2, path ?? "", symbolId ?? "", binding), group.Key.Item1, group.Key.Item2, path, symbolId,
                        binding, group.Select(o => o.NodeId).Distinct().Order(StringComparer.Ordinal).ToList(), group.Select(o => o.EvidenceId).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList(), targetEvidence, ""));
                }
                if (group.Key.Item2 == "File")
                {
                    if (call.Kind == "DynamicFunction") { reasons.Add("FUNCTION_NAME_IS_NOT_FILE_RESOLUTION"); continue; }
                    var result = Workspace.Bind(state.Snapshots[unit.SnapshotId], new(AblReferenceKind.RunExternal, group.Key.Item1, call.Location, true), moduleByPath.Keys);
                    var target = result.Target is null ? null : moduleByPath.GetValueOrDefault(result.Target);
                    Candidate(result.Target, null, receiver is null ? result.Binding.ToString() : "ReceiverDispatchUnknown", target?.EvidenceByItem.GetValueOrDefault("entry"));
                }
                else
                {
                    var matches = routines.Where(p => p.Routine.Name.Equals(group.Key.Item1, StringComparison.OrdinalIgnoreCase)
                        && (call.Kind == "DynamicFunction" ? p.Routine.Kind == AblRoutineKind.Function : p.Routine.Kind == AblRoutineKind.Procedure)
                        && (receiver is not null || p.Module.UnitPath == unit.UnitPath)).ToList();
                    foreach (var match in matches)
                    {
                        var structure = state.StructureUnits[state.CallContracts[state.Values[match.Module.ValueResultId].ContractResultId].StructureResultId];
                        Candidate(match.Module.UnitPath, match.Routine.Id, receiver is null ? "LocalDefinitionCandidate" : "ReceiverDispatchUnknown", structure.EvidenceByItem[match.Routine.Id]);
                    }
                    if (matches.Count == 0) reasons.Add("ROUTINE_CONTEXT_OR_DEFINITION_UNKNOWN");
                }
            }
            var truncated = targetWalk.Truncated || receiverWalk?.Truncated == true;
            resolutions.Add(new(id, unit.Id, call.Id, call.Kind, root, receiver, truncated ? "Truncated" : candidates.Count > 0 ? "CandidatesOnly" : "Unknown", truncated,
                targetWalk.Origins, receiverWalk?.Origins ?? [], candidates.OrderBy(c => c.Id, StringComparer.Ordinal).ToList(), reasons.Order(StringComparer.Ordinal).ToList(), unit.EvidenceByItem[call.Id], ""));
        }
        return new(context.Nodes, context.Links, resolutions, resolutions.All(r => !r.Truncated));
    }
}
