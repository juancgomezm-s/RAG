using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Compara un subconjunto nominal de contratos; no ejecuta ni evalúa argumentos.</summary>
public sealed class AblCallAnalyzer
{
    public const string Version = "abl-local-contract/1";
    internal const string ExtractKind = "abl.contract.v1";
    internal const string MapKind = "abl.contract-map.v1";

    public AblCallDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure,
        AblLimits? textLimits = null, AblCallLimits? limits = null, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Wire.Require(structure.SnapshotId == snapshot.Id && structure.UnitPath == unit.Path && structure.SourceSha256 == unit.Sha256
            && structure.ProfileId == snapshot.Profile.Fingerprint && structure.Analysis.Complete, "Entrada estructural de otra revisión o parcial.");
        Worker? worker = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation, (tokens, locate, complete) =>
        { worker = new(structure.Analysis, tokens, locate, limits, cancellation); worker.Run(complete); });
        if (worker is null) return new(false, [], [], structure.Analysis.Calls.Count(x => x.Kind == AblCallKind.Run),
            structure.Analysis.Calls.Count(x => x.Kind != AblCallKind.Run), lexical.Diagnostics, textLimits, limits);
        return worker.Result(lexical);
    }

    internal static AblCallStatus Status(bool supported, AblComparison count, IReadOnlyList<AblArgumentMatch> matches)
    {
        if (!supported) return AblCallStatus.Pending;
        if (count == AblComparison.Different || matches.Any(x => x.Mode == AblComparison.Different || x.Writable == AblComparison.Different))
            return AblCallStatus.ContradictedSubset;
        if (count == AblComparison.Same && matches.All(x => x.Mode == AblComparison.Same && x.Type == AblComparison.Same
            && x.Writable is AblComparison.Same or AblComparison.NotRequired)) return AblCallStatus.MatchedSubset;
        return AblCallStatus.Pending;
    }

    private sealed class BudgetExceeded : Exception { }
    private sealed class Worker(AblStructureDraft structure, IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate,
        AblCallLimits limits, CancellationToken cancellation)
    {
        private readonly List<AblProcedureSignature> _signatures = [];
        private readonly List<AblCallCheck> _checks = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private readonly Dictionary<long, int> _starts = [];
        private readonly Dictionary<int, int> _closing = [];
        private readonly Dictionary<string, AblDeclaration> _declarations = structure.Declarations.ToDictionary(x => x.Id, StringComparer.Ordinal);
        private readonly Dictionary<string, List<AblDeclaration>> _byName = structure.Declarations
            .GroupBy(x => (x.ScopeId ?? "?") + "|" + x.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
        private bool _complete;
        private int _argumentCount, _parameterCount, _matchCount;
        private static bool Is(T? token, string value) => token?.Kind == "word" && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
        private void Gap(string code, string message, EvidenceLocation? location = null) => _diagnostics.Add(new(code, message, location));
        private T[] Range(EvidenceLocation location)
        {
            if (!_starts.TryGetValue(location.ByteOffset, out var start)) return [];
            var end = start;
            while (end < tokens.Count && locate(tokens[end].Start, tokens[end].End).ByteOffset < location.ByteOffset + location.ByteLength) end++;
            return tokens.Skip(start).Take(end - start).ToArray();
        }
        public void Run(bool lexed)
        {
            _complete = lexed;
            try
            {
                var opens = new Stack<int>();
                for (var i = 0; i < tokens.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    _starts[locate(tokens[i].Start, tokens[i].End).ByteOffset] = i;
                    if (tokens[i].Kind == "(") opens.Push(i);
                    else if (tokens[i].Kind == ")" && opens.TryPop(out var open)) _closing.Add(open, i);
                }
                var parametersByScope = structure.Declarations.Where(x => x.Kind == AblDeclarationKind.Parameter && x.ScopeId is not null)
                    .GroupBy(x => x.ScopeId!).ToDictionary(x => x.Key, x => x.OrderBy(d => d.Location.ByteOffset).ToList());
                foreach (var routine in structure.Routines.Where(x => x.Kind == AblRoutineKind.Procedure && x.IsDefinition && x.Closed))
                {
                    cancellation.ThrowIfCancellationRequested();
                    var parameters = parametersByScope.GetValueOrDefault(routine.Id) ?? [];
                    _parameterCount = checked(_parameterCount + parameters.Count);
                    if (_parameterCount > limits.MaxParameters) throw new BudgetExceeded();
                    var header = Range(routine.Header);
                    var supported = structure.LocalBindingSafe && header.Length is 3 or 4 && Is(header[0], "PROCEDURE")
                        && header[1].Value.Equals(routine.Name, StringComparison.OrdinalIgnoreCase) && header[^1].Kind == ":"
                        && (header.Length == 3 || Is(header[2], "PRIVATE"))
                        && parameters.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() == parameters.Count;
                    foreach (var parameter in parameters)
                    {
                        var raw = Range(parameter.Location);
                        supported &= parameter.DetailsComplete && parameter.TypeName is not null && raw.Length >= 6
                            && Is(raw[0], "DEFINE") && new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(x => Is(raw[1], x)) && Is(raw[2], "PARAMETER");
                    }
                    _signatures.Add(new(routine.Id, parameters.Select(x => x.Id).ToList(), supported));
                    if (!supported) Gap("CONTRACT_SIGNATURE_UNKNOWN", "Firma no demostrada en el subconjunto escalar explícito; no se presupone cantidad/tipos.", routine.Header);
                }
                var signatures = _signatures.ToDictionary(x => x.RoutineId, StringComparer.Ordinal);
                var excluded = structure.Calls.Where(x => x.Kind != AblCallKind.Run).ToList();
                if (excluded.Count > 0) Gap("CONTRACT_EXPRESSIONS_OUTSIDE_SUBSET", "Candidatos estructurales de expresión excluidos del contrato RUN: " + excluded.Count + "; permanecen pendientes.", excluded[0].Location);
                foreach (var call in structure.Calls.Where(x => x.Kind == AblCallKind.Run).OrderBy(x => x.Location.ByteOffset))
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (_checks.Count >= limits.MaxChecks) throw new BudgetExceeded();
                    var signature = call.RoutineId is null ? null : signatures.GetValueOrDefault(call.RoutineId);
                    var arguments = new List<AblActualArgument>();
                    var parsed = call.Kind == AblCallKind.Run && ParseArguments(call, arguments);
                    var supported = parsed && arguments.All(x => x.SupportedForm) && call.Binding == AblLocalBinding.UniqueLocalDefinition
                        && signature is { Supported: true };
                    var count = supported ? arguments.Count == signature!.ParameterIds.Count ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                    var matches = new List<AblArgumentMatch>();
                    for (var p = 0; p < Math.Max(arguments.Count, signature?.ParameterIds.Count ?? 0); p++)
                    {
                        if (++_matchCount > limits.MaxArguments + limits.MaxParameters) throw new BudgetExceeded();
                        var actual = arguments.ElementAtOrDefault(p);
                        var parameter = signature is not null && p < signature.ParameterIds.Count ? _declarations[signature.ParameterIds[p]] : null;
                        var mode = supported && actual is not null && parameter is not null
                            ? actual.Mode.Equals(parameter.Direction, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                        var type = supported && actual?.TypeName is not null && parameter?.TypeName is not null
                            ? actual.TypeName.Equals(parameter.TypeName, StringComparison.OrdinalIgnoreCase) ? AblComparison.Same : AblComparison.Different : AblComparison.Unknown;
                        var writable = parameter?.Direction?.Equals("INPUT", StringComparison.OrdinalIgnoreCase) == true ? AblComparison.NotRequired
                            : actual?.Writable is null ? AblComparison.Unknown : actual.Writable.Value ? AblComparison.Same : AblComparison.Different;
                        matches.Add(new(p + 1, actual?.Id, parameter?.Id, mode, type, writable));
                    }
                    var status = Status(supported, count, matches);
                    _checks.Add(new(Wire.Id("contract", call.Id), call.Id, signature?.RoutineId, parsed, arguments, count, matches, status));
                    if (status != AblCallStatus.MatchedSubset) Gap("CONTRACT_" + status.ToString().ToUpperInvariant(),
                        call.Kind == AblCallKind.Function ? "Funciones fuera del contrato RUN de este incremento."
                            : "Contrato no coincidente o no demostrado: revisar cantidad/modo, destino asignable y tipos/conversiones.", call.Location);
                }
            }
            catch (BudgetExceeded) { _complete = false; Gap("CONTRACT_BUDGET", "Presupuesto de comprobaciones/argumentos/parámetros agotado; salida parcial."); }
        }

        private bool ParseArguments(AblLocalCall call, List<AblActualArgument> arguments)
        {
            if (!_starts.TryGetValue(call.Location.ByteOffset, out var start) || !Is(tokens[start], "RUN")) return false;
            var end = start;
            while (end < tokens.Count && locate(tokens[end].Start, tokens[end].End).ByteOffset < call.Location.ByteOffset + call.Location.ByteLength) end++;
            if (end - start < 3 || tokens[end - 1].Kind != ".") return false;
            var name = tokens[start + 1];
            if (name.Kind is not ("word" or "string") || !name.Literal || !name.Value.Equals(call.Name, StringComparison.OrdinalIgnoreCase)) return false;
            var cursor = start + 2; var after = cursor;
            if (cursor < end && tokens[cursor].Kind == "(")
            {
                if (!_closing.TryGetValue(cursor, out var close) || close >= end) return false;
                var argStart = cursor + 1; var p = argStart; var valid = true;
                while (p <= close)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (p == close || tokens[p].Kind == ",")
                    {
                        if (p > argStart) AddArgument(call, arguments, argStart, p);
                        else if (p != close || p != cursor + 1)
                        {
                            if (++_argumentCount > limits.MaxArguments) throw new BudgetExceeded();
                            var position = arguments.Count + 1; var missing = locate(tokens[p].Start, tokens[p].End);
                            arguments.Add(new(Wire.Id(call.Id, "argument", position.ToString(CultureInfo.InvariantCulture)), position,
                                "UNKNOWN", missing, "Missing", null, null, null, false));
                            valid = false; Gap("CONTRACT_EMPTY_ARGUMENT", "Posición de argumento vacía; no se inventa un valor.", missing);
                        }
                        argStart = p + 1; p++; continue;
                    }
                    if (tokens[p].Kind == "(" && _closing.TryGetValue(p, out var nested)) { p = nested + 1; continue; }
                    if (tokens[p].Kind is "{" or "}" or "[" or "]") valid = false;
                    p++;
                }
                after = close + 1;
                if (!valid) return false;
            }
            if (after == end - 1 || after == end - 2 && Is(tokens[after], "NO-ERROR")) return true;
            Gap("CONTRACT_RUN_SUFFIX", "Opciones RUN fuera del subconjunto; no se presume firma/argumentos simples.", call.Location); return false;
        }

        private void AddArgument(AblLocalCall call, List<AblActualArgument> arguments, int start, int end)
        {
            if (++_argumentCount > limits.MaxArguments) throw new BudgetExceeded();
            var location = locate(tokens[start].Start, tokens[end - 1].End); var cursor = start; var mode = "INPUT";
            if (new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(x => Is(tokens[cursor], x))) mode = tokens[cursor++].Value.ToUpperInvariant();
            string? declarationId = null, type = null; bool? writable = null; var kind = "Expression"; var supported = cursor < end;
            if (cursor < end && new[] { "TABLE", "TABLE-HANDLE", "DATASET", "DATASET-HANDLE", "BUFFER" }.Any(x => Is(tokens[cursor], x))) supported = false;
            if (end - cursor == 1)
            {
                var token = tokens[cursor];
                if (token.Kind == "string" && (token.Value.Contains('{') || token.Value.Contains('}'))) { kind = "ContextualLiteral"; supported = false; }
                else if (token.Kind == "string" && token.Literal) { kind = "CharacterLiteral"; type = "CHARACTER"; writable = false; }
                else if (Is(token, "TRUE") || Is(token, "FALSE")) { kind = "LogicalLiteral"; type = "LOGICAL"; writable = false; }
                else if (token.Kind == "word" && (decimal.TryParse(token.Value, System.Globalization.NumberStyles.Number, CultureInfo.InvariantCulture, out _) || token.Value == "?"))
                { kind = "UntypedLiteral"; writable = false; }
                else if (token.Kind == "word" && !token.Value.Contains('.'))
                {
                    var local = _byName.GetValueOrDefault((call.ScopeId ?? "?") + "|" + token.Value) ?? [];
                    if (local.Count == 0 && call.ScopeId != AblStructureAnalyzer.MainScope) local = _byName.GetValueOrDefault(AblStructureAnalyzer.MainScope + "|" + token.Value) ?? [];
                    if (local.Count == 1 && local[0].Kind is AblDeclarationKind.Variable or AblDeclarationKind.Parameter && local[0].DetailsComplete
                        && local[0].TypeName is not null && local[0].Location.ByteOffset < call.Location.ByteOffset)
                    { kind = "DeclaredScalar"; declarationId = local[0].Id; type = local[0].TypeName; writable = true; }
                    else kind = "UnresolvedName";
                }
            }
            if (type is null || !supported) Gap("CONTRACT_ARGUMENT_UNKNOWN", "Tipo/forma de argumento no demostrado; no se evalúa ni se deduce esquema/conversión.", location);
            var position = arguments.Count + 1;
            arguments.Add(new(Wire.Id(call.Id, "argument", position.ToString(CultureInfo.InvariantCulture)), position, mode, location, kind, declarationId, type, writable, supported));
        }

        public AblCallDraft Result(AblDraft lexical)
        {
            _complete &= lexical.Complete;
            foreach (var diagnostic in lexical.Diagnostics.Where(x => x.Code is "CANCELLED" or "SOURCE_CHANGED" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "REFERENCE_BUDGET"))
                Gap(diagnostic.Code, diagnostic.Message, diagnostic.Location);
            if (!_complete)
            {
                for (var i = 0; i < _checks.Count; i++) if (_checks[i].Status == AblCallStatus.MatchedSubset) _checks[i] = _checks[i] with { Status = AblCallStatus.Pending };
                if (_diagnostics.Count == 0) Gap("CONTRACT_PARTIAL", "Verificación parcial; no se presenta como coincidencia global.");
            }
            return new(_complete, _signatures, _checks, structure.Calls.Count(x => x.Kind == AblCallKind.Run) - _checks.Count,
                structure.Calls.Count(x => x.Kind != AblCallKind.Run), _diagnostics, lexical.Limits, limits);
        }
    }
}
