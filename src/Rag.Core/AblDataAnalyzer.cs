using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

public sealed partial class AblDataAnalyzer
{
    public const string BufferCopyVersion = "abl-data-access/6";
    public const string FieldCopyVersion = "abl-data-access/7";
    public const string BufferAliasVersion = "abl-data-access/8";
    public const string ExplicitTempBufferVersion = "abl-data-access/9";
    public const string CopyAssignVersion = "abl-data-access/10";
    public const string TableReturnVersion = "abl-data-access/11";
    public const string TableIdentityVersion = "abl-data-access/12";
    public const string Version = TableIdentityVersion;
    public const string PreCopyVersion = "abl-data-access/5";
    public const string TargetOnlyVersion = "abl-data-access/4";
    public const string PriorVersion = "abl-data-access/3";
    public const string PreviousVersion = "abl-data-access/2";
    public const string LegacyVersion = "abl-data-access/1";
    internal const string ExtractKind = "abl.data.v12", MapKind = "abl.data-map.v12";
    internal const string TableReturnExtractKind = "abl.data.v11", TableReturnMapKind = "abl.data-map.v11";
    internal const string CopyAssignExtractKind = "abl.data.v10", CopyAssignMapKind = "abl.data-map.v10";
    internal const string ExplicitTempBufferExtractKind = "abl.data.v9", ExplicitTempBufferMapKind = "abl.data-map.v9";
    internal const string BufferAliasExtractKind = "abl.data.v8", BufferAliasMapKind = "abl.data-map.v8";
    internal const string FieldCopyExtractKind = "abl.data.v7", FieldCopyMapKind = "abl.data-map.v7";
    internal const string RecordCopyExtractKind = "abl.data.v6", RecordCopyMapKind = "abl.data-map.v6";
    internal const string PreCopyExtractKind = "abl.data.v5", PreCopyMapKind = "abl.data-map.v5";
    internal const string TargetOnlyExtractKind = "abl.data.v4", TargetOnlyMapKind = "abl.data-map.v4";
    internal const string PriorExtractKind = "abl.data.v3", PriorMapKind = "abl.data-map.v3";
    internal const string PreviousExtractKind = "abl.data.v2", PreviousMapKind = "abl.data-map.v2";
    internal const string LegacyExtractKind = "abl.data.v1", LegacyMapKind = "abl.data-map.v1";
    internal static bool Name(string name) => name.Length <= 512 && name.Split('.').Length is >= 1 and <= 3 && name.Split('.').All(AblDynamicAnalyzer.Simple);
    internal static readonly HashSet<string> Flags = new(["NO-LOCK", "SHARE-LOCK", "EXCLUSIVE-LOCK", "NO-WAIT", "NO-ERROR", "NO-PREFETCH", "TRANSACTION", "FIRST", "LAST", "NEXT", "PREV", "CURRENT", "EACH", "BREAK", "DESCENDING"], StringComparer.OrdinalIgnoreCase);
    public AblDataDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblStructureResult structure, AblLimits? textLimits = null,
        AblDataLimits? limits = null, CancellationToken cancellation = default)
    {
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Wire.Require(structure.SnapshotId == snapshot.Id && structure.ProfileId == snapshot.Profile.Fingerprint && structure.UnitPath == unit.Path
            && structure.SourceSha256 == unit.Sha256 && structure.Analysis.Complete, "Datos requieren estructura completa de la misma revisión.");
        Parser? parser = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation,
            (tokens, locate, complete) => { parser = new(tokens, locate, structure, limits, cancellation); parser.Run(complete); });
        return parser is null ? new(false, true, 0, [], [], lexical.Diagnostics, textLimits, limits) : parser.Result(lexical, snapshot.Profile);
    }
    private sealed class Budget : Exception { }
    private sealed partial class Parser(IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate, AblStructureResult structure,
        AblDataLimits limits, CancellationToken cancellation)
    {
        private readonly List<AblDataStatement> _statements = [];
        private readonly List<AblDataAccess> _accesses = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private readonly List<AblRoutine> _objectRoutines = structure.Analysis.Routines
            .Where(routine => routine.Kind is AblRoutineKind.Method or AblRoutineKind.Constructor && routine.Body is not null).ToList();
        private bool _complete, _unknown; private int _position;
        private static bool Is(T? t, string name) => t?.Kind == "word" && t.Value.Equals(name, StringComparison.OrdinalIgnoreCase);
        private static readonly HashSet<string> Keywords = new(["AND", "OR", "NOT", "TRUE", "FALSE", "YES", "NO", "EQ", "NE", "GT", "GE", "LT", "LE", "MODULO", "MATCHES", "BEGINS", "CONTAINS", "WHERE", "BY", "OF", "USE-INDEX", "USING", "FRAME", "BROWSE", "WHEN", "TO", "THEN", "ELSE", "ASCENDING"], StringComparer.OrdinalIgnoreCase);
        private EvidenceLocation Span(int start, int end) => locate(tokens[start].Start, tokens[end - 1].End);
        private string? Scope(long offset)
        {
            var routines = structure.Analysis.Routines.Where(r => r.Body is not null && r.Closed);
            var scope = routines.Where(r => r.Body is { } b && offset >= b.ByteOffset && offset < b.ByteOffset + b.ByteLength)
                .OrderBy(r => r.Body!.ByteLength).FirstOrDefault()?.Id;
            return scope ?? (structure.Analysis.LocalBindingSafe ? AblStructureAnalyzer.MainScope : null);
        }
        private static string Id(string kind, EvidenceLocation l) => Wire.Id(kind, l.ByteOffset.ToString(CultureInfo.InvariantCulture), l.ByteLength.ToString(CultureInfo.InvariantCulture));
        private void Access(AblDataStatement statement, string role, int start, int end, string? name = null)
        {
            cancellation.ThrowIfCancellationRequested(); if (_accesses.Count + _copyFieldCount >= limits.MaxAccesses) throw new Budget();
            var location = Span(start, end); _accesses.Add(new(Id("data-access:" + role, location), statement.Id, role, name, location));
        }
        private void Reads(AblDataStatement statement, int start, int end)
        {
            for (var i = start; i < end; i++)
            {
                var t = tokens[i];
                if (t.Kind != "word" || !Name(t.Value) || Keywords.Contains(t.Value) || Flags.Contains(t.Value)
                    || i + 1 < end && tokens[i + 1].Kind is "(" or ":" || i > start && tokens[i - 1].Kind == ":") continue;
                Access(statement, t.Value.Contains('.') ? "ReadField" : "ReadName", i, i + 1, t.Value);
            }
        }
        private void Statement(int start, int end)
        {
            TableInterfaceSyntax(start, end);
            while (end > start && tokens[end - 1].Kind is "." or ":") end--;
            if (start >= end) return;
            var op = start;
            if (Is(tokens[op], "ELSE")) op++;
            if (op < end && Is(tokens[op], "IF")) { var then = Enumerable.Range(op, end - op).LastOrDefault(i => Is(tokens[i], "THEN"), -1); if (then < 0) return; op = then + 1; }
            if (op >= end) return;
            if (Is(tokens[op], "BUFFER-COPY")) { BufferCopy(op, end); return; }
            var implicitAssignment = tokens[op].Kind == "word" && Name(tokens[op].Value) && op + 1 < end && tokens[op + 1].Kind == "=";
            var operation = implicitAssignment ? "Assign" : tokens[op].Value.ToUpperInvariant() switch
            { "FIND" => "Find", "FOR" when op + 1 < end && (Is(tokens[op + 1], "EACH") || Is(tokens[op + 1], "FIRST") || Is(tokens[op + 1], "LAST")) => "For",
                "ASSIGN" => "Assign", "CREATE" => "Create", "DELETE" => "Delete", "OPEN" when op + 1 < end && Is(tokens[op + 1], "QUERY") => "OpaqueData",
                "GET" or "UPDATE" or "BUFFER-COPY" or "BUFFER-COMPARE" => "OpaqueData", _ => null };
            if (operation is null) return;
            if (_statements.Count >= limits.MaxStatements) throw new Budget();
            var begin = implicitAssignment ? op : op + 1; var target = begin;
            while (target < end && Flags.Contains(tokens[target].Value)) target++;
            var flags = tokens.Skip(op).Take(end - op).Where(t => t.Kind == "word" && Flags.Contains(t.Value)).Select(t => t.Value.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal).ToList();
            var bad = operation == "OpaqueData" || tokens.Skip(op).Take(end - op).Any(t => t.Kind is "{" or "}" or "[" or "]" or ":" || Is(t, "WHEN") || Is(t, "FRAME") || Is(t, "BROWSE") || Is(t, "OF") || Is(t, "USING"));
            var where = Enumerable.Range(begin, end - begin).FirstOrDefault(i => Is(tokens[i], "WHERE"), -1);
            var by = Enumerable.Range(begin, end - begin).FirstOrDefault(i => Is(tokens[i], "BY"), -1);
            EvidenceLocation? Clause(int index, int until)
            {
                if (index < 0 || index + 1 >= until) return null; var finish = index + 1;
                while (finish < until && !(tokens[finish].Kind == "word" && Flags.Contains(tokens[finish].Value)) && !Is(tokens[finish], "USE-INDEX")) finish++;
                return finish > index + 1 ? Span(index + 1, finish) : null;
            }
            var predicate = Clause(where, by > where && where >= 0 ? by : end); var ordering = Clause(by, end);
            var allEquals = Enumerable.Range(begin, end - begin).Where(i => tokens[i].Kind == "=").ToList();
            var equals = allEquals;
            var malformedEquality = false;
            if (operation == "Assign")
            {
            equals = new List<int>();
            var equalityDepth = 0;
            for (var i = begin; i < end; i++)
            {
                if (tokens[i].Kind == "(") equalityDepth++;
                else if (tokens[i].Kind == ")") equalityDepth--;
                else if (tokens[i].Kind == "=")
                {
                    if (equalityDepth == 0) equals.Add(i);
                    // Nested equality is expression syntax, not another assignment target.
                    // Reject an obviously missing operand; do not evaluate or infer its value.
                    else if (i == begin || i + 1 >= end
                        || tokens[i - 1].Kind is "(" or "=" or ","
                        || tokens[i + 1].Kind is ")" or "=" or ",") malformedEquality = true;
                }
                if (equalityDepth < 0) malformedEquality = true;
            }
            if (equalityDepth != 0) malformedEquality = true;
            bad |= malformedEquality;
            }
            if (operation == "Assign" && (equals.Count != 1 || equals[0] != begin + 1 || !Name(tokens[begin].Value) || tokens[begin].Kind != "word" || begin + 2 >= end)) bad = true;
            if (operation is "Create" or "Delete" && target < end && new[] { "BUFFER", "QUERY", "OBJECT", "WIDGET", "FILE", "ALIAS", "SOCKET", "SERVER", "PROCEDURE" }.Any(k => Is(tokens[target], k))) bad = true;
            if (operation is "Find" or "For" && tokens.Skip(begin).Take(end - begin).Any(t => t.Kind == ",")) bad = true;
            // Preserve a syntactically explicit target without interpreting a dynamic RHS/predicate.
            // Never derive expression dependencies, effective writes, filters or runtime record selection.
            var targetOnly = bad && !malformedEquality && tokens.Skip(op).Take(end - op).Any(t => t.Kind == ":")
                && !tokens.Skip(op).Take(end - op).Any(t => t.Kind is "{" or "}" or "[" or "]" or "," || Is(t, "WHEN") || Is(t, "FRAME") || Is(t, "BROWSE") || Is(t, "OF") || Is(t, "USING"))
                && (operation == "Assign" && allEquals.Count == 1 && allEquals[0] == begin + 1 && tokens[begin].Kind == "word" && Name(tokens[begin].Value) && begin + 2 < end
                    || operation == "Find" && target < end && tokens[target].Kind == "word" && Name(tokens[target].Value)
                    && where > target && tokens.Skip(target + 1).Take(where - target - 1).All(t => t.Kind == "word" && Flags.Contains(t.Value)));
            if (targetOnly) operation += "Target";
            var location = Span(op, end); var s = new AblDataStatement(Id("data-statement:" + operation, location), operation, Scope(location.ByteOffset), location, predicate, ordering, flags, bad); _statements.Add(s);
            if (targetOnly)
            {
                var at = operation == "AssignTarget" ? begin : target;
                Access(s, operation == "FindTarget" ? "ReadRecord" : tokens[at].Value.Contains('.') ? "WriteField" : "WriteName", at, at + 1, tokens[at].Value);
                _diagnostics.Add(new("DATA_EXPRESSION_UNKNOWN", "Destino nominal extraído; RHS/predicado dinámico opaco, sin dependencias de valor ni efectos ejecutados.", location));
                return;
            }
            if (bad)
            {
                Access(s, "Unknown", op, end); _diagnostics.Add(new("DATA_FORM_UNKNOWN", "Forma compuesta/dinámica o fuera del subconjunto; no se atribuyen lecturas/escrituras de BD.", location)); return;
            }
            if (operation == "Assign")
            {
                Access(s, tokens[begin].Value.Contains('.') ? "WriteField" : "WriteName", begin, begin + 1, tokens[begin].Value);
                Reads(s, begin + 2, end); return;
            }
            if (target >= end || tokens[target].Kind != "word" || !Name(tokens[target].Value))
            { Access(s, "Unknown", op, end); _diagnostics.Add(new("DATA_TARGET_UNKNOWN", "Registro nominal no reconocible; se conserva la ocurrencia.", location)); return; }
            Access(s, operation == "Create" ? "CreateRecord" : operation == "Delete" ? "DeleteRecord" : "ReadRecord", target, target + 1, tokens[target].Value);
            if (where >= 0) Reads(s, where + 1, by > where ? by : end);
            if (by >= 0) Reads(s, by + 1, end);
        }
        public void Run(bool complete)
        {
            _complete = complete; var start = 0; var parens = 0; var braces = 0; var brackets = 0;
            var objectHeaderEnds = _objectRoutines.Select(r => r.Header.ByteOffset + r.Header.ByteLength).ToHashSet();
            try
            {
                for (_position = 0; _position < tokens.Count; _position++)
                {
                    cancellation.ThrowIfCancellationRequested(); var t = tokens[_position];
                    if (t.Kind == "directive") { _unknown = true; start = _position + 1; continue; }
                    if (t.Kind is "{" or "}") { braces += t.Kind == "{" ? 1 : -1; _unknown = true; if (braces == 0) start = _position + 1; continue; }
                    if (braces != 0) continue;
                    parens += t.Kind == "(" ? 1 : t.Kind == ")" ? -1 : 0; brackets += t.Kind == "[" ? 1 : t.Kind == "]" ? -1 : 0;
                    if (parens < 0 || brackets < 0) { _complete = false; _diagnostics.Add(new("DATA_DELIMITER", "Delimitadores incompletos; no se adivinan sentencias.")); return; }
                    var delimiter = t.Kind == ":" && parens == 0 && brackets == 0 && objectHeaderEnds.Count > 0
                        ? Span(_position, _position + 1) : null;
                    var header = t.Kind == ":" && parens == 0 && brackets == 0
                        && (delimiter is not null && objectHeaderEnds.Contains(delimiter.ByteOffset + delimiter.ByteLength)
                            || tokens.Skip(start).Take(_position - start).Any(x => Is(x, "FOR") || Is(x, "DO") || Is(x, "REPEAT") || Is(x, "PROCEDURE") || Is(x, "FUNCTION") || Is(x, "CATCH") || Is(x, "FINALLY")));
                    if (parens == 0 && brackets == 0 && (t.Kind == "." || t.Kind == ":" && header)) { Statement(start, _position + 1); start = _position + 1; }
                }
                if (parens != 0 || braces != 0 || brackets != 0 || start < tokens.Count) { _complete = false; _diagnostics.Add(new("DATA_UNCLOSED", "Fragmento sin cierre: extracción parcial.")); }
            }
            catch (Budget) { _complete = false; _diagnostics.Add(new("DATA_BUDGET", "Presupuesto de sentencias/accesos agotado; extracción parcial.")); }
        }
        public AblDataDraft Result(AblDraft lexical, AnalysisProfile profile)
        {
            _complete &= lexical.Complete; _diagnostics.AddRange(lexical.Diagnostics.Where(d => d.Code is "CANCELLED" or "SOURCE_CHANGED" or "SOURCE_LINK" or "SOURCE_IO" or "BYTE_BUDGET" or "TOKEN_BUDGET" or "ENCODING" or "ENCODING_INVALID" or "ENCODING_BOM"));
            _diagnostics.Add(new("DATA_EFFECTS_UNKNOWN", "Accesos textuales/dependencias potenciales; sin valores, filtros evaluados, bloqueos/efectos ejecutados o BD vigente."));
            return new(_complete, _unknown || !structure.Analysis.LocalBindingSafe || profile.Unknowns().Count > 0, Math.Max(0, tokens.Count - _position), _statements, _accesses, _diagnostics, lexical.Limits, limits)
                { TableInterface = InterfaceResult() };
        }
    }
}


