namespace Rag.Core;

internal static class AblDataOriginPropagationProjection
{
    private readonly record struct Pair(string OriginId, string NodeId);
    private sealed record Relation(
        string Id, string Type, string From, string To, string Kind,
        string? SourceEvidenceId, string? TargetEvidenceId, string? RelationEvidenceId, string? PriorEvidenceId,
        bool ContextDependent, string? UnsupportedReason);
    private sealed record Cursor(Pair Pair, int NextRelationIndex);

    private static readonly HashSet<string> ValueKinds = new(StringComparer.Ordinal)
    {
        "ExpressionOperand", "DeclarationReference", "AssignmentCandidate", "ReturnCandidate",
        "FunctionArgumentCandidate", "FunctionReturnCandidate", "RunArgumentCandidate"
    };
    private static readonly HashSet<string> ModuleKinds = new(StringComparer.Ordinal)
    {
        "ExternalInputCandidate", "ExternalOutputCandidate"
    };

    public static AblDataOriginPropagationResult Build(AblValueMap valueMap, AblModuleMap moduleMap,
        AblDataOriginPropagationLimits limits, CancellationToken cancellation = default, AblDataOriginInputCoverage? inputCoverage = null)
    {
        limits.Validate();
        Wire.Require(valueMap is not null && moduleMap is not null, "Mapas de origenes requeridos.");
        Wire.Require(moduleMap.ValueMapId == valueMap.Id && moduleMap.SnapshotId == valueMap.SnapshotId
            && moduleMap.ProfileId == valueMap.ProfileId && moduleMap.Generation == valueMap.Generation,
            "Mapas de origenes mezclan instantanea, perfil, generacion o mapa simbolico.");

        var nodes = valueMap.Nodes.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var checks = moduleMap.Checks.ToDictionary(x => x.Id, StringComparer.Ordinal);
        var relations = new List<Relation>(valueMap.Links.Count + moduleMap.Bridges.Count);
        foreach (var link in valueMap.Links.OrderBy(x => x.From, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(nodes.ContainsKey(link.From) && nodes.ContainsKey(link.To), "Relacion simbolica sin extremos del mapa.");
            var from = nodes[link.From]; var to = nodes[link.To];
            string? unsupported = !ValueKinds.Contains(link.Kind) ? "UNSUPPORTED_RELATION_KIND"
                : link.ContractStatus is not null && link.ContractStatus != AblCallStatus.MatchedSubset
                    ? "CONTRACT_NOT_MATCHED:" + link.ContractStatus.Value
                    : from.EvidenceId is null ? "SOURCE_WITHOUT_CITATION"
                    : to.EvidenceId is null ? "TARGET_WITHOUT_CITATION" : null;
            relations.Add(new("value:" + link.Id, "ValueLink", link.From, link.To, link.Kind,
                from.EvidenceId, to.EvidenceId, link.EvidenceId, link.PriorEvidenceId, link.ContextDependent, unsupported));
        }
        foreach (var bridge in moduleMap.Bridges.OrderBy(x => x.From, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            Wire.Require(nodes.ContainsKey(bridge.From) && nodes.ContainsKey(bridge.To), "Puente de modulo sin extremos del mapa simbolico.");
            var from = nodes[bridge.From]; var to = nodes[bridge.To];
            Wire.Require(from.EvidenceId == bridge.SourceEvidenceId && to.EvidenceId == bridge.TargetEvidenceId,
                "Puente de modulo altero evidencia de sus extremos.");
            string? unsupported = !ModuleKinds.Contains(bridge.Kind) ? "UNSUPPORTED_RELATION_KIND"
                : !checks.TryGetValue(bridge.CheckId, out var check) ? "MODULE_CHECK_MISSING"
                : check.Status != AblCallStatus.MatchedSubset ? "MODULE_CHECK_NOT_MATCHED:" + check.Status
                : bridge.SourceEvidenceId is null ? "SOURCE_WITHOUT_CITATION"
                : bridge.TargetEvidenceId is null ? "TARGET_WITHOUT_CITATION" : null;
            relations.Add(new("module:" + bridge.Id, "ModuleBridge", bridge.From, bridge.To, bridge.Kind,
                bridge.SourceEvidenceId, bridge.TargetEvidenceId, bridge.EvidenceId, null, true, unsupported));
        }

        cancellation.ThrowIfCancellationRequested();
        var byFrom = relations.GroupBy(x => x.From, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var seeds = valueMap.Nodes.Where(x => x.EvidenceId is not null).OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => new AblDataOriginSeed(x.Id, x.Id, x.EvidenceId!, x.Kind, x.Symbol)).ToList();
        var excludedSeeds = valueMap.Nodes.Where(x => x.EvidenceId is null).OrderBy(x => x.Id, StringComparer.Ordinal)
            .Select(x => new AblDataOriginExcludedSeed(x.Id, x.Kind, x.Symbol, "NODE_WITHOUT_CITATION")).ToList();

        var stateByPair = new Dictionary<Pair, AblDataOriginState>();
        var states = new List<AblDataOriginState>();
        var boundaries = new List<AblDataOriginBoundary>();
        var frontier = new List<AblDataOriginFrontier>();
        var queue = new Queue<Cursor>();
        foreach (var seed in seeds)
        {
            cancellation.ThrowIfCancellationRequested();
            var pair = new Pair(seed.OriginId, seed.NodeId);
            if (states.Count >= limits.MaxStates)
            {
                frontier.Add(CursorFor(pair, 0, "PAIR_BUDGET_SEED", byFrom));
                continue;
            }
            var seedStateId = StateId(valueMap.Id, moduleMap.Id, pair);
            var state = new AblDataOriginState(seedStateId, seed.OriginId, seed.NodeId, seed.EvidenceId, seed.EvidenceId,
                null, null, null, null, null, null, null, null, Wire.Id("abl-data-origin-witness-v1", valueMap.Id, moduleMap.Id, seed.OriginId, seed.NodeId),
                0, false, "PotentialCandidate");
            stateByPair.Add(pair, state); states.Add(state); queue.Enqueue(new(pair, 0));
        }

        var stopReasons = new List<string>();
        var relationsExamined = 0;
        if (frontier.Count > 0)
        {
            stopReasons.Add("PAIR_BUDGET");
            while (queue.TryDequeue(out var pending)) frontier.Add(CursorFor(pending.Pair, pending.NextRelationIndex, "PENDING_AT_STOP", byFrom));
        }
        else
        {
            var stopped = false;
            while (queue.TryDequeue(out var cursor))
            {
                cancellation.ThrowIfCancellationRequested();
                var outgoing = byFrom.GetValueOrDefault(cursor.Pair.NodeId) ?? [];
                var current = stateByPair[cursor.Pair];
                for (var index = cursor.NextRelationIndex; index < outgoing.Length; index++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (relationsExamined >= limits.MaxRelations)
                    {
                        stopReasons.Add("RELATION_BUDGET");
                        frontier.Add(CursorFor(cursor.Pair, index, "RELATION_BUDGET", byFrom));
                        stopped = true; break;
                    }
                    var relation = outgoing[index];
                    relationsExamined++;
                    if (relation.UnsupportedReason is not null)
                    {
                        var boundaryId = Wire.Id("abl-data-origin-boundary-v1", valueMap.Id, moduleMap.Id, cursor.Pair.OriginId, relation.Id, relation.UnsupportedReason);
                        boundaries.Add(new(boundaryId, cursor.Pair.OriginId, relation.From, relation.To, relation.Id, relation.Type, relation.Kind,
                            relation.UnsupportedReason, relation.SourceEvidenceId, relation.TargetEvidenceId, relation.RelationEvidenceId,
                            relation.PriorEvidenceId, relation.ContextDependent));
                        continue;
                    }

                    var nextPair = new Pair(cursor.Pair.OriginId, relation.To);
                    if (stateByPair.ContainsKey(nextPair)) continue;
                    if (states.Count >= limits.MaxStates)
                    {
                        stopReasons.Add("PAIR_BUDGET");
                        frontier.Add(CursorFor(cursor.Pair, index, "PAIR_BUDGET", byFrom));
                        stopped = true; break;
                    }

                    var parent = current;
                    var nodeEvidence = relation.TargetEvidenceId!;
                    var contextDependent = parent.ContextDependent || relation.ContextDependent;
                    var stateId = StateId(valueMap.Id, moduleMap.Id, nextPair);
                    var witness = Wire.Id("abl-data-origin-witness-v1", parent.WitnessId, relation.Id);
                    var child = new AblDataOriginState(stateId, nextPair.OriginId, nextPair.NodeId, parent.OriginEvidenceId, nodeEvidence,
                        parent.StateId, relation.Id, relation.Type, relation.Kind, relation.SourceEvidenceId, relation.TargetEvidenceId,
                        relation.RelationEvidenceId, relation.PriorEvidenceId, witness, parent.Hops + 1, contextDependent,
                        contextDependent ? "ContextDependentCandidate" : "PotentialCandidate");
                    stateByPair.Add(nextPair, child); states.Add(child); queue.Enqueue(new(nextPair, 0));
                }
                if (stopped) break;
            }
            if (stopped)
                while (queue.TryDequeue(out var pending)) frontier.Add(CursorFor(pending.Pair, pending.NextRelationIndex, "PENDING_AT_STOP", byFrom));
        }

        cancellation.ThrowIfCancellationRequested();
        var inputSha = Wire.Hash(Wire.Encode(new
        {
            ValueMapId = valueMap.Id,
            ModuleMapId = moduleMap.Id,
            ProjectionContract = "abl-data-origin-propagation/v1"
        }));
        inputCoverage ??= new(false, true, true, []);
        var unsupportedRelationCount = relations.Count(x => x.UnsupportedReason is not null);
        var unmatchedModuleCheckCount = moduleMap.Checks.Count(x => x.Status != AblCallStatus.MatchedSubset);
        var coverageLimitations = new List<string>();
        if (inputCoverage.SnapshotPartial) coverageLimitations.Add("SNAPSHOT_PARTIAL");
        if (!inputCoverage.ValueUnitsComplete) coverageLimitations.Add("VALUE_INPUTS_PARTIAL");
        if (!inputCoverage.ModuleUnitsComplete) coverageLimitations.Add("MODULE_INPUTS_PARTIAL");
        coverageLimitations.AddRange(inputCoverage.ProfileUnknowns.Select(x => "PROFILE_UNKNOWN:" + x));
        if (unsupportedRelationCount > 0) coverageLimitations.Add("UNSUPPORTED_RELATIONS:" + unsupportedRelationCount);
        if (unmatchedModuleCheckCount > 0) coverageLimitations.Add("UNMATCHED_MODULE_CHECKS:" + unmatchedModuleCheckCount);
        if (excludedSeeds.Count > 0) coverageLimitations.Add("UNCITED_SEEDS:" + excludedSeeds.Count);
        if (boundaries.Count > 0) coverageLimitations.Add("REACHED_UNSUPPORTED_BOUNDARIES:" + boundaries.Count);
        if (stopReasons.Count > 0) coverageLimitations.Add("WORKLIST_LIMIT:" + string.Join(",", stopReasons));
        var stable = stopReasons.Count == 0 && frontier.Count == 0;
        var id = Wire.Id("abl-data-origin-propagation-v1", valueMap.Id, moduleMap.Id, inputSha,
            limits.MaxStates.ToString(System.Globalization.CultureInfo.InvariantCulture),
            limits.MaxRelations.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Wire.Encode(states.Select(x => x.StateId).ToList()), Wire.Encode(frontier));
        return new(id, valueMap.Id, moduleMap.Id, valueMap.SnapshotId, valueMap.ProfileId, valueMap.Generation, inputSha, limits,
            inputCoverage, unsupportedRelationCount, unmatchedModuleCheckCount, coverageLimitations,
            seeds, excludedSeeds, states, boundaries, frontier, stable, stopReasons, relationsExamined, !stable,
            "No hay checkpoint persistido: al ampliar presupuesto se recalcula desde los mapas de entrada vigentes.",
            "Stable significa worklist agotado en el subconjunto admitido; no cobertura completa. CoverageLimitations/Boundaries/ExcludedSeeds explicitan Unsupported, citas ausentes, perfil o entradas parciales. No propaga valores, no demuestra reaching definitions, causalidad, camino ejecutado ni comportamiento AVM. Cada par origen/nodo conserva un unico testigo determinista; rutas alternativas no se fusionan. La frontera enumera cursores/relaciones inmediatos no procesados, no sus descendientes aun desconocidos.");
    }

    private static string StateId(string valueMapId, string moduleMapId, Pair pair) =>
        Wire.Id("abl-data-origin-state-v1", valueMapId, moduleMapId, pair.OriginId, pair.NodeId);

    private static AblDataOriginFrontier CursorFor(Pair pair, int nextIndex, string reason,
        IReadOnlyDictionary<string, Relation[]> byFrom)
    {
        var outgoing = byFrom.GetValueOrDefault(pair.NodeId) ?? [];
        var relation = nextIndex >= 0 && nextIndex < outgoing.Length ? outgoing[nextIndex] : null;
        return new(pair.OriginId, pair.NodeId, nextIndex, relation?.Id, relation?.To, relation?.Type, relation?.Kind, relation?.UnsupportedReason, reason);
    }
}
