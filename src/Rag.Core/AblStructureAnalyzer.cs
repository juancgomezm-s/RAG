using System.Globalization;
using T = Rag.Core.AblAnalyzer.Token;

namespace Rag.Core;

/// <summary>Estructura local del subconjunto documentado; no analiza esquema ni ejecuta ABL.</summary>
public sealed partial class AblStructureAnalyzer
{
    public const string FieldLikeVersion = "abl-local-structure/9";
    public const string LikeFieldsVersion = "abl-local-structure/10";
    public const string Version = "abl-local-structure/11";
    internal const string LikeFieldsExtractKind = "abl.structure.v10";
    internal const string LikeFieldsMapKind = "abl.structure-map.v10";
    internal const string FieldLikeExtractKind = "abl.structure.v9";
    internal const string FieldLikeMapKind = "abl.structure-map.v9";
    public const string PreviousV8Version = "abl-local-structure/8";
    internal const string PreviousV8ExtractKind = "abl.structure.v8";
    internal const string PreviousV8MapKind = "abl.structure-map.v8";
    public const string PreviousV7Version = "abl-local-structure/7";
    internal const string PreviousV7ExtractKind = "abl.structure.v7";
    internal const string PreviousV7MapKind = "abl.structure-map.v7";
    public const string PreviousV6Version = "abl-local-structure/6";
    internal const string PreviousV6ExtractKind = "abl.structure.v6";
    internal const string PreviousV6MapKind = "abl.structure-map.v6";
    public const string PreviousV5Version = "abl-local-structure/5";
    internal const string PreviousV5ExtractKind = "abl.structure.v5";
    internal const string PreviousV5MapKind = "abl.structure-map.v5";
    public const string PreviousV4Version = "abl-local-structure/4";
    internal const string PreviousV4ExtractKind = "abl.structure.v4";
    internal const string PreviousV4MapKind = "abl.structure-map.v4";
    public const string PreviousV3Version = "abl-local-structure/3";
    internal const string PreviousV3ExtractKind = "abl.structure.v3";
    internal const string PreviousV3MapKind = "abl.structure-map.v3";
    public const string PreviousVersion = "abl-local-structure/2";
    public const string LegacyVersion = "abl-local-structure/1";
    internal const string ExtractKind = "abl.structure.v11";
    internal const string MapKind = "abl.structure-map.v11";
    internal const string PreviousExtractKind = "abl.structure.v2";
    internal const string PreviousMapKind = "abl.structure-map.v2";
    internal const string LegacyExtractKind = "abl.structure.v1";
    internal const string LegacyMapKind = "abl.structure-map.v1";
    public const string MainScope = "main";

    internal static string? ClassHeaderError(T[] header, out string? inherited) => Parser.ClassHeaderError(header, out inherited);

    internal static string? ObjectRoutineHeaderError(T[] header, string className, out string name, out string? type,
        out T[] parameters) => Parser.ObjectRoutineHeaderError(header, className, out name, out type, out parameters);

    public AblStructureDraft Analyze(Snapshot snapshot, InventoryEntry unit, AblLimits? textLimits = null,
        AblStructureLimits? limits = null, CancellationToken cancellation = default, string? adapterVersion = null)
    {
        adapterVersion ??= Version;
        Wire.Require(adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version or PreviousV6Version or PreviousV5Version or PreviousV4Version or PreviousV3Version, "Versión estructural de análisis no soportada.");
        textLimits ??= new(); limits ??= new(); textLimits.Validate(); limits.Validate();
        Parser? parser = null;
        var lexical = new AblAnalyzer().AnalyzeWithTokens(snapshot, unit, textLimits, cancellation, (tokens, locate, complete) =>
        {
            parser = new(tokens, locate, complete, limits, cancellation, adapterVersion != PreviousV3Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version or PreviousV6Version or PreviousV5Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version or PreviousV6Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion, adapterVersion is Version or LikeFieldsVersion, adapterVersion == Version);
            parser.Parse();
        });
        parser ??= new([], (_, _) => throw new InvalidOperationException("Sin tokens decodificados."), false, limits, cancellation, adapterVersion != PreviousV3Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version or PreviousV6Version or PreviousV5Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version or PreviousV6Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version or PreviousV7Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion or PreviousV8Version, adapterVersion is Version or LikeFieldsVersion or FieldLikeVersion, adapterVersion is Version or LikeFieldsVersion, adapterVersion == Version);
        return parser.Finish(lexical, snapshot.Profile);
    }

    // Additive in-memory entry point: all offsets are virtual, never source evidence.
    internal AblStructureDraft AnalyzeProjected(ReadOnlyMemory<byte> bytes,AnalysisProfile profile,AblLimits textLimits,
        AblStructureLimits limits,CancellationToken cancellation,bool typedData=false,bool extendedData=false)
    {
        textLimits.Validate();limits.Validate();Parser? parser=null;
        var lexical=new AblAnalyzer().AnalyzeProjectedWithTokens(bytes,profile.EncodingName,textLimits,cancellation,(tokens,locate,complete)=>
        {parser=new(tokens,locate,complete,limits,cancellation,true,true,typedData,extendedData);parser.Parse();});
        cancellation.ThrowIfCancellationRequested();
        parser??=new([],(_,_)=>throw new InvalidOperationException("No virtual tokens."),false,limits,cancellation,true,true,typedData,extendedData);
        return parser.Finish(lexical,profile);
    }

    private sealed class BudgetExceeded : Exception { }
    private sealed record Frame(string Kind, int? RoutineIndex = null, bool Unknown = false, string? DeclaredName = null,
        EvidenceLocation? CloseHeader = null);
    private sealed record ScopeSpan(EvidenceLocation Location, string? Scope);
    private sealed record ExpressionCall(string Name, string? Scope, EvidenceLocation Location);
    private sealed partial class Parser(IReadOnlyList<T> tokens, Func<int, int, EvidenceLocation> locate, bool lexed,
        AblStructureLimits limits, CancellationToken cancellation, bool classifySyntax, bool classMembers, bool typedData, bool extendedData, bool explicitTempBuffers = false, bool fieldLike = false, bool likeFields = false, bool closeScopes = false)
    {
        private readonly List<AblRoutine> _routines = [];
        private readonly List<AblDeclaration> _declarations = [];
        private readonly List<AblLocalCall> _calls = [];
        private readonly List<AblDataReference> _data = [];
        private readonly List<AblDiagnostic> _diagnostics = [];
        private readonly List<Frame> _stack = [];
        private readonly List<ScopeSpan> _scopes = [];
        private readonly List<ExpressionCall> _expressions = [];
        private readonly HashSet<int> _tokenStarts = tokens.Select(x => x.Start).ToHashSet();
        private bool _complete = lexed;
        private bool _safe = true;
        private bool _scopeUncertain;
        private EvidenceLocation? _pendingLabel;
        private int _items;
        private static readonly HashSet<string> PrimitiveTypes = new(StringComparer.OrdinalIgnoreCase)
        { "CHARACTER", "INTEGER", "INT64", "DECIMAL", "LOGICAL", "DATE", "DATETIME", "DATETIME-TZ", "HANDLE", "MEMPTR", "RAW", "RECID", "ROWID", "LONGCHAR" };
        private static readonly HashSet<string> NonFunction = new(StringComparer.OrdinalIgnoreCase)
        { "IF", "THEN", "ELSE", "WHILE", "WHERE", "FOR", "EACH", "RUN", "VALUE", "RETURN", "DO", "DISPLAY", "MESSAGE", "ASSIGN" };
        private static readonly HashSet<string> WordOperators = new(StringComparer.OrdinalIgnoreCase)
        { "AND", "OR", "NOT", "MODULO", "EQ", "NE", "GT", "GE", "LT", "LE", "BEGINS", "MATCHES", "CONTAINS" };
        // EXTENT(a)=... is a statement only in an explicit statement/ASSIGN position.
        // EXTENT(a) on the RHS, in a comparison or inside another call remains a function candidate.
        private static bool ExtentTarget(T[] s,int i,int operation)
        {
            if(!Is(s[i],"EXTENT") || !(i==operation || i==operation+1&&Is(s[operation],"ASSIGN"))) return false;
            var depth=0;
            for(var j=i+1;j<s.Length;j++)
            {
                if(s[j].Kind=="(")depth++;
                else if(s[j].Kind==")"&&--depth==0) return j+1<s.Length&&s[j+1].Value=="=";
                else if(s[j].Kind is "{" or "}" or "directive")return false;
            }
            return false;
        }
        private static bool Is(T? token, string value) => token?.Kind == "word" && token.Value.Equals(value, StringComparison.OrdinalIgnoreCase);
        private static bool Name(string value) => value.Length is > 0 and <= 1024 && (char.IsLetter(value[0]) || value[0] == '_')
            && value.All(c => char.IsLetterOrDigit(c) || c is '_' or '-');
        private static bool Qualified(T? token) => token?.Kind == "word" && token.Value.Length <= 3074
            && token.Value.Split('.').Length <= 3 && token.Value.Split('.').All(Name);
        private static bool ObjectName(T? token) => token?.Kind == "word" && token.Value.Length <= 3074
            && token.Value.Split('.').Length <= 32 && token.Value.Split('.').All(Name);
        private string? Scope => _scopeUncertain || _stack.Any(x => x.Unknown) ? null
            : _stack.LastOrDefault(x => x.RoutineIndex is not null)?.RoutineIndex is { } r ? _routines[r].Id : MainScope;
        private EvidenceLocation Span(IReadOnlyList<T> statement) => locate(statement[0].Start, statement[^1].End);
        private static string Id(string kind, string name, EvidenceLocation location)
            => Wire.Id(kind, name, location.ByteOffset.ToString(CultureInfo.InvariantCulture));
        private void Tick()
        {
            cancellation.ThrowIfCancellationRequested();
            if (_items++ >= limits.MaxItems) throw new BudgetExceeded();
        }
        private void Gap(string code, string message, EvidenceLocation? location = null, bool unsafeBinding = false)
        {
            if (_diagnostics.Count < limits.MaxItems) _diagnostics.Add(new(code, message, location));
            else { _complete = false; _safe = false; }
            if (unsafeBinding) _safe = false;
        }
        private void Push(Frame frame)
        {
            if (_stack.Count >= limits.MaxDepth) throw new BudgetExceeded();
            _stack.Add(frame);
        }
        private string? ScopeAt(long offset)
        {
            var low = 0; var high = _scopes.Count - 1; var found = -1;
            while (low <= high)
            {
                var mid = low + (high - low) / 2;
                if (_scopes[mid].Location.ByteOffset <= offset) { found = mid; low = mid + 1; } else high = mid - 1;
            }
            return found >= 0 && offset < _scopes[found].Location.ByteOffset + _scopes[found].Location.ByteLength ? _scopes[found].Scope : null;
        }
        private static bool Header(IReadOnlyList<T> statement)
            => statement.Count > 0 && (new[] { "PROCEDURE", "FUNCTION", "DO", "FOR", "REPEAT", "CASE", "CLASS", "METHOD", "CONSTRUCTOR", "DESTRUCTOR", "CATCH", "FINALLY" }
                .Any(x => Is(statement[0], x)) || statement.Any(x => Is(x, "DO")) || ElseForHeader(statement));

        private static bool ElseForHeader(IReadOnlyList<T> statement)
            => statement.Count > 3 && Is(statement[0], "ELSE") && Is(statement[1], "FOR")
                && new[] { "EACH", "FIRST", "LAST" }.Any(word => Is(statement[2], word));

        private static bool IsStrictCatchHeader(IReadOnlyList<T> statement)
            => statement.Count == 5 && Is(statement[0], "CATCH")
                && statement[1].Kind == "word" && Name(statement[1].Value)
                && Is(statement[2], "AS") && ObjectName(statement[3]) && statement[4].Kind == ":";

        public void Parse()
        {
            var statement = new List<T>(); var parentheses = 0; var braces = 0; var brackets = 0;
            try
            {
                foreach (var token in tokens)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (token.Kind == "directive")
                    { Gap("STRUCT_PREPROCESSOR", "Directiva opaca: no se fija actividad ni definición local efectiva.", locate(token.Start, token.End), true); continue; }
                    if (token.Kind is "{" or "}")
                    {
                        braces += token.Kind == "{" ? 1 : -1;
                        if (token.Kind == "{") Gap("STRUCT_INCLUDE", "Include/macro sin expandir: puede alterar ámbito y declaraciones locales.", locate(token.Start, token.End), true);
                        if (braces < 0)
                        { Gap("STRUCT_DELIMITER", "Cierre de include/macro sin apertura.", locate(token.Start, token.End), true); _complete = false; braces = 0; }
                        continue;
                    }
                    if (braces != 0) continue;
                    statement.Add(token);
                    parentheses += token.Kind == "(" ? 1 : token.Kind == ")" ? -1 : 0;
                    brackets += token.Kind == "[" ? 1 : token.Kind == "]" ? -1 : 0;
                    if (parentheses < 0 || brackets < 0)
                    { Gap("STRUCT_DELIMITER", "Delimitador sin apertura.", Span(statement), true); _complete = false; parentheses = brackets = 0; }
                    var adjacentAttribute = token.Kind == ":" && _tokenStarts.Contains(token.End);
                    var routineHeader = Is(statement[0], "PROCEDURE") || Is(statement[0], "FUNCTION")
                        || Is(statement[0], "METHOD") || Is(statement[0], "CONSTRUCTOR") || Is(statement[0], "DESTRUCTOR");
                    var labelHeader = statement.Count == 2 && statement[0].Kind == "word" && Name(statement[0].Value);
                    if (parentheses == 0 && brackets == 0 && (token.Kind == "." || token.Kind == ":"
                        && (Header(statement) || labelHeader) && (routineHeader || !adjacentAttribute)))
                    { Process(statement); statement.Clear(); }
                }
                if (statement.Count > 0)
                { Gap("STRUCT_TRUNCATED", "Sentencia/cabecera sin terminador del subconjunto.", Span(statement), true); _complete = false; }
                if (_stack.Count > 0)
                { Gap("STRUCT_UNCLOSED_SCOPE", "Ámbitos sin cierre explícito suficiente.", unsafeBinding: true); _complete = false; }
                if (braces != 0)
                { Gap("STRUCT_INCLUDE_UNCLOSED", "Include/macro sin cierre; el ámbito posterior permanece desconocido.", unsafeBinding: true); _complete = false; }
                if (_pendingLabel is not null)
                { Gap("STRUCT_LABEL_WITHOUT_BLOCK", "Etiqueta sin un bloque posterior confirmado.", _pendingLabel, true); _complete = false; }
            }
            catch (BudgetExceeded) { _complete = false; Gap("STRUCT_BUDGET", "Presupuesto de entidades/profundidad agotado; estructura parcial.", unsafeBinding: true); }
        }

        private void Process(List<T> statement)
        {
            var s = statement.ToArray(); var location = Span(s); var scope = Scope;
            _scopes.Add(new(location, scope));
            if (_pendingLabel is not null)
            {
                if (s[^1].Kind != ":" || !(Is(s[0], "DO") || Is(s[0], "REPEAT") || Is(s[0], "FOR") || Is(s[0], "CASE")))
                { Gap("STRUCT_LABEL_BLOCK", "La etiqueta no precede un bloque reconocido; no se deduce su destino.", _pendingLabel, true); _complete = false; }
                _pendingLabel = null;
            }
            if (s.Length == 2 && s[0].Kind == "word" && Name(s[0].Value) && s[^1].Kind == ":" && !Header(s))
            { _pendingLabel = location; Gap("STRUCT_LABEL", "Etiqueta textual; no se resuelven LEAVE/RETRY ni sus efectos.", location, true); return; }
            if (Is(s[0], "CLASS")) { ObjectClass(s, location); return; }
            if (Is(s[0], "METHOD") || Is(s[0], "CONSTRUCTOR")) { ObjectRoutine(s, location); return; }
            if (Is(s[0], "DESTRUCTOR"))
            { ObjectScopeGap("DESTRUCTOR", "Destructor fuera de la gramática implementada.", s, location); return; }
            if (Is(s[0], "PROCEDURE") || Is(s[0], "FUNCTION")) { Routine(s, location); return; }
            if (Is(s[0], "END")) { End(s, location); return; }
            if (Is(s[0], "DEFINE")) { Declaration(s, scope, location); return; }
            // Delimit only this exact local event header. Unknown scope prevents
            // its body from becoming an ordinary main/routine effect or binding.
            if (closeScopes && s.Length == 6 && Is(s[0], "ON") && Is(s[1], "CLOSE")
                && Is(s[2], "OF") && Is(s[3], "THIS-PROCEDURE") && Is(s[4], "DO") && s[5].Kind == ":")
            {
                Gap("STRUCT_CLOSE_SCOPE", "Evento CLOSE local delimitado; activacion, orden y efectos desconocidos.", location, true);
                Push(new("CLOSE-EVENT", Unknown: true, CloseHeader: location));
                return;
            }
            if (s[^1].Kind == ":" && Is(s[0], "CATCH"))
            {
                if (!IsStrictCatchHeader(s))
                {
                    Gap("STRUCT_CATCH_UNSUPPORTED", "Cabecera CATCH fuera de la forma estricta identificador AS clase calificada; no se deduce su ámbito.", location, true);
                    _complete = false;
                    Push(new("CATCH", Unknown: true));
                    return;
                }
                Gap("STRUCT_CATCH_SCOPE", "CATCH delimitado por cabecera y cierre; variable, tipo, despacho y efectos no se resuelven.", location);
                // El identificador CATCH oculta nombres externos, pero este modelo no representa su símbolo local.
                // Delimitar el bloque deja sus referencias contextuales, no ligadas al ámbito exterior.
                Push(new("CATCH", Unknown: true));
                return;
            }
            if (s[0].Kind == "word" && s[0].Value.StartsWith('@'))
            { Gap("STRUCT_ANNOTATION", "Anotación declarativa opaca; no acredita publicación, despacho o contrato de servicio.", location, true); return; }
            if (Is(s[0], "USING"))
            { Gap("STRUCT_USING", "USING declarado; no se resuelven imports, clases externas ni PROPATH efectivo.", location, true); return; }
            if (Is(s[0], "DEF") || Is(s[0], "VAR")) Gap("STRUCT_ABBREVIATION", "Declaración abreviada fuera del subconjunto.", location, true);
            if (s[^1].Kind == ":")
            {
                var finallyBlock = s.Length == 2 && Is(s[0], "FINALLY");
                var known = Is(s[0], "DO") || Is(s[0], "REPEAT") || Is(s[0], "CASE") || finallyBlock
                    || Is(s[0], "FOR") && new[] { "EACH", "FIRST", "LAST" }.Any(word => Is(s.ElementAtOrDefault(1), word))
                    || ElseForHeader(s)
                    || Is(s[0], "IF") && s.Any(x => Is(x, "THEN")) && s.Any(x => Is(x, "DO")) || Is(s[0], "ELSE") && Is(s.ElementAtOrDefault(1), "DO")
                    // ELSE IF ... THEN DO: opens the same textual block as IF ... THEN DO:; it was left as an unknown scope.
                    || Is(s[0], "ELSE") && Is(s.ElementAtOrDefault(1), "IF") && s.Any(x => Is(x, "THEN")) && s.Any(x => Is(x, "DO"));
                if (!known) Gap("STRUCT_UNSUPPORTED_SCOPE", "Cabecera de ámbito fuera del subconjunto; no se inventa su ámbito.", location, true);
                if (!known) _complete = false;
                if (finallyBlock) Gap("STRUCT_FINALLY", "Bloque FINALLY reconocido solo para delimitar ámbito; no acredita orden o efectos de limpieza.", location, true);
                Push(new(Is(s[0], "CASE") ? "CASE" : finallyBlock ? "FINALLY" : "BLOCK", Unknown: !known));
            }
            var op = 0;
            if (Is(s[0], "IF"))
            {
                var then = Array.FindLastIndex(s, x => Is(x, "THEN"));
                if (then >= 0)
                {
                    var inlineElse = Array.FindIndex(s, then + 1, x => Is(x, "ELSE"));
                    if (inlineElse >= 0 && Is(s.ElementAtOrDefault(inlineElse + 1), "ASSIGN"))
                    {
                        Gap("STRUCT_INLINE_IF_ELSE_UNSPLIT", "IF/THEN/ELSE con ASSIGN en una sola sentencia: no se atribuyen ramas sin separador sintáctico soportado.", location, true);
                        _complete = false;
                        op = s.Length;
                    }
                    else op = then + 1;
                }
            }
            else if (Is(s[0], "ELSE"))
            {
                if (Is(s.ElementAtOrDefault(1), "IF"))
                {
                    var then = Array.FindLastIndex(s, x => Is(x, "THEN"));
                    if (then >= 0) op = then + 1;
                }
                else if (Is(s.ElementAtOrDefault(1), "ASSIGN"))
                {
                    op = 1;
                }
                if (op < s.Length && Is(s[op], "ASSIGN"))
                {
                    Gap("STRUCT_ELSE_GUARD_UNMODELED", "ASSIGN inline tras ELSE se registra como acceso de datos; este análisis estructural no modela su guarda condicional.", location);
                }
            }
            if (op < s.Length) Data(s, op, scope, location);
            for (var i = 0; i + 1 < s.Length; i++)
                if (s[i].Kind == "word" && Name(s[i].Value) && s[i + 1].Kind == "(" && (i == 0 || s[i - 1].Kind != ":") && !NonFunction.Contains(s[i].Value)
                    && (!classifySyntax || !WordOperators.Contains(s[i].Value) && !ExtentTarget(s,i,op)))
                {
                    Tick(); _expressions.Add(new(s[i].Value, scope, locate(s[i].Start, s[i + 1].End)));
                }
        }

        private void ObjectScopeGap(string kind, string message, T[] s, EvidenceLocation location)
        {
            Gap("STRUCT_OBJECT_HEADER", message, location, true); _complete = false;
            if (s[^1].Kind == ":") Push(new(kind, Unknown: true));
        }

        private void ObjectClass(T[] s, EvidenceLocation location)
        {
            if (_stack.Count != 0 || _scopeUncertain)
            { ObjectScopeGap("CLASS", "Cabecera CLASS inválida, anidada o bajo ámbito incierto; no se establece una clase efectiva.", s, location); return; }
            if (ClassHeaderError(s, out var inherited) is { } error)
            { ObjectScopeGap("CLASS", error, s, location); return; }
            Gap("STRUCT_CLASS_DECLARED", "Clase declarada: " + s[1].Value + (inherited is null ? "; sin herencia declarada en esta cabecera."
                : "; herencia declarada: " + inherited + ", sin resolver implementación o despacho."), location, true);
            Push(new("CLASS", DeclaredName: s[1].Value));
        }

        internal static string? ClassHeaderError(T[] s, out string? inherited)
        {
            inherited = null;
            if (s[^1].Kind != ":" || !ObjectName(s.ElementAtOrDefault(1)))
                return "Cabecera CLASS inválida, anidada o bajo ámbito incierto; no se establece una clase efectiva.";
            var p = 2;
            if (p < s.Length - 1 && Is(s[p], "INHERITS"))
            {
                if (!ObjectName(s.ElementAtOrDefault(p + 1)))
                    return "INHERITS requiere un nombre nominal explícito; no se infiere la clase base.";
                inherited = s[p + 1].Value; p += 2;
            }
            if (p < s.Length - 1 && Is(s[p], "USE-WIDGET-POOL")) p++;
            return p == s.Length - 1 ? null : "Opciones CLASS fuera del subconjunto nominal soportado.";
        }

        private void ObjectRoutine(T[] s, EvidenceLocation location)
        {
            var constructor = Is(s[0], "CONSTRUCTOR"); var kind = constructor ? "CONSTRUCTOR" : "METHOD";
            if (_stack.Count != 1 || _stack[0].Kind != "CLASS" || _stack[0].Unknown || _scopeUncertain || s[^1].Kind != ":")
            { ObjectScopeGap(kind, "Método/constructor fuera de una clase inequívoca o anidado en otro ámbito; no se atribuye a otro método.", s, location); return; }
            if (ObjectRoutineHeaderError(s, _stack[0].DeclaredName!, out var name, out var type, out var parameters) is { } error)
            { ObjectScopeGap(kind, error, s, location); return; }
            Tick(); var id = Id("routine", name, location); var index = _routines.Count;
            _routines.Add(new(id, name, constructor ? AblRoutineKind.Constructor : AblRoutineKind.Method,
                type, location, null, false, true));
            Gap("STRUCT_OBJECT_DISPATCH", "Cabecera " + kind + " y ámbito reconocidos; modificadores, herencia, overrides y hooks no prueban ejecución o despacho.", location, true);
            if (type is not null && !PrimitiveTypes.Contains(type) && !type.Equals("VOID", StringComparison.OrdinalIgnoreCase))
                Gap("STRUCT_OBJECT_RETURN", "Retorno nominal de clase sin resolución de tipo o compatibilidad.", location, true);
            CaptureObjectParameters(parameters, id);
            Push(new(kind, index));
        }

        internal static string? ObjectRoutineHeaderError(T[] s, string className, out string name, out string? type, out T[] parameters)
        {
            name = "";
            type = null;
            parameters = [];
            if (s[^1].Kind != ":") return "Método/constructor sin apertura delimitable.";
            var constructor = Is(s[0], "CONSTRUCTOR");
            var p = 1; var modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var allowed = constructor ? new[] { "PUBLIC", "PROTECTED", "PRIVATE" }
                : new[] { "PUBLIC", "PROTECTED", "PRIVATE", "STATIC", "OVERRIDE", "FINAL" };
            while (p < s.Length && allowed.Any(word => Is(s[p], word)))
            {
                if (!modifiers.Add(s[p++].Value))
                    return "Modificador repetido en cabecera OO; no se elige uno.";
            }
            if (modifiers.Count(word => word.Equals("PUBLIC", StringComparison.OrdinalIgnoreCase)
                || word.Equals("PROTECTED", StringComparison.OrdinalIgnoreCase) || word.Equals("PRIVATE", StringComparison.OrdinalIgnoreCase)) > 1
                || modifiers.Contains("STATIC") && modifiers.Contains("OVERRIDE"))
                return "Combinación de modificadores fuera del subconjunto OO soportado.";
            if (!constructor)
            {
                if (p >= s.Length || !ObjectName(s[p]))
                    return "Tipo de retorno de METHOD ausente o no nominal.";
                type = s[p++].Value;
            }
            var nameToken = s.ElementAtOrDefault(p++);
            if (nameToken is not { Kind: "word" } || !Name(nameToken.Value) || p >= s.Length || s[p].Kind != "("
                || s.Length < p + 3 || s[^2].Kind != ")"
                || constructor && !nameToken.Value.Equals(className.Split('.')[^1], StringComparison.OrdinalIgnoreCase))
                return "Nombre o lista de parámetros OO inválidos; el constructor debe coincidir con la clase declarada.";
            name = nameToken.Value;
            parameters = s[(p + 1)..^2];
            return ObjectParametersShape(parameters) ? null
                : "Parámetros OO no delimitables o fuera de la gramática declarativa; no se inventa su firma.";
        }

        private static List<T[]> ObjectParameterGroups(T[] parameters)
        {
            if (parameters.Length == 0) return [];
            var groups = new List<T[]>(); var start = 0;
            for (var i = 0; i <= parameters.Length; i++)
                if (i == parameters.Length || parameters[i].Kind == ",") { groups.Add(parameters[start..i]); start = i + 1; }
            return groups;
        }

        private static bool ComplexObjectParameter(T[] parameter, int start)
        {
            var left = parameter.Length - start;
            if (left == 2 && new[] { "DATASET", "DATASET-HANDLE", "TABLE", "TABLE-HANDLE" }.Any(word => Is(parameter[start], word)))
                return parameter[start + 1].Kind == "word" && Name(parameter[start + 1].Value);
            return left == 4 && Is(parameter[start], "BUFFER") && parameter[start + 1].Kind == "word" && Name(parameter[start + 1].Value)
                && Is(parameter[start + 2], "FOR") && ObjectName(parameter[start + 3]);
        }

        private static bool ObjectParametersShape(T[] parameters)
        {
            foreach (var parameter in ObjectParameterGroups(parameters))
            {
                if (parameter.Length == 0) return false;
                var start = new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(word => Is(parameter[0], word)) ? 1 : 0;
                if (ComplexObjectParameter(parameter, start)) continue;
                if (parameter.Length - start != 3 || parameter[start].Kind != "word" || !Name(parameter[start].Value)
                    || !Is(parameter[start + 1], "AS") || !ObjectName(parameter[start + 2])) return false;
            }
            return true;
        }

        private void CaptureObjectParameters(T[] parameters, string scope)
        {
            foreach (var parameter in ObjectParameterGroups(parameters))
            {
                var start = new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(word => Is(parameter[0], word)) ? 1 : 0;
                if (typedData && CaptureDataParameter(parameter, start, scope)) continue;
                if (ComplexObjectParameter(parameter, start))
                { Gap("STRUCT_OBJECT_PARAMETER", "Parámetro DATASET/TABLE/BUFFER o handle de datos opaco; no se inventa una declaración escalar.", Span(parameter), true); continue; }
                Scalar(parameter, scope, AblDeclarationKind.Parameter, Span(parameter));
            }
        }

        private void Routine(T[] s, EvidenceLocation location)
        {
            var function = Is(s[0], "FUNCTION");
            var name = s.ElementAtOrDefault(1);
            if (name?.Kind != "word" || !Name(name.Value))
            { Gap("STRUCT_ROUTINE_NAME", "Nombre de rutina no literal/simple.", location, true); _complete = false; return; }
            var forward = function && s.Any(x => Is(x, "FORWARD"));
            var unsupported = s.Any(x => Is(x, "EXTERNAL") || Is(x, "SUPER") || Is(x, "IN")) || Scope != MainScope
                || _stack.Any(frame => frame.Kind == "CLASS");
            var headerValid = s[^1].Kind == ":" || forward && s[^1].Kind == ".";
            string? type = null;
            if (function)
            {
                var returns = Array.FindIndex(s, x => Is(x, "RETURNS"));
                if (returns >= 0 && returns + 1 < s.Length && PrimitiveTypes.Contains(s[returns + 1].Value)) type = s[returns + 1].Value;
                else Gap("STRUCT_RETURN_TYPE", "Tipo de retorno no resuelto en el subconjunto escalar.", location, true);
            }
            if (unsupported || !headerValid)
                Gap("STRUCT_ROUTINE_UNSUPPORTED", "Rutina externa/anidada/cabecera no soportada; no se considera definición local inequívoca.", location, true);
            if (_stack.Any(frame => frame.Kind == "CLASS" || frame.RoutineIndex is not null)) _complete = false;
            Tick(); var id = Id("routine", name.Value, location);
            var index = _routines.Count;
            _routines.Add(new(id, name.Value, forward ? AblRoutineKind.FunctionForward : function ? AblRoutineKind.Function : AblRoutineKind.Procedure,
                type, location, null, forward, !forward && !unsupported && headerValid));
            if (function) Parameters(s, id);
            if (!forward && s[^1].Kind == ":") Push(new(function ? "FUNCTION" : "PROCEDURE", index, unsupported));
            else if (!forward)
            { _complete = false; Push(new(function ? "FUNCTION" : "PROCEDURE", index, Unknown: true)); }
        }

        private void Parameters(T[] s, string scope)
        {
            var open = Array.FindIndex(s, x => x.Kind == "(");
            var close = Array.FindLastIndex(s, x => x.Kind == ")");
            if (open < 0 || close < open) { Gap("STRUCT_PARAMETERS", "Firma de función sin lista de parámetros soportada.", Span(s), true); return; }
            var start = open + 1;
            for (var i = start; i <= close; i++)
                if (i == close || s[i].Kind == ",")
                {
                    if (i > start) Scalar(s[start..i], scope, AblDeclarationKind.Parameter, Span(s[start..i]));
                    start = i + 1;
                }
        }

        private void End(T[] s, EvidenceLocation location)
        {
            if (_stack.Count == 0) { Gap("STRUCT_END_WITHOUT_SCOPE", "END sin ámbito conocido.", location, true); _complete = false; _scopeUncertain = true; return; }
            var top = _stack[^1];
            var explicitKind = s.Length == 3 && s[1].Kind == "word" ? s[1].Value.ToUpperInvariant() : null;
            if (top.CloseHeader is { } header)
            {
                if (s.Length != 2 || s[^1].Kind != ".")
                { Gap("STRUCT_END_MISMATCH", "CLOSE requiere END. coincidente; alcance posterior desconocido.", location, true); _complete = false; _scopeUncertain = true; }
                else Gap("STRUCT_CLOSE_BODY", "Cuerpo textual CLOSE conservado; no prueba activacion ni efectos.",
                    new(header.ByteOffset + header.ByteLength, location.ByteOffset + location.ByteLength - header.ByteOffset - header.ByteLength, "CLOSE body"));
                _stack.RemoveAt(_stack.Count - 1);
                return;
            }
            if (top.RoutineIndex is { } index)
            {
                var valid = explicitKind == top.Kind && s[^1].Kind == ".";
                var routine = _routines[index];
                _routines[index] = routine with { Body = new(routine.Header.ByteOffset + routine.Header.ByteLength,
                    location.ByteOffset + location.ByteLength - routine.Header.ByteOffset - routine.Header.ByteLength, routine.Name), Closed = valid };
                if (!valid) { Gap("STRUCT_ROUTINE_END", "Rutina sin END explícito coincidente con su tipo declarado.", location, true); _complete = false; _scopeUncertain = true; }
                _stack.RemoveAt(_stack.Count - 1); return;
            }
            if (explicitKind is not null && explicitKind != top.Kind || (top.Kind is "CLASS" or "FINALLY" or "CATCH") && (explicitKind != top.Kind || s[^1].Kind != "."))
            { Gap("STRUCT_END_MISMATCH", "Cierre no coincide con el bloque abierto; no se adivina alcance.", location, true); _complete = false; _scopeUncertain = true; }
            _stack.RemoveAt(_stack.Count - 1);
        }

        private void Declaration(T[] s, string? scope, EvidenceLocation location)
        {
            if (typedData && DataDeclaration(s, scope, location)) return;
            if (classMembers && ClassVariable(s, scope, location)) return;
            if (explicitTempBuffers && s.Length > 5 && Is(s[1], "BUFFER") && s[2].Kind == "word" && Name(s[2].Value) && Is(s[3], "FOR") && Is(s[4], "TEMP-TABLE"))
            {
                var complete = s.Length == 7 && s[^1].Kind == "." && s[5].Kind == "word" && Name(s[5].Value);
                Tick(); _declarations.Add(new AblDeclaration(Id("buffer", s[2].Value, location), s[2].Value, AblDeclarationKind.Buffer,
                    null, null, complete ? s[5].Value : null, scope, location, complete) { TargetKind = "TemporaryTable" });
                if (!complete) Gap("STRUCT_BUFFER_OPTIONS", "Destino temporal u opciones de buffer fuera del subconjunto.", location, true);
                return;
            }
            if (s.Length > 4 && Is(s[1], "BUFFER") && Name(s[2].Value) && Is(s[3], "FOR") && Qualified(s[4]))
            {
                var complete = s.Length == 6 && s[^1].Kind == ".";
                Tick(); _declarations.Add(new(Id("buffer", s[2].Value, location), s[2].Value, AblDeclarationKind.Buffer,
                    null, null, s[4].Value, scope, location, complete));
                if (!complete) Gap("STRUCT_BUFFER_OPTIONS", "Opciones de buffer fuera del subconjunto.", location, true);
                return;
            }
            if (s.Length > 2 && Is(s[1], "VARIABLE")) { Scalar(s[2..^1], scope, AblDeclarationKind.Variable, location); return; }
            var direction = s.Length > 1 && new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(x => Is(s[1], x));
            var parameter = direction ? 2 : 1;
            if (s.Length > parameter && Is(s[parameter], "PARAMETER"))
            {
                var body = (direction ? s[1..2].Concat(s[(parameter + 1)..^1]) : s[(parameter + 1)..^1]).ToArray();
                Scalar(body, scope, AblDeclarationKind.Parameter, location); return;
            }
            Gap("STRUCT_DECLARATION", "DEFINE fuera del subconjunto VARIABLE/PARAMETER escalar o BUFFER FOR.", location, true);
        }

        // A class member is not a unit-global variable. Keep nominal ownership separate
        // from ScopeId until class-scope lookup exists; never infer inheritance/dispatch.
        private bool ClassVariable(T[] s, string? scope, EvidenceLocation location)
        {
            var p = 1; var modifiers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var invalid = false;
            while (p < s.Length && new[] { "PRIVATE", "PROTECTED", "PUBLIC", "STATIC" }.Any(m => Is(s[p], m)))
                invalid |= !modifiers.Add(s[p++].Value);
            var inClass = _stack.Count == 1 && _stack[0].Kind == "CLASS" && !_stack[0].Unknown && scope is not null;
            if (modifiers.Count == 0 && !(inClass && p < s.Length && Is(s[p], "VARIABLE"))) return false;
            if (!inClass || invalid || modifiers.Count(m => !m.Equals("STATIC", StringComparison.OrdinalIgnoreCase)) > 1
                || p >= s.Length || !Is(s[p], "VARIABLE") || s[^1].Kind != ".")
            {
                Gap("STRUCT_CLASS_MEMBER_UNSUPPORTED", "Modificadores o ámbito de miembro fuera del subconjunto; no se promueve a variable global.", location, true);
                return true;
            }
            var before = _declarations.Count;
            Scalar(s[(p + 1)..^1], null, AblDeclarationKind.Variable, location);
            if (_declarations.Count > before)
                _declarations[^1] = _declarations[^1] with { DeclaringClass = _stack[0].DeclaredName };
            Gap("STRUCT_CLASS_MEMBER_SCOPE", "Miembro declarado de " + _stack[0].DeclaredName
                + "; ámbito nominal conservado, lookup de clase, herencia y despacho no resueltos.", location, true);
            return true;
        }

        private void Scalar(T[] s, string? scope, AblDeclarationKind kind, EvidenceLocation location)
        {
            var n = 0; string? direction = null;
            if (s.Length > 0 && new[] { "INPUT", "OUTPUT", "INPUT-OUTPUT" }.Any(x => Is(s[0], x))) { direction = s[0].Value; n++; }
            else if (kind == AblDeclarationKind.Parameter) direction = "INPUT";
            if (n >= s.Length || !Name(s[n].Value) || s[n].Kind != "word")
            { Gap("STRUCT_DECLARATION_NAME", "Nombre/parámetro no soportado; no se inventa declaración.", location, true); return; }
            var name = s[n++].Value; string? type = null;
            if (n + 1 < s.Length && Is(s[n], "AS") && PrimitiveTypes.Contains(s[n + 1].Value)) { type = s[n + 1].Value; n += 2; }
            var complete = type is not null && (n == s.Length || n + 1 == s.Length && Is(s[n], "NO-UNDO"));
            Tick(); _declarations.Add(new(Id("declaration", name, location), name, kind, direction, type, null, scope, location, complete));
            if (!complete) Gap("STRUCT_DECLARATION_TYPE", "Tipo/atributos fuera del subconjunto; AS/LIKE/clases no se resuelven por inferencia.", location, true);
        }

        private void Data(T[] s, int op, string? scope, EvidenceLocation location)
        {
            var operation = s[op].Value.ToUpperInvariant(); var n = op + 1;
            if (operation == "FOR" && n < s.Length && Is(s[n], "EACH")) { operation = "FOR EACH"; n++; }
            if (operation is not ("FIND" or "FOR EACH" or "CREATE" or "DELETE" or "ASSIGN"))
            {
                if (Qualified(s[op]) && s[op].Value.Contains('.') && n < s.Length && s[n].Kind == "=")
                    Gap("STRUCT_IMPLICIT_ASSIGNMENT", "Asignación implícita no interpretada en este incremento.", location);
                return;
            }
            if (operation == "FIND" && n < s.Length && new[] { "FIRST", "LAST", "NEXT", "PREV", "CURRENT" }.Any(x => Is(s[n], x))) n++;
            string? target = n < s.Length && Qualified(s[n]) ? s[n].Value : null;
            if (operation is "CREATE" or "DELETE" && target is not null && new[] { "BUFFER", "QUERY", "WIDGET", "OBJECT", "PROCEDURE", "FILE", "ALIAS", "SOCKET", "SERVER" }.Contains(target, StringComparer.OrdinalIgnoreCase)) target = null;
            if (operation == "ASSIGN")
            {
                var depth = 0; var equals = 0;
                foreach (var token in s.Skip(n)) { depth += token.Kind == "(" ? 1 : token.Kind == ")" ? -1 : 0; if (depth == 0 && token.Kind == "=") equals++; }
                if (n + 1 >= s.Length || s[n + 1].Kind != "=" || equals != 1 || s.Any(x => x.Kind == ":" || Is(x, "WHEN")))
                { target = null; Gap("STRUCT_ASSIGN_COMPLEX", "ASSIGN múltiple/compuesto/frame/atributo/WHEN no se interpreta como escritura de campo.", location); }
            }
            if (operation == "FOR EACH" && s.Any(x => x.Kind == ",")) Gap("STRUCT_MULTI_RECORD", "FOR EACH compuesto: solo se conserva la primera referencia textual.", location);
            Tick(); _data.Add(new(Id("data:" + operation, target ?? "?", location), operation, target, scope, location, null));
            if (target is null) Gap("STRUCT_DATA_TARGET", "Destino de operación no resuelto en el subconjunto; puede ser objeto, buffer dinámico u otra forma.", location);
        }

        public AblStructureDraft Finish(AblDraft lexical, AnalysisProfile profile)
        {
            _complete &= lexical.Complete;
            foreach (var diagnostic in lexical.Diagnostics.Where(x => x.Code != "RUN_UNBOUND"))
                Gap(diagnostic.Code, diagnostic.Message, diagnostic.Location);
            _safe &= _complete && !string.IsNullOrWhiteSpace(profile.LanguageVersion);
            foreach (var group in _routines.Where(x => x.IsDefinition).GroupBy(x => x.Kind + ":" + x.Name.ToUpperInvariant()).Where(x => x.Count() > 1))
                Gap("STRUCT_DUPLICATE_ROUTINE", "Más de una definición del mismo nombre/tipo; no se escoge una por orden.", group.First().Header);
            if (_routines.Any(x => x.IsDefinition && !x.Closed)) { _safe = false; _complete = false; Gap("STRUCT_UNCLOSED_ROUTINE", "Definición sin cuerpo cerrado."); }
            try
            {
                var routinesByName = _routines.Where(x => x.IsDefinition && x.Closed).GroupBy(x => x.Kind + ":" + x.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
                var buffersByName = _declarations.Where(x => x.Kind == AblDeclarationKind.Buffer && x.DetailsComplete)
                    .GroupBy(x => (x.ScopeId ?? "?") + "|" + x.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase);
                foreach (var reference in lexical.References.Where(x => x.Kind is not AblReferenceKind.Include and not AblReferenceKind.Preprocessor))
                {
                    Tick(); var scope = ScopeAt(reference.Location.ByteOffset);
                    var binding = reference.Kind == AblReferenceKind.Dynamic ? AblLocalBinding.Dynamic
                        : reference.Kind == AblReferenceKind.RunExternal ? AblLocalBinding.External : AblLocalBinding.Unresolved;
                    _calls.Add(new(Id("run", reference.Target ?? "?", reference.Location), AblCallKind.Run, reference.Target, scope, reference.Location, binding, null));
                }
                foreach (var expression in _expressions)
                {
                    Tick(); _calls.Add(new(Id("function", expression.Name, expression.Location), AblCallKind.Function, expression.Name, expression.Scope,
                        expression.Location, expression.Name.Equals("DYNAMIC-FUNCTION", StringComparison.OrdinalIgnoreCase) ? AblLocalBinding.Dynamic : AblLocalBinding.Unresolved, null));
                }
                for (var i = 0; i < _calls.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested(); var call = _calls[i];
                    if (call.Binding is AblLocalBinding.Dynamic or AblLocalBinding.External) continue;
                    var candidates = routinesByName.GetValueOrDefault((call.Kind == AblCallKind.Run ? AblRoutineKind.Procedure : AblRoutineKind.Function) + ":" + call.Name) ?? [];
                    var binding = !_safe || call.ScopeId is null ? AblLocalBinding.ContextDependent : candidates.Count > 1 ? AblLocalBinding.Ambiguous
                        : candidates.Count == 1 ? AblLocalBinding.UniqueLocalDefinition : AblLocalBinding.Unresolved;
                    _calls[i] = call with { Binding = binding, RoutineId = binding == AblLocalBinding.UniqueLocalDefinition ? candidates[0].Id : null };
                    if (binding != AblLocalBinding.UniqueLocalDefinition) Gap("STRUCT_CALL_" + binding.ToString().ToUpperInvariant(), "Llamada candidata sin definición local inequívoca.", call.Location);
                }
                for (var i = 0; i < _data.Count; i++)
                {
                    cancellation.ThrowIfCancellationRequested(); var data = _data[i]; var name = data.TargetName?.Split('.')[0];
                    var local = buffersByName.GetValueOrDefault((data.ScopeId ?? "?") + "|" + name) ?? [];
                    if (local.Count == 0 && data.ScopeId != MainScope) local = buffersByName.GetValueOrDefault(MainScope + "|" + name) ?? [];
                    if (_safe && data.ScopeId is not null && local.Count == 1) _data[i] = data with { BufferDeclarationId = local[0].Id };
                }
            }
            catch (BudgetExceeded) { _complete = false; _safe = false; Gap("STRUCT_BUDGET", "Presupuesto de entidades agotado al relacionar; salida parcial."); }
            catch (OperationCanceledException) { _complete = false; _safe = false; Gap("STRUCT_CANCELLED", "Cancelación conservada como estructura parcial."); }
            if (_data.Count > 0) Gap("STRUCT_SCHEMA_UNRESOLVED", "Nombres de operaciones/targets son referencias textuales: no se resolvió esquema, tabla, campo ni efecto transaccional.");
            if (!_complete && _diagnostics.Count == 0) Gap("STRUCT_PARTIAL", "Estructura parcial sin cierre suficiente.");
            if (!_safe) for (var i = 0; i < _calls.Count; i++)
                if (_calls[i].Binding == AblLocalBinding.UniqueLocalDefinition) _calls[i] = _calls[i] with { Binding = AblLocalBinding.ContextDependent, RoutineId = null };
            if (!_safe) for (var i = 0; i < _data.Count; i++) _data[i] = _data[i] with { BufferDeclarationId = null };
            return new(_complete, _safe, lexical.Encoding, lexical.Tokens, _routines, _declarations, _calls, _data, _diagnostics, lexical.Limits, limits) { DataDeclarations = typedData ? _dataDeclarations : null };
        }
    }
}
