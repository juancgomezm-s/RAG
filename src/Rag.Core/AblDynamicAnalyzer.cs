using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

public sealed class AblDynamicAnalyzer
{
    public const string Version = "abl-dynamic-origin/3";
    public const string PreviousVersion = "abl-dynamic-origin/2";
    public const string LegacyVersion = "abl-dynamic-origin/1";
    internal const string ExtractKind = "abl.dynamic.v3";
    internal const string MapKind = "abl.dynamic-map.v3";
    internal const string PreviousExtractKind = "abl.dynamic.v2";
    internal const string PreviousMapKind = "abl.dynamic-map.v2";
    internal const string LegacyExtractKind = "abl.dynamic.v1";
    internal const string LegacyMapKind = "abl.dynamic-map.v1";
    internal static bool Simple(string name) => name.Length is > 0 and <= 128 && (char.IsLetter(name[0]) || name[0] == '_')
        && name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
    internal static (string? Name, string? Kind) Reference(Snapshot snapshot, IReadOnlySet<string> routineNames, string value)
    {
        var normalized = value.Replace('\\', '/');
        if (normalized.Length is > 0 and <= 512 && Paths.SafeRelative(normalized) && !normalized.Contains(':')
            && Path.GetExtension(normalized).ToLowerInvariant() is ".p" or ".w" or ".r"
            && snapshot.Entries.Any(e => !e.IsDirectory && (e.Path.Equals(normalized, StringComparison.OrdinalIgnoreCase) || e.Path.EndsWith("/" + normalized, StringComparison.OrdinalIgnoreCase))))
            return (normalized, "File");
        return Simple(value) && routineNames.Contains(value) ? (value, "Routine") : (null, null);
    }
    public AblDynamicDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure, AblValueResult values,
        IReadOnlySet<string> routineNames, AblLimits? textLimits = null, AblDynamicLimits? limits = null, CancellationToken cancellation = default, string? adapterVersion = null,AblReceiverScopeInput? receiverScopes=null)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Wire.Require(structure.SnapshotId == snapshot.Id && structure.ProfileId == snapshot.Profile.Fingerprint && structure.UnitPath == unit.Path
            && structure.SourceSha256 == unit.Sha256 && values.SnapshotId == snapshot.Id && values.UnitPath == unit.Path && structure.Analysis.Complete && values.Analysis.Complete,
            "Entradas de dinámica parciales/de otra revisión.");
        adapterVersion ??= Version;
        Wire.Require(adapterVersion is Version or PreviousVersion or LegacyVersion, "Version de dinamica no soportada.");
        Wire.Require(receiverScopes is null || adapterVersion==Version&&receiverScopes.SnapshotId==snapshot.Id&&receiverScopes.ProfileId==snapshot.Profile.Fingerprint&&receiverScopes.RootPath==unit.Path&&!receiverScopes.RuntimeVerified,"Ambito de receptor ajeno al analisis.");
        Worker? worker = null; IReadOnlyList<T>? sourceTokens = null; Func<int,int,EvidenceLocation>? sourceLocate = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation,
            (tokens, locate, complete) => { worker = new(snapshot, structure, values, routineNames, tokens, locate, limits, cancellation,receiverScopes); worker.Run(complete);
                if(complete) { sourceTokens=tokens; sourceLocate=locate; } });
        AblDynamicDraft result=worker is null ? new(false, 0, [], [], [], lexical.Diagnostics, textLimits, limits) : worker.Result(lexical);
        if(adapterVersion!=LegacyVersion&&result.Complete&&sourceTokens is not null)result=result with{InstanceHandleFlow=AblInstanceHandleFlowAnalyzer.Analyze(snapshot,structure,result,sourceTokens,sourceLocate!,cancellation)};
        return result with{ReceiverScopes=receiverScopes};
    }
    private sealed class Budget : Exception { }
    private sealed class Worker(Snapshot snapshot, AblStructureResult structure, AblValueResult values, IReadOnlySet<string> names,
        IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate, AblDynamicLimits limits, CancellationToken cancellation,AblReceiverScopeInput? receiverScopes)
    {
        private readonly List<AblDynamicExpression> _expressions = [];
        private readonly List<AblDynamicHint> _hints = [];
        private readonly List<AblDynamicCall> _calls = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private readonly Dictionary<int, int> _closing = [];
        private readonly Dictionary<long, int> _starts = [];
        private readonly Dictionary<string, AblExpression> _baseByRange = values.Analysis.Expressions.GroupBy(e => e.Location.ByteOffset + ":" + e.Location.ByteLength)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        private bool _complete; private int _total;
        private static bool Is(T? token, string word) => token?.Kind == "word" && token.Value.Equals(word, StringComparison.OrdinalIgnoreCase);
        private EvidenceLocation Span(int start, int end) => locate(tokens[start].Start, tokens[Math.Max(start, end - 1)].End);
        private string? Scope(long offset)
        {
            if (!structure.Analysis.LocalBindingSafe) return null;
            var body = structure.Analysis.Routines.Where(r => r.Body is not null && offset >= r.Body.ByteOffset && offset < r.Body.ByteOffset + r.Body.ByteLength)
                .OrderBy(r => r.Body!.ByteLength).FirstOrDefault(); return body?.Id ?? AblStructureAnalyzer.MainScope;
        }
        private AblDynamicExpression Expression(int start, int end, string? scope, int depth = 0, bool symbol = false,AblReceiverScopeBinding? receiverBinding=null)
        {
            cancellation.ThrowIfCancellationRequested(); if (_expressions.Count >= limits.MaxExpressions || depth >= limits.MaxDepth) throw new Budget();
            var location = Span(start, end); var kind = "Opaque"; string? name = null, referenceKind = null, declaration = null; var children = new List<string>();
            if (end - start > 2 && tokens[start].Kind == "(" && _closing.GetValueOrDefault(start, -1) == end - 1)
            { kind = "Group"; children.Add(Expression(start + 1, end - 1, scope, depth + 1).Id); }
            else if (end - start == 1)
            {
                var token = tokens[start];
                if (symbol && token.Kind == "word" && Simple(token.Value)) { kind = "Symbol"; name = token.Value; referenceKind = "Routine"; }
                else if (token.Kind == "string")
                { kind = "Literal"; if (token.Literal && !token.Value.Contains('{') && !token.Value.Contains('}')) (name, referenceKind) = Reference(snapshot, names, token.Value); }
                else if (token.Kind == "word" && Simple(token.Value))
                {
                    kind = "Name"; name = token.Value;
                    var matches = structure.Analysis.Declarations.Where(d => d.ScopeId == scope && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count == 0 && scope != AblStructureAnalyzer.MainScope) matches = structure.Analysis.Declarations.Where(d => d.ScopeId == AblStructureAnalyzer.MainScope && d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (scope is not null && structure.Analysis.LocalBindingSafe && matches.Count == 1 && matches[0].DetailsComplete
                        && matches[0].Kind is AblDeclarationKind.Variable or AblDeclarationKind.Parameter && matches[0].Location.ByteOffset < location.ByteOffset) declaration = matches[0].Id;
                    if(receiverBinding is not null && receiverBinding.Name.Equals(name,StringComparison.OrdinalIgnoreCase)
                        && receiverBinding.UseLocation.ByteOffset==location.ByteOffset&&receiverBinding.UseLocation.ByteLength==location.ByteLength)declaration=receiverBinding.DeclarationId;
                }
            }
            else
            {
                var plus = new List<int>();
                for (var p = start; p < end; p++) { if (tokens[p].Kind == "(" && _closing.TryGetValue(p, out var close)) { p = close; continue; } if (tokens[p].Kind != "string" && tokens[p].Value == "+") plus.Add(p); }
                if (plus.Count == 1 && plus[0] > start && plus[0] < end - 1)
                { kind = "Constructed"; var at = plus[0]; children.Add(Expression(start, at, scope, depth + 1).Id); children.Add(Expression(at + 1, end, scope, depth + 1).Id); }
            }
            if (_expressions.Count >= limits.MaxExpressions) throw new Budget();
            var id = Wire.Id("dynamic-expression", location.ByteOffset.ToString(CultureInfo.InvariantCulture), location.ByteLength.ToString(CultureInfo.InvariantCulture), _expressions.Count.ToString(CultureInfo.InvariantCulture));
            var baseExpression = _baseByRange.GetValueOrDefault(location.ByteOffset + ":" + location.ByteLength);
            var expression = new AblDynamicExpression(id, kind, name, referenceKind, scope, location, children, declaration, baseExpression?.Id); _expressions.Add(expression); return expression;
        }
        public void Run(bool complete)
        {
            _complete = complete;
            try
            {
                var opens = new Stack<int>(); var unmatched = false;
                for (var i = 0; i < tokens.Count; i++)
                { cancellation.ThrowIfCancellationRequested(); _starts[locate(tokens[i].Start, tokens[i].End).ByteOffset] = i; if (tokens[i].Kind == "(") opens.Push(i); else if (tokens[i].Kind == ")") { if (opens.TryPop(out var open)) _closing.Add(open, i); else unmatched = true; } }
                if (unmatched || opens.Count > 0) { _complete = false; _diagnostics.Add(new("DYNAMIC_DELIMITER", "Paréntesis no delimitables; no se inventan llamadas.")); return; }
                var sites = new List<(int Start, int End, string Kind)>();
                foreach (var call in structure.Analysis.Calls.Where(c => c.Kind == AblCallKind.Run && c.Binding == AblLocalBinding.Dynamic))
                {
                    if (!_starts.TryGetValue(call.Location.ByteOffset, out var start)) continue; var end = start;
                    while (end < tokens.Count && locate(tokens[end].Start, tokens[end].End).ByteOffset < call.Location.ByteOffset + call.Location.ByteLength) end++;
                    sites.Add((start, end, "Run"));
                }
                for (var i = 0; i + 1 < tokens.Count; i++) if (Is(tokens[i], "DYNAMIC-FUNCTION") && tokens[i + 1].Kind == "(" && _closing.TryGetValue(i + 1, out var close)) sites.Add((i, close + 1, "DynamicFunction"));
                sites = sites.OrderBy(s => s.Start).ThenBy(s => s.Kind, StringComparer.Ordinal).ToList(); _total = sites.Count;
                foreach (var value in values.Analysis.Expressions.Where(e => e.Kind == "CharacterLiteral"))
                {
                    cancellation.ThrowIfCancellationRequested(); if (!_starts.TryGetValue(value.Location.ByteOffset, out var start)) continue; var token = tokens[start];
                    if (token.Kind != "string" || !token.Literal || locate(token.Start, token.End) != value.Location) continue;
                    var reference = Reference(snapshot, names, token.Value); if (reference.Name is null) continue;
                    if (_hints.Count >= limits.MaxHints) throw new Budget();
                    _hints.Add(new(Wire.Id("dynamic-hint", value.Id), value.Id, reference.Name, reference.Kind!, value.Location));
                }
                foreach (var site in sites)
                {
                    cancellation.ThrowIfCancellationRequested(); if (_calls.Count >= limits.MaxCalls) throw new Budget();
                    var scope = Scope(Span(site.Start, site.End).ByteOffset); var kind = site.Kind; var start = site.Start + 1; var end = site.End; var targetEnd = start + 1;
                    int? receiverStart = null; var receiverEnd = end; var symbol = false;
                    if (site.Kind == "DynamicFunction") { start++; end--; }
                    else if (start + 1 < end && Is(tokens[start], "VALUE") && tokens[start + 1].Kind == "(" && _closing.TryGetValue(start + 1, out var close))
                    {
                        var after = close + 1; start += 2; targetEnd = close; kind = "RunValue";
                        if (after < end && Is(tokens[after], "IN")) { receiverStart = after + 1; receiverEnd = receiverStart.Value + 1; kind = "RunValueHandle"; }
                        else if (after < end - 1 && tokens[after].Kind != "(" && !Is(tokens[after], "NO-ERROR")) kind = "UnsupportedDynamicRun";
                        end = targetEnd;
                    }
                    else
                    {
                        targetEnd = Math.Min(end, start + 1); symbol = true;
                        if (start + 1 < end && Is(tokens[start + 1], "IN")) { receiverStart = start + 2; receiverEnd = receiverStart.Value + 1; kind = "RunHandle"; }
                        else kind = "UnsupportedDynamicRun"; end = targetEnd;
                    }
                    if (site.Kind == "DynamicFunction")
                    {
                        var p = start; while (p < end && tokens[p].Kind != "," && !Is(tokens[p], "IN")) { if (tokens[p].Kind == "(" && _closing.TryGetValue(p, out var close)) p = close + 1; else p++; }
                        targetEnd = p;
                        if (p < end && Is(tokens[p], "IN")) { receiverStart = ++p; while (p < end && tokens[p].Kind != ",") { if (tokens[p].Kind == "(" && _closing.TryGetValue(p, out var close)) p = close + 1; else p++; } receiverEnd = p; }
                        end = targetEnd;
                    }
                    if (start >= end) { _complete = false; _diagnostics.Add(new("DYNAMIC_TARGET_EMPTY", "Destino dinámico vacío; salida parcial.", Span(site.Start, site.End))); break; }
                    var target = Expression(start, end, scope, symbol: symbol); string? receiver = null;
                    if (receiverStart is { } rs && rs < site.End - 1 && rs < receiverEnd)
                    {
                        var range=Span(rs,Math.Min(receiverEnd,site.End-1));var binding=kind=="RunHandle"?receiverScopes?.Bindings.SingleOrDefault(b=>b.UseLocation.ByteOffset==range.ByteOffset&&b.UseLocation.ByteLength==range.ByteLength):null;
                        receiver=Expression(rs,Math.Min(receiverEnd,site.End-1),binding?.ScopeId??scope,receiverBinding:binding).Id;
                    }
                    var location = Span(site.Start, site.End); var context = !structure.Analysis.LocalBindingSafe || scope is null || snapshot.Profile.Unknowns().Count > 0 || kind == "UnsupportedDynamicRun" || receiverStart is not null && receiver is null;
                    _calls.Add(new(Wire.Id("dynamic-call", location.ByteOffset.ToString(CultureInfo.InvariantCulture)), kind, location, target.Id, receiver, context));
                }
            }
            catch (Budget) { _complete = false; _diagnostics.Add(new("DYNAMIC_BUDGET", "Presupuesto de llamadas/expresiones/indicios/profundidad agotado; salida parcial.")); }
        }
        public AblDynamicDraft Result(AblDraft lexical)
        {
            _complete &= lexical.Complete; _diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "SOURCE_LINK" or "SOURCE_IO" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM"));
            _diagnostics.Add(new("DYNAMIC_RUNTIME_UNKNOWN", "Nombres/receptores son expresiones y dependencias potenciales; sin evaluar, ejecutar o resolver AVM/contexto de handles."));
            return new(_complete, _total - _calls.Count, _expressions, _hints, _calls, _diagnostics, lexical.Limits, limits);
        }
    }
}
