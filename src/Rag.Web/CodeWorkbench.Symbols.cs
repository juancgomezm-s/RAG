using Rag.Core;

namespace Rag.Web;

internal sealed record CodeSymbolLink(string Id, string Name, string Kind, string Unit, bool Current, bool Complete);

internal sealed partial class CodeWorkbench
{
    public object Symbols(string snapshotId, string? query, int? page)
    {
        var selected = InspectSymbols(snapshotId);
        var filter = Filter(query);
        var offset = Page(page);
        var scope = new SymbolScope(this, selected);
        var matches = selected.Nodes.Where(node => Matches(node.Name, filter) || Matches(scope.Unit(node).Result.UnitPath, filter))
            .Where(node => scope.CanRead(node.UnitResultId)).OrderBy(node => scope.Unit(node).Result.UnitPath, StringComparer.Ordinal)
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase).ThenBy(node => node.Id, StringComparer.Ordinal).ToList();
        return new { selected.Generation, selected.Current, selected.CanFollowMap, total = matches.Count, pageSize = PageSize,
            symbols = matches.Skip(offset).Take(PageSize).Select(scope.Link).ToList() };
    }

    public object Symbol(string snapshotId, string symbolId, int? page)
    {
        ValidateId(symbolId);
        var selected = InspectSymbols(snapshotId);
        var scope = new SymbolScope(this, selected);
        var offset = Page(page);
        var node = selected.Nodes.SingleOrDefault(item => item.Id == symbolId);
        Wire.Require(node is not null && scope.CanRead(node.UnitResultId), "El símbolo no está disponible en la revisión seleccionada.");
        var unit = scope.Unit(node).Result;
        var routine = unit.Analysis.Routines.SingleOrDefault(item => item.Id == node.LocalId);
        var declaration = unit.Analysis.Declarations.SingleOrDefault(item => item.Id == node.LocalId);
        var isMain = node.LocalId == AblStructureAnalyzer.MainScope;
        var edges = selected.CanFollowMap ? selected.Map!.Result.Edges : LocalRelations(unit);
        var outgoing = edges.Where(edge => edge.From == node.Id || isMain && edge.From is null && edge.UnitResultId == unit.Id).ToList();
        List<AblStructureEdge> incoming = selected.CanFollowMap
            ? edges.Where(edge => edge.To == node.Id && scope.CanRead(edge.UnitResultId)).ToList() : [];
        var cycles = selected.CanFollowMap ? selected.Map!.Result.CallCycles.Where(cycle => cycle.Contains(symbolId)
            && cycle.All(member => scope.CanRead(scope.Node(member)!.UnitResultId)))
            .Take(PageSize).Select(cycle => cycle.Take(PageSize).Select(member => scope.Link(scope.Node(member)!)).ToList()).ToList() : [];
        return new
        {
            symbol = scope.Link(node), selected.Generation, selected.CanFollowMap, evidenceId = node.EvidenceId,
            bodyEvidenceId = routine?.Body is null ? null : unit.EvidenceByItem.GetValueOrDefault("body:" + routine.Id),
            routine = routine is null ? null : new { routine.ReturnType, routine.Closed, routine.IsDefinition },
            declaration = declaration is null ? null : new { declaration.TypeName, declaration.Direction, declaration.TargetName, declaration.DetailsComplete },
            outgoing = outgoing.Skip(offset).Take(PageSize).Select(Relation).ToList(),
            incoming = incoming.Skip(offset).Take(PageSize).Select(Relation).ToList(),
            outgoingCount = outgoing.Count, incomingCount = selected.CanFollowMap ? (int?)incoming.Count : null,
            cycles, diagnostics = unit.Analysis.Diagnostics.Take(PageSize).ToList(), pageSize = PageSize
        };

        object Relation(AblStructureEdge edge)
        {
            var contract = scope.Contract(edge.UnitResultId);
            var check = contract?.Analysis.Checks.SingleOrDefault(item => item.CallId == edge.ItemId);
            var to = scope.VisibleLink(edge.To);
            return new
            {
                from = scope.VisibleLink(edge.From), to, edge.Kind, edge.TargetName, edge.EvidenceId,
                unknownScope = edge.From is null, hiddenDestination = edge.To is not null && to is null,
                contract = check is null ? null : new { check.Status, check.Count, check.ArgumentsComplete,
                    evidenceId = contract!.EvidenceByItem[check.Id] }
            };
        }
    }

    private AblSymbolSnapshotView InspectSymbols(string snapshotId)
    {
        RequireAvailable();
        ValidateId(snapshotId);
        Wire.Require(HasState(), "La carpeta de código todavía carece de inventario.");
        var selected = _workspace!.InspectAblSymbols(SourceId, _root!, snapshotId);
        RequireRepositoryReadable(selected.Snapshot);
        return selected;
    }

    private static List<AblStructureEdge> LocalRelations(AblStructureResult unit)
    {
        var draft = unit.Analysis;
        var edges = new List<AblStructureEdge>();
        string? Node(string? local) => local is null ? null : Workspace.StructureNodeId(unit, local);
        void Add(string? from, string? to, string kind, string? name, string id, EvidenceLocation loc) =>
            edges.Add(new(Node(from), Node(to), kind, name, unit.Id, id, unit.EvidenceByItem[id], loc));
        foreach (var routine in draft.Routines)
            Add(AblStructureAnalyzer.MainScope, routine.Id, "Contains", routine.Name, routine.Id, routine.Header);
        foreach (var declaration in draft.Declarations)
            Add(declaration.ScopeId, declaration.Id, "Declares", declaration.Name, declaration.Id, declaration.Location);
        foreach (var call in draft.Calls)
            Add(call.ScopeId, call.RoutineId, "Call:" + call.Binding, call.Name, call.Id, call.Location);
        foreach (var data in draft.DataReferences)
            Add(data.ScopeId, data.BufferDeclarationId, "Data:" + data.Operation, data.TargetName, data.Id, data.Location);
        return edges;
    }

    private sealed class SymbolScope(CodeWorkbench owner, AblSymbolSnapshotView selected)
    {
        private readonly Dictionary<string, AblResultView<AblStructureResult>> _units = selected.Units.ToDictionary(item => item.Result.Id);
        private readonly Dictionary<string, InventoryEntry> _entries = selected.Snapshot.Entries.ToDictionary(item => item.Path, StringComparer.Ordinal);
        private readonly Dictionary<string, AblStructureNode> _nodes = selected.Nodes.ToDictionary(item => item.Id);
        private readonly Dictionary<string, AblCallResult> _contracts = selected.Contracts.ToDictionary(item => item.StructureResultId);
        private readonly Dictionary<string, bool> _readable = new(StringComparer.Ordinal);

        public AblResultView<AblStructureResult> Unit(AblStructureNode node) => _units[node.UnitResultId];
        public AblStructureNode? Node(string id) => _nodes.GetValueOrDefault(id);
        public AblCallResult? Contract(string id) => _contracts.GetValueOrDefault(id);
        public CodeSymbolLink Link(AblStructureNode node)
        {
            var unit = Unit(node);
            return new(node.Id, node.Name, node.Kind, unit.Result.UnitPath, unit.Current, unit.Result.Analysis.Complete);
        }
        public CodeSymbolLink? VisibleLink(string? id) =>
            id is not null && Node(id) is { } node && CanRead(node.UnitResultId) ? Link(node) : null;
        public bool CanRead(string id)
        {
            if (_readable.TryGetValue(id, out var readable)) return readable;
            try { owner.RequireReadableUnit(_entries[_units[id].Result.UnitPath]); readable = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { readable = false; }
            _readable.Add(id, readable);
            return readable;
        }
    }
}
