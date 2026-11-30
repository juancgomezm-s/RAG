using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Modelo simbólico de referencias y contratos; nunca interpreta valores u operadores.</summary>
public sealed class AblValueAnalyzer
{
    public const string LegacyVersion = "abl-symbolic/1";
    public const string Version = "abl-symbolic/2";
    internal const string ExtractKind = "abl.values.v1";
    internal const string MapKind = "abl.values-map.v1";
    public AblValueDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure, AblCallResult contracts,
        AblLimits? textLimits = null, AblValueLimits? limits = null, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Wire.Require(structure.SnapshotId == snapshot.Id && structure.ProfileId == snapshot.Profile.Fingerprint && structure.UnitPath == unit.Path
            && structure.SourceSha256 == unit.Sha256 && contracts.StructureResultId == structure.Id && contracts.Analysis.Complete && structure.Analysis.Complete,
            "Entradas simbólicas de otra revisión o parciales.");
        Worker? worker = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation, (tokens, locate, complete) =>
        { worker = new(structure, contracts, tokens, locate, limits, cancellation); worker.Run(complete); });
        if (worker is null) return new(false, [], [], [], [], [], lexical.Diagnostics, textLimits, limits);
        return worker.Result(lexical);
    }
    private sealed class BudgetExceeded : Exception { }
    private sealed class Worker(AblStructureResult source, AblCallResult contracts, IReadOnlyList<T> tokens,
        Func<int, int, EvidenceLocation> locate, AblValueLimits limits, CancellationToken cancellation)
    {
        private readonly List<AblFunctionSignature> _signatures = [];
        private readonly List<AblExpression> _expressions = [];
        private readonly List<AblFunctionCheck> _checks = [];
        private readonly List<AblValueStep> _steps = [];
        private readonly List<AblValueLink> _links = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private readonly Dictionary<int, int> _closing = [];
        private readonly Dictionary<long, int> _starts = [];
        private readonly Dictionary<string, AblExpression> _nodes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, AblDeclaration> _declarations = source.Analysis.Declarations.ToDictionary(x => x.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, AblRoutine> _routines = source.Analysis.Routines.ToDictionary(x => x.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, AblLocalCall> _calls = source.Analysis.Calls.ToDictionary(x => x.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, List<AblDeclaration>> _names = source.Analysis.Declarations.GroupBy(x => (x.ScopeId ?? "?") + "|" + x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, AblFunctionSignature> _signatureByName = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _contextScopes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _expressionBySpan = new(StringComparer.Ordinal);
        private readonly HashSet<string> _linkIds = new(StringComparer.Ordinal);
        private readonly List<AblRoutine> _bodies = source.Analysis.Routines.Where(r => r.Body is not null).OrderBy(r => r.Body!.ByteOffset).ToList();
        private bool _complete;
        private static readonly HashSet<string> Operators = new(StringComparer.OrdinalIgnoreCase) { "+", "-", "*", "/", "=", "<>", "AND", "OR", "NOT" };
        private static readonly HashSet<string> Controls = new(StringComparer.OrdinalIgnoreCase) { "IF", "ELSE", "DO", "FOR", "REPEAT", "CASE", "WHEN", "ON", "CATCH", "FINALLY", "UNDO", "THROW", "LEAVE", "NEXT" };
        private static bool Is(T? token, string value) => token?.Kind == "word" && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
        private EvidenceLocation Span(int start, int end) => locate(tokens[start].Start, tokens[Math.Max(start, end - 1)].End);
        private string? ScopeAt(long offset)
        {
            if (!source.Analysis.LocalBindingSafe) return null;
            var low = 0; var high = _bodies.Count - 1; var found = -1;
            while (low <= high) { var mid = low + (high - low) / 2; if (_bodies[mid].Body!.ByteOffset <= offset) { found = mid; low = mid + 1; } else high = mid - 1; }
            if (found >= 0 && offset < _bodies[found].Body!.ByteOffset + _bodies[found].Body!.ByteLength)
                return _bodies[found].Closed && _bodies[found].IsDefinition ? _bodies[found].Id : null;
            return AblStructureAnalyzer.MainScope;
        }
        private void Gap(string code, string message, EvidenceLocation? location = null)
        {
            if (_diagnostics.Count >= limits.MaxLinks) throw new BudgetExceeded();
            _diagnostics.Add(new(code, message, location));
        }
        private (int Start, int End) Range(EvidenceLocation location)
        {
            if (!_starts.TryGetValue(location.ByteOffset, out var start)) return (-1, -1);
            var end = start;
            while (end < tokens.Count && locate(tokens[end].Start, tokens[end].End).ByteOffset < location.ByteOffset + location.ByteLength) end++;
            return (start, end);
        }
        private AblDeclaration? Resolve(string name, string? scope, long offset)
        {
            if (scope is null || !source.Analysis.LocalBindingSafe) return null;
            var found = _names.GetValueOrDefault(scope + "|" + name) ?? [];
            if (found.Count == 0 && scope != AblStructureAnalyzer.MainScope) found = _names.GetValueOrDefault(AblStructureAnalyzer.MainScope + "|" + name) ?? [];
            return found.Count == 1 && found[0].DetailsComplete && found[0].Kind is AblDeclarationKind.Variable or AblDeclarationKind.Parameter
                && found[0].Location.ByteOffset < offset ? found[0] : null;
        }
        private void Link(string from, string to, string kind, string item, string? prior = null, AblCallStatus? status = null, bool context = false)
        {
            if (_links.Count >= limits.MaxLinks) throw new BudgetExceeded();
            var id = Wire.Id(from, to, kind, item);
            if (!_linkIds.Add(id)) return;
            _links.Add(new(id, from, to, kind, item, prior, status, context));
        }
        private AblExpression Node(string kind, string? symbol, string? scope, EvidenceLocation location,
            List<string>? children = null, string? declaration = null, string? type = null, bool? writable = null)
        {
            if (_expressions.Count >= limits.MaxNodes) throw new BudgetExceeded();
            var id = Wire.Id("expression", kind, location.ByteOffset.ToString(CultureInfo.InvariantCulture), location.ByteLength.ToString(CultureInfo.InvariantCulture));
            if (_nodes.TryGetValue(id, out var existing)) return existing;
            var node = new AblExpression(id, kind, symbol, scope, location, children ?? [], declaration, type, writable);
            _nodes.Add(id, node); _expressions.Add(node);
            foreach (var child in node.Children) Link(child, id, "ExpressionOperand", id);
            if (declaration is not null) Link(declaration, id, "DeclarationReference", id, source.EvidenceByItem[declaration]);
            return node;
        }
        private AblExpression Unknown(int start, int end, string? scope, string reason)
        { var location = Span(start, end); Gap("VALUE_EXPRESSION_UNKNOWN", reason, location); return Node("Unknown", null, scope, location); }

        public void Run(bool lexed)
        {
            _complete = lexed;
            try
            {
                var opens = new Stack<int>();
                for (var i = 0; i < tokens.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested(); var location = locate(tokens[i].Start, tokens[i].End); _starts[location.ByteOffset] = i;
                    if (tokens[i].Kind == "(") opens.Push(i);
                    else if (tokens[i].Kind == ")" && opens.TryPop(out var open)) _closing.Add(open, i);
                    if (tokens[i].Kind == "word" && Controls.Contains(tokens[i].Value)) _contextScopes.Add(ScopeAt(location.ByteOffset) ?? "?");
                }
                Signatures();
                Statements();
                foreach (var check in contracts.Analysis.Checks)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var call = _calls[check.CallId];
                    foreach (var argument in check.Arguments)
                    {
                        var range = Range(argument.Location); if (range.Start < 0) continue;
                        var start = range.Start;
                        if (new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(x => Is(tokens[start], x))) start++;
                        var expression = start < range.End ? Expression(start, range.End, call.ScopeId, 0) : Unknown(range.Start, range.End, call.ScopeId, "Argumento sin expresión.");
                        var match = check.Matches.SingleOrDefault(m => m.ArgumentId == argument.Id);
                        if (match?.ParameterId is not null) Link(expression.Id, match.ParameterId, "RunArgumentCandidate", expression.Id,
                            contracts.EvidenceByItem[argument.Id], check.Status, true);
                    }
                }
                var returns = _steps.Where(s => s.Kind == "Return" && s.ScopeId is not null).GroupBy(s => s.ScopeId!).ToDictionary(g => g.Key, g => g.ToList());
                foreach (var signature in _signatures.Where(s => !returns.ContainsKey(s.RoutineId)))
                    Gap("VALUE_RETURN_NOT_MODELED", "No se modeló un RETURN directo de esta función; no se infiere valor ni camino.", _routines[signature.RoutineId].Header);
                foreach (var check in _checks.Where(x => x.RoutineId is not null))
                    foreach (var step in returns.GetValueOrDefault(check.RoutineId!) ?? [])
                        Link(step.ExpressionId, check.ExpressionId, "FunctionReturnCandidate", step.Id, source.EvidenceByItem[check.RoutineId!], check.Status, true);
                if (_steps.Count > 0) Gap("VALUE_EXECUTION_ORDER_UNKNOWN", "Grafo de dependencias potenciales: no calcula reaching definitions, ramas, efectos ni valores ejecutados.");
                var parsedCalls = _checks.Select(c => _nodes[c.ExpressionId].Location.ByteOffset).ToHashSet();
                var unparsed = source.Analysis.Calls.Count(c => c.Kind == AblCallKind.Function && !parsedCalls.Contains(c.Location.ByteOffset));
                if (unparsed > 0) Gap("VALUE_UNPARSED_CANDIDATES", "Candidatos estructurales de expresión fuera de contextos admitidos: " + unparsed + ".");
            }
            catch (BudgetExceeded) { _complete = false; _diagnostics.Add(new("VALUE_BUDGET", "Presupuesto simbólico agotado; salida parcial.")); }
        }

        private void Signatures()
        {
            var parameterGroups = source.Analysis.Declarations.Where(d => d.Kind == AblDeclarationKind.Parameter && d.ScopeId is not null)
                .GroupBy(d => d.ScopeId!).ToDictionary(g => g.Key, g => g.OrderBy(d => d.Location.ByteOffset).ToList());
            var functions = source.Analysis.Routines.Where(r => r.Kind == AblRoutineKind.Function && r.IsDefinition && r.Closed).ToList();
            var nameCounts = functions.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            var forwards = source.Analysis.Routines.Where(r => r.Kind == AblRoutineKind.FunctionForward).GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var routine in functions)
            {
                cancellation.ThrowIfCancellationRequested();
                var parameters = parameterGroups.GetValueOrDefault(routine.Id) ?? [];
                var forward = forwards.GetValueOrDefault(routine.Name) ?? [];
                bool Header(AblRoutine r)
                {
                    var range = Range(r.Header); if (range.Start < 0) return false;
                    var raw = tokens.Skip(range.Start).Take(range.End - range.Start).ToArray();
                    if (raw.Length < 7 || !Is(raw[0], "FUNCTION") || !Is(raw[2], "RETURNS") || r.ReturnType is null) return false;
                    var open = 4; if (Is(raw.ElementAtOrDefault(open), "PRIVATE")) open++;
                    if (open >= raw.Length || raw[open].Kind != "(" || !_closing.TryGetValue(range.Start + open, out var close)) return false;
                    var tail = close - range.Start + 1;
                    return r.Kind == AblRoutineKind.Function ? tail == raw.Length - 1 && raw[^1].Kind == ":"
                        : tail == raw.Length - 2 && Is(raw[tail], "FORWARD") && raw[^1].Kind == ".";
                }
                bool Params(List<AblDeclaration> list) => list.All(d => d.DetailsComplete && d.TypeName is not null)
                    && list.Select(d => d.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == list.Count;
                var agree = forward.All(f => Header(f) && Params(parameterGroups.GetValueOrDefault(f.Id) ?? []) && string.Equals(f.ReturnType, routine.ReturnType, StringComparison.OrdinalIgnoreCase)
                    && (parameterGroups.GetValueOrDefault(f.Id) ?? []).Select(d => (d.Direction?.ToUpperInvariant(), d.TypeName?.ToUpperInvariant()))
                        .SequenceEqual(parameters.Select(d => (d.Direction?.ToUpperInvariant(), d.TypeName?.ToUpperInvariant()))));
                var supported = source.Analysis.LocalBindingSafe && Header(routine) && Params(parameters) && agree
                    && nameCounts[routine.Name] == 1;
                var signature = new AblFunctionSignature(routine.Id, parameters.Select(d => d.Id).ToList(), forward.Select(f => f.Id).ToList(), routine.ReturnType, supported, agree);
                _signatures.Add(signature); if (nameCounts[routine.Name] == 1) _signatureByName[routine.Name] = signature;
                if (!supported) Gap("VALUE_FUNCTION_SIGNATURE_UNKNOWN", "Firma/prototipos/definición local no inequívocos.", routine.Header);
            }
        }

        private void Statements()
        {
            var headers = source.Analysis.Routines.ToDictionary(r => r.Header.ByteOffset, r => Range(r.Header).End);
            // Structure owns the exact source-only annotation range and its physical evidence.
            // Metadata attributes are not function arguments or executable expression operands.
            var annotations = source.Analysis.Diagnostics.Where(d => d.Code == "STRUCT_ANNOTATION" && d.Location is not null)
                .Select(d => d.Location!).ToDictionary(l => l.ByteOffset, l => Range(l).End);
            for (var i = 0; i < tokens.Count;)
            {
                cancellation.ThrowIfCancellationRequested();
                var offset = locate(tokens[i].Start, tokens[i].End).ByteOffset;
                if (annotations.TryGetValue(offset, out var annotationEnd) && annotationEnd > i) { i = annotationEnd; continue; }
                if (headers.TryGetValue(offset, out var skip) && skip > i) { i = skip; continue; }
                if (tokens[i].Kind == "directive") { i++; continue; }
                var end = i; var bracket = 0;
                while (end < tokens.Count)
                {
                    if (tokens[end].Kind == "(" && _closing.TryGetValue(end, out var close)) { end = close + 1; continue; }
                    bracket += tokens[end].Kind == "{" ? 1 : tokens[end].Kind == "}" ? -1 : 0;
                    if (bracket == 0 && (tokens[end].Kind == "." || tokens[end].Kind == ":" && tokens.Skip(i).Take(end - i).Any(t => t.Kind == "word" && Controls.Contains(t.Value)))) break;
                    end++;
                }
                if (end == tokens.Count) { Gap("VALUE_STATEMENT_UNKNOWN", "Sentencia fuera del delimitador admitido.", Span(i, tokens.Count)); break; }
                var scope = ScopeAt(offset); var context = _contextScopes.Contains(scope ?? "?");
                if (Is(tokens[i], "ASSIGN"))
                {
                    var equal = Enumerable.Range(i + 1, end - i - 1).Where(p => tokens[p].Kind == "=" && !InsideParentheses(i + 1, p)).ToList();
                    if (equal.Count == 1 && equal[0] == i + 2 && !tokens.Skip(i).Take(end - i).Any(t => t.Kind == ":" || Is(t, "WHEN")))
                    {
                        var target = Resolve(tokens[i + 1].Value, scope, offset); var expression = Expression(equal[0] + 1, end, scope, 0);
                        var step = Step("Assign", scope, target?.Id, expression.Id, Span(i, end + 1), Compare(expression.TypeName, target?.TypeName), context);
                        if (target is not null) Link(expression.Id, target.Id, "AssignmentCandidate", step.Id, source.EvidenceByItem[target.Id], context: true);
                        else Gap("VALUE_ASSIGN_TARGET_UNKNOWN", "Destino no es una declaración escalar visible; esquema/atributo sin resolver.", step.Location);
                    }
                    else Gap("VALUE_ASSIGN_COMPLEX", "ASSIGN múltiple/condicional/atributo fuera del modelo de este bloque.", Span(i, end + 1));
                }
                else if (Is(tokens[i], "RETURN"))
                {
                    var expression = i + 1 < end && !Is(tokens[i + 1], "ERROR") && !Is(tokens[i + 1], "NO-APPLY")
                        ? Expression(i + 1, end, scope, 0) : Unknown(i, end + 1, scope, "RETURN vacío/ERROR/NO-APPLY no se interpreta como valor de función.");
                    var routine = scope is null ? null : _routines.GetValueOrDefault(scope);
                    if (routine?.Kind != AblRoutineKind.Function) routine = null;
                    var step = Step("Return", scope, null, expression.Id, Span(i, end + 1), Compare(expression.TypeName, routine?.ReturnType), context);
                    if (routine is not null) Link(expression.Id, routine.Id, "ReturnCandidate", step.Id, source.EvidenceByItem[routine.Id], context: true);
                    if (step.TypeProof != AblComparison.Same) Gap("VALUE_RETURN_TYPE_UNKNOWN", "Retorno sin igualdad nominal demostrada; conversiones/control sin resolver.", step.Location);
                }
                else if (Is(tokens[i], "MESSAGE") || Is(tokens[i], "DISPLAY"))
                {
                    if (i + 1 < end) { var expression = Expression(i + 1, end, scope, 0); Step("Expression", scope, null, expression.Id, Span(i, end + 1), AblComparison.NotRequired, context); }
                }
                else if (tokens[i].Kind == "word" && Controls.Contains(tokens[i].Value)) Gap("VALUE_CONTROL_UNKNOWN", "Control de ramas/bloques conservado como contexto; no se escoge camino.", Span(i, end + 1));
                else if (!Is(tokens[i], "DEFINE") && !Is(tokens[i], "END") && !Is(tokens[i], "RUN") && tokens[i].Kind == "word" && i + 1 < end && tokens[i + 1].Kind == "(")
                { var expression = Expression(i, end, scope, 0); Step("Expression", scope, null, expression.Id, Span(i, end + 1), AblComparison.NotRequired, context); }
                i = end + 1;
            }
        }
        private bool InsideParentheses(int start, int position)
        {
            for (var i = start; i < position; i++) if (tokens[i].Kind == "(" && _closing.TryGetValue(i, out var end)) { if (end > position) return true; i = end; }
            return false;
        }
        private AblValueStep Step(string kind, string? scope, string? declaration, string expression, EvidenceLocation location, AblComparison proof, bool context)
        {
            if (_steps.Count >= limits.MaxNodes) throw new BudgetExceeded();
            var step = new AblValueStep(Wire.Id(kind, location.ByteOffset.ToString(CultureInfo.InvariantCulture)), kind, scope, declaration, expression, location, proof, context);
            _steps.Add(step); return step;
        }
        private static AblComparison Compare(string? first, string? second) => first is null || second is null ? AblComparison.Unknown
            : first.Equals(second, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different;

        private AblExpression Expression(int start, int end, string? scope, int depth)
        {
            cancellation.ThrowIfCancellationRequested();
            if (depth >= limits.MaxDepth) throw new BudgetExceeded();
            if (start >= end) return Unknown(Math.Max(0, start - 1), Math.Max(1, end), scope, "Expresión vacía.");
            var location = Span(start, end); var cache = scope + ":" + location.ByteOffset + ":" + location.ByteLength;
            if (_expressionBySpan.TryGetValue(cache, out var id)) return _nodes[id];
            AblExpression result;
            if (tokens[start].Kind == "(" && _closing.GetValueOrDefault(start, -1) == end - 1)
            { var child = Expression(start + 1, end - 1, scope, depth + 1); result = Node("Group", null, scope, location, [child.Id], type: child.TypeName); }
            else if (end - start == 1)
            {
                var token = tokens[start]; var declaration = token.Kind == "word" ? Resolve(token.Value, scope, location.ByteOffset) : null;
                if (token.Kind == "string" && token.Literal && !token.Value.Contains('{') && !token.Value.Contains('}')) result = Node("CharacterLiteral", null, scope, location, type: "CHARACTER", writable: false);
                else if (Is(token, "TRUE") || Is(token, "FALSE")) result = Node("LogicalLiteral", null, scope, location, type: "LOGICAL", writable: false);
                else if (declaration is not null) result = Node("Name", declaration.Name, scope, location, declaration: declaration.Id, type: declaration.TypeName, writable: true);
                else result = Unknown(start, end, scope, "Nombre/campo/literal sin tipo demostrable; no se evalúa ni consulta esquema.");
            }
            else if (tokens[start].Kind == "word" && tokens[start + 1].Kind == "(" && _closing.GetValueOrDefault(start + 1, -1) == end - 1)
                result = Function(start, end, scope, depth);
            else
            {
                var operators = new List<int>();
                for (var i = start; i < end; i++)
                { if (tokens[i].Kind == "(" && _closing.TryGetValue(i, out var close)) { i = close; continue; } if (tokens[i].Kind != "string" && Operators.Contains(tokens[i].Value)) operators.Add(i); }
                if (operators.Count == 1 && operators[0] > start && operators[0] < end - 1)
                {
                    var p = operators[0]; var left = Expression(start, p, scope, depth + 1); var right = Expression(p + 1, end, scope, depth + 1);
                    result = Node("Binary", tokens[p].Value.ToUpperInvariant(), scope, location, [left.Id, right.Id], writable: false);
                    Gap("VALUE_OPERATOR_TYPE_UNKNOWN", "Operador representado sin evaluación/tipo/conversión supuestos.", location);
                }
                else if (operators.Count == 1 && operators[0] == start && new[] { "+", "-", "NOT" }.Contains(tokens[start].Value, StringComparer.OrdinalIgnoreCase))
                { var child = Expression(start + 1, end, scope, depth + 1); result = Node("Unary", tokens[start].Value.ToUpperInvariant(), scope, location, [child.Id], writable: false); }
                else result = Unknown(start, end, scope, "Expresión fuera del subconjunto; no se adivina precedencia, método, array, macro o conversión.");
            }
            _expressionBySpan[cache] = result.Id; return result;
        }

        private AblExpression Function(int start, int end, string? scope, int depth)
        {
            if (_checks.Count >= limits.MaxChecks) throw new BudgetExceeded();
            var signature = _signatureByName.GetValueOrDefault(tokens[start].Value);
            var parameters = signature?.ParameterIds.Select(id => _declarations[id]).ToList() ?? [];
            var expressions = new List<AblExpression>(); var modes = new List<string>(); var cursor = start + 2; var argStart = cursor; var valid = true;
            for (; cursor <= end - 1; cursor++)
            {
                if (cursor == end - 1 || tokens[cursor].Kind == ",")
                {
                    if (cursor == argStart)
                    {
                        if (cursor != end - 1 || cursor != start + 2)
                        { valid = false; expressions.Add(Unknown(cursor, cursor + 1, scope, "Posición vacía de argumento conservada.")); modes.Add("UNKNOWN"); }
                        argStart = cursor + 1; continue;
                    }
                    var p = argStart; var mode = signature is { Supported: true } ? parameters.ElementAtOrDefault(expressions.Count)?.Direction?.ToUpperInvariant() ?? "UNKNOWN" : "UNKNOWN";
                    if (new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(x => Is(tokens[p], x))) mode = tokens[p++].Value.ToUpperInvariant();
                    expressions.Add(p < cursor ? Expression(p, cursor, scope, depth + 1) : Unknown(argStart, cursor, scope, "Argumento de función vacío."));
                    modes.Add(mode); argStart = cursor + 1;
                }
                else if (tokens[cursor].Kind == "(" && _closing.TryGetValue(cursor, out var nested)) cursor = nested;
            }
            var routine = signature is null ? null : _routines[signature.RoutineId];
            var location = Span(start, end);
            var available = routine is not null && (routine.Header.ByteOffset < location.ByteOffset
                || signature!.ForwardIds.Any(id => _routines[id].Header.ByteOffset < location.ByteOffset));
            var supported = signature is { Supported: true } && valid && expressions.All(e => e.Kind != "Unknown") && available && scope is not null;
            var count = supported ? expressions.Count == parameters.Count ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
            var args = new List<AblFunctionArgument>();
            for (var p = 0; p < expressions.Count; p++)
            {
                var formal = parameters.ElementAtOrDefault(p); var expression = expressions[p];
                var mode = supported && formal is not null ? Compare(modes[p], formal.Direction) : AblComparison.Unknown;
                var type = supported && formal is not null ? Compare(expression.TypeName, formal.TypeName) : AblComparison.Unknown;
                var writable = formal?.Direction?.Equals("INPUT", StringComparison.OrdinalIgnoreCase) == true ? AblComparison.NotRequired
                    : expression.Writable is null ? AblComparison.Unknown : expression.Writable.Value ? AblComparison.Same : AblComparison.Different;
                args.Add(new(p + 1, expression.Id, formal?.Id, modes[p], mode, type, writable));
            }
            var matches = args.Select(a => new AblArgumentMatch(a.Position, a.ExpressionId, a.ParameterId, a.ModeProof, a.TypeProof, a.WritableProof)).ToList();
            var status = AblCallAnalyzer.Status(supported, count, matches);
            var node = Node("Function", tokens[start].Value, scope, location, expressions.Select(e => e.Id).ToList(), type: status == AblCallStatus.MatchedSubset ? signature?.ReturnType : null, writable: false);
            var check = new AblFunctionCheck(Wire.Id("function-check", node.Id), node.Id, signature?.RoutineId, available, count, args, status);
            if (_checks.Count >= limits.MaxChecks) throw new BudgetExceeded();
            _checks.Add(check);
            foreach (var argument in args.Where(a => a.ParameterId is not null)) Link(argument.ExpressionId, argument.ParameterId!, "FunctionArgumentCandidate", node.Id,
                source.EvidenceByItem[argument.ParameterId!], status, true);
            if (status != AblCallStatus.MatchedSubset) Gap("VALUE_FUNCTION_PENDING", "Contrato de función no demostrado/coincidente; sin conversión ni destino inventado.", node.Location);
            return node;
        }

        public AblValueDraft Result(AblDraft lexical)
        {
            _complete &= lexical.Complete;
            foreach (var diagnostic in lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "REFERENCE_BUDGET")) _diagnostics.Add(diagnostic);
            if (!_complete)
            {
                for (var i = 0; i < _checks.Count; i++) if (_checks[i].Status == AblCallStatus.MatchedSubset) _checks[i] = _checks[i] with { Status = AblCallStatus.Pending };
                for (var i = 0; i < _links.Count; i++) if (_links[i].ContractStatus == AblCallStatus.MatchedSubset) _links[i] = _links[i] with { ContractStatus = AblCallStatus.Pending };
                _diagnostics.Add(new("VALUE_PARTIAL", "Salida simbólica parcial; no acredita todas las funciones/expresiones ni flujo ejecutado."));
            }
            return new(_complete, _signatures, _expressions, _checks, _steps, _links, _diagnostics, lexical.Limits, limits);
        }
    }
}
