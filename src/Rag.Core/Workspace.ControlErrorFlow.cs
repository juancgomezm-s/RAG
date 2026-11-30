namespace Rag.Core;

public sealed partial class Workspace
{
    private static readonly HashSet<string> ErrorFlowActions = new(StringComparer.Ordinal)
    { "UNDO", "THROW", "RETRY", "RETURN", "ERROR" };

    /// <summary>
    /// Projects transfer-like tokens and enclosing declarations from one explicitly selected current control map.
    /// This is a textual association only; it does not resolve runtime dispatch or establish rollback.
    /// </summary>
    public AblErrorFlowPage ControlErrorFlow(string mapId, string unitPath, int offset = 0, int take = 50,
        CancellationToken cancellation = default) => _store.Read(state =>
    {
        Wire.Text(mapId, "mapa de control");
        Wire.Text(unitPath, "unidad");
        Wire.Require(offset is >= 0 and <= 1_000_000 && take is >= 1 and <= 100, "Paginación de flujo de error fuera de rango.");
        cancellation.ThrowIfCancellationRequested();
        Wire.Require(state.ControlMaps.TryGetValue(mapId, out var map), "Mapa de control desconocido.");
        Wire.Require(CurrentControlMap(state, map), "Mapa de control obsoleto; no se consulta como vigente.");
        var unit = map.UnitResultIds.Select(id => state.Controls[id]).SingleOrDefault(x => string.Equals(x.UnitPath, unitPath, StringComparison.Ordinal));
        Wire.Require(unit is not null, "Unidad no pertenece al mapa de control.");

        var nodes = new Dictionary<string, AblControlMapNode>(StringComparer.Ordinal);
        var evidenceNodes = new List<AblControlMapNode>();
        foreach (var mapped in map.Nodes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (mapped.UnitResultId != unit!.Id) continue;
            nodes.Add(mapped.LocalId, mapped);
            evidenceNodes.Add(mapped);
        }
        var declarationsByParent = new Dictionary<string, List<AblControlMapNode>>(StringComparer.Ordinal);
        foreach (var declaration in evidenceNodes)
        {
            cancellation.ThrowIfCancellationRequested();
            if (declaration.Node.ParentId is not { } parentId || declaration.Node.Kind is not ("Policy" or "Catch" or "Finally")) continue;
            if (!declarationsByParent.TryGetValue(parentId, out var siblings)) declarationsByParent.Add(parentId, siblings = []);
            siblings.Add(declaration);
        }
        foreach (var siblings in declarationsByParent.Values)
            siblings.Sort((left, right) => Nullable.Compare(left.Node.Header?.ByteOffset, right.Node.Header?.ByteOffset));
        var candidates = new List<(AblControlMapNode Node, AblDeclaredTransfer Transfer, int ActionIndex, string EntryKind)>();
        foreach (var node in evidenceNodes.OrderBy(n => n.Node.Header?.ByteOffset ?? long.MaxValue).ThenBy(n => n.LocalId, StringComparer.Ordinal))
        {
            cancellation.ThrowIfCancellationRequested();
            for (var i = 0; i < node.Node.Transfers.Count; i++)
                if (ErrorFlowActions.Contains(node.Node.Transfers[i].Action))
                    candidates.Add((node, node.Node.Transfers[i], i, node.Node.Kind == "Policy" ? "DeclaredPolicyAction" : "ObservedTransferToken"));
            if (node.Node.Kind == "Statement" && node.Node.NoErrorObserved)
                candidates.Add((node, new AblDeclaredTransfer("NO-ERROR", null), -1, "ModifierObservation"));
        }

        AblErrorFlowReference Ref(AblControlMapNode n) => new(n.Id, n.Node.Kind, n.Node.Role, n.Node.Symbol, n.Node.BlockLabel,
            n.Node.TransactionDeclared, n.EvidenceId, n.Node.Header);
        var projected = new List<AblErrorFlowItem>(Math.Min(take, Math.Max(0, candidates.Count - offset)));
        foreach (var (node, transfer, actionIndex, entryKind) in candidates.Skip(offset).Take(take))
        {
            cancellation.ThrowIfCancellationRequested();
            var chain = new List<AblControlMapNode>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            AblControlMapNode? cursor = node;
            var ancestryComplete = true;
            while (cursor is not null)
            {
                cancellation.ThrowIfCancellationRequested();
                if (!seen.Add(cursor.LocalId)) { ancestryComplete = false; break; }
                chain.Add(cursor);
                var parentId = cursor.Node.ParentId;
                if (parentId is null) break;
                if (!nodes.TryGetValue(parentId, out var parent)) { ancestryComplete = false; break; }
                cursor = parent;
            }

            var blocks = chain.Where(n => (n.Node.Kind is "Block" or "Loop") && n.LocalId != node.LocalId
                    && string.Equals(n.Node.ScopeId, node.Node.ScopeId, StringComparison.Ordinal))
                .Select(Ref).ToList();
            var transactions = chain.Where(n => n.Node.TransactionDeclared && n.LocalId != node.LocalId
                    && string.Equals(n.Node.ScopeId, node.Node.ScopeId, StringComparison.Ordinal))
                .Select(Ref).ToList();
            var handlers = new List<AblErrorFlowReference>();
            foreach (var ancestor in chain.Where(n => string.Equals(n.Node.ScopeId, node.Node.ScopeId, StringComparison.Ordinal)))
                if (declarationsByParent.TryGetValue(ancestor.LocalId, out var declared))
                    handlers.AddRange(declared.Select(Ref));
            var handlerIds = new HashSet<string>(StringComparer.Ordinal);
            handlers = handlers.Where(h => handlerIds.Add(h.NodeId)).ToList();

            // The existing token pass records the next word generically. Only UNDO/RETRY have a label field
            // in the forms exposed by this projection; e.g. NEW after THROW is an expression, not a label.
            var label = entryKind == "ModifierObservation" || transfer.Action is not ("UNDO" or "RETRY") ? null : transfer.Label;
            var labelCandidates = label is null ? [] : chain.Where(n => (n.Node.Kind is "Block" or "Loop")
                    && n.LocalId != node.LocalId && string.Equals(n.Node.ScopeId, node.Node.ScopeId, StringComparison.Ordinal)
                    && string.Equals(n.Node.BlockLabel, label, StringComparison.OrdinalIgnoreCase))
                .Select(Ref).ToList();
            var labelAssociation = entryKind == "ModifierObservation" ? "NotApplicable" : label is null ? "NotSpecified" : labelCandidates.Count switch
            {
                1 => "UniqueEnclosingBlockCandidate",
                > 1 => "AmbiguousEnclosingBlockCandidates",
                _ => "NoEnclosingBlockCandidate"
            };
            var actions = node.Node.Transfers.Select(x => x.Action).ToList();
            var composite = entryKind != "ModifierObservation" && node.Node.Kind == "Statement" && actions.IndexOf("RETURN") >= 0 && actions.IndexOf("ERROR") > actions.IndexOf("RETURN")
                ? "RETURN_ERROR" : null;
            var unknowns = new List<string>
            {
                "ExecutionNotObserved"
            };
            if (entryKind == "ModifierObservation") unknowns.Add("NoErrorScopeEffectNotEvaluated");
            else unknowns.AddRange(["RuntimeDispatchUnknown", "RuntimeErrorTypeUnknown", "RollbackNotEstablished"]);
            if (!ancestryComplete) unknowns.Add("EnclosingStructureIncomplete");
            if (unit.Analysis.ContextUnknown) unknowns.Add("ProfileOrPreprocessingContextUnknown");
            var declarationOnly = node.Node.Kind == "Policy";
            projected.Add(new(Wire.Id(map.Id, node.Id, actionIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), entryKind, transfer.Action, label ?? ""),
                node.UnitResultId, unitPath, node.Node.Kind, node.Node.Symbol, entryKind, declarationOnly, transfer.Action, label,
                labelAssociation, labelCandidates.Count == 1, labelCandidates, actions, composite, node.Node.NoErrorObserved,
                node.EvidenceId, node.Node.Header, blocks, transactions, handlers, unknowns));
        }
        var hasMore = offset + projected.Count < candidates.Count;
        var sourceComplete = unit.Analysis.Complete;
        return new AblErrorFlowPage(map.Id, map.SnapshotId, map.ProfileId, map.Generation, unitPath, true, unit.Analysis.ContextUnknown,
            projected, candidates.Count, offset, take, hasMore, sourceComplete,
            offset > 0 || hasMore || !sourceComplete || unit.Analysis.ContextUnknown,
            "Proyección textual de transferencias y declaraciones del mapa de control seleccionado. Las etiquetas son asociaciones léxicas candidatas; los manejadores no se atribuyen como capturas efectivas y las declaraciones TRANSACTION no prueban rollback, despacho ni ejecución.");
    });
}
