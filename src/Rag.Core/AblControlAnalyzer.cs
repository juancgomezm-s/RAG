using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Control textual del subconjunto: candidatos de ramas/transferencias, sin ejecutar ni resolver rollback.</summary>
public sealed class AblControlAnalyzer
{
    public const string Version = "abl-control/3";
    public const string ObjectScopesVersion = "abl-control/2";
    public const string LegacyVersion = "abl-control/1";
    internal const string ExtractKind = "abl.control.v3";
    internal const string MapKind = "abl.control-map.v3";
    internal const string ObjectScopesExtractKind = "abl.control.v2";
    internal const string ObjectScopesMapKind = "abl.control-map.v2";
    internal const string LegacyExtractKind = "abl.control.v1";
    internal const string LegacyMapKind = "abl.control-map.v1";
    public AblControlDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblLimits? textLimits = null, AblControlLimits? limits = null,
        CancellationToken cancellation = default, string? adapterVersion = null)
    {
        adapterVersion ??= Version;
        Wire.Require(adapterVersion is Version or ObjectScopesVersion, "Contrato de analizador de control no admitido.");
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate(); Parser? parser = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation, (tokens, locate, complete) =>
        { parser = new(tokens, locate, limits, cancellation, adapterVersion == Version); parser.Parse(complete); });
        return parser is null ? new(false, true, 0, [], [], lexical.Diagnostics, textLimits, limits) : parser.Result(lexical, snapshot.Profile);
    }

    internal AblControlDraft AnalyzeProjected(ReadOnlyMemory<byte> projectedBytes, string? encodingName,
        AnalysisProfile profile, AblLimits? textLimits = null, AblControlLimits? limits = null,
        CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate(); Parser? parser = null;
        var hasDirective = false;
        var lexical = new AblAnalyzer().AnalyzeProjectedWithTokens(projectedBytes, encodingName, textLimits, cancellation,
            (tokens, locate, complete) =>
            {
                hasDirective = tokens.Any(token => token.Kind == "directive");
                parser = new(tokens, locate, limits, cancellation, true);
                parser.Parse(complete);
            });
        if (parser is null)
            return new(false, true, 0, [], [], lexical.Diagnostics, textLimits, limits);
        var result = parser.Result(lexical, profile);
        return hasDirective
            ? result with
            {
                ContextUnknown = true,
                Diagnostics = result.Diagnostics.Append(new AblDiagnostic("CONTROL_PREPROCESSOR",
                    "Directivas dentro de la unidad virtual conservan actividad desconocida.")).Distinct().ToList()
            }
            : result;
    }
    private sealed class StopParsing(string code, string message, EvidenceLocation? location = null) : Exception(message)
    { public string Code { get; } = code; public EvidenceLocation? Location { get; } = location; }
    private sealed record Chunk(string? Entry, List<string> Exits, bool Declaration = false);
    private sealed record Frame(string NodeId, string? Label, bool Loop, string EndId);
    private sealed class Parser(IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate, AblControlLimits limits, CancellationToken cancellation, bool eventRegions)
    {
        private readonly List<AblControlNode> _nodes = [];
        private readonly List<AblControlEdge> _edges = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private readonly Dictionary<string, int> _indices = new(StringComparer.Ordinal);
        private readonly Dictionary<int, int> _closing = [];
        private readonly Dictionary<string, (string Exit, string Error)> _sinks = new(StringComparer.Ordinal);
        private readonly List<Frame> _frames = [];
        private int _position;
        private bool _complete, _context, _classDeclared, _objectUnit;
        private static readonly HashSet<string> Actions = new(StringComparer.OrdinalIgnoreCase) { "UNDO", "THROW", "RETRY", "LEAVE", "NEXT", "RETURN", "ERROR", "NO-APPLY", "STOP", "QUIT" };
        private static readonly HashSet<string> Unsupported = new(StringComparer.OrdinalIgnoreCase) { "CASE", "WHEN", "OTHERWISE", "CLASS", "METHOD", "CONSTRUCTOR", "DESTRUCTOR", "TRIGGER", "ON" };
        private static readonly HashSet<string> PredicateEnd = new(StringComparer.OrdinalIgnoreCase)
            { "ON", "BY", "BREAK", "USE-INDEX", "NO-LOCK", "SHARE-LOCK", "EXCLUSIVE-LOCK", "NO-WAIT", "NO-PREFETCH", "NO-ERROR" };
        private static bool Is(T? token, string value) => token?.Kind == "word" && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
        private static bool Name(T token) => token.Kind == "word" && token.Value.Length is > 0 and <= 1024 && (char.IsLetter(token.Value[0]) || token.Value[0] == '_')
            && token.Value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
        private T? Current => _position < tokens.Count ? tokens[_position] : null;
        private EvidenceLocation Span(int start, int end) => locate(tokens[start].Start, tokens[Math.Max(start, end - 1)].End);
        private AblControlNode Get(string id) => _nodes[_indices[id]];
        private void Update(AblControlNode node) => _nodes[_indices[node.Id]] = node;
        private AblControlNode Node(string kind, string? parent, string role, string? scope, EvidenceLocation? header,
            string? symbol = null, string? label = null, bool synthetic = false, EvidenceLocation? predicate = null, bool transaction = false,
            bool noError = false, List<string>? effects = null, List<AblDeclaredTransfer>? transfers = null)
        {
            cancellation.ThrowIfCancellationRequested();
            if (_nodes.Count >= limits.MaxNodes) throw new StopParsing("CONTROL_BUDGET", "Presupuesto de nodos agotado.");
            var id = Wire.Id(kind, (header?.ByteOffset ?? -1).ToString(CultureInfo.InvariantCulture), _nodes.Count.ToString(CultureInfo.InvariantCulture));
            var node = new AblControlNode(id, kind, symbol, label, parent, role, scope, header, header, predicate, transaction, noError, effects ?? [], transfers ?? [], synthetic);
            _indices.Add(id, _nodes.Count); _nodes.Add(node);
            if (parent is not null) Edge(parent, id, "Contains", id); return node;
        }
        private void Edge(string from, string to, string kind, string item)
        {
            if (_edges.Count >= limits.MaxEdges) throw new StopParsing("CONTROL_BUDGET", "Presupuesto de enlaces agotado.");
            _edges.Add(new(Wire.Id(from, to, kind, _edges.Count.ToString(CultureInfo.InvariantCulture)), from, to, kind, item));
        }
        private void CloseExtent(string id, int start, int end) => Update(Get(id) with { Extent = Span(start, end) });
        private void Sinks(AblControlNode scope)
        {
            var exit = Node("ScopeExit", scope.Id, "Exit", scope.Id, scope.Header, synthetic: true);
            var error = Node("ErrorDispatchUnknown", scope.Id, "Error", scope.Id, scope.Header, synthetic: true);
            _sinks.Add(scope.Id, (exit.Id, error.Id));
        }
        public void Parse(bool lexed)
        {
            _complete = lexed;
            try
            {
                var stack = new Stack<int>(); var unmatched = false;
                for (var i = 0; i < tokens.Count; i++)
                {
                    if (tokens[i].Kind == "(") stack.Push(i);
                    else if (tokens[i].Kind == ")") { if (stack.TryPop(out var open)) _closing.Add(open, i); else unmatched = true; }
                    if (tokens[i].Kind == "string" && (tokens[i].Value.Contains('{') || tokens[i].Value.Contains('}'))) _context = true;
                    if (Is(tokens[i], "CLASS") && (i == 0 || tokens[i - 1].Kind is "." or "}" or "directive")) _objectUnit = true;
                }
                if (unmatched || stack.Count > 0) throw new StopParsing("CONTROL_DELIMITER", "Paréntesis sin correspondencia; no se inventa estructura.");
                var root = Node("Module", null, "Main", null, tokens.Count == 0 ? null : Span(0, 1));
                Update(root with { ScopeId = root.Id, Extent = tokens.Count == 0 ? null : Span(0, tokens.Count) }); Sinks(Get(root.Id));
                var body = Sequence(root.Id, root.Id, 0, false);
                if (_classDeclared && body.Entry is not null)
                    throw new StopParsing("CONTROL_CLASS_MAIN", "La clase comparte unidad con sentencias principales; no se establece un flujo principal.", Get(body.Entry).Header);
                if (body.Entry is not null) Edge(root.Id, body.Entry, "EnterMainCandidate", root.Id);
                foreach (var exit in body.Exits) Edge(exit, _sinks[root.Id].Exit, "NormalExitCandidate", exit);
                if (_position != tokens.Count) throw new StopParsing("CONTROL_END_UNMATCHED", "Cierre sin apertura en el ámbito principal.", Span(_position, _position + 1));
            }
            catch (StopParsing ex) { _complete = false; _diagnostics.Add(new(ex.Code, ex.Message, ex.Location)); }
        }
        private Chunk Sequence(string parent, string scope, int depth, bool stopAtEnd)
        {
            string? entry = null; var exits = new List<string>(); var haveNormal = false; var endBlocks = false; var finallySeen = false;
            while (_position < tokens.Count && !(stopAtEnd && Is(Current, "END")))
            {
                cancellation.ThrowIfCancellationRequested();
                if (Is(Current, "CATCH") || Is(Current, "FINALLY"))
                {
                    if (finallySeen) throw new StopParsing("CONTROL_HANDLER_ORDER", "CATCH/FINALLY después del FINALLY; orden no admitido.", Span(_position, _position + 1));
                    finallySeen = Is(Current, "FINALLY"); endBlocks = true;
                    var handler = Statement(parent, scope, "EndBlock", depth + 1); if (handler.Entry is not null)
                        Edge(parent, handler.Entry, finallySeen ? "FinallyDeclared" : "CatchDeclared", handler.Entry);
                    continue;
                }
                if (endBlocks) throw new StopParsing("CONTROL_HANDLER_ORDER", "Sentencia ejecutable/declaración tras bloques finales; no se adivina alcance.", Span(_position, _position + 1));
                var statement = Statement(parent, scope, "Body", depth + 1); if (statement.Declaration || statement.Entry is null) continue;
                entry ??= statement.Entry;
                if (haveNormal) foreach (var prior in exits) Edge(prior, statement.Entry, "NextCandidate", prior);
                exits = statement.Exits; haveNormal = true;
            }
            return new(entry, exits);
        }
        private Chunk Statement(string parent, string scope, string role, int depth)
        {
            if (depth > limits.MaxDepth) throw new StopParsing("CONTROL_BUDGET", "Presupuesto de profundidad de control agotado.");
            if (Current is null) throw new StopParsing("CONTROL_TRUNCATED", "Falta sentencia/cuerpo.");
            if (Current.Kind == "directive")
            { _context = true; _diagnostics.Add(new("CONTROL_PREPROCESSOR", "Directiva no evaluada; actividad de ramas desconocida.", Span(_position, _position + 1))); _position++; return new(null, []); }
            if (Current.Kind == "{")
                return Include(parent, scope, role, _objectUnit && Get(parent).Kind == "Module"
                    || Get(scope).Kind is "Class" or "Method" or "Constructor");
            if (Is(Current, "CLASS") && Get(parent).Kind == "Module") return Class(parent, depth);
            if (Get(parent).Kind == "Module" && IsMetadata(Current)) return Metadata(parent, scope);
            if (Is(Current, "IF")) return If(parent, scope, role, depth);
            if (Is(Current, "PROCEDURE") || Is(Current, "FUNCTION")) return Routine(parent, scope, role, depth);
            if (eventRegions && _position + 5 < tokens.Count && Is(Current, "ON") && Is(tokens[_position + 1], "CLOSE")
                && Is(tokens[_position + 2], "OF") && Is(tokens[_position + 3], "THIS-PROCEDURE")
                && Is(tokens[_position + 4], "DO") && tokens[_position + 5].Kind == ":")
                return CloseEvent(parent, scope, depth);
            var start = _position; string? label = null;
            if (_position + 2 < tokens.Count && Name(tokens[_position]) && !IsBasicBlock(tokens[_position])
                && tokens[_position + 1].Kind == ":" && IsBasicBlock(tokens[_position + 2]))
            { label = tokens[_position].Value; _position += 2; }
            if (new[] { "DO", "FOR", "REPEAT", "CATCH", "FINALLY" }.Any(k => Is(Current, k))) return Block(parent, scope, role, depth, start, label);
            if (Is(Current, "ELSE") || Is(Current, "END") || Current.Kind == "word" && Unsupported.Contains(Current.Value))
                throw new StopParsing("CONTROL_UNSUPPORTED", "Control/cierre fuera del subconjunto; se conserva parcialidad sin inventar ramas.", Span(_position, _position + 1));
            return Simple(parent, scope, role);
        }
        private Chunk Include(string parent, string scope, string role, bool declaration)
        {
            var begin = _position; var level = 0;
            do { if (tokens[_position].Kind == "{") level++; else if (tokens[_position].Kind == "}") level--; _position++; } while (_position < tokens.Count && level > 0);
            var header = Span(begin, _position);
            if (level != 0) throw new StopParsing("CONTROL_INCLUDE_UNCLOSED", "Include/macro sin cierre.", header);
            _context = true; var node = Node("OpaqueInclude", parent, declaration ? "Declaration" : role, scope, header);
            _diagnostics.Add(new("CONTROL_INCLUDE", "Include/macro sin expandir; puede cambiar control/alcance.", node.Header));
            return declaration ? new(null, [], true) : new(node.Id, [node.Id]);
        }
        private static bool IsMetadata(T token) => Is(token, "USING") || Is(token, "BLOCK-LEVEL")
            || token.Kind == "word" && token.Value.StartsWith('@');
        private static bool IsBasicBlock(T token) => Is(token, "DO") || Is(token, "FOR") || Is(token, "REPEAT");

        private Chunk Metadata(string parent, string scope)
        {
            var start = _position;
            StatementEnd(stopAtObjectBoundary: true);
            Node("OpaqueDeclaration", parent, "Declaration", scope, Span(start, _position));
            _context = true;
            return new(null, [], true);
        }
        private Chunk Class(string parent, int depth)
        {
            var start = _position; var end = HeaderEnd(true); var header = Span(start, end + 1);
            if (_classDeclared) throw new StopParsing("CONTROL_CLASS_HEADER", "Más de una clase en la unidad.", header);
            if (AblStructureAnalyzer.ClassHeaderError(tokens.Skip(start).Take(end - start + 1).ToArray(), out _) is { } error)
                throw new StopParsing("CONTROL_CLASS_HEADER", error, header);
            _classDeclared = true;
            _context = true;
            var name = tokens[start + 1].Value;
            var node = Node("Class", parent, "Declaration", null, header, symbol: name);
            Update(node with { ScopeId = node.Id });
            _diagnostics.Add(new("CONTROL_OBJECT_DISPATCH_UNKNOWN", "Clase y rutinas delimitadas textualmente; herencia, invocación, overrides y hooks sin resolver.", header));
            _position = end + 1;
            while (Current is { } member && !Is(member, "END"))
            {
                cancellation.ThrowIfCancellationRequested();
                if (depth + 1 > limits.MaxDepth) throw new StopParsing("CONTROL_BUDGET", "Presupuesto de profundidad de control agotado.");
                if (Is(member, "METHOD") || Is(member, "CONSTRUCTOR")) ObjectRoutine(node.Id, name, depth + 1);
                else if (member.Kind is "directive" or "{") Statement(node.Id, node.Id, "Declaration", depth + 1);
                else if (IsMetadata(member) || Is(member, "DEFINE")) Metadata(node.Id, node.Id);
                else throw new StopParsing("CONTROL_CLASS_MEMBER", "Miembro de clase fuera del subconjunto declarativo.", Span(_position, _position + 1));
            }
            End("CLASS", true);
            CloseExtent(node.Id, start, _position);
            return new(null, [], true);
        }
        private void ObjectRoutine(string parent, string className, int depth)
        {
            var start = _position; var end = HeaderEnd(true); var header = Span(start, end + 1);
            var kind = Is(Current, "METHOD") ? "Method" : "Constructor";
            if (AblStructureAnalyzer.ObjectRoutineHeaderError(tokens.Skip(start).Take(end - start + 1).ToArray(), className,
                out var name, out _, out _) is { } error)
                throw new StopParsing("CONTROL_OBJECT_HEADER", error, header);
            _position = end + 1;
            RoutineBody(parent, depth, start, kind, name, header);
        }
        private Chunk If(string parent, string scope, string role, int depth)
        {
            var start = _position++; var condition = _position;
            while (_position < tokens.Count && !Is(Current, "THEN"))
            {
                if (Current!.Kind == "(" && _closing.TryGetValue(_position, out var end)) { _position = end + 1; continue; }
                if (Current.Kind == ".") break; _position++;
            }
            if (_position >= tokens.Count || !Is(Current, "THEN") || condition == _position)
                throw new StopParsing("CONTROL_IF_HEADER", "IF sin condición/THEN delimitable.", Span(start, Math.Min(tokens.Count, Math.Max(start + 1, _position))));
            var predicate = Span(condition, _position); _position++;
            var guard = Node("If", parent, role, scope, Span(start, _position), predicate: predicate);
            var join = Node("Join", guard.Id, "Join", scope, guard.Header, synthetic: true);
            var yes = Statement(guard.Id, scope, "Then", depth + 1);
            if (yes.Entry is null || yes.Declaration) throw new StopParsing("CONTROL_IF_BODY", "THEN sin sentencia admitida.", guard.Header);
            Edge(guard.Id, yes.Entry, "TrueCandidate", guard.Id); foreach (var exit in yes.Exits) Edge(exit, join.Id, "JoinCandidate", guard.Id);
            var normal = yes.Exits.Count > 0;
            if (Is(Current, "ELSE"))
            {
                _position++; var no = Statement(guard.Id, scope, "Else", depth + 1);
                if (no.Entry is null || no.Declaration) throw new StopParsing("CONTROL_IF_BODY", "ELSE sin sentencia admitida.", guard.Header);
                Edge(guard.Id, no.Entry, "FalseCandidate", guard.Id); foreach (var exit in no.Exits) Edge(exit, join.Id, "JoinCandidate", guard.Id);
                normal |= no.Exits.Count > 0;
            }
            else { Edge(guard.Id, join.Id, "FalseCandidate", guard.Id); normal = true; }
            CloseExtent(guard.Id, start, _position); return new(guard.Id, normal ? [join.Id] : []);
        }
        private int HeaderEnd(bool routine = false)
        {
            for (var p = _position; p < tokens.Count; p++)
            {
                if (tokens[p].Kind == "(" && _closing.TryGetValue(p, out var close)) { p = close; continue; }
                if (tokens[p].Kind == ".") return p;
                if (tokens[p].Kind != ":") continue;
                if (!routine && p > _position && p + 1 < tokens.Count && tokens[p - 1].Kind is "word" or ")" or "]" && tokens[p + 1].Kind == "word"
                    && tokens[p - 1].End == tokens[p].Start && tokens[p].End == tokens[p + 1].Start
                    && !new[] { "DO", "REPEAT", "TRANSACTION", "THROW", "RETRY", "LEAVE", "NEXT", "FINALLY" }.Any(k => Is(tokens[p - 1], k))) continue;
                return p;
            }
            throw new StopParsing("CONTROL_HEADER_UNCLOSED", "Cabecera sin terminador del subconjunto.");
        }
        private Chunk Routine(string parent, string scope, string role, int depth)
        {
            var start = _position; var kind = Is(Current, "PROCEDURE") ? "Procedure" : "Function"; var end = HeaderEnd(true);
            var name = _position + 1 < tokens.Count && Name(tokens[_position + 1]) ? tokens[_position + 1].Value : null;
            if (name is null) throw new StopParsing("CONTROL_ROUTINE_NAME", "Rutina sin nombre simple.", Span(start, end + 1));
            var header = Span(start, end + 1); _position = end + 1;
            if (tokens[end].Kind == ".") { Node("RoutineDeclaration", parent, role, scope, header, symbol: name); return new(null, [], true); }
            if (Get(parent).Kind != "Module") throw new StopParsing("CONTROL_ROUTINE_NESTED", "Rutina anidada/no principal; no se inventa alcance.", header);
            RoutineBody(parent, depth, start, kind, name, header);
            return new(null, [], true);
        }
        private void RoutineBody(string parent, int depth, int start, string kind, string name, EvidenceLocation header)
        {
            var node = Node(kind, parent, "Declaration", null, header, symbol: name); Update(node with { ScopeId = node.Id }); Sinks(Get(node.Id));
            var body = Sequence(node.Id, node.Id, depth + 1, true); End(kind.ToUpperInvariant(), true);
            if (body.Entry is not null) Edge(node.Id, body.Entry, "EnterRoutineCandidate", node.Id);
            foreach (var exit in body.Exits) Edge(exit, _sinks[node.Id].Exit, "NormalExitCandidate", exit);
            CloseExtent(node.Id, start, _position);
        }
        private Chunk CloseEvent(string parent, string scope, int depth)
        {
            var start = _position;
            if (Get(scope).Kind == "EventRegion")
                throw new StopParsing("CONTROL_EVENT_NESTED", "Registro de evento dentro de evento no acreditado; se conserva parcial.", Span(start, start + 6));
            var header = Span(start, start + 6);
            _context = true;
            _diagnostics.Add(new("CONTROL_EVENT_ACTIVATION_UNKNOWN", "Region CLOSE delimitada; registro, activacion, orden y efectos desconocidos. Sin entrada desde flujo normal.", header));
            var node = Node("EventRegion", parent, "Declaration", null, header, "CLOSE OF THIS-PROCEDURE");
            Update(node with { ScopeId = node.Id }); Sinks(Get(node.Id));
            _position += 6;
            var bodyStart = _position;
            // Transfer labels/loops of the registration site are not the event's runtime stack.
            var enclosingFrames = _frames.ToArray(); _frames.Clear();
            try
            {
                var body = Sequence(node.Id, node.Id, depth + 1, true);
                var bodyEnd = _position;
                End(null, false);
                // Containment preserves the body. No dispatch or event-entry edge is inferred.
                foreach (var exit in body.Exits) Edge(exit, _sinks[node.Id].Exit, "NormalExitCandidate", exit);
                CloseExtent(node.Id, start, _position);
                if (bodyEnd > bodyStart)
                    _diagnostics.Add(new("CONTROL_EVENT_BODY_UNKNOWN", "Cuerpo del evento conservado como region separada, no como efecto del flujo normal.", Span(bodyStart, bodyEnd)));
            }
            finally { _frames.Clear(); _frames.AddRange(enclosingFrames); }
            return new(null, [], true);
        }
        private EvidenceLocation? LoopPredicate(int end)
        {
            var start = -1;
            var finish = end;
            for (var p = _position + 1; p < end; p++)
            {
                var token = tokens[p];
                if (token.Kind == "(" && _closing.TryGetValue(p, out var close)) { p = close; continue; }
                if (token.Kind != "word" || tokens[p - 1].Kind == ":") continue;
                if (start < 0)
                {
                    if (Is(token, "WHILE") || Is(token, "WHERE")) start = p + 1;
                }
                else if (PredicateEnd.Contains(token.Value)) { finish = p; break; }
            }
            if (start < 0) return null;
            if (start >= finish) throw new StopParsing("CONTROL_LOOP_CONDITION", "Condición de bucle vacía.", Span(_position, end + 1));
            return Span(start, finish);
        }
        private Chunk Block(string parent, string scope, string role, int depth, int start, string? label)
        {
            var keyword = Current!.Value.ToUpperInvariant(); var end = HeaderEnd(keyword is "CATCH" or "FINALLY");
            if (tokens[end].Kind != ":") throw new StopParsing("CONTROL_BLOCK_HEADER", "Bloque sin dos puntos.", Span(start, end + 1));
            var headerTokens = tokens.Skip(_position).Take(end - _position).ToList();
            var loop = keyword is "FOR" or "REPEAT" || headerTokens.Any(t => Is(t, "WHILE") || Is(t, "TO"));
            var transaction = headerTokens.Any(t => Is(t, "TRANSACTION"));
            var kind = keyword == "CATCH" ? "Catch" : keyword == "FINALLY" ? "Finally" : loop ? "Loop" : "Block";
            string? symbol = keyword;
            if (keyword == "CATCH")
            {
                var asIndex = headerTokens.FindIndex(t => Is(t, "AS")); var typeIndex = asIndex + 1;
                if (typeIndex < headerTokens.Count && Is(headerTokens[typeIndex], "CLASS")) typeIndex++;
                if (asIndex < 0 || typeIndex >= headerTokens.Count || headerTokens[typeIndex].Kind != "word") throw new StopParsing("CONTROL_CATCH_TYPE", "CATCH sin clase textual delimitable.", Span(start, end + 1));
                symbol = headerTokens[typeIndex].Value;
            }
            var predicate = loop ? LoopPredicate(end) : null;
            var node = Node(kind, parent, role, scope, Span(start, end + 1), symbol, label, transaction: transaction, predicate: predicate);
            var join = Node("Join", node.Id, "Exit", scope, node.Header, synthetic: true);
            for (var p = 0; p + 1 < headerTokens.Count; p++)
                if (Is(headerTokens[p], "ON") && new[] { "ERROR", "STOP", "ENDKEY", "QUIT" }.Any(k => Is(headerTokens[p + 1], k)))
                {
                    var next = p + 2; while (next < headerTokens.Count && !Is(headerTokens[next], "ON")) next++;
                    var effects = headerTokens.Skip(p + 2).Take(next - p - 2).Where(t => t.Kind == "word" && Actions.Contains(t.Value)).Select(t => t.Value.ToUpperInvariant()).Distinct().ToList();
                    var policyTokens = headerTokens.Skip(p + 2).Take(next - p - 2).ToList();
                    var policy = Node("Policy", node.Id, "DeclaredPolicy", scope, locate(headerTokens[p].Start, headerTokens[next - 1].End), headerTokens[p + 1].Value.ToUpperInvariant(), effects: effects, transfers: Transfers(policyTokens));
                    Edge(node.Id, policy.Id, "PolicyDeclared", policy.Id); p = next - 1;
                }
            _position = end + 1; _frames.Add(new(node.Id, label, loop, join.Id));
            var body = Sequence(node.Id, scope, depth + 1, true); _frames.RemoveAt(_frames.Count - 1);
            End(keyword is "CATCH" or "FINALLY" ? keyword : null, keyword is "CATCH" or "FINALLY");
            if (body.Entry is not null) Edge(node.Id, body.Entry, loop ? "IterationCandidate" : "EnterBlockCandidate", node.Id);
            else Edge(node.Id, join.Id, "EmptyBlockCandidate", node.Id);
            foreach (var exit in body.Exits) Edge(exit, loop ? node.Id : join.Id, loop ? "LoopBackCandidate" : "BlockExitCandidate", exit);
            if (loop) Edge(node.Id, join.Id, "LoopExitCandidate", node.Id);
            CloseExtent(node.Id, start, _position); return new(node.Id, [join.Id]);
        }
        private void End(string? expected, bool explicitRequired)
        {
            if (!Is(Current, "END")) throw new StopParsing("CONTROL_BLOCK_UNCLOSED", "Bloque/rutina sin END.");
            var begin = _position++;
            var qualifier = Current?.Kind == "word" ? Current.Value.ToUpperInvariant() : null;
            if (qualifier is not null) _position++;
            if (Current?.Kind != "." || explicitRequired && qualifier != expected || !explicitRequired && qualifier is not null)
                throw new StopParsing("CONTROL_END_MISMATCH", "END no coincide con el cierre explícito admitido.", Span(begin, Math.Min(tokens.Count, Math.Max(begin + 1, _position))));
            _position++;
        }
        private Chunk Simple(string parent, string scope, string role)
        {
            var start = _position;
            StatementEnd(Get(scope).Kind is "Method" or "Constructor");
            var raw = tokens.Skip(start).Take(_position - start).ToList(); var first = raw[0];
            var effects = first.Kind == "word" && Actions.Contains(first.Value) ? raw.Where(t => t.Kind == "word" && Actions.Contains(t.Value)).Select(t => t.Value.ToUpperInvariant()).Distinct().ToList() : [];
            var head = first.Kind == "word" && new[] { "ASSIGN", "DEFINE", "RUN", "FIND", "CREATE", "DELETE", "DISPLAY", "MESSAGE", "RETURN", "UNDO", "THROW", "LEAVE", "NEXT", "STOP", "QUIT" }.Contains(first.Value, StringComparer.OrdinalIgnoreCase) ? first.Value.ToUpperInvariant() : "OPAQUE";
            var node = Node("Statement", parent, role, scope, Span(start, _position), head, noError: raw.Any(t => Is(t, "NO-ERROR")), effects: effects,
                transfers: effects.Count == 0 ? [] : Transfers(raw));
            if (head is "RETURN" or "THROW" or "STOP" or "QUIT" || head == "UNDO")
            {
                var normalReturn = head == "RETURN" && !effects.Contains("ERROR");
                if (effects.Any(e => e is "RETRY" or "NEXT" or "LEAVE")) Transfer(node, raw, effects.First(e => e is "RETRY" or "NEXT" or "LEAVE"));
                else Edge(node.Id, normalReturn ? _sinks[scope].Exit : _sinks[scope].Error, normalReturn ? "ReturnCandidate" : "ErrorDispatchUnknown", node.Id);
                return new(node.Id, []);
            }
            if (head is "LEAVE" or "NEXT") { Transfer(node, raw, head); return new(node.Id, []); }
            return new(node.Id, [node.Id]);
        }
        private void StatementEnd(bool stopAtObjectBoundary)
        {
            if (Current?.Kind == ".") { _position++; return; }
            var start = _position++;
            while (Current is { } token && token.Kind != ".")
            {
                if (stopAtObjectBoundary && (Is(token, "END") || Is(token, "METHOD") || Is(token, "CONSTRUCTOR") || Is(token, "DESTRUCTOR")
                    || Is(token, "CLASS") && !Is(tokens[_position - 1], "AS")))
                    throw new StopParsing("CONTROL_STATEMENT_UNCLOSED", "Sentencia sin punto antes del límite OO.", Span(start, _position));
                if (token.Kind == "(" && _closing.TryGetValue(_position, out var close)) _position = close + 1;
                else _position++;
            }
            if (Current is null) throw new StopParsing("CONTROL_STATEMENT_UNCLOSED", "Sentencia sin punto final del subconjunto.", Span(start, tokens.Count));
            _position++;
        }
        private void Transfer(AblControlNode node, List<T> raw, string action)
        {
            var at = raw.FindIndex(t => Is(t, action)); var label = at + 1 < raw.Count && Name(raw[at + 1]) ? raw[at + 1].Value : null;
            var matches = label is null ? action == "RETRY" ? [] : _frames.Where(f => f.Loop).TakeLast(1).ToList()
                : _frames.Where(f => string.Equals(f.Label, label, StringComparison.OrdinalIgnoreCase) && (action != "NEXT" || f.Loop)).ToList();
            if (matches.Count == 1) Edge(node.Id, action == "LEAVE" ? matches[0].EndId : matches[0].NodeId, action + "TargetCandidate", node.Id);
            else
            {
                if (label is null && action == "LEAVE") Edge(node.Id, _sinks[node.ScopeId!].Exit, "LeaveScopeCandidate", node.Id);
                else { Edge(node.Id, _sinks[node.ScopeId!].Error, "TransferTargetUnknown", node.Id); _diagnostics.Add(new("CONTROL_TRANSFER_TARGET_UNKNOWN", "Etiqueta/bloque de transferencia no inequívoco; no se asume RETRY/rollback.", node.Header)); }
            }
        }
        private static List<AblDeclaredTransfer> Transfers(List<T> tokens)
        {
            var result = new List<AblDeclaredTransfer>();
            for (var p = 0; p < tokens.Count; p++)
                if (tokens[p].Kind == "word" && Actions.Contains(tokens[p].Value)) result.Add(new(tokens[p].Value.ToUpperInvariant(),
                    p + 1 < tokens.Count && Name(tokens[p + 1]) && !Actions.Contains(tokens[p + 1].Value) ? tokens[p + 1].Value : null));
            return result;
        }
        public AblControlDraft Result(AblDraft lexical, AnalysisProfile profile)
        {
            _complete &= lexical.Complete; _context |= profile.Unknowns().Count > 0;
            if (_context) _diagnostics.Add(new("CONTROL_CONTEXT_UNKNOWN", "Perfil o preprocesado no confirmado; las asociaciones son textuales y pueden cambiar con su expansión/configuración."));
            _diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "REFERENCE_BUDGET" or "ENCODING" or "ENCODING_INVALID"));
            if (_nodes.Count > 0) _diagnostics.Add(new("CONTROL_RUNTIME_UNKNOWN", "Condiciones, transacciones, despacho de errores/FINALLY y efectos son candidatos textuales: no se evalúan ni se acredita rollback o ejecución."));
            if (!_complete && _diagnostics.Count == 0) _diagnostics.Add(new("CONTROL_PARTIAL", "Control parcial sin cierre suficiente."));
            return new(_complete, _context, tokens.Count - _position, _nodes, _edges, _diagnostics, lexical.Limits, limits);
        }
    }
}
