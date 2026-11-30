namespace Rag.Core;

internal sealed class AblModuleBudgetException(string message) : Exception(message);

internal static class AblModuleGraph
{
    internal static AblModuleGraphDraft Build(WorkspaceState state, List<AblModuleResult> units, AblValueMap values,
        AblModuleLimits limits, CancellationToken cancellation = default)
    {
        limits.Validate();
        if (units.Sum(u => (long)u.Analysis.ParameterIds.Count) > limits.MaxParameters
            || units.Sum(u => (long)u.Analysis.CallCheckIds.Count) > limits.MaxCalls) throw new AblModuleBudgetException("Presupuesto agregado entre módulos agotado.");
        var checks = new List<AblModuleCheck>(); var bridges = new List<AblModuleBridge>();
        var matchCount = 0;
        var byPath = units.ToDictionary(u => u.UnitPath, StringComparer.Ordinal);
        var nodes = values.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var lexical = state.AblGraphs[state.StructureMaps[state.ContractMaps[values.ContractMapId].StructureMapId].LexicalGraphId];
        var lexicalByRange = lexical.Edges.ToLookup(e => (e.From, e.Location.ByteOffset, e.Location.ByteLength));
        var declarationsByModule = units.ToDictionary(u => u.Id, u => state.StructureUnits[state.CallContracts[state.Values[u.ValueResultId].ContractResultId].StructureResultId]
            .Analysis.Declarations.ToDictionary(d => d.Id, StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var unit in units)
        {
            var value = state.Values[unit.ValueResultId]; var contract = state.CallContracts[value.ContractResultId]; var structure = state.StructureUnits[contract.StructureResultId];
            var callIndex = structure.Analysis.Calls.ToDictionary(c => c.Id, StringComparer.Ordinal); var contractIndex = contract.Analysis.Checks.ToDictionary(c => c.Id, StringComparer.Ordinal);
            var expressions = value.Analysis.Expressions.OrderBy(e => e.Location.ByteOffset).ToList();
            AblExpression? ArgumentExpression(AblActualArgument actual)
            {
                var low = 0; var high = expressions.Count;
                while (low < high) { var mid = low + (high - low) / 2; if (expressions[mid].Location.ByteOffset < actual.Location.ByteOffset) low = mid + 1; else high = mid; }
                AblExpression? found = null; var end = actual.Location.ByteOffset + actual.Location.ByteLength;
                for (var p = low; p < expressions.Count && expressions[p].Location.ByteOffset < end; p++)
                {
                    var expression = expressions[p];
                    if (expression.Location.ByteOffset + expression.Location.ByteLength <= end && (found is null || expression.Location.ByteLength > found.Location.ByteLength)) found = expression;
                }
                return found;
            }
            foreach (var checkId in unit.Analysis.CallCheckIds)
            {
                cancellation.ThrowIfCancellationRequested(); var prior = contractIndex[checkId]; var call = callIndex[prior.CallId];
                var edges = lexicalByRange[(unit.UnitPath, call.Location.ByteOffset, call.Location.ByteLength)];
                var edge = edges.Count() == 1 ? edges.First() : null;
                AblModuleResult? target = edge?.To is not null ? byPath.GetValueOrDefault(edge.To) : null;
                var targetValue = target is null ? null : state.Values[target.ValueResultId];
                var parameters = target is null ? [] : target.Analysis.ParameterIds.Select(id => declarationsByModule[target.Id][id]).ToList();
                var binding = edge?.Binding.ToString() ?? "Unsupported";
                var eligible = call.Binding == AblLocalBinding.External && edge is { Binding: AblBinding.CandidateInInventory, ContextDependent: false }
                    && target is { Analysis.EntrySupported: true } && structure.Analysis.LocalBindingSafe && call.ScopeId is not null
                    && state.Snapshots[unit.SnapshotId].Profile.Unknowns().Count == 0 && prior.ArgumentsComplete && prior.Arguments.All(a => a.SupportedForm);
                var count = !eligible ? AblComparison.Unknown : prior.Arguments.Count == parameters.Count ? AblComparison.Same : AblComparison.Different;
                var matches = new List<AblModuleMatch>();
                for (var i = 0; i < Math.Max(prior.Arguments.Count, parameters.Count); i++)
                {
                    if (matchCount++ >= limits.MaxMatches) throw new AblModuleBudgetException("Presupuesto de correspondencias entre módulos agotado.");
                    cancellation.ThrowIfCancellationRequested(); var actual = prior.Arguments.ElementAtOrDefault(i); var parameter = parameters.ElementAtOrDefault(i);
                    var mode = eligible && actual is not null && parameter is not null ? actual.Mode.Equals(parameter.Direction, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                    var type = eligible && actual?.TypeName is not null && parameter?.TypeName is not null ? actual.TypeName.Equals(parameter.TypeName, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                    var writable = parameter?.Direction?.Equals("INPUT", StringComparison.OrdinalIgnoreCase) == true ? AblComparison.NotRequired
                        : actual?.Writable is null ? AblComparison.Unknown : actual.Writable.Value ? AblComparison.Same : AblComparison.Different;
                    var expression = actual is null ? null : ArgumentExpression(actual);
                    string? inputNode = expression is null ? null : Wire.Id(value.Id, expression.Id);
                    string? parameterNode = parameter is null ? null : Wire.Id(targetValue!.Id, parameter.Id);
                    string? outputNode = actual?.DeclarationId is null ? null : Wire.Id(value.Id, actual.DeclarationId);
                    matches.Add(new(i + 1, actual?.Id, parameter?.Id, mode, type, writable, inputNode, parameterNode, outputNode,
                        actual is null ? null : contract.EvidenceByItem[actual.Id], parameter is null ? null : target!.EvidenceByItem[parameter.Id]));
                }
                var status = AblCallAnalyzer.Status(eligible, count, matches.Select(m => new AblArgumentMatch(m.Position, m.ArgumentId, m.ParameterId, m.Mode, m.Type, m.Writable)).ToList());
                var reason = status switch { AblCallStatus.MatchedSubset => "Ambos extremos nominales concuerdan en el subconjunto; destino y flujo siguen candidatos.",
                    AblCallStatus.ContradictedSubset => "Discrepancia demostrada en cantidad/modo/asignabilidad del subconjunto; no diagnostica AVM completo.",
                    _ => "Destino, contexto, firma, argumento o tipo/conversión sin demostrar; no se promueve a enlace de flujo." };
                var id = Wire.Id(unit.Id, checkId);
                var check = new AblModuleCheck(id, unit.Id, checkId, target?.Id, binding, reason, count, status, matches,
                    structure.EvidenceByItem[call.Id], target?.EvidenceByItem.GetValueOrDefault("entry"), ""); checks.Add(check);
                if (status != AblCallStatus.MatchedSubset) continue;
                foreach (var match in matches)
                {
                    var mode = parameters[match.Position - 1].Direction!;
                    void Bridge(string? from, string? to, string kind)
                    {
                        if (from is null || to is null || !nodes.TryGetValue(from, out var a) || !nodes.TryGetValue(to, out var b) || a.EvidenceId is null || b.EvidenceId is null) return;
                        if (bridges.Count >= limits.MaxBridges) throw new AblModuleBudgetException("Presupuesto de puentes entre módulos agotado.");
                        bridges.Add(new(Wire.Id(id, match.Position.ToString(System.Globalization.CultureInfo.InvariantCulture), kind), from, to, kind,
                            id, match.Position, a.EvidenceId, b.EvidenceId, ""));
                    }
                    if (mode is "INPUT" or "INPUT-OUTPUT") Bridge(match.InputNodeId, match.ParameterNodeId, "ExternalInputCandidate");
                    if (mode is "OUTPUT" or "INPUT-OUTPUT") Bridge(match.ParameterNodeId, match.OutputNodeId, "ExternalOutputCandidate");
                }
            }
        }
        var graph = values.Nodes.ToDictionary(n => n.Id, n => new WorkItem { Id = n.Id }, StringComparer.Ordinal);
        foreach (var link in values.Links) graph[link.From].DependsOn.Add(link.To);
        foreach (var bridge in bridges) graph[bridge.From].DependsOn.Add(bridge.To);
        cancellation.ThrowIfCancellationRequested(); var cycles = DependencyGraph.Cycles(graph); cancellation.ThrowIfCancellationRequested();
        return new(checks, bridges, cycles);
    }
}
